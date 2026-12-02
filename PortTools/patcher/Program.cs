using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>
/// OngekiPatcher — Reproducible, read-only-source Mono.Cecil patcher for Ongeki (SDDT) -> Android.
/// Never modifies the source PC directory; reads from --src-managed and writes patched copies to --out-managed.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        string pcDir = Environment.GetEnvironmentVariable("ONGEKI_PC_DIR") ?? ".";
        string srcManaged = Path.Combine(pcDir, Path.Combine("mu3_Data", "Managed"));
        string outManaged = Path.GetFullPath(Path.Combine("..", Path.Combine("build", "Managed")));
        string shimDll    = Path.Combine(outManaged, "OngekiAndroidShim.dll");

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--src" && i + 1 < args.Length) srcManaged = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outManaged = args[++i];
            else if (args[i] == "--shim" && i + 1 < args.Length) shimDll = args[++i];
        }

        if (!File.Exists(shimDll))
        {
            Console.Error.WriteLine("ERROR: OngekiAndroidShim.dll not found at " + shimDll);
            return 1;
        }

        Directory.CreateDirectory(outManaged);

        // Read shim assembly to discover implemented AMDaemonBackend & PathRedirect methods
        var shimResolver = new DefaultAssemblyResolver();
        shimResolver.AddSearchDirectory(srcManaged);
        shimResolver.AddSearchDirectory(outManaged);
        using var shimAsm = AssemblyDefinition.ReadAssembly(shimDll, new ReaderParameters { AssemblyResolver = shimResolver });
        var amBackendType   = shimAsm.MainModule.GetType("OngekiAndroidShim.AMDaemonBackend");
        var pathRedirType   = shimAsm.MainModule.GetType("OngekiAndroidShim.PathRedirect");
        var touchUiType     = shimAsm.MainModule.GetType("OngekiAndroidShim.OngekiTouchUI");
        var nativeShimsType = shimAsm.MainModule.GetType("OngekiAndroidShim.NativeShims");
        var dataCacheType   = shimAsm.MainModule.GetType("OngekiAndroidShim.DataCacheHelper");
        var abShimType      = shimAsm.MainModule.GetType("OngekiAndroidShim.AssetBundleShim");
        var pureDeflateType = shimAsm.MainModule.GetType("OngekiAndroidShim.PureDeflateStream");

        var amBackendMethods = new Dictionary<string, MethodDefinition>();
        foreach (var m in amBackendType.Methods)
            if (m.IsStatic && m.IsPublic) amBackendMethods[m.Name] = m;

        var nativeShimMethods = new Dictionary<string, MethodDefinition>();
        foreach (var m in nativeShimsType.Methods)
            if (m.IsStatic && m.IsPublic) nativeShimMethods[m.Name] = m;

        // Copy unmodified framework / helper DLLs (we'll overwrite the 3 patched ones)
        // NOTE: UnityEngine.dll, UnityEngine.UI.dll, UnityEngine.Networking.dll, mscorlib.dll, System*.dll
        // will be taken from Unity 5.6.7f1 AndroidPlayer so they match Android libmono.so/libunity.so!
        string[] gameOnlyDlls = { "TextMeshPro.dll", "zxing.unity.dll" };
        foreach (var name in gameOnlyDlls)
        {
            string sp = Path.Combine(srcManaged, name);
            if (File.Exists(sp))
            {
                File.Copy(sp, Path.Combine(outManaged, name), true);
                Console.WriteLine("COPIED: " + name);
            }
        }

        PatchAMDaemon(
            Path.Combine(srcManaged, "AMDaemon.NET.dll"),
            Path.Combine(outManaged, "AMDaemon.NET.dll"),
            srcManaged, outManaged, amBackendMethods);

        PatchGameAssembly(
            Path.Combine(srcManaged, "Assembly-CSharp-firstpass.dll"),
            Path.Combine(outManaged, "Assembly-CSharp-firstpass.dll"),
            srcManaged, outManaged, pathRedirType, touchUiType, dataCacheType, abShimType, pureDeflateType, nativeShimMethods, isMain: false);

        string mainAsmSrc = Path.Combine(srcManaged, "Assembly-CSharp.dll");
        string monomodCandidate = Path.GetFullPath(Path.Combine(outManaged, "..", "Managed_monomod", "Assembly-CSharp.dll"));
        if (File.Exists(monomodCandidate))
        {
            Console.WriteLine("Using MonoMod pre-patched Assembly-CSharp.dll: " + monomodCandidate);
            mainAsmSrc = monomodCandidate;
        }

        PatchGameAssembly(
            mainAsmSrc,
            Path.Combine(outManaged, "Assembly-CSharp.dll"),
            srcManaged, outManaged, pathRedirType, touchUiType, dataCacheType, abShimType, pureDeflateType, nativeShimMethods, isMain: true);

        Console.WriteLine("ALL PATCHES SUCCEEDED!");
        return 0;
    }

    static void PatchAMDaemon(
        string srcPath, string dstPath, string srcManaged, string outManaged,
        Dictionary<string, MethodDefinition> backendMethods)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(srcManaged);
        resolver.AddSearchDirectory(outManaged);

        using var asm = AssemblyDefinition.ReadAssembly(srcPath,
            new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        var mod = asm.MainModule;

        int wired = 0, stubbed = 0;
        foreach (var t in AllTypes(mod))
        {
            foreach (var m in t.Methods)
            {
                if (m.PInvokeInfo == null) continue;
                if (!m.PInvokeInfo.Module.Name.Equals("amdaemon_api", StringComparison.OrdinalIgnoreCase)) continue;

                // Convert P/Invoke into pure IL managed method (order matters in Mono.Cecil!)
                m.PInvokeInfo = null;
                m.IsPInvokeImpl = false;
                m.Attributes &= ~MethodAttributes.PInvokeImpl;
                m.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
                m.Body = new MethodBody(m);
                var il = m.Body.GetILProcessor();

                if (backendMethods.TryGetValue(m.Name, out var target) &&
                    target.Parameters.Count == m.Parameters.Count)
                {
                    var imported = mod.ImportReference(target);
                    for (int i = 0; i < m.Parameters.Count; i++)
                    {
                        il.Append(il.Create(OpCodes.Ldarg, m.Parameters[i]));
                    }
                    il.Append(il.Create(OpCodes.Call, imported));
                    il.Append(il.Create(OpCodes.Ret));
                    wired++;
                }
                else
                {
                    EmitDefaultReturn(m, il);
                    stubbed++;
                }
            }
        }

        asm.Write(dstPath);
        Console.WriteLine($"PATCHED AMDaemon.NET.dll: {wired} wired to AMDaemonBackend, {stubbed} safely stubbed.");
    }

    static void PatchGameAssembly(
        string srcPath, string dstPath, string srcManaged, string outManaged,
        TypeDefinition pathRedirType, TypeDefinition touchUiType, TypeDefinition dataCacheType,
        TypeDefinition abShimType, TypeDefinition pureDeflateType,
        Dictionary<string, MethodDefinition> nativeShimMethods, bool isMain)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(srcManaged);
        resolver.AddSearchDirectory(outManaged);

        using var asm = AssemblyDefinition.ReadAssembly(srcPath,
            new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
        var mod = asm.MainModule;

        var getDataPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetDataPath"));
        var getStreamingPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetStreamingAssetsPath"));
        var getOptionPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetOptionPath"));
        var enumOptionDirs = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "EnumerateOptionDirectories"));
        var getPersistPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetPersistentDataPath"));
        var resolveDBPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "ResolveDBPath"));
        var resolveIniPath = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "ResolveIniPath"));
        var getPrivProf = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetPrivateProfileString"));
        var writePrivProf = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "WritePrivateProfileString"));
        var setUnhEx = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "SetUnhandledExceptionFilter"));
        var getCurTid = mod.ImportReference(pathRedirType.Methods.First(m => m.Name == "GetCurrentThreadId"));
        var touchAutoInit = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "AutoInit"));
        var hookLoadSceneAsync = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "HookLoadSceneAsync"));
        var isAsyncDone = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "IsAsyncDone"));
        var getAsyncProgress = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "GetAsyncProgress"));
        var sanitizeObj = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "SanitizeObject"));
        var sanitizeParticles = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "SanitizeParticles"));
        var getLeverNorm = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "GetLeverNormalized"));
        var getLeverDirect = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "GetLeverDirect"));
        var clampBattleRt = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "ClampBattleRenderTextureSize"));
        var clampRtAA = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "ClampRenderTextureAA"));
        var createDummySS = mod.ImportReference(touchUiType.Methods.First(m => m.Name == "CreateDummyScreenshot"));
        var dataCacheTryGet = mod.ImportReference(dataCacheType.Methods.First(m => m.Name == "TryGet"));
        var getFilesCI = mod.ImportReference(dataCacheType.Methods.First(m => m.Name == "GetFilesCaseInsensitive"));
        var tryPopFumen = mod.ImportReference(dataCacheType.Methods.First(m => m.Name == "TryPopulateFumenAnalysisCache"));
        var abLoadFromFile = mod.ImportReference(abShimType.Methods.First(m => m.Name == "LoadFromFile"));
        var abLoadFromFileAsync = mod.ImportReference(abShimType.Methods.First(m => m.Name == "LoadFromFileAsync"));
        var pureDeflateTypeRef = mod.ImportReference(pureDeflateType);
        var pureDeflateCtor2 = mod.ImportReference(pureDeflateType.Methods.First(m => m.IsConstructor && m.Parameters.Count == 2));
        var pureDeflateCtor3 = mod.ImportReference(pureDeflateType.Methods.First(m => m.IsConstructor && m.Parameters.Count == 3));

        int pathCalls = 0, pinvokesFixed = 0, pinvokesWired = 0, extraPatches = 0;

        foreach (var t in AllTypes(mod))
        {
            foreach (var m in t.Methods)
            {
                // 1. Replace ALL native P/Invokes with managed NativeShims / PathRedirect / safe stubs
                if (m.PInvokeInfo != null)
                {
                    string modName = m.PInvokeInfo.Module.Name.ToLowerInvariant();
                    string epName = m.PInvokeInfo.EntryPoint ?? m.Name;

                    m.PInvokeInfo = null;
                    m.IsPInvokeImpl = false;
                    m.Attributes &= ~MethodAttributes.PInvokeImpl;
                    m.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
                    m.Body = new MethodBody(m);
                    var il = m.Body.GetILProcessor();

                    if (m.Name == "GetPrivateProfileString" && m.Parameters.Count == 6)
                    {
                        for (int i = 0; i < 6; i++) il.Append(il.Create(OpCodes.Ldarg, m.Parameters[i]));
                        il.Append(il.Create(OpCodes.Call, getPrivProf));
                        il.Append(il.Create(OpCodes.Ret));
                        pinvokesWired++;
                    }
                    else if (m.Name == "WritePrivateProfileString" && m.Parameters.Count == 4)
                    {
                        for (int i = 0; i < 4; i++) il.Append(il.Create(OpCodes.Ldarg, m.Parameters[i]));
                        il.Append(il.Create(OpCodes.Call, writePrivProf));
                        il.Append(il.Create(OpCodes.Ret));
                        pinvokesWired++;
                    }
                    else if (m.Name == "SetUnhandledExceptionFilter" && m.Parameters.Count == 1)
                    {
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Call, setUnhEx));
                        il.Append(il.Create(OpCodes.Ret));
                        pinvokesWired++;
                    }
                    else if (m.Name == "GetCurrentThreadId" && m.Parameters.Count == 0)
                    {
                        il.Append(il.Create(OpCodes.Call, getCurTid));
                        il.Append(il.Create(OpCodes.Ret));
                        pinvokesWired++;
                    }
                    else if ((nativeShimMethods.TryGetValue(epName, out var target) || nativeShimMethods.TryGetValue(m.Name, out target))
                             && target.Parameters.Count == m.Parameters.Count)
                    {
                        var imported = mod.ImportReference(target);
                        for (int i = 0; i < m.Parameters.Count; i++)
                            il.Append(il.Create(OpCodes.Ldarg, m.Parameters[i]));
                        il.Append(il.Create(OpCodes.Call, imported));
                        il.Append(il.Create(OpCodes.Ret));
                        pinvokesWired++;
                    }
                    else
                    {
                        EmitDefaultReturn(m, il);
                    }
                    pinvokesFixed++;
                    continue;
                }

                if (!m.HasBody) continue;

                // 2. Rewrite Application.dataPath / streamingAssetsPath / persistentDataPath
                //    AND UnityEngine.AssetBundle.LoadFromFile* -> AssetBundleShim
                //    AND DataStudioManager.Loader Directory.GetFiles -> DataCacheHelper.GetFilesCaseInsensitive
                //    AND System.IO.Compression.DeflateStream -> PureDeflateStream (no libMonoPosixHelper.so on Android!)
                foreach (var v in m.Body.Variables)
                {
                    if (v.VariableType.FullName == "System.IO.Compression.DeflateStream")
                        v.VariableType = pureDeflateTypeRef;
                }
                bool isDataLoader = (t.FullName == "MU3.Data.DataStudioManager/Loader");
                foreach (var ins in m.Body.Instructions)
                {
                    if (ins.OpCode.Code == Code.Newobj && ins.Operand is MethodReference ctorMr &&
                        ctorMr.DeclaringType.FullName == "System.IO.Compression.DeflateStream")
                    {
                        if (ctorMr.Parameters.Count == 3) { ins.Operand = pureDeflateCtor3; extraPatches++; }
                        else if (ctorMr.Parameters.Count == 2) { ins.Operand = pureDeflateCtor2; extraPatches++; }
                        continue;
                    }
                    if (ins.OpCode.Code != Code.Call && ins.OpCode.Code != Code.Callvirt) continue;
                    if (ins.Operand is not MethodReference mr) continue;
                    if (mr.DeclaringType.FullName == "System.IO.Compression.DeflateStream")
                    {
                        var repl = pureDeflateType.Methods.FirstOrDefault(pm => pm.Name == mr.Name && pm.Parameters.Count == mr.Parameters.Count);
                        if (repl != null) { ins.Operand = mod.ImportReference(repl); extraPatches++; continue; }
                    }
                    string fn = mr.FullName;
                    if (fn == "System.String UnityEngine.Application::get_dataPath()")
                    {
                        ins.Operand = getDataPath; pathCalls++;
                    }
                    else if (fn == "System.String UnityEngine.Application::get_streamingAssetsPath()")
                    {
                        ins.Operand = getStreamingPath; pathCalls++;
                    }
                    else if (fn == "System.String UnityEngine.Application::get_persistentDataPath()")
                    {
                        ins.Operand = getPersistPath; pathCalls++;
                    }
                    else if (fn == "UnityEngine.AssetBundle UnityEngine.AssetBundle::LoadFromFile(System.String)")
                    {
                        ins.Operand = abLoadFromFile; extraPatches++;
                    }
                    else if (fn == "UnityEngine.AssetBundleCreateRequest UnityEngine.AssetBundle::LoadFromFileAsync(System.String)")
                    {
                        ins.Operand = abLoadFromFileAsync; extraPatches++;
                    }
                    else if (isDataLoader && fn == "System.String[] System.IO.Directory::GetFiles(System.String,System.String,System.IO.SearchOption)")
                    {
                        ins.Operand = getFilesCI; extraPatches++;
                    }
                    else if (fn == "UnityEngine.AsyncOperation UnityEngine.SceneManagement.SceneManager::LoadSceneAsync(System.String,UnityEngine.SceneManagement.LoadSceneMode)")
                    {
                        ins.Operand = hookLoadSceneAsync; extraPatches++;
                    }
                    else if (t.FullName == "MU3.SceneLoader" && fn == "System.Boolean UnityEngine.AsyncOperation::get_isDone()")
                    {
                        ins.OpCode = OpCodes.Call;
                        ins.Operand = isAsyncDone; extraPatches++;
                    }
                    else if (t.FullName == "MU3.SceneLoader" && fn == "System.Single UnityEngine.AsyncOperation::get_progress()")
                    {
                        ins.OpCode = OpCodes.Call;
                        ins.Operand = getAsyncProgress; extraPatches++;
                    }
                }

                if (!isMain) continue;

                // 3. Patch DBLoader.loadAll(string dirPath): dirPath = PathRedirect.ResolveDBPath(dirPath)
                if (t.FullName == "MU3.DB.DBLoader" && m.Name == "loadAll" && m.Parameters.Count == 1)
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                    il.InsertBefore(first, il.Create(OpCodes.Call, resolveDBPath));
                    il.InsertBefore(first, il.Create(OpCodes.Starg_S, m.Parameters[0]));
                    extraPatches++;
                }

                // 4. Patch MU3.IniFile.construct(string filename): filename = PathRedirect.ResolveIniPath(filename)
                if (t.FullName == "MU3.IniFile" && m.Name == "construct" && m.Parameters.Count == 1)
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
                    il.InsertBefore(first, il.Create(OpCodes.Call, resolveIniPath));
                    il.InsertBefore(first, il.Create(OpCodes.Starg_S, m.Parameters[0]));
                    extraPatches++;
                }

                // 5. Disable COM3 LED board serial port on Android (force Bd15093_6IF into clean dummy mode)
                if (t.FullName == "MU3.Mecha.Bd15093_6IF")
                {
                    if (m.Name == "isDummy")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_1));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "_construct" && m.Parameters.Count == 1)
                    {
                        // Store _initParam = param; skip constructing Bd15093_6Control (no COM3!)
                        var initParamField = t.Fields.FirstOrDefault(f => f.Name == "_initParam");
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        if (initParamField != null)
                        {
                            il.Append(il.Create(OpCodes.Ldarg_0));
                            il.Append(il.Create(OpCodes.Ldarg_1));
                            il.Append(il.Create(OpCodes.Stfld, initParamField));
                        }
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "_preExecute" || m.Name == "_postExecute" || m.Name == "_setLedColor" || m.Name == "_clearError")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "_getLedAnimeSpeed")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_R4, 1.0f));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "_isFinishedFirmUpdate" && m.Parameters.Count == 1)
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldarg_1));
                        il.Append(il.Create(OpCodes.Ldc_I4_1));
                        il.Append(il.Create(OpCodes.Stind_I1));
                        il.Append(il.Create(OpCodes.Ldc_I4_1));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "_getBoardInfo")
                    {
                        var boardInfoType = mod.GetType("MU3.Mecha.BoardInfo");
                        var ctor = boardInfoType?.Methods.FirstOrDefault(x => x.IsConstructor && x.Parameters.Count == 0);
                        if (ctor != null)
                        {
                            var il = m.Body.GetILProcessor();
                            m.Body.Instructions.Clear();
                            m.Body.ExceptionHandlers.Clear();
                            m.Body.Variables.Clear();
                            il.Append(il.Create(OpCodes.Newobj, ctor));
                            il.Append(il.Create(OpCodes.Ret));
                            extraPatches++;
                        }
                    }
                }

                // 5b. Force lever calibration bounds to always report valid on Android touch slider
                if (t.FullName == "MU3.AM.BackupSetting" && (m.Name == "isLeverMoveMinValid" || m.Name == "isLeverMoveMaxValid"))
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ldc_I4_1));
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 5c. Skip QR Camera init & Warning screen in MU3.Sequence.Initialize (LoadBoost style)
                if (t.FullName == "MU3.Sequence.Initialize")
                {
                    if (m.Name == "Enter_InitQRReader")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "Execute_InitQRReader")
                    {
                        var setNextRef = m.Body.Instructions
                            .Select(i => i.Operand as MethodReference)
                            .FirstOrDefault(mr => mr != null && mr.Name == "setNextState");
                        if (setNextRef != null)
                        {
                            var il = m.Body.GetILProcessor();
                            m.Body.Instructions.Clear();
                            m.Body.ExceptionHandlers.Clear();
                            m.Body.Variables.Clear();
                            il.Append(il.Create(OpCodes.Ldarg_0));
                            il.Append(il.Create(OpCodes.Ldc_I4_4)); // EState.CheckDelivery = 4
                            il.Append(il.Create(OpCodes.Call, setNextRef));
                            il.Append(il.Create(OpCodes.Ret));
                            extraPatches++;
                        }
                    }
                    else if (m.Name == "Enter_Warning" || m.Name == "Enter_CollabSetting")
                    {
                        var setNextRef = t.Methods
                            .Where(x => x.HasBody)
                            .SelectMany(x => x.Body.Instructions)
                            .Select(i => i.Operand as MethodReference)
                            .FirstOrDefault(mr => mr != null && mr.Name == "setNextState");
                        if (setNextRef != null)
                        {
                            var il = m.Body.GetILProcessor();
                            m.Body.Instructions.Clear();
                            m.Body.ExceptionHandlers.Clear();
                            m.Body.Variables.Clear();
                            il.Append(il.Create(OpCodes.Ldarg_0));
                            il.Append(il.Create(OpCodes.Ldc_I4, 10)); // EState.StateEnd = 10
                            il.Append(il.Create(OpCodes.Call, setNextRef));
                            il.Append(il.Create(OpCodes.Ret));
                            extraPatches++;
                        }
                    }
                }

                // 6. Prevent unhandled exception abortProc from immediately quitting the app during Android debugging
                if (t.FullName == "MU3.App.ApplicationMU3" && m.Name == "onLogMessageReceived")
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 7. Bootstrap OngekiTouchUI.AutoInit() at MU3.Launcher.Awake() and ApplicationMU3.Awake()
                if ((t.FullName == "MU3.Launcher" || t.FullName == "MU3.App.ApplicationMU3") && m.Name == "Awake")
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    il.InsertBefore(first, il.Create(OpCodes.Call, touchAutoInit));
                    extraPatches++;
                }

                // 8. Inject DataCacheHelper.TryGet fast path at start of DataStudioManager.Deserialize<T>(string filePath, out T dsr)
                if (t.FullName == "MU3.Data.DataStudioManager" && m.Name == "Deserialize" && m.GenericParameters.Count == 1 && m.Parameters.Count == 2)
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    var objVar = new VariableDefinition(mod.TypeSystem.Object);
                    m.Body.Variables.Add(objVar);
                    m.Body.InitLocals = true;

                    // if (DataCacheHelper.TryGet(filePath, out object obj) && obj is T) { dsr = (T)obj; return true; }
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                    il.InsertBefore(first, il.Create(OpCodes.Ldloca, objVar));
                    il.InsertBefore(first, il.Create(OpCodes.Call, dataCacheTryGet));
                    il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
                    il.InsertBefore(first, il.Create(OpCodes.Ldloc, objVar));
                    il.InsertBefore(first, il.Create(OpCodes.Isinst, m.GenericParameters[0]));
                    il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
                    il.InsertBefore(first, il.Create(OpCodes.Ldloc, objVar));
                    il.InsertBefore(first, il.Create(OpCodes.Unbox_Any, m.GenericParameters[0]));
                    il.InsertBefore(first, il.Create(OpCodes.Stobj, m.GenericParameters[0]));
                    il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_1));
                    il.InsertBefore(first, il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 9. Fast-load data_fumen_analysis_cache.bin in DataManager.makeFumenAnalysisDataList()
                if (t.FullName == "MU3.Data.DataManager" && m.Name == "makeFumenAnalysisDataList" && m.Parameters.Count == 0)
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                    il.InsertBefore(first, il.Create(OpCodes.Call, tryPopFumen));
                    il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
                    il.InsertBefore(first, il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 10. DisableEncryption (matching PC Assembly-CSharp.DisableEncryption.mm.dll)
                if (t.FullName == "MU3.NetConfig")
                {
                    if (m.Name == "get_EncryptVersion" || m.Name == "get_UseTLS")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_0));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "set_EncryptVersion" || m.Name == "set_UseTLS")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 11. DisableMaintenance (prevent 4AM-7AM JST server maintenance lockouts)
                if (t.FullName == "MU3.Operation.ClosingManager" || t.FullName == "MU3.Operation.MaintenanceTimer")
                {
                    if (m.Name == "isUnderServerMaintenance" || m.Name == "isAutoRebootNeeded" ||
                        m.Name == "isShowRemainingMinutes" || m.Name == "isReceptionClosed" ||
                        m.Name == "isForceLogout" || m.Name == "isClosed")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_0));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "getRemainingMinutes" || m.Name == "getClosedRemainingMinutes" ||
                             m.Name == "getServerMaintenanceSec" || m.Name == "getAutoRebootSec")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4, int.MaxValue));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 12. UnlockAllMusic (all songs unlocked from start for smooth Android play)
                if (t.FullName == "MU3.DataStudio.MusicData")
                {
                    if (m.Name == "get_CostToUnlock" || m.Name == "get_IsLockedAtTheBeginning")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_0));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "get_PossessingFromTheBeginning")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_1));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 13. Skip unimplemented CriMana .usm attract movie in MU3.Sequence.Advertise -> straight to Title screen!
                if (t.FullName == "MU3.Sequence.Advertise" && m.Name == "Enter_Movie")
                {
                    var setNextRef = m.Body.Instructions
                        .Select(i => i.Operand as MethodReference)
                        .FirstOrDefault(mr => mr != null && mr.Name == "setNextState");
                    if (setNextRef != null)
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldc_I4_3)); // EState.Title = 3
                        il.Append(il.Create(OpCodes.Call, setNextRef));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 14. DisableGP fallback (skip if Assembly-CSharp.DisableGP.mm.dll was already applied via MonoMod)
                bool hasDisableGpMod = mod.GetType("MU3.Mod.TestMenuEnable") != null &&
                    mod.GetType("MU3.User.UserManager")?.Methods.Any(x => x.Name == "orig_initialize") == true;
                if (!hasDisableGpMod && t.FullName == "MU3.Scene_25_Login")
                {
                    if (m.Name == "PurchaseGP_Init")
                    {
                        var modeField = t.Fields.FirstOrDefault(f => f.Name == "mode_");
                        var setMethod = t.Methods.Where(x => x.HasBody)
                            .SelectMany(x => x.Body.Instructions)
                            .Select(i => i.Operand as MethodReference)
                            .FirstOrDefault(mr => mr != null && mr.Name == "set" && mr.DeclaringType.Name.StartsWith("Mode"));
                        if (modeField != null && setMethod != null)
                        {
                            var il = m.Body.GetILProcessor();
                            m.Body.Instructions.Clear();
                            m.Body.ExceptionHandlers.Clear();
                            m.Body.Variables.Clear();
                            il.Append(il.Create(OpCodes.Ldarg_0));
                            il.Append(il.Create(OpCodes.Ldfld, modeField));
                            il.Append(il.Create(OpCodes.Ldc_I4_2)); // State.Login = 2
                            il.Append(il.Create(OpCodes.Callvirt, setMethod));
                            il.Append(il.Create(OpCodes.Ret));
                            extraPatches++;
                        }
                    }
                    else if (m.Name == "ExchangeGP_Init")
                    {
                        var invFin = t.Methods.FirstOrDefault(x => x.Name == "invokeOnFinish" && x.Parameters.Count == 1);
                        if (invFin != null)
                        {
                            var il = m.Body.GetILProcessor();
                            m.Body.Instructions.Clear();
                            m.Body.ExceptionHandlers.Clear();
                            m.Body.Variables.Clear();
                            il.Append(il.Create(OpCodes.Ldarg_0));
                            il.Append(il.Create(OpCodes.Ldc_I4_1));
                            il.Append(il.Create(OpCodes.Call, invFin));
                            il.Append(il.Create(OpCodes.Ret));
                            extraPatches++;
                        }
                    }
                }
                if (!hasDisableGpMod && t.FullName == "MU3.User.UserManager")
                {
                    if (m.Name == "get_GP")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4, 999));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "checkBattleGP")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_I4_1));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 15. Disable EyeAdaptationComponent (uses DX11/GLCore ComputeShader KEyeHistogram not compiled for GLES3)
                //     and BloomComponent (without EyeAdaptation auto-exposure, HDR bloom washes out daytime 3D stages)
                if ((t.FullName == "UnityEngine.PostProcessing.EyeAdaptationComponent" ||
                     t.FullName == "UnityEngine.PostProcessing.BloomComponent") && m.Name == "get_active")
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 16. Sanitize Mesh+AnimatedUV ParticleSystems before instantiation (prevents Unity 5.6.7f1 ARMv7 TransformParticleMeshAnimatedUVs SIGSEGV)
                if (t.FullName == "MU3.Utility" && (m.Name == "Instantiate" || m.Name == "Instantiate2D" || m.Name == "InstantiateSwap")
                    && m.Parameters.Count >= 1 && m.Parameters[0].ParameterType.FullName == "UnityEngine.GameObject")
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                    il.InsertBefore(first, il.Create(OpCodes.Call, sanitizeParticles));
                    extraPatches++;
                }
                if (t.FullName == "MU3.AssetBundleDB" && m.Name.StartsWith("load") && m.ReturnType.FullName == "UnityEngine.Object")
                {
                    // Sanitize any loaded asset right before returning
                    var il = m.Body.GetILProcessor();
                    var rets = m.Body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList();
                    foreach (var r in rets)
                    {
                        il.InsertBefore(r, il.Create(OpCodes.Call, sanitizeObj));
                    }
                    extraPatches++;
                }

                // 17. Direct Lever Input Bridge: wire JvsAnalog directly to OngekiTouchUI lever (fixes 0-range calibration lock!)
                if (t.FullName == "MU3.Mecha.Jvs/JvsAnalog")
                {
                    if (m.Name == "getValue" || m.Name == "get_rawValue")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Call, getLeverNorm));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "get_min")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_R4, -1.0f));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "get_max")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldc_R4, 1.0f));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                    else if (m.Name == "get_directValue")
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Call, getLeverDirect));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 18. Fix post-song OOM SIGSEGV in MU3.Log.takeScreenShot (1800x2880 ReadPixels crashes 32-bit ARMv7!)
                if (t.FullName == "MU3.Log/<takeScreenShot>c__Iterator0" && m.Name == "MoveNext")
                {
                    var onResultField = t.Fields.FirstOrDefault(f => f.Name == "onResult");
                    var pcField = t.Fields.FirstOrDefault(f => f.Name == "$PC");
                    if (onResultField != null && pcField != null)
                    {
                        var invokeMethod = onResultField.FieldType.Resolve().Methods.First(mm => mm.Name == "Invoke");
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        var skipLabel = il.Create(OpCodes.Ldarg_0);
                        // if (this.onResult != null) this.onResult.Invoke(OngekiTouchUI.CreateDummyScreenshot());
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldfld, onResultField));
                        il.Append(il.Create(OpCodes.Brfalse, skipLabel));
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldfld, onResultField));
                        il.Append(il.Create(OpCodes.Call, createDummySS));
                        il.Append(il.Create(OpCodes.Callvirt, mod.ImportReference(invokeMethod)));
                        il.Append(skipLabel);
                        il.Append(il.Create(OpCodes.Ldc_I4_M1));
                        il.Append(il.Create(OpCodes.Stfld, pcField));
                        il.Append(il.Create(OpCodes.Ldc_I4_0));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }
                if (t.FullName == "MU3.Log/<takeScreenShot>c__Iterator1" && m.Name == "MoveNext")
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 19. Disable physical arcade cabinet COM-port LED board polling threads (burned 96% of a big CPU core!)
                if ((t.FullName == "Comio.Host" && m.Name == "_startThread") ||
                    (t.FullName == "Comio.BD15275.Host" && m.Name == "startThread"))
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ldc_I4_1)); // return true
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }
                if (t.FullName == "MU3.Mecha.ChainLed" && m.Name == "startThread")
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 20. Allow Aime login when card's lastDataVersion/lastRomVersion (e.g. PC 1.50.17 with option packs)
                //     is newer than local Android A000 (1.50.00): skip the DialogID.3 version-downgrade error popup!
                if (t.FullName == "MU3.BaseDialogController" && m.Name == "getUserPrevData")
                {
                    var insList = m.Body.Instructions;
                    for (int i = 0; i < insList.Count - 4; i++)
                    {
                        // Match: ldc.i4.3 ; ldarg.0 ; ldftn onFinishError ; newobj OnFinish ; call UIDialog::create
                        if (insList[i].OpCode.Code == Code.Ldc_I4_3 &&
                            insList[i + 2].OpCode.Code == Code.Ldftn &&
                            insList[i + 2].Operand is MethodReference mrErr &&
                            mrErr.Name == "onFinishError")
                        {
                            // Find the jump right before i (ble.un target = after DialogID.3 block)
                            if (i >= 1 && (insList[i - 1].OpCode.Code == Code.Ble_Un || insList[i - 1].OpCode.Code == Code.Ble_Un_S) &&
                                insList[i - 1].Operand is Instruction skipTarget)
                            {
                                // Redirect any branch targeting insList[i] (the bgt.un for romVersion) to skipTarget,
                                // and turn the ble.un into unconditional br skipTarget!
                                var dialogStart = insList[i];
                                foreach (var x in insList)
                                {
                                    if (x.Operand == dialogStart) x.Operand = skipTarget;
                                }
                                insList[i - 1].OpCode = OpCodes.Pop;
                                insList[i - 1].Operand = null;
                                var il = m.Body.GetILProcessor();
                                il.InsertAfter(insList[i - 1], il.Create(OpCodes.Br, skipTarget));
                                il.InsertAfter(insList[i - 1], il.Create(OpCodes.Pop));
                                extraPatches++;
                                break;
                            }
                        }
                    }
                }
                // 21. Scale oversized BattleCamera offscreen stage RenderTextures in Perf/Balanced presets
                //     (keeps notes, lanes & UI crisp at full native resolution while slashing 3D stage fillrate!)
                if (t.FullName == "MU3.Battle.BattleCamera" && m.Name == "checkRenderTextureSize" && m.Parameters.Count == 5)
                {
                    var il = m.Body.GetILProcessor();
                    var first = m.Body.Instructions[0];
                    // Instance method: arg0=this, arg1=ref RenderTexture, arg2=int width, arg3=int height
                    il.InsertBefore(first, il.Create(OpCodes.Ldarga_S, m.Parameters[1]));
                    il.InsertBefore(first, il.Create(OpCodes.Ldarga_S, m.Parameters[2]));
                    il.InsertBefore(first, il.Create(OpCodes.Call, clampBattleRt));
                    extraPatches++;
                }

                // 22. Clamp Sxc.Unity.Gfx.RenderTarget MSAA to 1x in Perf/Balanced presets
                if (t.FullName == "Sxc.Unity.Gfx.RenderTarget" && m.Name == "CreateRenderTexture")
                {
                    var insList = m.Body.Instructions;
                    for (int i = 0; i < insList.Count; i++)
                    {
                        if (insList[i].OpCode.Code == Code.Callvirt &&
                            insList[i].Operand is MethodReference mrAA &&
                            mrAA.DeclaringType.FullName == "UnityEngine.RenderTexture" &&
                            mrAA.Name == "set_antiAliasing")
                        {
                            var il = m.Body.GetILProcessor();
                            il.InsertBefore(insList[i], il.Create(OpCodes.Call, clampRtAA));
                            extraPatches++;
                            break;
                        }
                    }
                }

                // 23. Redirect MU3.DataStudio.DataStudioConfig::GetOptionImagePath() & Loader::EnumerateOptionDirectories()
                //     to PathRedirect so custom Option paths, OptionEnabled toggle, and Mod option packs work seamlessly!
                if (t.FullName == "MU3.DataStudio.DataStudioConfig" && m.Name == "GetOptionImagePath" && m.Parameters.Count == 0)
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Call, getOptionPath));
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }
                if (t.FullName == "MU3.Data.DataStudioManager/Loader" && m.Name == "EnumerateOptionDirectories" && m.Parameters.Count == 1)
                {
                    var il = m.Body.GetILProcessor();
                    m.Body.Instructions.Clear();
                    m.Body.ExceptionHandlers.Clear();
                    m.Body.Variables.Clear();
                    il.Append(il.Create(OpCodes.Ldarg_0));
                    il.Append(il.Create(OpCodes.Call, enumOptionDirs));
                    il.Append(il.Create(OpCodes.Ret));
                    extraPatches++;
                }

                // 24. Fix high-FPS chart runaway in MU3.Notes.NotesManager::progressFrameAndFrameReal():
                //     Original arcade code hardcoded `_frame += 1.0f` per rendered frame (assuming 60Hz VSync),
                //     making notes run 1.4x-2.4x faster than audio on 84/90/120/144Hz screens!
                //     Directly locking `_frame = _frameReal` (from microsecond Stopwatch * 0.06f) keeps
                //     chart timing 100.00% synced to music at ANY refresh rate (30-240 FPS)!
                if (t.FullName == "MU3.Notes.NotesManager" && m.Name == "progressFrameAndFrameReal" && m.Parameters.Count == 0)
                {
                    var fFrame = t.Fields.FirstOrDefault(f => f.Name == "_frame");
                    var fFrameReal = t.Fields.FirstOrDefault(f => f.Name == "_frameReal");
                    if (fFrame != null && fFrameReal != null)
                    {
                        var il = m.Body.GetILProcessor();
                        m.Body.Instructions.Clear();
                        m.Body.ExceptionHandlers.Clear();
                        m.Body.Variables.Clear();
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldfld, fFrameReal));
                        il.Append(il.Create(OpCodes.Stfld, fFrame));
                        il.Append(il.Create(OpCodes.Ret));
                        extraPatches++;
                    }
                }

                // 25. In MU3.AccessCodeCreator::.ctor(), default hideAccessCode_ = false so tapping a card on
                //     "アクセスコード確認" immediately reveals the 20-digit Access Code & real QR code on personal phones
                //     (pressing R-M still toggles privacy cover hide/show anytime).
                if (t.FullName == "MU3.AccessCodeCreator" && m.Name == ".ctor" && m.HasBody)
                {
                    var insns = m.Body.Instructions;
                    for (int i = 1; i < insns.Count; i++)
                    {
                        if (insns[i].OpCode == OpCodes.Stfld &&
                            insns[i].Operand is FieldReference fr &&
                            fr.Name == "hideAccessCode_" &&
                            insns[i - 1].OpCode == OpCodes.Ldc_I4_1)
                        {
                            insns[i - 1].OpCode = OpCodes.Ldc_I4_0;
                            extraPatches++;
                            break;
                        }
                    }
                }
            }
        }

        // Remove unused MonoMod assembly reference left behind by MonoModder so Android Mono never looks for MonoMod.dll
        var mmRef = mod.AssemblyReferences.FirstOrDefault(r => r.Name == "MonoMod");
        if (mmRef != null) mod.AssemblyReferences.Remove(mmRef);

        asm.Write(dstPath);
        Console.WriteLine($"PATCHED {Path.GetFileName(dstPath)}: {pathCalls} path calls, {pinvokesWired}/{pinvokesFixed} P/Invokes wired, {extraPatches} targeted hooks.");
    }

    static List<TypeDefinition> AllTypes(ModuleDefinition mod)
    {
        var list = new List<TypeDefinition>(mod.Types);
        for (int i = 0; i < list.Count; i++)
            list.AddRange(list[i].NestedTypes);
        return list;
    }

    static void EmitDefaultReturn(MethodDefinition m, ILProcessor il)
    {
        string rt = m.ReturnType.FullName;
        if (rt == "System.Void")
        {
            il.Append(il.Create(OpCodes.Ret));
            return;
        }
        if (rt == "System.Boolean" || rt == "System.Int32" || rt == "System.UInt32" ||
            rt == "System.Int16" || rt == "System.UInt16" || rt == "System.Byte" || rt == "System.SByte" ||
            rt == "System.Char")
        {
            il.Append(il.Create(OpCodes.Ldc_I4_0));
        }
        else if (rt == "System.Int64" || rt == "System.UInt64")
        {
            il.Append(il.Create(OpCodes.Ldc_I4_0));
            il.Append(il.Create(OpCodes.Conv_I8));
        }
        else if (rt == "System.Single")
        {
            il.Append(il.Create(OpCodes.Ldc_R4, 0f));
        }
        else if (rt == "System.Double")
        {
            il.Append(il.Create(OpCodes.Ldc_R8, 0.0));
        }
        else if (rt == "System.IntPtr" || rt == "System.UIntPtr")
        {
            il.Append(il.Create(OpCodes.Ldc_I4_0));
            il.Append(il.Create(OpCodes.Conv_I));
        }
        else if (!m.ReturnType.IsValueType)
        {
            il.Append(il.Create(OpCodes.Ldnull));
        }
        else
        {
            // Enum or struct
            var v = new VariableDefinition(m.ReturnType);
            m.Body.Variables.Add(v);
            m.Body.InitLocals = true;
            il.Append(il.Create(OpCodes.Ldloca_S, v));
            il.Append(il.Create(OpCodes.Initobj, m.ReturnType));
            il.Append(il.Create(OpCodes.Ldloc_0));
        }
        il.Append(il.Create(OpCodes.Ret));
    }
}

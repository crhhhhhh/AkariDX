using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// OngekiDX Android Mod Loader:
    /// Supports 3 kinds of community mods inside /sdcard/OngekiDX/mods/ (or custom ModsDirPath):
    ///   1. Managed C# Plugin DLLs (*.dll) -> loaded via Mono Assembly.Load, auto-attaches MonoBehaviour / BaseUnityPlugin or calls static Init()/Main().
    ///   2. AssetBundle & Audio Overrides (mods/<ModName>/assets/<bundle>, mods/<ModName>/audio/<file>) -> highest priority over game data!
    ///   3. Custom Option / Chart Packs (mods/<ModName>/DataConfig.xml or mods/<ModName>/option/<Pack>/DataConfig.xml) -> auto-mounted into DataStudio!
    /// </summary>
    public static class ModLoader
    {
        public class ModEntry
        {
            public string Id;        // filename or folder name
            public string FullPath;
            public string Kind;      // "DLL", "资源/音频", "曲包", "混合"
            public bool Enabled;
            public bool Loaded;
            public string Status;
        }

        private static bool _initialized = false;
        private static readonly List<ModEntry> _entries = new List<ModEntry>();
        private static readonly Dictionary<string, string> _abOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _audioOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _modOptionDirs = new List<string>();
        private static GameObject _modHostGo;

        public static List<ModEntry> Entries { get { return _entries; } }
        public static int EnabledCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < _entries.Count; i++) if (_entries[i].Enabled) c++;
                return c;
            }
        }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            OngekiSettings.EnsureLoaded();
            ScanMods(true);
        }

        public static void ScanMods(bool loadDlls)
        {
            _entries.Clear();
            _abOverrides.Clear();
            _audioOverrides.Clear();
            _modOptionDirs.Clear();

            string root = OngekiSettings.GetEffectiveModsDir();
            if (!Directory.Exists(root))
            {
                Debug.Log("[OngekiMod] Mods dir not found: " + root);
                return;
            }

            try
            {
                // 1. Scan loose .dll plugins in mods root
                string[] dlls = Directory.GetFiles(root, "*.dll", SearchOption.TopDirectoryOnly);
                Array.Sort(dlls);
                for (int i = 0; i < dlls.Length; i++)
                {
                    string fn = Path.GetFileName(dlls[i]);
                    bool en = OngekiSettings.ModsEnabled && !OngekiSettings.IsModDisabled(fn);
                    ModEntry e = new ModEntry { Id = fn, FullPath = dlls[i], Kind = "DLL插件", Enabled = en, Status = en ? "就绪" : "已禁用" };
                    _entries.Add(e);
                    if (en && loadDlls) LoadPluginDll(e);
                }

                // 2. Scan mod subfolders (can contain .dll, assets/, audio/, DataConfig.xml, option/)
                string[] dirs = Directory.GetDirectories(root);
                Array.Sort(dirs);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string dir = dirs[i];
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name) || name.StartsWith(".")) continue;

                    bool hasDll = false, hasAssets = false, hasAudio = false, hasOpt = false;
                    string[] subDlls = null;
                    try { subDlls = Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly); } catch { }
                    if (subDlls != null && subDlls.Length > 0) hasDll = true;
                    if (Directory.Exists(dir + "/assets") || Directory.Exists(dir + "/android_ab_override")) hasAssets = true;
                    if (Directory.Exists(dir + "/audio") || Directory.Exists(dir + "/SoundData")) hasAudio = true;
                    if (File.Exists(dir + "/DataConfig.xml") || File.Exists(dir + "/DataConfig.Xml") || Directory.Exists(dir + "/option")) hasOpt = true;

                    if (!hasDll && !hasAssets && !hasAudio && !hasOpt) continue;

                    List<string> kinds = new List<string>();
                    if (hasDll) kinds.Add("DLL");
                    if (hasAssets || hasAudio) kinds.Add("资源");
                    if (hasOpt) kinds.Add("曲包");
                    string kindStr = string.Join("+", kinds.ToArray());

                    bool en = OngekiSettings.ModsEnabled && !OngekiSettings.IsModDisabled(name);
                    ModEntry e = new ModEntry { Id = name, FullPath = dir, Kind = kindStr, Enabled = en, Status = en ? "已挂载" : "已禁用" };
                    _entries.Add(e);

                    if (!en) continue;

                    // Register AssetBundle overrides
                    IndexFilesIn(dir + "/assets", _abOverrides);
                    IndexFilesIn(dir + "/android_ab_override", _abOverrides);

                    // Register Audio overrides
                    IndexFilesIn(dir + "/audio", _audioOverrides);
                    IndexFilesIn(dir + "/SoundData", _audioOverrides);

                    // Register Option / Chart packs
                    if (File.Exists(dir + "/DataConfig.xml") || File.Exists(dir + "/DataConfig.Xml"))
                    {
                        _modOptionDirs.Add(dir);
                    }
                    if (Directory.Exists(dir + "/option"))
                    {
                        string[] optSubs = Directory.GetDirectories(dir + "/option");
                        Array.Sort(optSubs);
                        for (int k = 0; k < optSubs.Length; k++)
                        {
                            if (File.Exists(optSubs[k] + "/DataConfig.xml") || File.Exists(optSubs[k] + "/DataConfig.Xml"))
                                _modOptionDirs.Add(optSubs[k]);
                        }
                    }

                    // Load DLLs inside mod folder
                    if (loadDlls && subDlls != null)
                    {
                        for (int k = 0; k < subDlls.Length; k++)
                            LoadPluginDllPath(subDlls[k], e);
                    }
                }

                Debug.Log(string.Format("[OngekiMod] Scanned {0}: {1} mods ({2} enabled, {3} AB overrides, {4} audio overrides, {5} mod option packs)",
                    root, _entries.Count, EnabledCount, _abOverrides.Count, _audioOverrides.Count, _modOptionDirs.Count));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiMod] ScanMods error: " + ex.Message);
            }
        }

        private static void IndexFilesIn(string dir, Dictionary<string, string> target)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                for (int i = 0; i < files.Length; i++)
                {
                    string fn = Path.GetFileName(files[i]);
                    if (string.IsNullOrEmpty(fn) || fn.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)) continue;
                    target[fn] = files[i];
                }
            }
            catch { }
        }

        private static void LoadPluginDll(ModEntry e)
        {
            LoadPluginDllPath(e.FullPath, e);
        }

        private static void LoadPluginDllPath(string dllPath, ModEntry e)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(dllPath);
                Assembly asm = Assembly.Load(bytes);
                if (asm == null) return;
                int activated = 0;
                Type[] types = null;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException rtle) { types = rtle.Types; }

                if (types != null)
                {
                    for (int i = 0; i < types.Length; i++)
                    {
                        Type t = types[i];
                        if (t == null || t.IsAbstract || t.IsInterface) continue;

                        if (typeof(MonoBehaviour).IsAssignableFrom(t))
                        {
                            if (_modHostGo == null)
                            {
                                _modHostGo = new GameObject("OngekiAndroidMods");
                                UnityEngine.Object.DontDestroyOnLoad(_modHostGo);
                            }
                            try
                            {
                                _modHostGo.AddComponent(t);
                                activated++;
                            }
                            catch (Exception cex)
                            {
                                Debug.LogWarning("[OngekiMod] AddComponent(" + t.FullName + ") err: " + cex.Message);
                            }
                        }
                        else
                        {
                            MethodInfo mInit = t.GetMethod("Init", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                                ?? t.GetMethod("Load", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)
                                ?? t.GetMethod("Main", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                            if (mInit != null)
                            {
                                try
                                {
                                    mInit.Invoke(null, null);
                                    activated++;
                                }
                                catch (Exception mex)
                                {
                                    Debug.LogWarning("[OngekiMod] " + t.FullName + "." + mInit.Name + "() err: " + mex.Message);
                                }
                            }
                        }
                    }
                }
                e.Loaded = true;
                e.Status = "已加载(" + activated + ")";
                Debug.Log("[OngekiMod] Loaded DLL: " + Path.GetFileName(dllPath) + " (activated=" + activated + ")");
            }
            catch (Exception ex)
            {
                e.Status = "加载失败";
                Debug.LogWarning("[OngekiMod] Failed to load DLL " + dllPath + ": " + ex.Message);
            }
        }

        public static string FindAssetBundleOverride(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !OngekiSettings.ModsEnabled) return null;
            string path;
            return _abOverrides.TryGetValue(fileName, out path) ? path : null;
        }

        public static string FindAudioOverride(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !OngekiSettings.ModsEnabled) return null;
            string path;
            return _audioOverrides.TryGetValue(fileName, out path) ? path : null;
        }

        public static List<string> GetModOptionDirs()
        {
            return OngekiSettings.ModsEnabled ? _modOptionDirs : new List<string>();
        }

        public static string CreateExampleLayout()
        {
            string root = OngekiSettings.GetEffectiveModsDir();
            try
            {
                Directory.CreateDirectory(root);
                string ex = root + "/ExampleMod";
                Directory.CreateDirectory(ex + "/assets");
                Directory.CreateDirectory(ex + "/audio");
                Directory.CreateDirectory(ex + "/option");
                string readme =
                    "=== OngekiDX Android Mod 使用说明 ===\r\n" +
                    "1. C# 插件 Mod：直接将 .dll 放入 " + root + "/ 或子文件夹即可自动加载\r\n" +
                    "   （自动挂载 MonoBehaviour / BaseUnityPlugin，或调用 public static void Init()）。\r\n" +
                    "2. 资源/立绘/模型替换 Mod：将 AssetBundle 放入 mods/<Mod名>/assets/ （自动支持 PC LZ4/LZMA 实时转换）。\r\n" +
                    "3. 音频替换 Mod：将 .acb/.awb 放入 mods/<Mod名>/audio/ 。\r\n" +
                    "4. 自制谱/扩展曲包 Mod：将含 DataConfig.xml 的曲包目录放入 mods/<Mod名>/option/ 即可自动挂载。\r\n";
                File.WriteAllText(root + "/README_MODS.txt", readme, System.Text.Encoding.UTF8);
                return "已创建 Mod 目录结构: " + root;
            }
            catch (Exception ex)
            {
                return "创建失败: " + ex.Message;
            }
        }
    }
}

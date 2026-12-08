using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Public helper API exposed to third-party C# Controller DLL drivers loaded by AkariDX.
    /// Allows managed C# mu3io.dll plugins to directly access Android USB Host devices (HID / Vendor / CDC)
    /// and trigger game events without needing JNI boilerplate.
    /// </summary>
    public static class AkariControllerApi
    {
        private static AndroidJavaClass _usbBridge;
        private static bool _bridgeLookedUp = false;

        private static AndroidJavaClass GetUsbBridge()
        {
            if (_bridgeLookedUp) return _usbBridge;
            _bridgeLookedUp = true;
            if (Application.platform != RuntimePlatform.Android) return null;
            try { _usbBridge = new AndroidJavaClass("com.AkariDX.UsbHidControllerBridge"); }
            catch { _usbBridge = null; }
            return _usbBridge;
        }

        private static AndroidJavaObject GetCurrentActivity()
        {
            if (Application.platform != RuntimePlatform.Android) return null;
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    return up.GetStatic<AndroidJavaObject>("currentActivity");
                }
            }
            catch { return null; }
        }

        public static string ListUsbDevices()
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return "非安卓环境";
            try { return b.CallStatic<string>("getDeviceSummaryList", GetCurrentActivity()) ?? ""; }
            catch (Exception ex) { return "枚举异常: " + ex.Message; }
        }

        public static bool OpenUsbDevice(int vid, int pid, int interfaceIndex)
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return false;
            try { return b.CallStatic<bool>("openRawDevice", GetCurrentActivity(), vid, pid, interfaceIndex); }
            catch { return false; }
        }

        public static void CloseUsbDevice()
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return;
            try { b.CallStatic("closeRawDevice"); }
            catch { }
        }

        public static bool IsUsbConnected()
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return false;
            try { return b.CallStatic<bool>("isRawConnected"); }
            catch { return false; }
        }

        public static byte[] UsbBulkRead(int maxLen, int timeoutMs)
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return null;
            try { return b.CallStatic<byte[]>("rawBulkRead", maxLen, timeoutMs); }
            catch { return null; }
        }

        public static int UsbBulkWrite(byte[] data, int timeoutMs)
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null || data == null) return -1;
            try { return b.CallStatic<int>("rawBulkWrite", data, timeoutMs); }
            catch { return -1; }
        }

        public static int UsbControlTransfer(int reqType, int req, int val, int idx, byte[] buf, int timeoutMs)
        {
            AndroidJavaClass b = GetUsbBridge();
            if (b == null) return -1;
            try { return b.CallStatic<int>("rawControlTransfer", reqType, req, val, idx, buf, timeoutMs); }
            catch { return -1; }
        }

        public static void TriggerAimeTap()
        {
            OngekiTouchUI.AimeTapRequested = true;
        }

        public static void Log(string msg)
        {
            Debug.Log("[AkariControllerDLL] " + (msg ?? ""));
        }
    }

    /// <summary>
    /// Controller Driver DLL / Native SO Manager for AkariDX (standard segatools mu3io ABI!).
    ///
    /// Scans /sdcard/AkariDX/controllers/ (and /sdcard/AkariDX/mu3io.dll):
    ///   1. Managed C# DLLs (*.dll) implementing standard mu3_io_* methods (duck-typed, static OR instance):
    ///        uint/int/void mu3_io_init()
    ///        uint/int/void mu3_io_poll()
    ///        void mu3_io_get_opbtns(out byte opbtn)       // 0x01=TEST, 0x02=SERVICE
    ///        void mu3_io_get_gamebtns(out byte left, out byte right)
    ///             // left:  0x01=L1, 0x02=L2, 0x04=L3, 0x08=LW, 0x10=L-MENU
    ///             // right: 0x01=R1, 0x02=R2, 0x04=R3, 0x08=RW, 0x10=R-MENU
    ///        void mu3_io_get_lever(out short pos)         // -32768..+32767
    ///        void mu3_io_led_set_colors(byte board, byte[] rgb)  // optional
    ///        void mu3_io_close()                                 // optional
    ///   2. Android ARMv7 Native Shared Libraries (*.so) exporting the exact C mu3_io_* ABI via dlopen/dlsym!
    ///   3. Detects Windows Native x86/x64 PE DLLs cleanly and shows a clear guidance message instead of crashing.
    /// </summary>
    public static class ControllerDllManager
    {
        public class DriverEntry
        {
            public string FileName;
            public string FullPath;
            public string Kind;     // "C# DLL", "Android .so", "Windows原生DLL"
            public bool Compatible;
            public string Status;
        }

        // Standard C# delegates (fast zero-alloc per-frame calls!)
        private delegate uint ManagedPollUInt();
        private delegate int ManagedPollInt();
        private delegate void ManagedPollVoid();
        private delegate void ManagedGetOpBtns(out byte opbtn);
        private delegate void ManagedGetGameBtns(out byte left, out byte right);
        private delegate void ManagedGetLever(out short pos);
        private delegate void ManagedSetLed(byte board, byte[] rgb);
        private delegate void ManagedClose();
        private delegate string ManagedGetStatus();

        // Standard C ABI delegates for Android ARMv7 native .so (libmu3io.so)
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint NativeInitFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint NativePollFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeGetOpBtnsFn(out byte opbtn);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeGetGameBtnsFn(out byte left, out byte right);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeGetLeverFn(out short pos);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeCloseFn();

        [DllImport("dl", EntryPoint = "dlopen")]
        private static extern IntPtr dlopen(string filename, int flags);
        [DllImport("dl", EntryPoint = "dlsym")]
        private static extern IntPtr dlsym(IntPtr handle, string symbol);
        [DllImport("dl", EntryPoint = "dlclose")]
        private static extern int dlclose(IntPtr handle);
        [DllImport("dl", EntryPoint = "dlerror")]
        private static extern IntPtr dlerror();

        private const int RTLD_NOW = 2;

        // Discovered driver list
        private static readonly List<DriverEntry> _entries = new List<DriverEntry>();
        public static List<DriverEntry> Entries { get { return _entries; } }

        // Active driver state
        private static bool _initialized = false;
        private static bool _active = false;
        private static bool _isNativeSo = false;
        private static string _activeName = "";
        private static string _statusText = "未加载手台 DLL";
        private static int _pollCount = 0;

        // Managed driver bindings
        private static object _managedInstance = null;
        private static ManagedPollUInt _mPollUInt;
        private static ManagedPollInt _mPollInt;
        private static ManagedPollVoid _mPollVoid;
        private static ManagedGetOpBtns _mGetOpBtns;
        private static ManagedGetGameBtns _mGetGameBtns;
        private static ManagedGetLever _mGetLever;
        private static ManagedSetLed _mSetLed;
        private static ManagedClose _mClose;
        private static ManagedGetStatus _mGetStatus;

        // Native .so bindings
        private static IntPtr _nativeHandle = IntPtr.Zero;
        private static NativePollFn _nPoll;
        private static NativeGetOpBtnsFn _nGetOpBtns;
        private static NativeGetGameBtnsFn _nGetGameBtns;
        private static NativeGetLeverFn _nGetLever;
        private static NativeCloseFn _nClose;

        // Live polled state (read every frame by OngekiTouchUI)
        public static byte LastOpBtns = 0;
        public static byte LastLeftBtns = 0;
        public static byte LastRightBtns = 0;
        public static short LastLeverRaw = 0;
        public static bool HasLeverOutput = false;

        public static bool IsActive { get { return _active; } }
        public static string ActiveName { get { return _activeName; } }
        public static string StatusText { get { return _statusText; } }
        public static int PollCount { get { return _pollCount; } }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            OngekiSettings.EnsureLoaded();
            ScanDrivers(OngekiSettings.ControllerDllEnabled);
        }

        public static void ScanDrivers(bool autoLoadSelected)
        {
            _entries.Clear();
            List<string> candidates = new List<string>();
            string dir = OngekiSettings.GetEffectiveControllersDir();

            try
            {
                if (Directory.Exists(dir))
                {
                    string[] dlls = Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly);
                    Array.Sort(dlls);
                    for (int i = 0; i < dlls.Length; i++) candidates.Add(dlls[i]);

                    string[] sos = Directory.GetFiles(dir, "*.so", SearchOption.TopDirectoryOnly);
                    Array.Sort(sos);
                    for (int i = 0; i < sos.Length; i++) candidates.Add(sos[i]);
                }

                // Also allow dropping mu3io.dll / libmu3io.so directly into /sdcard/AkariDX/ root!
                string rootMu3Dll = PathRedirect.RootPath + "/mu3io.dll";
                if (File.Exists(rootMu3Dll) && !ContainsPath(candidates, rootMu3Dll))
                    candidates.Add(rootMu3Dll);
                string rootMu3So = PathRedirect.RootPath + "/libmu3io.so";
                if (File.Exists(rootMu3So) && !ContainsPath(candidates, rootMu3So))
                    candidates.Add(rootMu3So);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AkariCtrlDLL] Scan error: " + ex.Message);
            }

            DriverEntry firstCompat = null;
            DriverEntry selectedMatch = null;
            string wanted = OngekiSettings.SelectedControllerDll ?? "";

            for (int i = 0; i < candidates.Count; i++)
            {
                string path = candidates[i];
                string fn = Path.GetFileName(path);
                DriverEntry e = ClassifyFile(path, fn);
                _entries.Add(e);
                if (e.Compatible)
                {
                    if (firstCompat == null) firstCompat = e;
                    if (!string.IsNullOrEmpty(wanted) && string.Equals(fn, wanted, StringComparison.OrdinalIgnoreCase))
                        selectedMatch = e;
                }
            }

            if (autoLoadSelected && OngekiSettings.ControllerDllEnabled && !_active)
            {
                DriverEntry target = selectedMatch ?? firstCompat;
                if (target != null)
                {
                    LoadDriver(target.FullPath);
                }
                else if (_entries.Count > 0)
                {
                    _statusText = "发现 " + _entries.Count + " 个文件，但均为不兼容的 Windows 原生 DLL";
                }
                else
                {
                    _statusText = "未发现手台 DLL (目录: " + dir + ")";
                }
            }
            else if (!_active && _entries.Count == 0)
            {
                _statusText = "未加载手台 DLL";
            }
        }

        private static bool ContainsPath(List<string> list, string p)
        {
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static DriverEntry ClassifyFile(string path, string fileName)
        {
            DriverEntry e = new DriverEntry { FileName = fileName, FullPath = path, Kind = "未知", Compatible = false, Status = "未知格式" };
            try
            {
                byte[] hdr = ReadHeadBytes(path, 1024);
                if (hdr == null || hdr.Length < 64)
                {
                    e.Status = "文件过小";
                    return e;
                }
                // ELF binary (.so)
                if (hdr[0] == 0x7F && hdr[1] == (byte)'E' && hdr[2] == (byte)'L' && hdr[3] == (byte)'F')
                {
                    bool is32 = (hdr[4] == 1);
                    ushort eMachine = (ushort)(hdr[18] | (hdr[19] << 8));
                    if (is32 && eMachine == 40) // EM_ARM (armeabi-v7a)
                    {
                        e.Kind = "Android .so";
                        e.Compatible = true;
                        e.Status = "ARMv7 可加载";
                    }
                    else
                    {
                        e.Kind = "非ARMv7 .so";
                        e.Compatible = false;
                        e.Status = "架构不匹配(需armeabi-v7a)";
                    }
                    return e;
                }
                // PE binary (.dll)
                if (hdr[0] == (byte)'M' && hdr[1] == (byte)'Z')
                {
                    int peOff = hdr[0x3C] | (hdr[0x3D] << 8) | (hdr[0x3E] << 16) | (hdr[0x3F] << 24);
                    if (peOff > 0 && peOff + 24 < hdr.Length &&
                        hdr[peOff] == (byte)'P' && hdr[peOff + 1] == (byte)'E' && hdr[peOff + 2] == 0 && hdr[peOff + 3] == 0)
                    {
                        int optOff = peOff + 24;
                        ushort magic = (ushort)(hdr[optOff] | (hdr[optOff + 1] << 8));
                        int clrDirOff = (magic == 0x020B) ? (optOff + 224) : (optOff + 208);
                        if (clrDirOff + 8 <= hdr.Length)
                        {
                            uint clrRva = (uint)(hdr[clrDirOff] | (hdr[clrDirOff + 1] << 8) | (hdr[clrDirOff + 2] << 16) | (hdr[clrDirOff + 3] << 24));
                            uint clrSz = (uint)(hdr[clrDirOff + 4] | (hdr[clrDirOff + 5] << 8) | (hdr[clrDirOff + 6] << 16) | (hdr[clrDirOff + 7] << 24));
                            if (clrRva != 0u && clrSz != 0u)
                            {
                                e.Kind = "C# DLL";
                                e.Compatible = true;
                                e.Status = "托管 mu3io 可加载";
                                return e;
                            }
                        }
                        e.Kind = "Windows原生DLL";
                        e.Compatible = false;
                        e.Status = "Windows x86/x64 原生库，安卓无法直接运行";
                        return e;
                    }
                }
            }
            catch (Exception ex)
            {
                e.Status = "读取失败: " + ex.Message;
            }
            return e;
        }

        private static byte[] ReadHeadBytes(string path, int maxLen)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int n = (int)Math.Min(maxLen, fs.Length);
                byte[] buf = new byte[n];
                int read = 0;
                while (read < n)
                {
                    int r = fs.Read(buf, read, n - read);
                    if (r <= 0) break;
                    read += r;
                }
                return buf;
            }
        }

        public static bool LoadDriver(string fullPath)
        {
            Unload();
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
            {
                _statusText = "手台驱动文件不存在";
                return false;
            }

            string fn = Path.GetFileName(fullPath);
            DriverEntry info = ClassifyFile(fullPath, fn);
            if (!info.Compatible)
            {
                _statusText = fn + ": " + info.Status;
                Debug.LogWarning("[AkariCtrlDLL] Incompatible driver " + fn + ": " + info.Status);
                return false;
            }

            bool ok = info.Kind == "Android .so" ? LoadNativeSo(fullPath, fn) : LoadManagedDll(fullPath, fn);
            if (ok)
            {
                OngekiSettings.SelectedControllerDll = fn;
                OngekiSettings.SaveToDisk(false);
                MarkEntryStatus(fn, "运行中");
            }
            return ok;
        }

        private static void MarkEntryStatus(string fn, string status)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].FileName, fn, StringComparison.OrdinalIgnoreCase))
                    _entries[i].Status = status;
                else if (_entries[i].Compatible && _entries[i].Status == "运行中")
                    _entries[i].Status = "就绪";
            }
        }

        private static Delegate BindDelegate(Type delegateType, MethodInfo method, object instance)
        {
            if (method == null) return null;
            try
            {
                if (method.IsStatic)
                    return Delegate.CreateDelegate(delegateType, method, false);
                return Delegate.CreateDelegate(delegateType, instance, method, false);
            }
            catch
            {
                return null;
            }
        }

        private static bool LoadManagedDll(string dllPath, string fn)
        {
            try
            {
                byte[] raw = File.ReadAllBytes(dllPath);
                Assembly asm = Assembly.Load(raw);
                if (asm == null)
                {
                    _statusText = "Assembly.Load 返回空";
                    return false;
                }

                Type[] types = null;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException rtle) { types = rtle.Types; }

                if (types == null)
                {
                    _statusText = "无法枚举 DLL 类型";
                    return false;
                }

                // Locate any type implementing mu3_io_poll / mu3_io_get_gamebtns / mu3_io_get_lever
                // NOTE: In C# CLR metadata, a `static class` has IsAbstract == true && IsSealed == true!
                BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
                Type driverType = null;
                for (int i = 0; i < types.Length; i++)
                {
                    Type t = types[i];
                    if (t == null || t.IsInterface || (t.IsAbstract && !t.IsSealed)) continue;
                    if (t.GetMethod("mu3_io_get_gamebtns", bf) != null ||
                        t.GetMethod("mu3_io_get_lever", bf) != null ||
                        t.GetMethod("mu3_io_poll", bf) != null)
                    {
                        driverType = t;
                        break;
                    }
                }

                if (driverType == null)
                {
                    _statusText = fn + " 未找到 mu3_io_* 导出方法";
                    return false;
                }

                MethodInfo mInit = driverType.GetMethod("mu3_io_init", bf);
                MethodInfo mPoll = driverType.GetMethod("mu3_io_poll", bf);
                MethodInfo mOp = driverType.GetMethod("mu3_io_get_opbtns", bf);
                MethodInfo mGame = driverType.GetMethod("mu3_io_get_gamebtns", bf);
                MethodInfo mLever = driverType.GetMethod("mu3_io_get_lever", bf);
                MethodInfo mLed = driverType.GetMethod("mu3_io_led_set_colors", bf);
                MethodInfo mClose = driverType.GetMethod("mu3_io_close", bf) ?? driverType.GetMethod("Shutdown", bf);
                MethodInfo mStat = driverType.GetMethod("GetStatus", bf) ?? driverType.GetMethod("mu3_io_get_status", bf);

                bool needsInstance = !driverType.IsAbstract && (
                    (mInit != null && !mInit.IsStatic) ||
                    (mPoll != null && !mPoll.IsStatic) ||
                    (mOp != null && !mOp.IsStatic) ||
                    (mGame != null && !mGame.IsStatic) ||
                    (mLever != null && !mLever.IsStatic) ||
                    (mLed != null && !mLed.IsStatic) ||
                    (mClose != null && !mClose.IsStatic) ||
                    (mStat != null && !mStat.IsStatic));

                object inst = needsInstance ? Activator.CreateInstance(driverType) : null;
                _managedInstance = inst;

                // Call mu3_io_init() if present
                if (mInit != null)
                {
                    object ret = mInit.Invoke(mInit.IsStatic ? null : _managedInstance, null);
                    if (ret is uint && (uint)ret != 0u)
                    {
                        _statusText = fn + " 初始化返回错误码 0x" + ((uint)ret).ToString("X");
                        _managedInstance = null;
                        return false;
                    }
                    if (ret is int && (int)ret != 0)
                    {
                        _statusText = fn + " 初始化返回错误码 " + ret;
                        _managedInstance = null;
                        return false;
                    }
                }

                // Bind fast delegates (Mono 2.0/3.5 requires the 2-arg CreateDelegate overload for static methods!)
                if (mPoll != null)
                {
                    if (mPoll.ReturnType == typeof(uint))
                        _mPollUInt = (ManagedPollUInt)BindDelegate(typeof(ManagedPollUInt), mPoll, _managedInstance);
                    else if (mPoll.ReturnType == typeof(int))
                        _mPollInt = (ManagedPollInt)BindDelegate(typeof(ManagedPollInt), mPoll, _managedInstance);
                    else if (mPoll.ReturnType == typeof(void))
                        _mPollVoid = (ManagedPollVoid)BindDelegate(typeof(ManagedPollVoid), mPoll, _managedInstance);
                }
                if (mOp != null)
                    _mGetOpBtns = (ManagedGetOpBtns)BindDelegate(typeof(ManagedGetOpBtns), mOp, _managedInstance);
                if (mGame != null)
                    _mGetGameBtns = (ManagedGetGameBtns)BindDelegate(typeof(ManagedGetGameBtns), mGame, _managedInstance);
                if (mLever != null)
                    _mGetLever = (ManagedGetLever)BindDelegate(typeof(ManagedGetLever), mLever, _managedInstance);
                if (mLed != null)
                    _mSetLed = (ManagedSetLed)BindDelegate(typeof(ManagedSetLed), mLed, _managedInstance);
                if (mClose != null)
                    _mClose = (ManagedClose)BindDelegate(typeof(ManagedClose), mClose, _managedInstance);
                if (mStat != null && mStat.ReturnType == typeof(string) && mStat.GetParameters().Length == 0)
                    _mGetStatus = (ManagedGetStatus)BindDelegate(typeof(ManagedGetStatus), mStat, _managedInstance);

                if (_mGetGameBtns == null && _mGetLever == null && _mGetOpBtns == null)
                {
                    _statusText = fn + " 的 mu3_io_* 方法签名不匹配";
                    Unload();
                    return false;
                }

                _isNativeSo = false;
                _active = true;
                _activeName = fn;
                _pollCount = 0;
                HasLeverOutput = (_mGetLever != null);
                _statusText = "已加载 C# DLL: " + fn;
                Debug.Log("[AkariCtrlDLL] Loaded managed mu3io DLL: " + fn + " (type=" + driverType.FullName + ")");
                return true;
            }
            catch (Exception ex)
            {
                _statusText = "加载失败: " + ex.Message;
                Debug.LogWarning("[AkariCtrlDLL] LoadManagedDll error: " + ex);
                Unload();
                return false;
            }
        }

        private static bool LoadNativeSo(string soPath, string fn)
        {
            if (Application.platform != RuntimePlatform.Android)
            {
                _statusText = "仅安卓支持加载 .so";
                return false;
            }
            try
            {
                // Copy into app private directory (sdcard is mounted noexec on Android)
                string privDir = Path.Combine(Application.persistentDataPath, "native_io");
                Directory.CreateDirectory(privDir);
                string dstPath = Path.Combine(privDir, fn);
                File.Copy(soPath, dstPath, true);

                IntPtr h = dlopen(dstPath, RTLD_NOW);
                if (h == IntPtr.Zero)
                {
                    IntPtr errPtr = dlerror();
                    string err = errPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(errPtr) : "dlopen failed";
                    _statusText = "无法加载 .so (请改用 C# DLL): " + err;
                    Debug.LogWarning("[AkariCtrlDLL] dlopen failed: " + err);
                    return false;
                }

                _nativeHandle = h;
                IntPtr pInit = dlsym(h, "mu3_io_init");
                IntPtr pPoll = dlsym(h, "mu3_io_poll");
                IntPtr pOp = dlsym(h, "mu3_io_get_opbtns");
                IntPtr pGame = dlsym(h, "mu3_io_get_gamebtns");
                IntPtr pLever = dlsym(h, "mu3_io_get_lever");
                IntPtr pClose = dlsym(h, "mu3_io_close");

                if (pInit != IntPtr.Zero)
                {
                    NativeInitFn initFn = (NativeInitFn)Marshal.GetDelegateForFunctionPointer(pInit, typeof(NativeInitFn));
                    uint rc = initFn();
                    if (rc != 0u)
                    {
                        _statusText = fn + " mu3_io_init 失败: 0x" + rc.ToString("X");
                        Unload();
                        return false;
                    }
                }

                if (pPoll != IntPtr.Zero) _nPoll = (NativePollFn)Marshal.GetDelegateForFunctionPointer(pPoll, typeof(NativePollFn));
                if (pOp != IntPtr.Zero) _nGetOpBtns = (NativeGetOpBtnsFn)Marshal.GetDelegateForFunctionPointer(pOp, typeof(NativeGetOpBtnsFn));
                if (pGame != IntPtr.Zero) _nGetGameBtns = (NativeGetGameBtnsFn)Marshal.GetDelegateForFunctionPointer(pGame, typeof(NativeGetGameBtnsFn));
                if (pLever != IntPtr.Zero) _nGetLever = (NativeGetLeverFn)Marshal.GetDelegateForFunctionPointer(pLever, typeof(NativeGetLeverFn));
                if (pClose != IntPtr.Zero) _nClose = (NativeCloseFn)Marshal.GetDelegateForFunctionPointer(pClose, typeof(NativeCloseFn));

                if (_nGetGameBtns == null && _nGetLever == null && _nGetOpBtns == null)
                {
                    _statusText = fn + " 未导出标准 mu3_io_* 函数";
                    Unload();
                    return false;
                }

                _isNativeSo = true;
                _active = true;
                _activeName = fn;
                _pollCount = 0;
                HasLeverOutput = (_nGetLever != null);
                _statusText = "已加载原生 .so: " + fn;
                Debug.Log("[AkariCtrlDLL] Loaded native Android ARMv7 .so: " + fn);
                return true;
            }
            catch (Exception ex)
            {
                _statusText = "加载 .so 异常: " + ex.Message;
                Unload();
                return false;
            }
        }

        public static void PollFrame()
        {
            if (!_active || !OngekiSettings.ControllerDllEnabled) return;
            try
            {
                if (_isNativeSo)
                {
                    if (_nPoll != null) _nPoll();
                    byte op = 0, l = 0, r = 0;
                    short lev = 0;
                    if (_nGetOpBtns != null) _nGetOpBtns(out op);
                    if (_nGetGameBtns != null) _nGetGameBtns(out l, out r);
                    if (_nGetLever != null) _nGetLever(out lev);
                    LastOpBtns = op;
                    LastLeftBtns = l;
                    LastRightBtns = r;
                    LastLeverRaw = lev;
                }
                else
                {
                    if (_mPollUInt != null) _mPollUInt();
                    else if (_mPollInt != null) _mPollInt();
                    else if (_mPollVoid != null) _mPollVoid();

                    byte op = 0, l = 0, r = 0;
                    short lev = 0;
                    if (_mGetOpBtns != null) _mGetOpBtns(out op);
                    if (_mGetGameBtns != null) _mGetGameBtns(out l, out r);
                    if (_mGetLever != null) _mGetLever(out lev);
                    LastOpBtns = op;
                    LastLeftBtns = l;
                    LastRightBtns = r;
                    LastLeverRaw = lev;
                }
                _pollCount++;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AkariCtrlDLL] Poll error (unloading driver): " + ex.Message);
                _statusText = "轮询异常已停止: " + ex.Message;
                Unload();
            }
        }

        public static string GetLiveStatusText()
        {
            if (!_active) return _statusText;
            if (_mGetStatus != null)
            {
                try
                {
                    string s = _mGetStatus();
                    if (!string.IsNullOrEmpty(s)) return _activeName + " · " + s;
                }
                catch { }
            }
            return _statusText;
        }

        public static void SetLedColors(byte board, byte[] rgb)
        {
            if (!_active || _isNativeSo || _mSetLed == null || rgb == null) return;
            try { _mSetLed(board, rgb); }
            catch { }
        }

        public static void Unload()
        {
            bool wasActive = _active;
            _active = false;
            HasLeverOutput = false;
            LastOpBtns = 0;
            LastLeftBtns = 0;
            LastRightBtns = 0;
            LastLeverRaw = 0;

            try { if (_mClose != null) _mClose(); } catch { }
            try { if (_nClose != null) _nClose(); } catch { }
            if (_nativeHandle != IntPtr.Zero)
            {
                try { dlclose(_nativeHandle); } catch { }
                _nativeHandle = IntPtr.Zero;
            }
            AkariControllerApi.CloseUsbDevice();

            _managedInstance = null;
            _mPollUInt = null;
            _mPollInt = null;
            _mPollVoid = null;
            _mGetOpBtns = null;
            _mGetGameBtns = null;
            _mGetLever = null;
            _mSetLed = null;
            _mClose = null;
            _mGetStatus = null;
            _nPoll = null;
            _nGetOpBtns = null;
            _nGetGameBtns = null;
            _nGetLever = null;
            _nClose = null;
            _activeName = "";
            if (wasActive)
            {
                _statusText = "已卸载手台 DLL";
                for (int i = 0; i < _entries.Count; i++)
                    if (_entries[i].Status == "运行中") _entries[i].Status = "就绪";
            }
        }

        public static string CreateSampleControllerTemplate()
        {
            string dir = OngekiSettings.GetEffectiveControllersDir();
            try
            {
                Directory.CreateDirectory(dir);
                string readme =
                    "=== AkariDX 手台驱动 DLL (mu3io) 开发与使用说明 ===\r\n\r\n" +
                    "1. 放置位置：\r\n" +
                    "   将编译好的 C# 托管手台驱动 .dll（或安卓 armeabi-v7a .so）放入：\r\n" +
                    "   " + dir + "/  （或直接放 " + PathRedirect.RootPath + "/mu3io.dll）\r\n\r\n" +
                    "2. 重要提示（Windows 原生 mu3io.dll 说明）：\r\n" +
                    "   PC 端 C/C++ 编译的 Windows x86/x64 mu3io.dll 无法在安卓 ARM 上直接执行。\r\n" +
                    "   请使用纯 C# (.NET Framework 3.5 / Mono) 编译的托管 DLL，或使用 UDP 转发脚本桥接 PC 端手台！\r\n\r\n" +
                    "3. 标准 mu3io 接口签名（静态或实例类均可，无需引用任何外部 DLL）：\r\n" +
                    "   public static uint mu3_io_init()\r\n" +
                    "   public static uint mu3_io_poll()\r\n" +
                    "   public static void mu3_io_get_opbtns(out byte opbtn)            // 0x01=TEST, 0x02=SERVICE\r\n" +
                    "   public static void mu3_io_get_gamebtns(out byte left, out byte right)\r\n" +
                    "       // left : 0x01=L1, 0x02=L2, 0x04=L3, 0x08=LW(左侧墙), 0x10=L-MENU\r\n" +
                    "       // right: 0x01=R1, 0x02=R2, 0x04=R3, 0x08=RW(右侧墙), 0x10=R-MENU\r\n" +
                    "   public static void mu3_io_get_lever(out short pos)              // -32768 .. +32767\r\n" +
                    "   public static void mu3_io_close()                               // 可选：卸载时释放资源\r\n" +
                    "   public static string GetStatus()                                // 可选：在设置页显示状态\r\n\r\n" +
                    "4. 访问安卓 USB 设备：\r\n" +
                    "   如果驱动需要直接读写 USB（如厂商自定义协议/串口/灯光），可引用 OngekiAndroidShim.dll\r\n" +
                    "   并调用 OngekiAndroidShim.AkariControllerApi.OpenUsbDevice(vid, pid, intfIndex) / UsbBulkRead / UsbBulkWrite。\r\n\r\n" +
                    "5. 一键编译示例（使用 Mono mcs 或 .NET csc）：\r\n" +
                    "   mcs -target:library -out:UdpMu3io.dll SampleMu3ioController.cs\r\n";

                string sampleCs =
                    "// AkariDX Sample Managed mu3io Controller DLL (UDP Receiver on port 19880)\r\n" +
                    "// Packet format (5 bytes): [opbtn, left, right, leverLo, leverHi] (little-endian int16)\r\n" +
                    "// Compile: mcs -target:library -out:UdpMu3io.dll SampleMu3ioController.cs\r\n" +
                    "using System;\r\n" +
                    "using System.Net;\r\n" +
                    "using System.Net.Sockets;\r\n" +
                    "using System.Threading;\r\n\r\n" +
                    "public static class SampleMu3ioController\r\n" +
                    "{\r\n" +
                    "    private static UdpClient _udp;\r\n" +
                    "    private static Thread _th;\r\n" +
                    "    private static volatile bool _run;\r\n" +
                    "    private static volatile byte _op, _left, _right;\r\n" +
                    "    private static volatile int _lever;\r\n" +
                    "    private static volatile int _pkts;\r\n\r\n" +
                    "    public static uint mu3_io_init()\r\n" +
                    "    {\r\n" +
                    "        _run = true;\r\n" +
                    "        _udp = new UdpClient(19880);\r\n" +
                    "        _udp.Client.ReceiveTimeout = 200;\r\n" +
                    "        _th = new Thread(ReadLoop);\r\n" +
                    "        _th.IsBackground = true;\r\n" +
                    "        _th.Start();\r\n" +
                    "        return 0;\r\n" +
                    "    }\r\n\r\n" +
                    "    private static void ReadLoop()\r\n" +
                    "    {\r\n" +
                    "        IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);\r\n" +
                    "        while (_run)\r\n" +
                    "        {\r\n" +
                    "            try\r\n" +
                    "            {\r\n" +
                    "                byte[] d = _udp.Receive(ref ep);\r\n" +
                    "                if (d != null && d.Length >= 5)\r\n" +
                    "                {\r\n" +
                    "                    _op = d[0];\r\n" +
                    "                    _left = d[1];\r\n" +
                    "                    _right = d[2];\r\n" +
                    "                    _lever = (short)(d[3] | (d[4] << 8));\r\n" +
                    "                    _pkts++;\r\n" +
                    "                }\r\n" +
                    "            }\r\n" +
                    "            catch { }\r\n" +
                    "        }\r\n" +
                    "    }\r\n\r\n" +
                    "    public static uint mu3_io_poll() { return 0; }\r\n" +
                    "    public static void mu3_io_get_opbtns(out byte opbtn) { opbtn = _op; }\r\n" +
                    "    public static void mu3_io_get_gamebtns(out byte left, out byte right) { left = _left; right = _right; }\r\n" +
                    "    public static void mu3_io_get_lever(out short pos) { pos = (short)_lever; }\r\n" +
                    "    public static string GetStatus() { return \"UDP :19880 (包: \" + _pkts + \")\"; }\r\n\r\n" +
                    "    public static void mu3_io_close()\r\n" +
                    "    {\r\n" +
                    "        _run = false;\r\n" +
                    "        try { if (_udp != null) _udp.Close(); } catch { }\r\n" +
                    "        _udp = null;\r\n" +
                    "    }\r\n" +
                    "}\r\n";

                File.WriteAllText(Path.Combine(dir, "README_CONTROLLER_DLL.txt"), readme, Encoding.UTF8);
                File.WriteAllText(Path.Combine(dir, "SampleMu3ioController.cs"), sampleCs, Encoding.UTF8);
                return "已生成示例到 " + dir;
            }
            catch (Exception ex)
            {
                return "生成失败: " + ex.Message;
            }
        }
    }
}

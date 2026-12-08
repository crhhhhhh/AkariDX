using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Ongeki Android Touch Controller, External Keyboard/Mouse Support,
    /// Full In-Game Settings UI (ALL.Net / Keychip / Aime / Keybinds / Touch / Audio),
    /// and Runtime Diagnostics & Crash Guards.
    /// </summary>
    public class OngekiTouchUI : MonoBehaviour
    {
        public static OngekiTouchUI Instance { get; private set; }

        // Logical button states (true = physically pressed by user)
        public static readonly Dictionary<string, bool> CurrentButtons = new Dictionary<string, bool>();
        public static readonly Dictionary<string, bool> PrevButtons = new Dictionary<string, bool>();

        // Lever position: -1.0 (far left) to +1.0 (far right)
        public static float LeverValue = 0.0f;
        public static float PrevLeverValue = 0.0f;

        // Aime virtual card tap pulse
        public static bool AimeTapRequested = false;

        // InputId constants from JvsButtonTableRecord.bin
        public const string ID_TEST       = "switch_system_00";
        public const string ID_SERVICE    = "switch_player_0_06";
        public const string ID_PUSH0      = "switch_push_00";
        public const string ID_PUSH1      = "switch_push_01";
        public const string ID_LEFT_WALL  = "switch_player_1_15";
        public const string ID_LEFT_1     = "switch_player_0_00";
        public const string ID_LEFT_2     = "switch_player_0_05";
        public const string ID_LEFT_3     = "switch_player_0_04";
        public const string ID_RIGHT_1    = "switch_player_0_01";
        public const string ID_RIGHT_2    = "switch_player_1_00";
        public const string ID_RIGHT_3    = "switch_player_0_15";
        public const string ID_RIGHT_WALL = "switch_player_0_14";
        public const string ID_RIGHT_MENU = "switch_player_0_13";
        public const string ID_LEFT_MENU  = "switch_player_1_14";

        private static readonly string[] AllButtonIds = new string[]
        {
            ID_TEST, ID_SERVICE, ID_PUSH0, ID_PUSH1,
            ID_LEFT_WALL, ID_LEFT_1, ID_LEFT_2, ID_LEFT_3,
            ID_RIGHT_1, ID_RIGHT_2, ID_RIGHT_3, ID_RIGHT_WALL,
            ID_RIGHT_MENU, ID_LEFT_MENU
        };

        // Multi-touch tracking: fingerId -> lever finger
        private int _leverFingerId = -1;
        private float _leverRelStartX = 0f;
        private float _leverRelStartVal = 0f;

        private bool _showTopMenu = false;
        private bool _showSettings = false;
        private bool _showBetaNotice = false;
        private bool _betaDontShowAgain = false;
        private int _settingsTab = 0; // 0=Network/Aime, 1=Keyboard, 2=Touch, 3=Audio/System
        private Vector2 _settingsScroll = Vector2.zero;
        private int _scrollFingerId = -1;
        private float _scrollStartY = 0f;
        private float _scrollLastY = 0f;
        private bool _scrollDragging = false;
        private float _scrollSuppressUntil = 0f;
        private float _scrollVelY = 0f;
        private Rect _scrollViewRect;
        private float _scrollMaxY = 0f;
        private bool _mouseScrollDown = false;
        private int _rebindingSlot = -1;
        private string _settingsToast = "";
        private float _settingsToastUntil = 0f;
        private string _optionSummaryCache = "";

        // Strictly on-demand Android NFC Aime reader state (0 JNI calls & 0 RF polling during gameplay)
        private bool _appBackgrounded = false;
        private bool _nfcChecked = false;
        private bool _nfcSupported = false;
        private bool _nfcEnabledCached = false;
        private bool _nfcReaderActive = false;
        private float _nextNfcPollTime = 0f;
        private float _nextNfcEnableCheckTime = 0f;
        private string _hudToast = "";
        private float _hudToastUntil = 0f;
        private readonly object _nfcUiLock = new object();
        private string _pendingNfcSettingsCode = null;
        private string _pendingNfcSettingsLabel = null;
        private string _pendingNfcHudToast = null;

        private bool _showDebugLog = false;
        private readonly Queue<string> _recentLogs = new Queue<string>();
        private float _fpsAccum = 0f;
        private int _fpsFrames = 0;
        private float _fpsDisplay = 60f;
        private string _fpsMenuLabel = "MENU 60";
        private string _cachedSceneName = "";
        private float _nextCamOptTime = 0f;
        private float _nextCamOptTime2 = 0f;
        private int _lastScreenW = 0;
        private int _lastScreenH = 0;
        private Rect _activeLeverRect;
        private GUIStyle _cachedBtnStyle;
        private GUIStyle _cachedHudPillStyle;
        private GUIStyle _cachedHudAccentStyle;
        private GUIStyle _cachedHudPinkStyle;
        private GUIStyle _cachedSideMenuStyle;
        private GUIStyle _cachedPanelCardStyle;
        private GUIStyle _cachedLeverTrackStyle;
        private GUIStyle _cachedSidePillIdleStyle;
        private GUIStyle _cachedSidePillLmIdleStyle;
        private GUIStyle _cachedSidePillRmIdleStyle;
        private GUIStyle _cachedSidePillLmStyle;
        private GUIStyle _cachedSidePillRmStyle;
        private GUIStyle _cachedPadStyle;
        private GUIStyle _cachedPadShadowStyle;
        private GUIStyle _cachedLogStyle;
        private GUIStyle _cachedModalBtnStyle;
        private GUIStyle _cachedModalInputStyle;
        private GUIStyle _cachedTitleStyle;
        private GUIStyle _cachedSubTitleStyle;
        private GUIStyle _cachedSectionTitleStyle;
        private GUIStyle _cachedLabelStyle;
        private GUIStyle _cachedSubLabelStyle;
        private GUIStyle _cachedCloseBtnStyle;
        private GUIStyle _cachedActiveTabStyle;
        private GUIStyle _cachedActionCyanStyle;
        private GUIStyle _cachedActionMintStyle;
        private GUIStyle _cachedActionGoldStyle;
        private GUIStyle _cachedSectionCardStyle;
        private GUIStyle _cachedStatusBadgeStyle;
        private GUIStyle _cachedSidebarStyle;
        private GUIStyle _cachedNavBtnStyle;
        private GUIStyle _cachedNavActiveStyle;
        private GUIStyle _cachedToastStyle;
        private GUIStyle _cachedToastLabelStyle;
        private GUIStyle _cachedSwitchSubStyle;
        private float _cachedStyleW = -1f;
        private float _cachedStyleH = -1f;
        private Texture2D _texWhite;
        private Texture2D _texRoundPill;
        private Texture2D _texRoundPillActive;
        private Texture2D _texRoundPink;
        private Texture2D _texRoundGold;
        private Texture2D _texRoundMint;
        private Texture2D _texSideLmIdle;
        private Texture2D _texSideRmIdle;
        private Texture2D _texPanelCard;
        private Texture2D _texSectionCard;
        private Texture2D _texStatusBadge;
        private Texture2D _texSidebarBg;
        private AndroidJavaClass _mouseBridge;
        private bool _mouseBridgeInstalled;
        private bool _mouseCaptureAllowed = true;
        private int _mouseEventCountCached;
        private bool _mouseCapturedCached;
        private float _nextMouseStatPoll;
        private AndroidJavaClass _usbHidBridge;
        private bool _usbHidInited;
        private bool _usbHidConnected;
        private string _usbHidStatus = "未连接 USB 直连手台";
        private int _usbHidPackets;
        private string _usbDeviceListText = "";
        private int _liveTestBtnMask = 0;
        private float _liveTestLever = 0f;
        private short _prevDllLeverRaw = 0;
        private bool _hasPrevDllLever = false;
        private short _prevTestDllLeverRaw = 0;
        private bool _hasPrevTestDllLever = false;
        private Texture2D _texInputBox;
        private Texture2D _texHeaderGrad;
        private Texture2D _texModalBanner;
        private Texture2D _texWingBackdrop;
        private Texture2D _texSparkle;
        private Texture2D _texDot;
        private Texture2D _texScrollThumb;
        private Texture2D _texSwitchOn;
        private Texture2D _texSwitchOff;
        private Texture2D _texBarTrack;
        private Texture2D _texBarFill;
        private Texture2D _texToastCard;
        private Texture2D _texKeycapIdle;
        private Texture2D _texKeycapDown;
        private Texture2D _texLeverTrack;
        private Texture2D _texLeverKnob;
        private Font _uiFont;
        private static Texture2D _dummyScreenshot;

        // Scene load diagnostics
        private static AsyncOperation _trackedAsync;
        private static string _trackedScene;
        private static float _trackedNextLog;

        public static float GetLeverNormalized()
        {
            float v = Mathf.Clamp(LeverValue, -1.0f, 1.0f);
            return OngekiSettings.LeverInvert ? -v : v;
        }

        public static long GetLeverDirect()
        {
            float v = GetLeverNormalized();
            return (long)Mathf.Clamp((v + 1.0f) * 0.5f * 65535.0f, 0f, 65535f);
        }

        public static void ClampBattleRenderTextureSize(ref int width, ref int height)
        {
            OngekiSettings.ClampBattleRenderTextureSize(ref width, ref height);
        }

        public static int ClampRenderTextureAA(int aa)
        {
            return OngekiSettings.ClampRenderTextureAA(aa);
        }

        public static Texture2D CreateDummyScreenshot()
        {
            if (_dummyScreenshot == null)
            {
                _dummyScreenshot = new Texture2D(4, 4, TextureFormat.RGB24, false);
                Color[] cols = new Color[16];
                for (int i = 0; i < 16; i++) cols[i] = new Color(0.08f, 0.08f, 0.12f, 1f);
                _dummyScreenshot.SetPixels(cols);
                _dummyScreenshot.Apply();
            }
            return _dummyScreenshot;
        }

        public static AsyncOperation HookLoadSceneAsync(string sceneName, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            AsyncOperation ao = UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(sceneName, mode);
            _trackedAsync = ao;
            _trackedScene = sceneName;
            _trackedNextLog = Time.realtimeSinceStartup + 3.0f;
            return ao;
        }

        public static bool IsAsyncDone(AsyncOperation ao)
        {
            return ao == null || ao.isDone;
        }

        public static float GetAsyncProgress(AsyncOperation ao)
        {
            return ao == null ? 1.0f : ao.progress;
        }

        // One-shot GUI button pulse timers (for top HUD taps)
        private readonly Dictionary<string, float> _pulseUntil = new Dictionary<string, float>();

        private struct BtnZone
        {
            public string id;
            public string label;
            public float x;
            public float w;
            public Color color;
        }

        private BtnZone[] _zones;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static void AutoInit()
        {
            if (Instance != null) return;
            OngekiSettings.EnsureLoaded();
            ModLoader.Initialize();
            ControllerDllManager.Initialize();
            Debug.Log("[OngekiDX] AutoInit! activeScene=" + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name +
                " scenesInBuild=" + UnityEngine.SceneManagement.SceneManager.sceneCountInBuildSettings +
                " obbExists=" + File.Exists("/sdcard/Android/obb/com.AkariDX/main.1.com.AkariDX.obb") +
                " sdRootExists=" + Directory.Exists(PathRedirect.RootPath));
            OngekiSettings.ApplyOrientation();
            Application.runInBackground = false;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            Input.multiTouchEnabled = true;
            try
            {
                QualitySettings.asyncUploadBufferSize = 32;
                QualitySettings.asyncUploadTimeSlice = 8;
            }
            catch { }

            for (int i = 0; i < AllButtonIds.Length; i++)
            {
                CurrentButtons[AllButtonIds[i]] = false;
                PrevButtons[AllButtonIds[i]] = false;
            }

            RequestPermissionsIfNeeded();

            GameObject go = new GameObject("OngekiAndroidRuntime");
            UnityEngine.Object.DontDestroyOnLoad(go);
            Instance = go.AddComponent<OngekiTouchUI>();

            // Persistent full-screen black clear camera (depth=-1000, cullingMask=0) so Adreno/Mali tiled GPUs
            // always hardware-clear top/bottom letterbox (20:9 phones) and left/right pillarbox (10:16 tablets)
            // even during LoadSceneAsync transitions, eliminating uninitialized VRAM mosaic artifacts at 0 cost.
            GameObject clearCamGo = new GameObject("OngekiClearCamera");
            UnityEngine.Object.DontDestroyOnLoad(clearCamGo);
            Camera clearCam = clearCamGo.AddComponent<Camera>();
            clearCam.depth = -1000f;
            clearCam.cullingMask = 0;
            clearCam.clearFlags = CameraClearFlags.SolidColor;
            clearCam.backgroundColor = Color.black;
            clearCam.rect = new Rect(0f, 0f, 1f, 1f);
            clearCam.orthographic = true;
            clearCam.allowHDR = false;
            clearCam.allowMSAA = false;
            clearCam.useOcclusionCulling = false;
        }

        private static void RequestPermissionsIfNeeded()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (act != null)
                    {
                        int perm = act.Call<int>("checkSelfPermission", "android.permission.READ_EXTERNAL_STORAGE");
                        if (perm != 0)
                        {
                            act.Call("requestPermissions", new string[] {
                                "android.permission.READ_EXTERNAL_STORAGE",
                                "android.permission.WRITE_EXTERNAL_STORAGE"
                            }, 101);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] Permission request warning: " + ex.Message);
            }
#endif
        }

        void Awake()
        {
            // Skip IMGUI EventType.Layout pass on every frame (cuts OnGUI CPU cost in half!)
            useGUILayout = false;
            OngekiSettings.EnsureLoaded();
            _showBetaNotice = !OngekiSettings.BetaNoticeDismissed;
            _texWhite = new Texture2D(1, 1);
            _texWhite.SetPixel(0, 0, Color.white);
            _texWhite.Apply();

            BuildArcadeUiTextures();

            try
            {
                _uiFont = Font.CreateDynamicFontFromOSFont(
                    new string[] { "Noto Sans CJK SC", "Droid Sans Fallback", "MiSans", "Roboto", "sans-serif" }, 24);
            }
            catch { _uiFont = null; }

            // ONGEKI Re:Fresh authentic arcade deck palette & tight-seam zero-deadzone layout
            _zones = new BtnZone[]
            {
                new BtnZone { id = ID_LEFT_WALL,  label = "LW", x = 0.002f, w = 0.110f, color = new Color(0.78f, 0.28f, 1.00f, 1f) },
                new BtnZone { id = ID_LEFT_1,     label = "L1", x = 0.116f, w = 0.122f, color = new Color(1.00f, 0.24f, 0.36f, 1f) },
                new BtnZone { id = ID_LEFT_2,     label = "L2", x = 0.242f, w = 0.122f, color = new Color(0.14f, 0.89f, 0.44f, 1f) },
                new BtnZone { id = ID_LEFT_3,     label = "L3", x = 0.368f, w = 0.122f, color = new Color(0.16f, 0.56f, 1.00f, 1f) },
                new BtnZone { id = ID_RIGHT_1,    label = "R1", x = 0.510f, w = 0.122f, color = new Color(1.00f, 0.24f, 0.36f, 1f) },
                new BtnZone { id = ID_RIGHT_2,    label = "R2", x = 0.636f, w = 0.122f, color = new Color(0.14f, 0.89f, 0.44f, 1f) },
                new BtnZone { id = ID_RIGHT_3,    label = "R3", x = 0.762f, w = 0.122f, color = new Color(0.16f, 0.56f, 1.00f, 1f) },
                new BtnZone { id = ID_RIGHT_WALL, label = "RW", x = 0.888f, w = 0.110f, color = new Color(0.78f, 0.28f, 1.00f, 1f) },
            };

            Application.logMessageReceived += OnUnityLog;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
        }

        // ==================== Procedural ONGEKI Re:Fresh UI Texture Kit ====================

        private static float RoundedRectSdf(float px, float py, float w, float h, float r)
        {
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float qx = Mathf.Abs(px - cx) - (cx - r);
            float qy = Mathf.Abs(py - cy) - (cy - r);
            float outDist = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
            float inDist = Mathf.Min(Mathf.Max(qx, qy), 0f);
            return outDist + inDist - r;
        }

        private static float Sparkle4Sdf(float px, float py, float cx, float cy, float size)
        {
            float dx = Mathf.Abs(px - cx) / Mathf.Max(1f, size);
            float dy = Mathf.Abs(py - cy) / Mathf.Max(1f, size);
            // Smooth 4-point pop sparkle star (ONGEKI Re:Fresh prism star motif)
            float s = Mathf.Pow(dx, 0.55f) + Mathf.Pow(dy, 0.55f);
            return Mathf.Clamp01((1.0f - s) * 2.2f);
        }

        private static Texture2D MakeRoundedGlassTex(int w, int h, float radius, Color fillTop, Color fillBot, Color borderCol, float borderW)
        {
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1); // 0=bottom, 1=top in Unity Texture2D
                Color baseFill = Color.Lerp(fillBot, fillTop, ty);
                float topGloss = (ty > 0.62f) ? ((ty - 0.62f) / 0.38f) * 0.14f : 0f;
                for (int x = 0; x < w; x++)
                {
                    float d = RoundedRectSdf(x + 0.5f, y + 0.5f, w, h, radius);
                    float cov = Mathf.Clamp01(0.5f - d);
                    if (cov <= 0.001f)
                    {
                        cols[y * w + x] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }
                    Color fill = new Color(
                        Mathf.Min(1f, baseFill.r + topGloss),
                        Mathf.Min(1f, baseFill.g + topGloss),
                        Mathf.Min(1f, baseFill.b + topGloss),
                        baseFill.a);
                    float borderMask = Mathf.Clamp01(d + borderW + 0.5f);
                    Color c = Color.Lerp(fill, borderCol, borderMask);
                    c.a *= cov;
                    cols[y * w + x] = c;
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeModalBannerTex(int w, int h)
        {
            // Signature ONGEKI Re:Fresh Pop Header: deep midnight-cyan-magenta gradient,
            // 45-deg arcade speed stripes, halftone dot matrix, 4-point sparkle stars, and 4-color Re:Fresh spectrum bar!
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            Color cLeft  = new Color(0.06f, 0.11f, 0.24f, 0.98f);
            Color cMid   = new Color(0.08f, 0.24f, 0.42f, 0.98f);
            Color cRight = new Color(0.32f, 0.10f, 0.34f, 0.98f);
            Color cPink  = new Color(1.00f, 0.26f, 0.58f, 1f);
            Color cCyan  = new Color(0.14f, 0.84f, 1.00f, 1f);
            Color cMint  = new Color(0.18f, 0.93f, 0.68f, 1f);
            Color cGold  = new Color(1.00f, 0.84f, 0.24f, 1f);

            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1); // 0=bottom, 1=top
                for (int x = 0; x < w; x++)
                {
                    float tx = (float)x / (float)(w - 1);
                    // Bottom 5px rainbow Re:Fresh spectrum stripe
                    if (y < 5)
                    {
                        Color rc;
                        if (tx < 0.33f) rc = Color.Lerp(cPink, cCyan, tx / 0.33f);
                        else if (tx < 0.66f) rc = Color.Lerp(cCyan, cMint, (tx - 0.33f) / 0.33f);
                        else rc = Color.Lerp(cMint, cGold, (tx - 0.66f) / 0.34f);
                        cols[y * w + x] = rc;
                        continue;
                    }

                    // Smooth diagonal multi-stop backdrop
                    float diagT = Mathf.Clamp01(tx * 0.85f + (1f - ty) * 0.22f);
                    Color c = (diagT < 0.55f)
                        ? Color.Lerp(cLeft, cMid, diagT / 0.55f)
                        : Color.Lerp(cMid, cRight, (diagT - 0.55f) / 0.45f);

                    // 45-degree pop arcade speed stripes
                    float stripePos = (x + y * 0.72f) % 44f;
                    if (stripePos < 14f)
                    {
                        float sMask = (1f - Mathf.Abs(stripePos - 7f) / 7f) * 0.08f * (0.4f + tx * 0.6f);
                        c = Color.Lerp(c, new Color(0.45f, 0.92f, 1.0f, 1f), sMask);
                    }

                    // Classic SEGA ONGEKI halftone dot pattern fading across the right half
                    if (tx > 0.32f)
                    {
                        float cell = 10f;
                        float gx = (x % cell) - cell * 0.5f;
                        float gy = (y % cell) - cell * 0.5f;
                        float dist = Mathf.Sqrt(gx * gx + gy * gy);
                        float fade = Mathf.Clamp01((tx - 0.32f) / 0.55f);
                        float dotR = fade * 2.4f;
                        if (dist < dotR)
                        {
                            float dCov = Mathf.Clamp01(dotR - dist);
                            Color dotCol = Color.Lerp(cCyan, cPink, tx);
                            c = Color.Lerp(c, dotCol, dCov * 0.22f);
                        }
                    }

                    // Top subtle glass edge highlight (1:1 aspect stars are drawn separately via _texSparkle so they never stretch!)
                    if (y >= h - 3) c = Color.Lerp(c, new Color(0.60f, 0.96f, 1.0f, 1f), 0.28f);
                    cols[y * w + x] = c;
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeSparkleTex(int sz)
        {
            Texture2D tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[sz * sz];
            float c = sz * 0.5f;
            float r = sz * 0.46f;
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float s = Sparkle4Sdf(x + 0.5f, y + 0.5f, c, c, r);
                    float glow = Mathf.Clamp01(1.0f - Mathf.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c)) / r);
                    float a = Mathf.Clamp01(s + glow * glow * 0.25f);
                    cols[y * sz + x] = new Color(1f, 0.99f, 0.94f, a);
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeCircleDotTex(int sz)
        {
            Texture2D tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[sz * sz];
            float c = sz * 0.5f;
            float r = sz * 0.42f;
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float d = Mathf.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c)) - r;
                    float a = Mathf.Clamp01(0.8f - d);
                    cols[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeWingBackdropTex(int w, int h)
        {
            // Sleek dark carbon-navy ONGEKI Re:Fresh cabinet side-wing console texture
            // (dark enough to never distract during 120 FPS gameplay, rich enough to eliminate dead black bars!)
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            Color cTop = new Color(0.03f, 0.05f, 0.11f, 1f);
            Color cMid = new Color(0.05f, 0.08f, 0.16f, 1f);
            Color cBot = new Color(0.02f, 0.04f, 0.09f, 1f);
            Color cCyan = new Color(0.14f, 0.82f, 1.00f, 1f);
            Color cPink = new Color(1.00f, 0.28f, 0.58f, 1f);

            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1);
                Color baseC = (ty > 0.5f)
                    ? Color.Lerp(cMid, cTop, (ty - 0.5f) * 2f)
                    : Color.Lerp(cBot, cMid, ty * 2f);
                for (int x = 0; x < w; x++)
                {
                    float tx = (float)x / (float)(w - 1);
                    Color c = baseC;

                    // Subtle diagonal arcade carbon weave / speed stripes
                    float s = (x + y * 0.85f) % 36f;
                    if (s < 4f)
                    {
                        c = Color.Lerp(c, new Color(0.20f, 0.55f, 0.82f, 1f), 0.06f);
                    }

                    // Soft ambient neon top-corner & bottom-deck glow
                    float topGlow = Mathf.Clamp01(1f - Mathf.Sqrt(tx * tx * 1.2f + (1f - ty) * (1f - ty) * 2.4f));
                    float botGlow = Mathf.Clamp01(1f - Mathf.Sqrt((1f - tx) * (1f - tx) * 1.4f + ty * ty * 2.2f));
                    c = Color.Lerp(c, cCyan, topGlow * 0.11f);
                    c = Color.Lerp(c, cPink, botGlow * 0.09f);

                    // Subtle halftone dots near top corner
                    if (ty > 0.68f)
                    {
                        float cell = 12f;
                        float gx = (x % cell) - cell * 0.5f;
                        float gy = (y % cell) - cell * 0.5f;
                        float dist = Mathf.Sqrt(gx * gx + gy * gy);
                        float fade = (ty - 0.68f) / 0.32f;
                        if (dist < fade * 2.0f)
                        {
                            c = Color.Lerp(c, cCyan, 0.10f * fade);
                        }
                    }

                    // Faint geometric sparkle star accent in upper console area
                    float star = Sparkle4Sdf(x, y, w * 0.5f, h * 0.82f, 16f);
                    if (star > 0.01f)
                    {
                        c = Color.Lerp(c, new Color(0.55f, 0.94f, 1.0f, 1f), star * 0.18f);
                    }
                    cols[y * w + x] = c;
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeToggleSwitchTex(int w, int h, bool on)
        {
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            float r = h * 0.5f - 1f;
            float thumbR = h * 0.37f;
            float thumbCx = on ? (w - h * 0.5f) : (h * 0.5f);
            float thumbCy = h * 0.5f;
            Color trackTop = on ? new Color(0.14f, 0.88f, 0.82f, 0.98f) : new Color(0.14f, 0.19f, 0.29f, 0.95f);
            Color trackBot = on ? new Color(0.10f, 0.64f, 0.92f, 0.98f) : new Color(0.09f, 0.13f, 0.21f, 0.96f);
            Color borderC  = on ? new Color(0.76f, 1.00f, 0.96f, 0.95f) : new Color(0.34f, 0.45f, 0.62f, 0.78f);

            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1);
                Color trackFill = Color.Lerp(trackBot, trackTop, ty);
                for (int x = 0; x < w; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float d = RoundedRectSdf(px, py, w, h, r);
                    float cov = Mathf.Clamp01(0.5f - d);
                    if (cov <= 0.001f) { cols[y * w + x] = new Color(0f, 0f, 0f, 0f); continue; }

                    float bMask = Mathf.Clamp01(d + 2.0f);
                    Color c = Color.Lerp(trackFill, borderC, bMask);

                    // Subtle shadow + crisp white circular thumb
                    float td = Mathf.Sqrt((px - thumbCx) * (px - thumbCx) + (py - thumbCy) * (py - thumbCy)) - thumbR;
                    float sd = Mathf.Sqrt((px - thumbCx) * (px - thumbCx) + (py - (thumbCy - 1.5f)) * (py - (thumbCy - 1.5f))) - (thumbR + 1.2f);
                    if (sd < 0.5f && td >= 0f)
                    {
                        c = Color.Lerp(c, new Color(0f, 0f, 0f, 1f), Mathf.Clamp01(0.5f - sd) * 0.30f);
                    }
                    if (td < 0.8f)
                    {
                        float tCov = Mathf.Clamp01(0.8f - td);
                        Color thumbC = on
                            ? Color.Lerp(new Color(0.90f, 0.99f, 1.0f, 1f), Color.white, ty)
                            : Color.Lerp(new Color(0.62f, 0.72f, 0.85f, 1f), new Color(0.86f, 0.92f, 0.98f, 1f), ty);
                        c = Color.Lerp(c, thumbC, tCov);
                    }
                    c.a *= cov;
                    cols[y * w + x] = c;
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeKeycapTex(int w, int h, float radius, bool pressed)
        {
            // 3D Sanwa-style illuminated ONGEKI arcade keycap (white-tinted, multiplied by button RGB via GUI.color)
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1); // 0=bottom, 1=top
                for (int x = 0; x < w; x++)
                {
                    float tx = (float)x / (float)(w - 1);
                    float d = RoundedRectSdf(x + 0.5f, y + 0.5f, w, h, radius);
                    float cov = Mathf.Clamp01(0.5f - d);
                    if (cov <= 0.001f)
                    {
                        cols[y * w + x] = new Color(0f, 0f, 0f, 0f);
                        continue;
                    }
                    // Outer recessed housing bezel + inner sculpted Sanwa plunger rim
                    float outerRim = Mathf.Clamp01(d + (pressed ? 4.2f : 3.0f));
                    float innerD = RoundedRectSdf(x + 0.5f, y + 0.5f, w, h, radius * 0.72f) + 6.5f;
                    float innerBevel = Mathf.Clamp01(1.0f - Mathf.Abs(innerD) * 0.55f) * (pressed ? 0.55f : 0.34f);

                    // Top convex dome gloss + subtle 45-deg arcade glass reflection band
                    float topSheen = (ty > 0.72f) ? ((ty - 0.72f) / 0.28f) * (pressed ? 0.62f : 0.36f) : 0f;
                    float diagDist = Mathf.Abs((tx * 0.7f + ty * 0.9f) - 1.08f);
                    float diagGloss = Mathf.Clamp01(1.0f - diagDist * 6.5f) * (pressed ? 0.32f : 0.16f);

                    // Intense bottom LED underglow strip + radial core bloom when pressed
                    float botLed = (ty < 0.16f) ? (1.0f - ty / 0.16f) * (pressed ? 0.95f : 0.76f) : 0f;
                    float cx = tx - 0.5f;
                    float cy = ty - 0.45f;
                    float coreBloom = pressed ? Mathf.Clamp01(1.0f - Mathf.Sqrt(cx * cx + cy * cy) * 1.9f) * 0.55f : 0f;

                    float bodyA = pressed ? Mathf.Lerp(0.84f, 0.64f, ty) : Mathf.Lerp(0.46f, 0.20f, ty);
                    float alpha = Mathf.Clamp01(Mathf.Max(
                        bodyA + topSheen * 0.42f + botLed * 0.45f + innerBevel * 0.35f + coreBloom * 0.3f,
                        outerRim * (pressed ? 1.0f : 0.94f)));

                    float whiteMix = Mathf.Clamp01((pressed ? 0.44f : 0.08f) + topSheen * 0.75f + diagGloss + botLed * 0.50f + outerRim * (pressed ? 0.65f : 0.32f) + innerBevel * 0.55f + coreBloom);
                    float shade = Mathf.Lerp(0.84f, 1.0f, whiteMix);
                    cols[y * w + x] = new Color(shade, shade, shade, alpha * cov);
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeHeaderGradientTex(int w, int h)
        {
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color cPink = new Color(1.00f, 0.26f, 0.58f, 1f); // ONGEKI Sakura-Magenta
            Color cCyan = new Color(0.14f, 0.84f, 1.00f, 1f); // Electric Sky Cyan
            Color cMint = new Color(0.18f, 0.93f, 0.68f, 1f); // Re:Fresh Mint
            Color cGold = new Color(1.00f, 0.84f, 0.24f, 1f); // Sunny Gold
            Color[] cols = new Color[w * h];
            for (int x = 0; x < w; x++)
            {
                float t = (float)x / (float)(w - 1);
                Color c;
                if (t < 0.33f) c = Color.Lerp(cPink, cCyan, t / 0.33f);
                else if (t < 0.66f) c = Color.Lerp(cCyan, cMint, (t - 0.33f) / 0.33f);
                else c = Color.Lerp(cMint, cGold, (t - 0.66f) / 0.34f);
                for (int y = 0; y < h; y++) cols[y * w + x] = c;
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeLeverKnobTex(int w, int h)
        {
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color[] cols = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ty = (float)y / (float)(h - 1);
                for (int x = 0; x < w; x++)
                {
                    float tx = (float)x / (float)(w - 1);
                    float d = RoundedRectSdf(x + 0.5f, y + 0.5f, w, h, 12f);
                    float cov = Mathf.Clamp01(0.5f - d);
                    if (cov <= 0.001f) { cols[y * w + x] = new Color(0, 0, 0, 0); continue; }

                    // Sculpted 3D pearl-metallic arcade joystick shuttle + twin grip ridges + glowing cyan-mint prism core
                    float centerDist = Mathf.Abs(tx - 0.5f);
                    Color baseC = Color.Lerp(new Color(0.72f, 0.84f, 0.95f, 0.96f), new Color(1.0f, 1.0f, 1.0f, 0.99f), ty);
                    // Twin recessed grip ridges flanking center
                    if (Mathf.Abs(centerDist - 0.24f) < 0.04f && ty > 0.18f && ty < 0.82f)
                    {
                        baseC = Color.Lerp(baseC, new Color(0.28f, 0.44f, 0.62f, 1f), 0.45f);
                    }
                    if (centerDist < 0.13f)
                    {
                        float stripe = 1.0f - (centerDist / 0.13f);
                        Color coreCol = Color.Lerp(new Color(0.14f, 0.88f, 1.0f, 1f), new Color(0.22f, 0.98f, 0.78f, 1f), ty);
                        baseC = Color.Lerp(baseC, coreCol, stripe * 0.92f);
                    }
                    float rim = Mathf.Clamp01(d + 2.6f);
                    Color rimC = new Color(0.22f, 0.90f, 1.0f, 1f);
                    Color c = Color.Lerp(baseC, rimC, rim * 0.88f);
                    c.a *= cov;
                    cols[y * w + x] = c;
                }
            }
            tex.SetPixels(cols);
            tex.Apply();
            return tex;
        }

        private void BuildArcadeUiTextures()
        {
            _texRoundPill = MakeRoundedGlassTex(64, 36, 12f,
                new Color(0.12f, 0.17f, 0.28f, 0.90f),
                new Color(0.06f, 0.09f, 0.17f, 0.94f),
                new Color(0.34f, 0.84f, 1.00f, 0.80f), 1.8f);

            _texRoundPillActive = MakeRoundedGlassTex(64, 36, 12f,
                new Color(0.20f, 0.90f, 0.92f, 0.98f),
                new Color(0.10f, 0.64f, 0.96f, 0.98f),
                new Color(0.82f, 1.00f, 0.98f, 0.96f), 2.0f);

            _texRoundPink = MakeRoundedGlassTex(64, 36, 12f,
                new Color(1.00f, 0.32f, 0.60f, 0.96f),
                new Color(0.84f, 0.14f, 0.46f, 0.98f),
                new Color(1.00f, 0.82f, 0.92f, 0.94f), 1.8f);

            _texRoundGold = MakeRoundedGlassTex(64, 36, 12f,
                new Color(1.00f, 0.82f, 0.24f, 0.96f),
                new Color(0.90f, 0.56f, 0.08f, 0.98f),
                new Color(1.00f, 0.96f, 0.78f, 0.94f), 1.8f);

            _texRoundMint = MakeRoundedGlassTex(64, 36, 12f,
                new Color(0.18f, 0.88f, 0.64f, 0.96f),
                new Color(0.08f, 0.64f, 0.46f, 0.98f),
                new Color(0.76f, 1.00f, 0.90f, 0.94f), 1.8f);

            // Authentic ONGEKI cabinet L-MENU (Ruby Red) & R-MENU (Sunny Gold) idle arcade buttons
            _texSideLmIdle = MakeRoundedGlassTex(96, 48, 14f,
                new Color(0.24f, 0.09f, 0.16f, 0.88f),
                new Color(0.12f, 0.05f, 0.09f, 0.92f),
                new Color(1.00f, 0.30f, 0.46f, 0.92f), 2.2f);

            _texSideRmIdle = MakeRoundedGlassTex(96, 48, 14f,
                new Color(0.24f, 0.19f, 0.07f, 0.88f),
                new Color(0.13f, 0.10f, 0.04f, 0.92f),
                new Color(1.00f, 0.82f, 0.22f, 0.92f), 2.2f);

            _texPanelCard = MakeRoundedGlassTex(64, 64, 16f,
                new Color(0.07f, 0.10f, 0.18f, 0.97f),
                new Color(0.04f, 0.06f, 0.12f, 0.99f),
                new Color(0.24f, 0.86f, 1.00f, 0.88f), 2.2f);

            _texSectionCard = MakeRoundedGlassTex(64, 64, 14f,
                new Color(0.11f, 0.16f, 0.27f, 0.88f),
                new Color(0.08f, 0.11f, 0.20f, 0.94f),
                new Color(0.28f, 0.64f, 0.90f, 0.44f), 1.5f);

            _texStatusBadge = MakeRoundedGlassTex(64, 36, 10f,
                new Color(0.05f, 0.09f, 0.17f, 0.94f),
                new Color(0.04f, 0.07f, 0.14f, 0.96f),
                new Color(0.24f, 0.66f, 0.92f, 0.36f), 1.2f);

            _texSidebarBg = MakeRoundedGlassTex(64, 64, 14f,
                new Color(0.06f, 0.09f, 0.17f, 0.95f),
                new Color(0.04f, 0.06f, 0.12f, 0.98f),
                new Color(0.24f, 0.74f, 0.96f, 0.35f), 1.2f);

            _texScrollThumb = MakeRoundedGlassTex(16, 48, 7f,
                new Color(0.24f, 0.92f, 0.98f, 0.85f),
                new Color(0.16f, 0.72f, 0.96f, 0.85f),
                new Color(0.80f, 1.00f, 1.00f, 0.65f), 0.8f);

            _texSparkle = MakeSparkleTex(48);
            _texDot = MakeCircleDotTex(24);

            _texInputBox = MakeRoundedGlassTex(64, 34, 9f,
                new Color(0.04f, 0.06f, 0.11f, 0.96f),
                new Color(0.06f, 0.09f, 0.16f, 0.96f),
                new Color(0.28f, 0.72f, 0.96f, 0.75f), 1.5f);

            _texToastCard = MakeRoundedGlassTex(96, 40, 12f,
                new Color(0.08f, 0.22f, 0.30f, 0.96f),
                new Color(0.05f, 0.13f, 0.20f, 0.98f),
                new Color(0.22f, 0.94f, 0.78f, 0.92f), 1.8f);

            _texBarTrack = MakeRoundedGlassTex(64, 16, 7f,
                new Color(0.05f, 0.08f, 0.15f, 0.95f),
                new Color(0.07f, 0.11f, 0.19f, 0.95f),
                new Color(0.24f, 0.44f, 0.68f, 0.60f), 1.2f);

            _texBarFill = MakeRoundedGlassTex(64, 16, 7f,
                new Color(0.22f, 0.94f, 0.86f, 1f),
                new Color(0.14f, 0.72f, 1.00f, 1f),
                new Color(0.75f, 1.00f, 0.96f, 0.90f), 1.0f);

            _texHeaderGrad = MakeHeaderGradientTex(256, 6);
            _texModalBanner = MakeModalBannerTex(512, 96);
            _texWingBackdrop = MakeWingBackdropTex(256, 512);
            _texSwitchOn = MakeToggleSwitchTex(92, 42, true);
            _texSwitchOff = MakeToggleSwitchTex(92, 42, false);
            _texKeycapIdle = MakeKeycapTex(96, 128, 16f, false);
            _texKeycapDown = MakeKeycapTex(96, 128, 16f, true);

            _texLeverTrack = MakeRoundedGlassTex(192, 56, 20f,
                new Color(0.07f, 0.11f, 0.20f, 0.64f),
                new Color(0.03f, 0.05f, 0.11f, 0.78f),
                new Color(0.22f, 0.88f, 0.96f, 0.82f), 2.2f);

            _texLeverKnob = MakeLeverKnobTex(56, 80);
        }

        void OnApplicationPause(bool paused)
        {
            _appBackgrounded = paused;
            if (paused) SetNfcReaderActive(false);
            else _nextNfcEnableCheckTime = 0f;
            CriAudioEngine.SetAppBackgroundPaused(paused);
        }

        void OnApplicationFocus(bool hasFocus)
        {
            _appBackgrounded = !hasFocus;
            if (!hasFocus) SetNfcReaderActive(false);
            else _nextNfcEnableCheckTime = 0f;
            CriAudioEngine.SetAppBackgroundPaused(!hasFocus);
        }

        void OnApplicationQuit()
        {
            SetNfcReaderActive(false);
            TriggerUsbHidDisconnect();
            ControllerDllManager.Unload();
            CriAudioEngine.ShutdownAllAudio();
        }

        void OnDestroy()
        {
            SetNfcReaderActive(false);
            TriggerUsbHidDisconnect();
            ControllerDllManager.Unload();
            CriAudioEngine.ShutdownAllAudio();
            Application.logMessageReceived -= OnUnityLog;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        // ==================== Strictly On-Demand Android NFC Aime Reader ====================

        private void EnsureNfcCapabilityChecked(bool refreshEnabled)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_nfcChecked && !_nfcSupported) return;
            if (_nfcChecked && !refreshEnabled) return;
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaClass bridge = new AndroidJavaClass("com.AkariDX.NfcAimeBridge"))
                {
                    if (act != null)
                    {
                        if (!_nfcChecked)
                        {
                            _nfcSupported = bridge.CallStatic<bool>("isNfcSupported", act);
                            _nfcChecked = true;
                        }
                        if (_nfcSupported)
                        {
                            _nfcEnabledCached = bridge.CallStatic<bool>("isNfcEnabled", act);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _nfcChecked = true;
                _nfcSupported = false;
                _nfcEnabledCached = false;
                Debug.LogWarning("[OngekiNFC] Capability check failed: " + ex.Message);
            }
#else
            _nfcChecked = true;
            _nfcSupported = false;
            _nfcEnabledCached = false;
#endif
        }

        private void SetNfcReaderActive(bool active)
        {
            if (active)
            {
                EnsureNfcCapabilityChecked(false);
                if (!_nfcSupported) return;
            }
            if (_nfcReaderActive == active) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaClass bridge = new AndroidJavaClass("com.AkariDX.NfcAimeBridge"))
                {
                    if (act == null) return;
                    if (active)
                    {
                        _nfcEnabledCached = bridge.CallStatic<bool>("isNfcEnabled", act);
                        if (!_nfcEnabledCached) return;
                        bridge.CallStatic("clearPendingScan");
                    }
                    bridge.CallStatic("setReaderActive", act, active);
                    _nfcReaderActive = active;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiNFC] setReaderActive(" + active + ") error: " + ex.Message);
                if (active) _nfcReaderActive = false;
            }
#else
            _nfcReaderActive = false;
#endif
        }

        private string PollNfcBridgeScan()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_nfcReaderActive) return null;
            try
            {
                using (AndroidJavaClass bridge = new AndroidJavaClass("com.AkariDX.NfcAimeBridge"))
                {
                    return bridge.CallStatic<string>("pollLastScan");
                }
            }
            catch
            {
                return null;
            }
#else
            return null;
#endif
        }

        private void ShowHudToast(string msg)
        {
            _hudToast = msg;
            _hudToastUntil = Time.realtimeSinceStartup + 3.0f;
        }

        private void HandleNfcScanPayload(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return;
            string[] parts = payload.Split('|');
            if (parts.Length < 3) return;

            string kind = parts[0];
            bool forSettings = (_showSettings && _settingsTab == 0);
            bool forGame = AMDaemonBackend.IsAimeScanning;

            if (kind == "AIME")
            {
                string code20 = OngekiSettings.OnlyDigits(parts[1]);
                string label = parts[2];
                if (code20.Length < 16) return;
                if (code20.Length > 20) code20 = code20.Substring(0, 20);
                else if (code20.Length < 20) code20 = code20.PadLeft(20, '0');

                if (forSettings)
                {
                    OngekiSettings.AimeAccessCode = code20;
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    ShowToast("NFC 已录入 (" + label + "): " + code20);
                }
                else if (forGame)
                {
                    AMDaemonBackend.PresentNfcCardAsync(code20, 0u, false);
                    ShowHudToast("NFC 刷卡成功 (" + label + ")");
                }
            }
            else if (kind == "FELICA" && parts.Length >= 4)
            {
                string idmHex = parts[1];
                string pmmHex = parts[2];
                string label = parts[3];
                if (forSettings) ShowToast("检测到 FeliCa/AIC 卡，正在解析卡号...");
                else if (forGame) ShowHudToast("NFC 检测到 FeliCa/AIC，正在读取...");

                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    uint aimeId;
                    bool hasId;
                    string code20 = AMDaemonBackend.ResolveFeliCaAccessCode(idmHex, pmmHex, out aimeId, out hasId);
                    if (forSettings)
                    {
                        lock (_nfcUiLock)
                        {
                            _pendingNfcSettingsCode = code20;
                            _pendingNfcSettingsLabel = label;
                        }
                    }
                    else if (forGame)
                    {
                        AMDaemonBackend.PresentNfcCardAsync(code20, aimeId, hasId);
                        lock (_nfcUiLock)
                        {
                            _pendingNfcHudToast = "NFC 刷卡成功 (" + label + ")";
                        }
                    }
                });
            }
        }

        private void UpdateNfcOnDemand()
        {
            // Drain any async FeliCa resolution UI feedback on main thread
            string setCode = null, setLbl = null, hudMsg = null;
            lock (_nfcUiLock)
            {
                if (_pendingNfcSettingsCode != null)
                {
                    setCode = _pendingNfcSettingsCode;
                    setLbl = _pendingNfcSettingsLabel;
                    _pendingNfcSettingsCode = null;
                    _pendingNfcSettingsLabel = null;
                }
                if (_pendingNfcHudToast != null)
                {
                    hudMsg = _pendingNfcHudToast;
                    _pendingNfcHudToast = null;
                }
            }
            if (!string.IsNullOrEmpty(setCode))
            {
                OngekiSettings.AimeAccessCode = setCode;
                OngekiSettings.SaveToDisk(true);
                AMDaemonBackend.SyncFromSettings();
                ShowToast("NFC 已录入 (" + (setLbl ?? "FeliCa") + "): " + setCode);
            }
            if (!string.IsNullOrEmpty(hudMsg))
            {
                ShowHudToast(hudMsg);
            }

            // Strictly ON only when game is actively waiting for a card (AimeUnit_start) or user is on SET -> Network/Aime.
            // OFF everywhere else (song select, 33_PlayMusic gameplay, results, background) -> 0 JNI calls & 0 RF polling!
            bool wantNfc = OngekiSettings.NfcAimeEnabled && !_appBackgrounded
                && (AMDaemonBackend.IsAimeScanning || (_showSettings && _settingsTab == 0));

            if (!wantNfc)
            {
                if (_nfcReaderActive) SetNfcReaderActive(false);
                return;
            }

            EnsureNfcCapabilityChecked(false);
            if (!_nfcSupported) return;

            float now = Time.realtimeSinceStartup;
            if (!_nfcReaderActive)
            {
                if (now >= _nextNfcEnableCheckTime)
                {
                    _nextNfcEnableCheckTime = now + 2.0f;
                    EnsureNfcCapabilityChecked(true);
                    if (_nfcEnabledCached)
                    {
                        SetNfcReaderActive(true);
                    }
                }
                return;
            }

            // Lightweight 8Hz poll ONLY while ReaderMode is actively listening for a card
            if (now >= _nextNfcPollTime)
            {
                _nextNfcPollTime = now + 0.12f;
                string scan = PollNfcBridgeScan();
                if (!string.IsNullOrEmpty(scan))
                {
                    HandleNfcScanPayload(scan);
                }
            }
        }

        public static UnityEngine.Object SanitizeObject(UnityEngine.Object obj)
        {
            GameObject go = obj as GameObject;
            if (go != null) SanitizeParticles(go);
            else
            {
                Component c = obj as Component;
                if (c != null) SanitizeParticles(c.gameObject);
            }
            return obj;
        }

        public static void SanitizeParticles(GameObject go)
        {
            if (go == null) return;
            ParticleSystemRenderer[] psrs = go.GetComponentsInChildren<ParticleSystemRenderer>(true);
            if (psrs == null || psrs.Length == 0) return;
            for (int i = 0; i < psrs.Length; i++)
            {
                ParticleSystemRenderer psr = psrs[i];
                if (psr == null || psr.renderMode != ParticleSystemRenderMode.Mesh) continue;
                ParticleSystem ps = psr.GetComponent<ParticleSystem>();
                if (ps == null) continue;
                ParticleSystem.TextureSheetAnimationModule tsa = ps.textureSheetAnimation;
                if (!tsa.enabled) continue;
                if (psr.mesh != null && psr.mesh.name == "Quad")
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                else
                    tsa.enabled = false;
            }
        }

        private void OnSceneLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m)
        {
            _cachedSceneName = s.name ?? "";
            Debug.Log("[OngekiDX] SCENE LOADED: " + _cachedSceneName + " (buildIdx=" + s.buildIndex + ", mode=" + m + ", rootObjs=" + s.rootCount + ")");
            try
            {
                GameObject[] roots = s.GetRootGameObjects();
                if (roots != null)
                {
                    for (int i = 0; i < roots.Length; i++) SanitizeParticles(roots[i]);
                }
            }
            catch { }

            CriAudioEngine.EnsureSingleAudioListener();
            // Skip LiteBattleMode stage/camera toggling during synchronous OnSceneLoaded so PlayMusic.Execute_LoadStage() succeeds cleanly first!
            OngekiSettings.ApplyCameraOptimization(false);
            _nextCamOptTime = Time.realtimeSinceStartup + 0.6f;
            _nextCamOptTime2 = Time.realtimeSinceStartup + 2.6f;
            if (_cachedSceneName == "20_Advertise")
            {
                DataCacheHelper.ReleaseCache();
            }
        }

        private void OnUnityLog(string msg, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || msg.StartsWith("[OngekiDX]") || msg.StartsWith("[OngekiAudio]") || msg.StartsWith("[OngekiSettings]"))
            {
                lock (_recentLogs)
                {
                    _recentLogs.Enqueue("[" + type + "] " + msg);
                    while (_recentLogs.Count > 18) _recentLogs.Dequeue();
                }
            }
        }

        private static bool IsLandscapeScreen()
        {
            return Screen.width > Screen.height;
        }

        private static float GetLandscapeWingNorm()
        {
            float w = Screen.width > 0 ? (float)Screen.width : 1920f;
            float h = Screen.height > 0 ? (float)Screen.height : 1080f;
            float gameW = h * (9.0f / 16.0f);
            return Mathf.Clamp((w - gameW) * 0.5f / w, 0.24f, 0.40f);
        }

        private static float GetLandscapePadH()
        {
            return Mathf.Clamp(OngekiSettings.PadHeight * 2.3f, 0.32f, 0.58f);
        }

        private static float GetLandscapeLeverH()
        {
            return Mathf.Clamp(OngekiSettings.LeverHeight * 2.1f, 0.14f, 0.24f);
        }

        private static float GetPortraitPadH()
        {
            if (OngekiSettings.SideWallAboveKeys)
                return Mathf.Clamp(OngekiSettings.PadHeight * 1.58f, 0.25f, 0.38f);
            return Mathf.Clamp(OngekiSettings.PadHeight * 1.32f, 0.21f, 0.34f);
        }

        private Rect GetLeverNormRect()
        {
            if (IsLandscapeScreen())
            {
                float wing = GetLandscapeWingNorm();
                float padH = GetLandscapePadH();
                float levH = GetLandscapeLeverH();
                float levY = Mathf.Max(0.22f, (0.985f - padH) - levH - 0.028f);
                return new Rect(0.012f, levY, wing - 0.024f, levH);
            }
            float pPadH = GetPortraitPadH();
            float pLevH = Mathf.Clamp(OngekiSettings.LeverHeight * 1.12f, 0.065f, 0.14f);
            float padTop = 0.99f - pPadH;
            float levTop = Mathf.Max(0.42f, padTop - pLevH - 0.014f);
            return new Rect(0.04f, levTop, 0.92f, pLevH);
        }

        private Rect GetRightLeverNormRect()
        {
            float wing = GetLandscapeWingNorm();
            Rect left = GetLeverNormRect();
            return new Rect(1.0f - wing + 0.012f, left.y, wing - 0.024f, left.height);
        }

        private Rect GetLeftMenuNormRect(Rect leverRect)
        {
            if (IsLandscapeScreen())
            {
                float wing = GetLandscapeWingNorm();
                float mw = Mathf.Clamp(wing * 0.34f, 0.075f, 0.125f);
                return new Rect(0.012f, 0.055f, mw, 0.090f);
            }
            return new Rect(0.006f, leverRect.y - 0.048f, 0.092f, 0.038f);
        }

        private Rect GetRightMenuNormRect(Rect leverRect)
        {
            if (IsLandscapeScreen())
            {
                float wing = GetLandscapeWingNorm();
                float mw = Mathf.Clamp(wing * 0.34f, 0.075f, 0.125f);
                return new Rect(1.0f - 0.012f - mw, 0.115f, mw, 0.090f);
            }
            return new Rect(1.0f - 0.006f - 0.092f, leverRect.y - 0.048f, 0.092f, 0.038f);
        }

        private static Rect ExpandRect(Rect r, float padX, float padY)
        {
            return new Rect(r.x - padX, r.y - padY, r.width + padX * 2f, r.height + padY * 2f);
        }

        private Rect GetZoneNormRectByIndex(int idx)
        {
            if (IsLandscapeScreen())
            {
                float wing = GetLandscapeWingNorm();
                float totalPadH = GetLandscapePadH();
                float marginX = 0.008f;
                float groupW = wing - marginX * 2f;
                float topY = 0.985f - totalPadH;
                float rightStartX = 1.0f - wing + marginX;

                if (OngekiSettings.SideWallAboveKeys)
                {
                    float innerGap = 0.005f;
                    float wallH = totalPadH * 0.27f;
                    float wallGap = 0.012f;
                    float rgbY = topY + wallH + wallGap;
                    float rgbH = totalPadH - wallH - wallGap;
                    float rgbW = (groupW - innerGap * 2f) / 3.0f;

                    if (idx == 0) return new Rect(marginX, topY, groupW, wallH);
                    if (idx == 7) return new Rect(rightStartX, topY, groupW, wallH);
                    if (idx >= 1 && idx <= 3)
                        return new Rect(marginX + (idx - 1) * (rgbW + innerGap), rgbY, rgbW, rgbH);
                    return new Rect(rightStartX + (idx - 4) * (rgbW + innerGap), rgbY, rgbW, rgbH);
                }
                else
                {
                    // Classic 4-key single row on each wing (LW+L1..L3 / R1..R3+RW)
                    float innerGap = 0.004f;
                    float keyW = (groupW - innerGap * 3f) * 0.25f;
                    if (idx < 4)
                        return new Rect(marginX + idx * (keyW + innerGap), topY, keyW, totalPadH);
                    return new Rect(rightStartX + (idx - 4) * (keyW + innerGap), topY, keyW, totalPadH);
                }
            }

            // Portrait mode (larger comfortable pads!)
            float pPadH = GetPortraitPadH();
            float pTopY = 0.99f - pPadH;
            if (OngekiSettings.SideWallAboveKeys)
            {
                float pWallH = pPadH * 0.30f;
                float pWallGap = 0.008f;
                float pRgbY = pTopY + pWallH + pWallGap;
                float pRgbH = pPadH - pWallH - pWallGap;
                float pMarginX = 0.006f;
                float pCenterGap = 0.014f;
                float pHalfW = (1.0f - pMarginX * 2f - pCenterGap) * 0.5f;
                float pGap = 0.005f;
                float pRgbW = (pHalfW - pGap * 2f) / 3.0f;
                float pRightX = pMarginX + pHalfW + pCenterGap;

                if (idx == 0) return new Rect(pMarginX, pTopY, pHalfW, pWallH);
                if (idx == 7) return new Rect(pRightX, pTopY, pHalfW, pWallH);
                if (idx >= 1 && idx <= 3)
                    return new Rect(pMarginX + (idx - 1) * (pRgbW + pGap), pRgbY, pRgbW, pRgbH);
                return new Rect(pRightX + (idx - 4) * (pRgbW + pGap), pRgbY, pRgbW, pRgbH);
            }
            else
            {
                BtnZone z = _zones[idx];
                return new Rect(z.x, pTopY, z.w, pPadH);
            }
        }

        private Rect GetZoneHitRectByIndex(int idx)
        {
            Rect nr = GetZoneNormRectByIndex(idx);
            bool isUpperWall = OngekiSettings.SideWallAboveKeys && (idx == 0 || idx == 7);
            float ov = isUpperWall
                ? 0.006f
                : (IsLandscapeScreen() ? (OngekiSettings.KeyOverlapMargin * 0.65f) : OngekiSettings.KeyOverlapMargin);
            float topExtra = OngekiSettings.SideWallAboveKeys ? (isUpperWall ? 0.008f : 0.003f) : (IsLandscapeScreen() ? 0.018f : 0.010f);
            float botExtra = isUpperWall ? 0.003f : 0.018f;
            return new Rect(nr.x - ov, nr.y - topExtra, nr.width + ov * 2f, nr.height + topExtra + botExtra);
        }

        public static void ScheduleBattleOptimization()
        {
            if (Instance != null)
            {
                Instance._nextCamOptTime = Time.realtimeSinceStartup + 0.15f;
                Instance._nextCamOptTime2 = Time.realtimeSinceStartup + 2.0f;
            }
        }

        void Update()
        {
            if (Screen.width != _lastScreenW || Screen.height != _lastScreenH)
            {
                bool hadPrev = (_lastScreenW > 0 && _lastScreenH > 0);
                bool prevLand = (_lastScreenW > _lastScreenH);
                _lastScreenW = Screen.width;
                _lastScreenH = Screen.height;
                bool nowLand = (Screen.width > Screen.height);
                _leverFingerId = -1;
                _scrollFingerId = -1;
                _scrollVelY = 0f;
                _settingsScroll = Vector2.zero;
                OngekiSettings.OnScreenDimensionsChanged();
                ScheduleBattleOptimization();
                if (hadPrev && prevLand != nowLand)
                {
                    ShowHudToast(nowLand ? "已自动切换：横屏双侧模式" : "已自动切换：竖屏大按键模式");
                }
            }
            _fpsAccum += Time.unscaledDeltaTime;
            _fpsFrames++;
            if (_fpsAccum >= 0.5f)
            {
                _fpsDisplay = _fpsFrames / _fpsAccum;
                _fpsMenuLabel = string.Format("MENU {0:F0}", _fpsDisplay);
                _fpsAccum = 0f;
                _fpsFrames = 0;
            }
            if (_nextCamOptTime > 0f && Time.realtimeSinceStartup >= _nextCamOptTime)
            {
                _nextCamOptTime = 0f;
                OngekiSettings.ApplyCameraOptimization();
            }
            if (_nextCamOptTime2 > 0f && Time.realtimeSinceStartup >= _nextCamOptTime2)
            {
                _nextCamOptTime2 = 0f;
                OngekiSettings.ApplyCameraOptimization();
            }
            if (_trackedAsync != null)
            {
                if (_trackedAsync.isDone)
                {
                    Debug.Log("[OngekiDX] LoadSceneAsync DONE: " + _trackedScene + " active=" + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
                    _trackedAsync = null;
                }
                else if (Time.realtimeSinceStartup >= _trackedNextLog)
                {
                    Debug.Log("[OngekiDX] LoadSceneAsync WAIT: " + _trackedScene + " prog=" + _trackedAsync.progress.ToString("F3") + " allowAct=" + _trackedAsync.allowSceneActivation);
                    _trackedNextLog = Time.realtimeSinceStartup + 2.0f;
                }
            }
            UpdateNfcOnDemand();
            UpdateHardwareBridgeStates();
            if (_showSettings) UpdateSettingsTouchScroll();
        }

        private void UpdateSettingsTouchScroll()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            float sh = Screen.height > 0 ? (float)Screen.height : 1080f;
            bool activeDrag = false;

            if (Input.touchCount > 0)
            {
                for (int i = 0; i < Input.touchCount; i++)
                {
                    Touch t = Input.GetTouch(i);
                    Vector2 guiPos = new Vector2(t.position.x, sh - t.position.y);
                    if (t.phase == TouchPhase.Began && _scrollFingerId < 0 && _scrollViewRect.Contains(guiPos))
                    {
                        _scrollFingerId = t.fingerId;
                        _scrollStartY = guiPos.y;
                        _scrollLastY = guiPos.y;
                        _scrollDragging = false;
                        _scrollVelY = 0f;
                        activeDrag = true;
                    }
                    else if (t.fingerId == _scrollFingerId)
                    {
                        if (t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary)
                        {
                            float dy = guiPos.y - _scrollLastY;
                            if (!_scrollDragging && Mathf.Abs(guiPos.y - _scrollStartY) > 12f)
                            {
                                _scrollDragging = true;
                            }
                            if (_scrollDragging)
                            {
                                _settingsScroll.y = Mathf.Clamp(_settingsScroll.y - dy, 0f, _scrollMaxY);
                                if (dt > 0.001f) _scrollVelY = Mathf.Lerp(_scrollVelY, -dy / dt, 0.55f);
                                _scrollSuppressUntil = Time.realtimeSinceStartup + 0.14f;
                            }
                            _scrollLastY = guiPos.y;
                            activeDrag = true;
                        }
                        else
                        {
                            if (_scrollDragging) _scrollSuppressUntil = Time.realtimeSinceStartup + 0.14f;
                            _scrollFingerId = -1;
                            _scrollDragging = false;
                        }
                    }
                }
            }
            else
            {
                _scrollFingerId = -1;
                // Also support smooth mouse/stylus drag inside the scroll view
                Vector2 mPos = new Vector2(Input.mousePosition.x, sh - Input.mousePosition.y);
                if (Input.GetMouseButtonDown(0) && _scrollViewRect.Contains(mPos))
                {
                    _mouseScrollDown = true;
                    _scrollStartY = mPos.y;
                    _scrollLastY = mPos.y;
                    _scrollDragging = false;
                    _scrollVelY = 0f;
                    activeDrag = true;
                }
                else if (_mouseScrollDown && Input.GetMouseButton(0))
                {
                    float dy = mPos.y - _scrollLastY;
                    if (!_scrollDragging && Mathf.Abs(mPos.y - _scrollStartY) > 12f)
                        _scrollDragging = true;
                    if (_scrollDragging)
                    {
                        _settingsScroll.y = Mathf.Clamp(_settingsScroll.y - dy, 0f, _scrollMaxY);
                        if (dt > 0.001f) _scrollVelY = Mathf.Lerp(_scrollVelY, -dy / dt, 0.55f);
                        _scrollSuppressUntil = Time.realtimeSinceStartup + 0.14f;
                    }
                    _scrollLastY = mPos.y;
                    activeDrag = true;
                }
                else if (_mouseScrollDown)
                {
                    if (_scrollDragging) _scrollSuppressUntil = Time.realtimeSinceStartup + 0.14f;
                    _mouseScrollDown = false;
                    _scrollDragging = false;
                }
            }

            // Kinetic inertia decay after finger lift
            if (!activeDrag && Mathf.Abs(_scrollVelY) > 10f)
            {
                _settingsScroll.y += _scrollVelY * dt;
                if (_settingsScroll.y <= 0f || _settingsScroll.y >= _scrollMaxY)
                {
                    _settingsScroll.y = Mathf.Clamp(_settingsScroll.y, 0f, _scrollMaxY);
                    _scrollVelY = 0f;
                }
                else
                {
                    _scrollVelY *= Mathf.Exp(-6.5f * dt);
                }
            }
        }

        public static void PollInputFrame()
        {
            for (int i = 0; i < AllButtonIds.Length; i++)
            {
                string id = AllButtonIds[i];
                bool cur;
                CurrentButtons.TryGetValue(id, out cur);
                PrevButtons[id] = cur;
                CurrentButtons[id] = false;
            }
            PrevLeverValue = LeverValue;

            if (Instance != null)
            {
                Instance.ReadTouchAndInputs();
            }
        }

        private void ReadTouchAndInputs()
        {
            float now = Time.realtimeSinceStartup;
            foreach (KeyValuePair<string, float> kv in _pulseUntil)
            {
                if (now <= kv.Value) CurrentButtons[kv.Key] = true;
            }

            if (OngekiSettings.ControllerDllEnabled && ControllerDllManager.IsActive)
            {
                ControllerDllManager.PollFrame();
            }

            // Do not pass touches or keyboard presses through to the game while Settings panel is open!
            if (_showSettings || _showBetaNotice)
            {
                if (_showSettings && _settingsTab == 1)
                {
                    UpdateLiveControllerTestPreview();
                }
                return;
            }

            float sw = Screen.width > 0 ? (float)Screen.width : 1080f;
            float sh = Screen.height > 0 ? (float)Screen.height : 1920f;
            bool isLand = IsLandscapeScreen();
            Rect leverRect = GetLeverNormRect();
            Rect rightLeverRect = isLand ? GetRightLeverNormRect() : new Rect(0f, 0f, 0f, 0f);
            Rect lmHitRect = ExpandRect(GetLeftMenuNormRect(leverRect), 0.010f, 0.012f);
            Rect rmHitRect = ExpandRect(GetRightMenuNormRect(leverRect), 0.010f, 0.012f);
            bool leverFingerSeen = false;

            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch t = Input.GetTouch(i);
                bool isEnd = (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled);
                if (isEnd && t.fingerId != _leverFingerId)
                {
                    if (t.deltaTime > 0.03f) continue;
                }

                float nx = t.position.x / sw;
                float ny = 1.0f - (t.position.y / sh);
                Vector2 np = new Vector2(nx, ny);

                // Side menu buttons (L-M / R-M): true continuous hold + quick-tap support (for 2s hold logout!)
                if (OngekiSettings.ShowTouchControls && t.fingerId != _leverFingerId)
                {
                    if (lmHitRect.Contains(np))
                    {
                        if (!isEnd) CurrentButtons[ID_LEFT_MENU] = true;
                        if (t.phase == TouchPhase.Began) _pulseUntil[ID_LEFT_MENU] = now + 0.06f;
                        continue;
                    }
                    if (rmHitRect.Contains(np))
                    {
                        if (!isEnd) CurrentButtons[ID_RIGHT_MENU] = true;
                        if (t.phase == TouchPhase.Began) _pulseUntil[ID_RIGHT_MENU] = now + 0.06f;
                        continue;
                    }
                }

                // Fullscreen movable lever: anywhere above the key pads (including center game lane & wings) moves the lever!
                bool inLeverZone = false;
                Rect matchedRail = leverRect;
                bool inTopRightHud = (ny < 0.095f && nx > 0.62f);
                if (!inTopRightHud)
                {
                    if (isLand)
                    {
                        float wing = GetLandscapeWingNorm();
                        float keyTop = 0.985f - GetLandscapePadH() - 0.006f;
                        Rect leftGrab = new Rect(leverRect.x - 0.012f, leverRect.y - 0.045f, leverRect.width + 0.024f,
                            Mathf.Max(0.05f, Mathf.Min(leverRect.yMax + 0.020f, keyTop) - (leverRect.y - 0.045f)));
                        Rect rightGrab = new Rect(rightLeverRect.x - 0.012f, rightLeverRect.y - 0.045f, rightLeverRect.width + 0.024f,
                            Mathf.Max(0.05f, Mathf.Min(rightLeverRect.yMax + 0.020f, keyTop) - (rightLeverRect.y - 0.045f)));
                        if (leftGrab.Contains(np)) { inLeverZone = true; matchedRail = leverRect; }
                        else if (rightGrab.Contains(np)) { inLeverZone = true; matchedRail = rightLeverRect; }
                        else if (ny >= 0.06f && ny < keyTop)
                        {
                            inLeverZone = true;
                            if (nx >= wing && nx <= (1.0f - wing))
                                matchedRail = new Rect(wing, 0.06f, 1.0f - wing * 2f, keyTop - 0.06f);
                            else
                                matchedRail = (nx < 0.5f) ? leverRect : rightLeverRect;
                        }
                    }
                    else
                    {
                        float pKeyTop = 0.99f - GetPortraitPadH() - 0.006f;
                        if (ny >= 0.06f && ny < pKeyTop)
                        {
                            inLeverZone = true;
                            matchedRail = new Rect(0.04f, 0.06f, 0.92f, pKeyTop - 0.06f);
                        }
                    }
                }

                if (t.fingerId == _leverFingerId || (!isEnd && _leverFingerId < 0 && inLeverZone))
                {
                    if (_leverFingerId != t.fingerId)
                    {
                        _leverFingerId = t.fingerId;
                        _leverRelStartX = nx;
                        _leverRelStartVal = LeverValue;
                        _activeLeverRect = matchedRail;
                    }

                    if (OngekiSettings.LeverRelativeMode)
                    {
                        float relScale = isLand ? (2.2f / Mathf.Max(0.25f, _activeLeverRect.width)) * 0.45f : 2.2f;
                        float dx = (nx - _leverRelStartX) * relScale * OngekiSettings.LeverSensitivity;
                        LeverValue = Mathf.Clamp(_leverRelStartVal + dx, -1.0f, 1.0f);
                    }
                    else
                    {
                        float rel = (nx - _activeLeverRect.x) / Mathf.Max(0.05f, _activeLeverRect.width);
                        float centered = (rel * 2.0f - 1.0f) * OngekiSettings.LeverSensitivity;
                        LeverValue = Mathf.Clamp(centered, -1.0f, 1.0f);
                    }

                    if (isEnd)
                    {
                        _leverFingerId = -1;
                    }
                    else
                    {
                        leverFingerSeen = true;
                    }
                    continue;
                }

                if (OngekiSettings.ShowTouchControls && _zones != null)
                {
                    for (int z = 0; z < _zones.Length; z++)
                    {
                        if (GetZoneHitRectByIndex(z).Contains(np))
                        {
                            CurrentButtons[_zones[z].id] = true;
                            if (t.phase == TouchPhase.Began)
                                _pulseUntil[_zones[z].id] = now + 0.025f;
                        }
                    }
                }
            }

            if (!leverFingerSeen) _leverFingerId = -1;

            // External Keyboard Support (customizable via Settings!)
            if (IsKeyHeld(OngekiSettings.KeyLeftWall))  CurrentButtons[ID_LEFT_WALL]  = true;
            if (IsKeyHeld(OngekiSettings.KeyLeft1))     CurrentButtons[ID_LEFT_1]     = true;
            if (IsKeyHeld(OngekiSettings.KeyLeft2))     CurrentButtons[ID_LEFT_2]     = true;
            if (IsKeyHeld(OngekiSettings.KeyLeft3))     CurrentButtons[ID_LEFT_3]     = true;
            if (IsKeyHeld(OngekiSettings.KeyRight1))    CurrentButtons[ID_RIGHT_1]    = true;
            if (IsKeyHeld(OngekiSettings.KeyRight2))    CurrentButtons[ID_RIGHT_2]    = true;
            if (IsKeyHeld(OngekiSettings.KeyRight3))    CurrentButtons[ID_RIGHT_3]    = true;
            if (IsKeyHeld(OngekiSettings.KeyRightWall)) CurrentButtons[ID_RIGHT_WALL] = true;
            if (IsKeyHeld(OngekiSettings.KeyLeftMenu))  CurrentButtons[ID_LEFT_MENU]  = true;
            if (IsKeyHeld(OngekiSettings.KeyRightMenu)) CurrentButtons[ID_RIGHT_MENU] = true;
            if (IsKeyHeld(OngekiSettings.KeyTest))      CurrentButtons[ID_TEST]       = true;
            if (IsKeyHeld(OngekiSettings.KeyService))   CurrentButtons[ID_SERVICE]    = true;
            if (OngekiSettings.KeyAime != KeyCode.None && Input.GetKeyDown(OngekiSettings.KeyAime))
                AimeTapRequested = true;

            // Keyboard Lever Control
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            bool kLeft = IsKeyHeld(OngekiSettings.KeyLeverLeft);
            bool kRight = IsKeyHeld(OngekiSettings.KeyLeverRight);
            if (kLeft && !kRight)
                LeverValue = Mathf.Clamp(LeverValue - OngekiSettings.KeyLeverSpeed * dt, -1.0f, 1.0f);
            else if (kRight && !kLeft)
                LeverValue = Mathf.Clamp(LeverValue + OngekiSettings.KeyLeverSpeed * dt, -1.0f, 1.0f);
            if (OngekiSettings.KeyLeverCenter != KeyCode.None && Input.GetKeyDown(OngekiSettings.KeyLeverCenter))
                LeverValue = 0.0f;

            // External USB / Bluetooth Mouse & Simulated KB+Mouse Arcade Controller Lever
            UpdateNativeMouseLever(sw);

            // Direct USB HID Gamepad buttons (for HID-Gamepad arcade controllers)
            if (_usbHidConnected && _usbHidBridge != null)
            {
                try
                {
                    int gpMask = _usbHidBridge.CallStatic<int>("getGamepadButtonMask");
                    if (gpMask != 0)
                    {
                        if ((gpMask & (1 << 0)) != 0) CurrentButtons[ID_LEFT_WALL]  = true;
                        if ((gpMask & (1 << 1)) != 0) CurrentButtons[ID_LEFT_1]     = true;
                        if ((gpMask & (1 << 2)) != 0) CurrentButtons[ID_LEFT_2]     = true;
                        if ((gpMask & (1 << 3)) != 0) CurrentButtons[ID_LEFT_3]     = true;
                        if ((gpMask & (1 << 4)) != 0) CurrentButtons[ID_RIGHT_1]    = true;
                        if ((gpMask & (1 << 5)) != 0) CurrentButtons[ID_RIGHT_2]    = true;
                        if ((gpMask & (1 << 6)) != 0) CurrentButtons[ID_RIGHT_3]    = true;
                        if ((gpMask & (1 << 7)) != 0) CurrentButtons[ID_RIGHT_WALL] = true;
                        if ((gpMask & (1 << 8)) != 0) CurrentButtons[ID_LEFT_MENU]  = true;
                        if ((gpMask & (1 << 9)) != 0) CurrentButtons[ID_RIGHT_MENU] = true;
                        if ((gpMask & (1 << 10)) != 0) CurrentButtons[ID_TEST]      = true;
                        if ((gpMask & (1 << 11)) != 0) CurrentButtons[ID_SERVICE]   = true;
                    }
                }
                catch { }
            }

            // Controller Driver DLL (standard mu3io ABI)
            if (OngekiSettings.ControllerDllEnabled && ControllerDllManager.IsActive)
            {
                byte op = ControllerDllManager.LastOpBtns;
                byte lb = ControllerDllManager.LastLeftBtns;
                byte rb = ControllerDllManager.LastRightBtns;
                if ((op & 0x01) != 0) CurrentButtons[ID_TEST]       = true;
                if ((op & 0x02) != 0) CurrentButtons[ID_SERVICE]    = true;
                if ((lb & 0x01) != 0) CurrentButtons[ID_LEFT_1]     = true;
                if ((lb & 0x02) != 0) CurrentButtons[ID_LEFT_2]     = true;
                if ((lb & 0x04) != 0) CurrentButtons[ID_LEFT_3]     = true;
                if ((lb & 0x08) != 0) CurrentButtons[ID_LEFT_WALL]  = true;
                if ((lb & 0x10) != 0) CurrentButtons[ID_LEFT_MENU]  = true;
                if ((rb & 0x01) != 0) CurrentButtons[ID_RIGHT_1]    = true;
                if ((rb & 0x02) != 0) CurrentButtons[ID_RIGHT_2]    = true;
                if ((rb & 0x04) != 0) CurrentButtons[ID_RIGHT_3]    = true;
                if ((rb & 0x08) != 0) CurrentButtons[ID_RIGHT_WALL] = true;
                if ((rb & 0x10) != 0) CurrentButtons[ID_RIGHT_MENU] = true;

                if (ControllerDllManager.HasLeverOutput)
                {
                    short curRaw = ControllerDllManager.LastLeverRaw;
                    if (!_hasPrevDllLever)
                    {
                        _prevDllLeverRaw = curRaw;
                        _hasPrevDllLever = true;
                        if (curRaw != 0)
                        {
                            float dllNorm0 = (float)curRaw / 32767.0f;
                            float dllSign0 = OngekiSettings.LeverInvert ? -1.0f : 1.0f;
                            LeverValue = Mathf.Clamp(dllNorm0 * OngekiSettings.LeverSensitivity * dllSign0, -1.0f, 1.0f);
                        }
                    }
                    else if (curRaw != _prevDllLeverRaw)
                    {
                        _prevDllLeverRaw = curRaw;
                        float dllNorm = (float)curRaw / 32767.0f;
                        float dllSign = OngekiSettings.LeverInvert ? -1.0f : 1.0f;
                        LeverValue = Mathf.Clamp(dllNorm * OngekiSettings.LeverSensitivity * dllSign, -1.0f, 1.0f);
                    }
                }
            }
            else
            {
                _hasPrevDllLever = false;
            }
        }

        private void UpdateLiveControllerTestPreview()
        {
            // Bit order for 10-key tester bar: [0..9] = LW, L1, L2, L3, R1, R2, R3, RW, LM, RM
            int mask = 0;
            if (IsKeyHeld(OngekiSettings.KeyLeftWall))  mask |= (1 << 0);
            if (IsKeyHeld(OngekiSettings.KeyLeft1))     mask |= (1 << 1);
            if (IsKeyHeld(OngekiSettings.KeyLeft2))     mask |= (1 << 2);
            if (IsKeyHeld(OngekiSettings.KeyLeft3))     mask |= (1 << 3);
            if (IsKeyHeld(OngekiSettings.KeyRight1))    mask |= (1 << 4);
            if (IsKeyHeld(OngekiSettings.KeyRight2))    mask |= (1 << 5);
            if (IsKeyHeld(OngekiSettings.KeyRight3))    mask |= (1 << 6);
            if (IsKeyHeld(OngekiSettings.KeyRightWall)) mask |= (1 << 7);
            if (IsKeyHeld(OngekiSettings.KeyLeftMenu))  mask |= (1 << 8);
            if (IsKeyHeld(OngekiSettings.KeyRightMenu)) mask |= (1 << 9);

            float lev = _liveTestLever;
            float sign = OngekiSettings.LeverInvert ? -1.0f : 1.0f;

            if (_usbHidConnected && _usbHidBridge != null)
            {
                try
                {
                    mask |= (_usbHidBridge.CallStatic<int>("getGamepadButtonMask") & 0x3FF);
                    if (_usbHidBridge.CallStatic<bool>("hasAbsLever"))
                    {
                        float ax = _usbHidBridge.CallStatic<float>("getAbsLever");
                        lev = Mathf.Clamp(ax * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                    }
                    else
                    {
                        float udx = _usbHidBridge.CallStatic<float>("consumeDeltaX");
                        if (udx != 0.0f)
                            lev = Mathf.Clamp(lev + (udx / 320.0f) * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                    }
                }
                catch { }
            }

            if (OngekiSettings.ControllerDllEnabled && ControllerDllManager.IsActive)
            {
                byte lb = ControllerDllManager.LastLeftBtns;
                byte rb = ControllerDllManager.LastRightBtns;
                if ((lb & 0x08) != 0) mask |= (1 << 0);
                if ((lb & 0x01) != 0) mask |= (1 << 1);
                if ((lb & 0x02) != 0) mask |= (1 << 2);
                if ((lb & 0x04) != 0) mask |= (1 << 3);
                if ((rb & 0x01) != 0) mask |= (1 << 4);
                if ((rb & 0x02) != 0) mask |= (1 << 5);
                if ((rb & 0x04) != 0) mask |= (1 << 6);
                if ((rb & 0x08) != 0) mask |= (1 << 7);
                if ((lb & 0x10) != 0) mask |= (1 << 8);
                if ((rb & 0x10) != 0) mask |= (1 << 9);

                if (ControllerDllManager.HasLeverOutput)
                {
                    short curTestRaw = ControllerDllManager.LastLeverRaw;
                    if (!_hasPrevTestDllLever)
                    {
                        _prevTestDllLeverRaw = curTestRaw;
                        _hasPrevTestDllLever = true;
                        if (curTestRaw != 0)
                        {
                            float dllNorm0 = (float)curTestRaw / 32767.0f;
                            lev = Mathf.Clamp(dllNorm0 * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                        }
                    }
                    else if (curTestRaw != _prevTestDllLeverRaw)
                    {
                        _prevTestDllLeverRaw = curTestRaw;
                        float dllNorm = (float)curTestRaw / 32767.0f;
                        lev = Mathf.Clamp(dllNorm * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                    }
                }
            }
            else
            {
                _hasPrevTestDllLever = false;
            }

            if (_mouseBridge != null && OngekiSettings.MouseLeverEnabled)
            {
                try
                {
                    float mdx = _mouseBridge.CallStatic<float>("consumeDeltaX");
                    if (mdx != 0.0f)
                        lev = Mathf.Clamp(lev + (mdx / 320.0f) * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                    else if (_mouseBridge.CallStatic<bool>("isJoystickActive"))
                    {
                        float jx = _mouseBridge.CallStatic<float>("getJoystickX");
                        lev = Mathf.Clamp(jx * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                    }
                }
                catch { }
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            bool kL = IsKeyHeld(OngekiSettings.KeyLeverLeft);
            bool kR = IsKeyHeld(OngekiSettings.KeyLeverRight);
            if (kL && !kR) lev = Mathf.Clamp(lev - OngekiSettings.KeyLeverSpeed * dt, -1.0f, 1.0f);
            else if (kR && !kL) lev = Mathf.Clamp(lev + OngekiSettings.KeyLeverSpeed * dt, -1.0f, 1.0f);

            _liveTestBtnMask = mask;
            _liveTestLever = lev;
        }

        private void EnsureMouseLeverBridge()
        {
            if (_mouseBridgeInstalled) return;
            _mouseBridgeInstalled = true;
            if (Application.platform != RuntimePlatform.Android) return;
            try
            {
                _mouseBridge = new AndroidJavaClass("com.AkariDX.MouseLeverBridge");
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity");
                    if (act != null)
                        _mouseBridge.CallStatic("install", act);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AkariDX] MouseLeverBridge init warning: " + ex.Message);
                _mouseBridge = null;
            }
        }

        private void EnsureUsbHidBridge(bool autoProbe)
        {
            if (Application.platform != RuntimePlatform.Android) return;
            if (_usbHidBridge == null && !_usbHidInited)
            {
                _usbHidInited = true;
                try
                {
                    _usbHidBridge = new AndroidJavaClass("com.AkariDX.UsbHidControllerBridge");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[AkariDX] UsbHidControllerBridge init warning: " + ex.Message);
                    _usbHidBridge = null;
                }
            }
            if (autoProbe && _usbHidBridge != null)
            {
                try
                {
                    using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    {
                        AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity");
                        if (act != null)
                        {
                            if (OngekiSettings.RootHidEnabled)
                                _usbHidBridge.CallStatic("connectRootEvdev", act);
                            else
                                _usbHidBridge.CallStatic("autoConnectKnown", act);
                        }
                    }
                }
                catch { }
            }
        }

        private void TriggerManualUsbHidConnect()
        {
            EnsureUsbHidBridge(false);
            if (_usbHidBridge == null) { ShowToast("USB HID 桥接不可用"); return; }
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity");
                    if (act != null)
                    {
                        if (OngekiSettings.RootHidEnabled)
                            _usbHidBridge.CallStatic("connectRootEvdev", act);
                        else
                            _usbHidBridge.CallStatic("manualConnectAny", act);
                        _usbHidStatus = _usbHidBridge.CallStatic<string>("getStatusText") ?? _usbHidStatus;
                        _usbDeviceListText = _usbHidBridge.CallStatic<string>("getDeviceSummaryList", act) ?? "";
                        ShowToast(_usbHidStatus);
                    }
                }
                _nextMouseStatPoll = 0f;
            }
            catch (Exception ex) { ShowToast("USB 扫描失败: " + ex.Message); }
        }

        private void TriggerUsbHidDisconnect()
        {
            if (_usbHidBridge == null) return;
            try
            {
                _usbHidBridge.CallStatic("disconnect");
                _usbHidConnected = false;
                _usbHidPackets = 0;
                _usbHidStatus = "已断开 USB 直连";
            }
            catch { }
        }

        private void UpdateHardwareBridgeStates()
        {
            if (Application.platform != RuntimePlatform.Android) return;
            if (!_mouseBridgeInstalled) EnsureMouseLeverBridge();
            if (!_usbHidInited) EnsureUsbHidBridge(true);

            if (_mouseBridge != null)
            {
                bool wantCapture = OngekiSettings.MouseLeverEnabled && !_showSettings && !_showBetaNotice && !_showTopMenu && !_usbHidConnected;
                if (wantCapture != _mouseCaptureAllowed)
                {
                    _mouseCaptureAllowed = wantCapture;
                    try
                    {
                        using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                        {
                            AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity");
                            if (act != null)
                                _mouseBridge.CallStatic("setCaptureAllowed", act, wantCapture);
                        }
                    }
                    catch { }
                }
            }

            if (_usbHidBridge != null)
            {
                try { _usbHidConnected = _usbHidBridge.CallStatic<bool>("isConnected"); }
                catch { _usbHidConnected = false; }

                // Allow rebinding keys directly from USB HID controller
                if (_showSettings && _rebindingSlot >= 0 && _usbHidConnected)
                {
                    try
                    {
                        int pressed = _usbHidBridge.CallStatic<int>("consumeLastPressedKey");
                        if (pressed > 0)
                        {
                            KeyCode kc = (KeyCode)pressed;
                            if (kc == KeyCode.Escape)
                            {
                                _rebindingSlot = -1;
                                ShowToast("已取消键位录制");
                            }
                            else
                            {
                                SetKeyBySlot(_rebindingSlot, kc);
                                OngekiSettings.SaveToDisk(false);
                                ShowToast("已绑定 " + KeySlotNames[_rebindingSlot] + " -> " + kc);
                                _rebindingSlot = -1;
                            }
                        }
                    }
                    catch { }
                }
            }

            if (_showSettings && _settingsTab == 1 && Time.realtimeSinceStartup >= _nextMouseStatPoll)
            {
                _nextMouseStatPoll = Time.realtimeSinceStartup + 0.25f;
                if (_mouseBridge != null)
                {
                    try
                    {
                        _mouseEventCountCached = _mouseBridge.CallStatic<int>("getEventCount");
                        _mouseCapturedCached = _mouseBridge.CallStatic<bool>("isPointerCaptured");
                    }
                    catch { }
                }
                if (_usbHidBridge != null)
                {
                    try
                    {
                        _usbHidStatus = _usbHidBridge.CallStatic<string>("getStatusText") ?? "未连接";
                        _usbHidPackets = _usbHidBridge.CallStatic<int>("getPacketCount");
                    }
                    catch { }
                }
            }
        }

        private void UpdateNativeMouseLever(float sw)
        {
            if (Application.platform == RuntimePlatform.Android)
            {
                float sign = OngekiSettings.LeverInvert ? -1.0f : 1.0f;

                // 1. Direct USB HID Controller (Yuancon ONGEKI Lite, composite KB+Mouse, HID Joystick)
                if (_usbHidConnected && _usbHidBridge != null)
                {
                    try
                    {
                        if (_usbHidBridge.CallStatic<bool>("hasAbsLever"))
                        {
                            float ax = _usbHidBridge.CallStatic<float>("getAbsLever");
                            LeverValue = Mathf.Clamp(ax * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                            return;
                        }
                        float udx = _usbHidBridge.CallStatic<float>("consumeDeltaX");
                        if (udx != 0.0f)
                        {
                            LeverValue = Mathf.Clamp(LeverValue + (udx / 320.0f) * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                            return;
                        }
                    }
                    catch { }
                }

                // 2. Standard Android USB / Bluetooth Mouse & Gamepad Joystick
                if (_mouseBridge != null && OngekiSettings.MouseLeverEnabled)
                {
                    try
                    {
                        float mdx = _mouseBridge.CallStatic<float>("consumeDeltaX");
                        if (mdx != 0.0f)
                        {
                            LeverValue = Mathf.Clamp(LeverValue + (mdx / 320.0f) * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                        }
                        else if (_mouseBridge.CallStatic<bool>("isJoystickActive"))
                        {
                            float jx = _mouseBridge.CallStatic<float>("getJoystickX");
                            LeverValue = Mathf.Clamp(jx * OngekiSettings.LeverSensitivity * sign, -1.0f, 1.0f);
                        }
                    }
                    catch { }
                }
            }
            else if (OngekiSettings.MouseLeverEnabled && Input.touchCount == 0 && Input.mousePresent)
            {
                float mx = Mathf.Clamp01(Input.mousePosition.x / sw);
                LeverValue = Mathf.Clamp((mx * 2.0f - 1.0f) * OngekiSettings.LeverSensitivity, -1.0f, 1.0f);
            }
        }

        private bool IsKeyHeld(KeyCode kc)
        {
            if (kc == KeyCode.None) return false;
            if (Input.GetKey(kc)) return true;
            if (_usbHidConnected && _usbHidBridge != null)
            {
                try { return _usbHidBridge.CallStatic<bool>("isUnityKeyHeld", (int)kc); }
                catch { }
            }
            return false;
        }

        private void PulseButton(string id, float durationSec)
        {
            _pulseUntil[id] = Time.realtimeSinceStartup + durationSec;
        }

        private void ShowToast(string msg)
        {
            _settingsToast = msg;
            _settingsToastUntil = Time.realtimeSinceStartup + 3.0f;
        }

        private void DrawSolidRect(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _texWhite);
            GUI.color = prev;
        }

        private void DrawBorderRect(Rect r, Color c, float t)
        {
            DrawSolidRect(new Rect(r.x, r.y, r.width, t), c);
            DrawSolidRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            DrawSolidRect(new Rect(r.x, r.y, t, r.height), c);
            DrawSolidRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        private KeyCode GetKeyBySlot(int slot)
        {
            switch (slot)
            {
                case 0:  return OngekiSettings.KeyLeftWall;
                case 1:  return OngekiSettings.KeyLeft1;
                case 2:  return OngekiSettings.KeyLeft2;
                case 3:  return OngekiSettings.KeyLeft3;
                case 4:  return OngekiSettings.KeyRight1;
                case 5:  return OngekiSettings.KeyRight2;
                case 6:  return OngekiSettings.KeyRight3;
                case 7:  return OngekiSettings.KeyRightWall;
                case 8:  return OngekiSettings.KeyLeftMenu;
                case 9:  return OngekiSettings.KeyRightMenu;
                case 10: return OngekiSettings.KeyAime;
                case 11: return OngekiSettings.KeyTest;
                case 12: return OngekiSettings.KeyService;
                case 13: return OngekiSettings.KeyLeverLeft;
                case 14: return OngekiSettings.KeyLeverRight;
                case 15: return OngekiSettings.KeyLeverCenter;
                default: return KeyCode.None;
            }
        }

        private void SetKeyBySlot(int slot, KeyCode kc)
        {
            switch (slot)
            {
                case 0:  OngekiSettings.KeyLeftWall = kc; break;
                case 1:  OngekiSettings.KeyLeft1 = kc; break;
                case 2:  OngekiSettings.KeyLeft2 = kc; break;
                case 3:  OngekiSettings.KeyLeft3 = kc; break;
                case 4:  OngekiSettings.KeyRight1 = kc; break;
                case 5:  OngekiSettings.KeyRight2 = kc; break;
                case 6:  OngekiSettings.KeyRight3 = kc; break;
                case 7:  OngekiSettings.KeyRightWall = kc; break;
                case 8:  OngekiSettings.KeyLeftMenu = kc; break;
                case 9:  OngekiSettings.KeyRightMenu = kc; break;
                case 10: OngekiSettings.KeyAime = kc; break;
                case 11: OngekiSettings.KeyTest = kc; break;
                case 12: OngekiSettings.KeyService = kc; break;
                case 13: OngekiSettings.KeyLeverLeft = kc; break;
                case 14: OngekiSettings.KeyLeverRight = kc; break;
                case 15: OngekiSettings.KeyLeverCenter = kc; break;
            }
        }

        private static readonly string[] KeySlotNames = new string[]
        {
            "LW 左墙 (Left Wall)",
            "L1 左红 (Left Red)",
            "L2 左绿 (Left Green)",
            "L3 左蓝 (Left Blue)",
            "R1 右红 (Right Red)",
            "R2 右绿 (Right Green)",
            "R3 右蓝 (Right Blue)",
            "RW 右墙 (Right Wall)",
            "L-MENU 左菜单",
            "R-MENU 右菜单",
            "AIME 虚拟刷卡",
            "TEST 测试菜单",
            "SERVICE 投币/服务",
            "摇杆左移 (Lever Left)",
            "摇杆右移 (Lever Right)",
            "摇杆回中 (Lever Center)"
        };

        void OnGUI()
        {
            float w = Screen.width;
            float h = Screen.height;
            bool isLand = w > h;
            float minDim = Mathf.Min(w, h);
            float effTopSafe = Mathf.Clamp(Mathf.Max(OngekiSettings.GetAutoTopCutoutFraction(), OngekiSettings.TopSafeMargin), 0f, 0.08f);
            float topY = 4f + h * effTopSafe;
            float topH = isLand ? Mathf.Clamp(minDim * 0.058f, 34f, 84f) : Mathf.Clamp(h * 0.030f, 28f, 80f);

            // Fast-path during gameplay: ignore ALL non-Repaint IMGUI events (touch/drag/move in the lower 95% play area)
            // so multi-touch gameplay triggers only 1 Repaint pass/frame instead of 5-8 IMGUI passes!
            Event ev = Event.current;
            if (!_showSettings && !_showBetaNotice && !_showTopMenu && !_showDebugLog && ev != null && ev.type != EventType.Repaint)
            {
                if (ev.type != EventType.MouseDown && ev.type != EventType.MouseUp) return;
                if (ev.mousePosition.y > topY + topH + 28f) return;
            }

            // Apply CJK-capable OS font if available
            if (_uiFont != null) GUI.skin.font = _uiFont;

            // Clean 9:16 ONGEKI Re:Fresh cabinet side-wing backdrop (landscape & wide tablets) + top/bottom letterbox mask (tall phones)
            if (OngekiSettings.ShowPillarbox && (ev == null || ev.type == EventType.Repaint))
            {
                Rect vp = OngekiSettings.GetGameViewportRect();
                if (vp.width < 0.995f)
                {
                    float leftM = vp.x * w;
                    float rightX = (vp.x + vp.width) * w;
                    GUI.DrawTexture(new Rect(0f, 0f, leftM, h), _texWingBackdrop);
                    GUI.DrawTexture(new Rect(rightX, 0f, w - rightX, h), _texWingBackdrop);
                    // Subtle luminous ONGEKI Re:Fresh neon edge framing the 9:16 gameplay viewport
                    DrawSolidRect(new Rect(leftM - 2f, 0f, 2f, h), new Color(0.18f, 0.86f, 1.00f, 0.45f));
                    DrawSolidRect(new Rect(rightX, 0f, 2f, h), new Color(1.00f, 0.30f, 0.60f, 0.45f));
                }
                else if (vp.height < 0.995f)
                {
                    // Convert Unity viewport (y=0 bottom) to IMGUI coords (y=0 top)
                    float topMaskH = (1.0f - (vp.y + vp.height)) * h;
                    float botMaskY = (1.0f - vp.y) * h;
                    if (topMaskH > 1f) DrawSolidRect(new Rect(0f, 0f, w, topMaskH), Color.black);
                    if (botMaskY < h - 1f)
                    {
                        DrawSolidRect(new Rect(0f, botMaskY, w, h - botMaskY), Color.black);
                        DrawSolidRect(new Rect(0f, botMaskY, w, 2f), new Color(0.18f, 0.86f, 1.00f, 0.35f));
                    }
                }
            }

            string curScene = _cachedSceneName;

            if (_cachedBtnStyle == null || Mathf.Abs(_cachedStyleW - w) > 1f || Mathf.Abs(_cachedStyleH - h) > 1f)
            {
                _cachedStyleW = w;
                _cachedStyleH = h;
                int hudFont = Mathf.Max(11, (int)(topH * 0.40f));
                int modalFont = Mathf.Max(13, (int)(minDim * (isLand ? 0.025f : 0.023f)));

                _cachedHudPillStyle = new GUIStyle(GUI.skin.button);
                _cachedHudPillStyle.normal.background = _texRoundPill;
                _cachedHudPillStyle.hover.background = _texRoundPill;
                _cachedHudPillStyle.active.background = _texRoundPillActive;
                _cachedHudPillStyle.border = new RectOffset(14, 14, 10, 10);
                _cachedHudPillStyle.padding = new RectOffset(6, 6, 2, 2);
                _cachedHudPillStyle.normal.textColor = new Color(0.92f, 0.97f, 1.0f, 0.96f);
                _cachedHudPillStyle.hover.textColor = Color.white;
                _cachedHudPillStyle.active.textColor = Color.white;
                _cachedHudPillStyle.fontSize = hudFont;
                _cachedHudPillStyle.fontStyle = FontStyle.Bold;
                _cachedHudPillStyle.alignment = TextAnchor.MiddleCenter;

                _cachedHudAccentStyle = new GUIStyle(_cachedHudPillStyle);
                _cachedHudAccentStyle.normal.background = _texRoundPillActive;
                _cachedHudAccentStyle.hover.background = _texRoundPillActive;
                _cachedHudAccentStyle.normal.textColor = new Color(0.03f, 0.08f, 0.14f, 1f);

                _cachedHudPinkStyle = new GUIStyle(_cachedHudPillStyle);
                _cachedHudPinkStyle.normal.background = _texRoundPink;
                _cachedHudPinkStyle.hover.background = _texRoundPink;
                _cachedHudPinkStyle.normal.textColor = Color.white;

                _cachedSideMenuStyle = new GUIStyle(GUI.skin.label);
                _cachedSideMenuStyle.fontSize = Mathf.Max(11, (int)(minDim * (isLand ? 0.025f : 0.022f)));
                _cachedSideMenuStyle.fontStyle = FontStyle.Bold;
                _cachedSideMenuStyle.alignment = TextAnchor.MiddleCenter;
                _cachedSideMenuStyle.normal.textColor = new Color(0.96f, 0.99f, 1.0f, 0.98f);

                _cachedPanelCardStyle = new GUIStyle(GUI.skin.box);
                _cachedPanelCardStyle.normal.background = _texPanelCard;
                _cachedPanelCardStyle.border = new RectOffset(18, 18, 18, 18);

                _cachedSectionCardStyle = new GUIStyle(GUI.skin.box);
                _cachedSectionCardStyle.normal.background = _texSectionCard;
                _cachedSectionCardStyle.border = new RectOffset(14, 14, 14, 14);

                _cachedStatusBadgeStyle = new GUIStyle(GUI.skin.box);
                _cachedStatusBadgeStyle.normal.background = _texStatusBadge;
                _cachedStatusBadgeStyle.border = new RectOffset(12, 12, 10, 10);

                _cachedSidebarStyle = new GUIStyle(GUI.skin.box);
                _cachedSidebarStyle.normal.background = _texSidebarBg;
                _cachedSidebarStyle.border = new RectOffset(14, 14, 14, 14);

                _cachedToastStyle = new GUIStyle(GUI.skin.box);
                _cachedToastStyle.normal.background = _texToastCard;
                _cachedToastStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedLeverTrackStyle = new GUIStyle(GUI.skin.box);
                _cachedLeverTrackStyle.normal.background = _texLeverTrack;
                _cachedLeverTrackStyle.border = new RectOffset(22, 22, 16, 16);

                _cachedSidePillIdleStyle = new GUIStyle(GUI.skin.box);
                _cachedSidePillIdleStyle.normal.background = _texRoundPill;
                _cachedSidePillIdleStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedSidePillLmIdleStyle = new GUIStyle(GUI.skin.box);
                _cachedSidePillLmIdleStyle.normal.background = _texSideLmIdle;
                _cachedSidePillLmIdleStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedSidePillRmIdleStyle = new GUIStyle(GUI.skin.box);
                _cachedSidePillRmIdleStyle.normal.background = _texSideRmIdle;
                _cachedSidePillRmIdleStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedSidePillLmStyle = new GUIStyle(GUI.skin.box);
                _cachedSidePillLmStyle.normal.background = _texRoundPink;
                _cachedSidePillLmStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedSidePillRmStyle = new GUIStyle(GUI.skin.box);
                _cachedSidePillRmStyle.normal.background = _texRoundGold;
                _cachedSidePillRmStyle.border = new RectOffset(14, 14, 10, 10);

                _cachedBtnStyle = _cachedHudPillStyle;

                // NOTE: Use FontStyle.Normal on ALL CJK text styles to avoid Unity 5.6 Android FreeType synthetic-bold vertical squashing!
                _cachedModalBtnStyle = new GUIStyle(_cachedHudPillStyle);
                _cachedModalBtnStyle.fontSize = modalFont;
                _cachedModalBtnStyle.fontStyle = FontStyle.Normal;
                _cachedModalBtnStyle.border = new RectOffset(14, 14, 10, 10);
                _cachedModalBtnStyle.padding = new RectOffset(10, 10, 4, 4);

                _cachedCloseBtnStyle = new GUIStyle(_cachedModalBtnStyle);
                _cachedCloseBtnStyle.normal.background = _texRoundPink;
                _cachedCloseBtnStyle.hover.background = _texRoundPink;
                _cachedCloseBtnStyle.normal.textColor = Color.white;

                _cachedActiveTabStyle = new GUIStyle(_cachedModalBtnStyle);
                _cachedActiveTabStyle.normal.background = _texRoundPillActive;
                _cachedActiveTabStyle.hover.background = _texRoundPillActive;
                _cachedActiveTabStyle.normal.textColor = new Color(0.03f, 0.08f, 0.14f, 1f);

                _cachedNavBtnStyle = new GUIStyle(_cachedModalBtnStyle);
                _cachedNavBtnStyle.alignment = TextAnchor.MiddleLeft;
                _cachedNavBtnStyle.padding = new RectOffset(18, 12, 4, 4);
                _cachedNavBtnStyle.normal.textColor = new Color(0.82f, 0.90f, 0.98f, 0.95f);

                _cachedNavActiveStyle = new GUIStyle(_cachedActiveTabStyle);
                _cachedNavActiveStyle.alignment = TextAnchor.MiddleLeft;
                _cachedNavActiveStyle.padding = new RectOffset(18, 12, 4, 4);
                _cachedNavActiveStyle.normal.textColor = new Color(0.02f, 0.08f, 0.14f, 1f);

                _cachedActionCyanStyle = new GUIStyle(_cachedActiveTabStyle);

                _cachedActionMintStyle = new GUIStyle(_cachedModalBtnStyle);
                _cachedActionMintStyle.normal.background = _texRoundMint;
                _cachedActionMintStyle.hover.background = _texRoundMint;
                _cachedActionMintStyle.normal.textColor = new Color(0.02f, 0.10f, 0.08f, 1f);

                _cachedActionGoldStyle = new GUIStyle(_cachedModalBtnStyle);
                _cachedActionGoldStyle.normal.background = _texRoundGold;
                _cachedActionGoldStyle.hover.background = _texRoundGold;
                _cachedActionGoldStyle.normal.textColor = new Color(0.14f, 0.08f, 0.01f, 1f);

                _cachedTitleStyle = new GUIStyle(GUI.skin.label);
                _cachedTitleStyle.fontSize = (int)(modalFont * 1.24f);
                _cachedTitleStyle.fontStyle = FontStyle.Bold; // pure ASCII "O.N.G.E.K.I. DX"
                _cachedTitleStyle.alignment = TextAnchor.MiddleLeft;
                _cachedTitleStyle.normal.textColor = Color.white;

                _cachedSubTitleStyle = new GUIStyle(GUI.skin.label);
                _cachedSubTitleStyle.fontSize = (int)(modalFont * 0.80f);
                _cachedSubTitleStyle.fontStyle = FontStyle.Normal;
                _cachedSubTitleStyle.alignment = TextAnchor.MiddleLeft;
                _cachedSubTitleStyle.normal.textColor = new Color(0.56f, 0.96f, 0.92f, 1f);

                _cachedSectionTitleStyle = new GUIStyle(GUI.skin.label);
                _cachedSectionTitleStyle.fontSize = (int)(modalFont * 1.04f);
                _cachedSectionTitleStyle.fontStyle = FontStyle.Normal;
                _cachedSectionTitleStyle.alignment = TextAnchor.MiddleLeft;
                _cachedSectionTitleStyle.normal.textColor = new Color(0.45f, 0.94f, 1.00f, 1f);

                _cachedLabelStyle = new GUIStyle(GUI.skin.label);
                _cachedLabelStyle.fontSize = modalFont;
                _cachedLabelStyle.fontStyle = FontStyle.Normal;
                _cachedLabelStyle.normal.textColor = new Color(0.95f, 0.98f, 1.0f, 1f);
                _cachedLabelStyle.wordWrap = true;
                _cachedLabelStyle.alignment = TextAnchor.MiddleLeft;

                _cachedSubLabelStyle = new GUIStyle(GUI.skin.label);
                _cachedSubLabelStyle.fontSize = (int)(modalFont * 0.84f);
                _cachedSubLabelStyle.fontStyle = FontStyle.Normal;
                _cachedSubLabelStyle.normal.textColor = new Color(0.68f, 0.82f, 0.95f, 1f);
                _cachedSubLabelStyle.wordWrap = true;
                _cachedSubLabelStyle.alignment = TextAnchor.MiddleLeft;

                _cachedSwitchSubStyle = new GUIStyle(_cachedSubLabelStyle);
                _cachedSwitchSubStyle.alignment = TextAnchor.MiddleRight;
                _cachedSwitchSubStyle.fontStyle = FontStyle.Normal;

                _cachedToastLabelStyle = new GUIStyle(_cachedLabelStyle);
                _cachedToastLabelStyle.fontStyle = FontStyle.Normal;
                _cachedToastLabelStyle.alignment = TextAnchor.MiddleCenter;
                _cachedToastLabelStyle.normal.textColor = new Color(0.86f, 1.00f, 0.95f, 1f);

                _cachedModalInputStyle = new GUIStyle(GUI.skin.textField);
                _cachedModalInputStyle.normal.background = _texInputBox;
                _cachedModalInputStyle.focused.background = _texInputBox;
                _cachedModalInputStyle.hover.background = _texInputBox;
                _cachedModalInputStyle.active.background = _texInputBox;
                _cachedModalInputStyle.border = new RectOffset(10, 10, 8, 8);
                _cachedModalInputStyle.padding = new RectOffset(14, 14, 6, 6);
                _cachedModalInputStyle.normal.textColor = new Color(0.94f, 0.98f, 1.0f, 1f);
                _cachedModalInputStyle.focused.textColor = Color.white;
                _cachedModalInputStyle.fontSize = modalFont;
                _cachedModalInputStyle.alignment = TextAnchor.MiddleLeft;

                _cachedPadStyle = new GUIStyle(GUI.skin.label);
                _cachedPadStyle.alignment = TextAnchor.LowerCenter;
                _cachedPadStyle.padding = new RectOffset(0, 0, 0, Mathf.Max(8, (int)(h * 0.014f)));
                _cachedPadStyle.fontStyle = FontStyle.Bold;
                _cachedPadStyle.fontSize = Mathf.Max(13, (int)(minDim * (isLand ? 0.028f : 0.025f)));

                _cachedPadShadowStyle = new GUIStyle(_cachedPadStyle);
                _cachedPadShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.72f);

                _cachedLogStyle = new GUIStyle(GUI.skin.label);
                _cachedLogStyle.fontSize = Mathf.Max(11, (int)(minDim * 0.017f));
                _cachedLogStyle.wordWrap = true;
                _cachedLogStyle.normal.textColor = Color.white;
            }
            GUIStyle btnStyle = _cachedBtnStyle;

            if (_showTopMenu)
            {
                DrawSolidRect(new Rect(0f, topY - 4f, w, topH + 10f), new Color(0.04f, 0.07f, 0.14f, 0.90f));
                GUI.DrawTexture(new Rect(0f, topY + topH + 5f, w, 3f), _texHeaderGrad);
                float bw = w / 8.0f;
                if (GUI.Button(new Rect(bw * 0 + 3, topY, bw - 6, topH), "设置", _cachedHudAccentStyle))
                {
                    _showSettings = !_showSettings;
                    _showTopMenu = false;
                    _rebindingSlot = -1;
                }
                if (GUI.Button(new Rect(bw * 1 + 3, topY, bw - 6, topH), "AIME", _cachedHudPinkStyle)) AimeTapRequested = true;
                if (GUI.Button(new Rect(bw * 2 + 3, topY, bw - 6, topH), "L-MENU", btnStyle)) PulseButton(ID_LEFT_MENU, 0.15f);
                if (GUI.Button(new Rect(bw * 3 + 3, topY, bw - 6, topH), "R-MENU", btnStyle)) PulseButton(ID_RIGHT_MENU, 0.15f);
                if (GUI.Button(new Rect(bw * 4 + 3, topY, bw - 6, topH), "TEST", btnStyle))   PulseButton(ID_TEST, 0.15f);
                if (GUI.Button(new Rect(bw * 5 + 3, topY, bw - 6, topH), OngekiSettings.ShowTouchControls ? "触控:开" : "触控:关", btnStyle))
                {
                    OngekiSettings.ShowTouchControls = !OngekiSettings.ShowTouchControls;
                    OngekiSettings.SaveToDisk(false);
                }
                if (GUI.Button(new Rect(bw * 6 + 3, topY, bw - 6, topH), _showDebugLog ? "日志:开" : "日志", btnStyle)) _showDebugLog = !_showDebugLog;
                if (GUI.Button(new Rect(bw * 7 + 3, topY, bw - 6, topH), "收起", btnStyle))   _showTopMenu = false;
            }
            else if (!_showSettings)
            {
                // Sleek ONGEKI Re:Fresh frosted-glass top-right HUD pills
                float refW = isLand ? minDim : w;
                float pillW = Mathf.Clamp(refW * 0.148f, 86f, 224f);
                float setW = Mathf.Clamp(refW * 0.098f, 60f, 156f);
                float pillH = topH * 0.90f;
                if (GUI.Button(new Rect(w - pillW - 8f, topY + 2f, pillW, pillH), _fpsMenuLabel, _cachedHudPillStyle))
                {
                    _showTopMenu = true;
                }
                if (GUI.Button(new Rect(w - pillW - setW - 14f, topY + 2f, setW, pillH), "SET", _cachedHudAccentStyle))
                {
                    _showSettings = true;
                    _rebindingSlot = -1;
                }
                if (curScene == "20_Advertise" || curScene == "25_Login" || AMDaemonBackend.IsAimeScanning)
                {
                    string aimeLbl = _nfcReaderActive ? "● AIME·NFC" : "AIME";
                    float aimeW = Mathf.Clamp(refW * (_nfcReaderActive ? 0.185f : 0.112f), _nfcReaderActive ? 112f : 68f, 260f);
                    if (GUI.Button(new Rect(w - pillW - setW - aimeW - 20f, topY + 2f, aimeW, pillH), aimeLbl, _cachedHudPinkStyle))
                        AimeTapRequested = true;
                }
            }

            if (!_showSettings && Time.realtimeSinceStartup < _hudToastUntil && !string.IsNullOrEmpty(_hudToast)
                && (ev == null || ev.type == EventType.Repaint))
            {
                float tw = Mathf.Min(w * 0.78f, 640f);
                float th = topH * 1.20f;
                float tx = (w - tw) * 0.5f;
                float ty = topY + topH + 14f;
                GUI.Box(new Rect(tx, ty, tw, th), GUIContent.none, _cachedToastStyle);
                if (_texSparkle != null)
                {
                    float sp = th * 0.50f;
                    GUI.DrawTexture(new Rect(tx + 14f, ty + (th - sp) * 0.5f, sp, sp), _texSparkle, ScaleMode.ScaleToFit, true);
                    GUI.Label(new Rect(tx + 18f + sp, ty, tw - 32f - sp, th), _hudToast, _cachedToastLabelStyle);
                }
                else
                {
                    GUI.Label(new Rect(tx + 14f, ty, tw - 28f, th), _hudToast, _cachedToastLabelStyle);
                }
            }

            if (_showDebugLog && !_showSettings)
            {
                GUI.Box(new Rect(8, topY + topH + 10, w - 16, h * 0.35f), GUIContent.none, _cachedPanelCardStyle);
                string txt = string.Format("AkariDX {0:F0} FPS | {1} | Lever:{2:F2} | {3}\n",
                    _fpsDisplay, curScene, GetLeverNormalized(), AMDaemonBackend.NetworkStatusText);
                lock (_recentLogs)
                {
                    foreach (string s in _recentLogs) txt += s + "\n";
                }
                GUI.Label(new Rect(18, topY + topH + 16, w - 36, h * 0.34f), txt, _cachedLogStyle);
            }

            if (_showSettings)
            {
                DrawSettingsModal(w, h);
                return;
            }

            if (_showBetaNotice)
            {
                DrawBetaNoticeModal(w, h);
                return;
            }

            if (!OngekiSettings.ShowTouchControls) return;

            // Touch pads, lever, and L-M/R-M are read directly via Input.touches in ReadTouchAndInputs(),
            // so skip redundant non-Repaint IMGUI passes (MouseDown/Drag/Up/Used) during gameplay!
            if (Event.current == null || Event.current.type != EventType.Repaint) return;

            Rect leverNorm = GetLeverNormRect();
            float op = OngekiSettings.PadOpacity;

            // Authentic ONGEKI cabinet L-MENU (Ruby Red) & R-MENU (Sunny Gold) illuminated arcade switches
            Rect lmNorm = GetLeftMenuNormRect(leverNorm);
            Rect rmNorm = GetRightMenuNormRect(leverNorm);
            Rect lmRect = new Rect(lmNorm.x * w, lmNorm.y * h, lmNorm.width * w, lmNorm.height * h);
            Rect rmRect = new Rect(rmNorm.x * w, rmNorm.y * h, rmNorm.width * w, rmNorm.height * h);
            bool lmDown = false;
            bool rmDown = false;
            CurrentButtons.TryGetValue(ID_LEFT_MENU, out lmDown);
            CurrentButtons.TryGetValue(ID_RIGHT_MENU, out rmDown);

            Color prevGuiCol = GUI.color;
            float sideAlpha = Mathf.Clamp(op + 0.62f, 0.42f, 0.96f);
            GUI.color = new Color(1f, 1f, 1f, lmDown ? 1.0f : sideAlpha);
            GUI.Box(lmRect, GUIContent.none, lmDown ? _cachedSidePillLmStyle : _cachedSidePillLmIdleStyle);
            GUI.Label(lmRect, "L-M", _cachedSideMenuStyle);

            GUI.color = new Color(1f, 1f, 1f, rmDown ? 1.0f : sideAlpha);
            GUI.Box(rmRect, GUIContent.none, rmDown ? _cachedSidePillRmStyle : _cachedSidePillRmIdleStyle);
            GUI.Label(rmRect, "R-M", _cachedSideMenuStyle);
            GUI.color = prevGuiCol;

            // Sculpted ONGEKI Re:Fresh Lever Rail (in landscape, render BOTH synced left & right wing rails!)
            Rect lr = new Rect(leverNorm.x * w, leverNorm.y * h, leverNorm.width * w, leverNorm.height * h);
            DrawLeverRail(lr, op);
            if (isLand)
            {
                Rect rLeverNorm = GetRightLeverNormRect();
                Rect rlr = new Rect(rLeverNorm.x * w, rLeverNorm.y * h, rLeverNorm.width * w, rLeverNorm.height * h);
                DrawLeverRail(rlr, op);
            }

            // 8 Sculpted 3D Illuminated Sanwa-Style ONGEKI Arcade Keycaps (zero per-frame style allocations)
            GUIStyle padLabel = _cachedPadStyle;
            float idleAlpha = Mathf.Clamp(op * 1.45f + 0.30f, 0.14f, 0.94f);
            float textAlpha = Mathf.Clamp(op + 0.56f, 0.24f, 0.98f);

            for (int i = 0; i < _zones.Length; i++)
            {
                BtnZone z = _zones[i];
                Rect nr = GetZoneNormRectByIndex(i);
                Rect r = new Rect(nr.x * w, nr.y * h, nr.width * w, nr.height * h);
                bool down = false;
                CurrentButtons.TryGetValue(z.id, out down);

                GUI.color = down
                    ? new Color(Mathf.Min(1f, z.color.r + 0.25f), Mathf.Min(1f, z.color.g + 0.25f), Mathf.Min(1f, z.color.b + 0.25f), 0.98f)
                    : new Color(z.color.r, z.color.g, z.color.b, idleAlpha);
                GUI.DrawTexture(r, down ? _texKeycapDown : _texKeycapIdle);
                GUI.color = prevGuiCol;

                bool isWallKey = OngekiSettings.SideWallAboveKeys && (i == 0 || i == 7);
                padLabel.alignment = isWallKey ? TextAnchor.MiddleCenter : TextAnchor.LowerCenter;
                padLabel.padding.bottom = isWallKey ? 0 : Mathf.Max(8, (int)(h * 0.014f));
                _cachedPadShadowStyle.alignment = padLabel.alignment;
                _cachedPadShadowStyle.padding.bottom = padLabel.padding.bottom;

                Rect shadowR = new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height);
                _cachedPadShadowStyle.normal.textColor = new Color(0f, 0f, 0f, textAlpha * 0.72f);
                GUI.Label(shadowR, z.label, _cachedPadShadowStyle);
                padLabel.normal.textColor = down ? Color.white : new Color(0.97f, 0.99f, 1.0f, textAlpha);
                GUI.Label(r, z.label, padLabel);
            }
        }

        private void DrawLeverRail(Rect lr, float op)
        {
            Color prevGuiCol = GUI.color;
            bool dragging = (_leverFingerId >= 0);
            float vis = dragging ? 1.0f : 0.62f;
            float railAlpha = Mathf.Clamp((op * 0.42f + 0.16f) * vis, 0.12f, 0.44f);
            GUI.color = new Color(1f, 1f, 1f, railAlpha);
            GUI.Box(lr, GUIContent.none, _cachedLeverTrackStyle);

            float midY = lr.y + lr.height * 0.5f;
            float trackInset = lr.width * 0.045f;
            float trackLeft = lr.x + trackInset;
            float trackW = lr.width - trackInset * 2f;
            // Airy translucent luminous groove
            DrawSolidRect(new Rect(trackLeft, midY - 2.5f, trackW, 5f), new Color(0.02f, 0.05f, 0.12f, 0.30f * vis));
            DrawSolidRect(new Rect(trackLeft, midY - 1.2f, trackW, 2.4f), new Color(0.55f, 0.90f, 1.0f, 0.22f * vis));

            // 9 translucent calibration ticks
            for (int ti = 0; ti <= 8; ti++)
            {
                float tx = trackLeft + trackW * (ti * 0.125f);
                bool isCenter = (ti == 4);
                bool isMajor = (ti % 2 == 0);
                float th = isCenter ? (lr.height * 0.50f) : (isMajor ? (lr.height * 0.28f) : (lr.height * 0.16f));
                float tw = isCenter ? 3.0f : (isMajor ? 1.8f : 1.2f);
                Color tickCol = isCenter
                    ? new Color(0.32f, 0.98f, 0.88f, 0.48f * vis)
                    : (isMajor ? new Color(0.65f, 0.90f, 1f, 0.24f * vis) : new Color(0.55f, 0.80f, 0.95f, 0.13f * vis));
                DrawSolidRect(new Rect(tx - tw * 0.5f, midY - th * 0.5f, tw, th), tickCol);
            }

            float dispVal = GetLeverNormalized();
            float knobW = Mathf.Clamp(lr.width * 0.115f, 38f, 124f);
            float knobH = lr.height * 0.86f;
            float knobX = lr.x + ((dispVal + 1.0f) * 0.5f) * (lr.width - knobW);
            float knobCenterX = knobX + knobW * 0.5f;
            float railCenterX = lr.x + lr.width * 0.5f;
            float trailX = Mathf.Min(railCenterX, knobCenterX);
            float trailW = Mathf.Abs(knobCenterX - railCenterX);
            if (trailW > 2f)
            {
                Color glowCol = (dispVal < 0f)
                    ? new Color(1.00f, 0.28f, 0.60f, 0.20f * vis)
                    : new Color(0.14f, 0.86f, 1.00f, 0.20f * vis);
                Color coreCol = (dispVal < 0f)
                    ? new Color(1.00f, 0.42f, 0.68f, 0.48f * vis)
                    : new Color(0.24f, 0.94f, 1.00f, 0.48f * vis);
                DrawSolidRect(new Rect(trailX, midY - 6f, trailW, 12f), glowCol);
                DrawSolidRect(new Rect(trailX, midY - 2.5f, trailW, 5f), coreCol);
            }

            float knobAlpha = dragging
                ? Mathf.Clamp(op * 0.55f + 0.46f, 0.50f, 0.78f)
                : Mathf.Clamp(op * 0.42f + 0.26f, 0.28f, 0.52f);
            GUI.color = new Color(1f, 1f, 1f, knobAlpha);
            GUI.DrawTexture(new Rect(knobX, midY - knobH * 0.5f, knobW, knobH), _texLeverKnob);
            GUI.color = prevGuiCol;
        }

        // ==================== Full In-Game Settings UI ====================

        private void DrawSettingsModal(float w, float h)
        {
            // Listen for physical keyboard key when recording a binding
            if (_rebindingSlot >= 0)
            {
                Event ev = Event.current;
                if (ev != null && ev.type == EventType.KeyDown && ev.keyCode != KeyCode.None)
                {
                    if (ev.keyCode == KeyCode.Escape)
                    {
                        _rebindingSlot = -1;
                        ShowToast("已取消键位录制");
                    }
                    else
                    {
                        SetKeyBySlot(_rebindingSlot, ev.keyCode);
                        OngekiSettings.SaveToDisk(false);
                        ShowToast("已绑定 " + KeySlotNames[_rebindingSlot] + " -> " + ev.keyCode);
                        _rebindingSlot = -1;
                    }
                    ev.Use();
                }
            }

            // Fullscreen dimmed midnight backdrop (consumes all background clicks)
            DrawSolidRect(new Rect(0, 0, w, h), new Color(0.01f, 0.03f, 0.08f, 0.86f));

            bool isLand = w > h;
            float minDim = Mathf.Min(w, h);
            float panelW = isLand ? Mathf.Min(w * 0.92f, h * 1.62f) : (w * 0.94f);
            float panelH = isLand ? (h * 0.92f) : (h * 0.88f);
            float panelX = (w - panelW) * 0.5f;
            float panelY = (h - panelH) * 0.5f;

            // Main frosted glass modal container
            GUI.Box(new Rect(panelX, panelY, panelW, panelH), GUIContent.none, _cachedPanelCardStyle);

            int baseFont = Mathf.Max(13, (int)(minDim * (isLand ? 0.025f : 0.023f)));
            GUIStyle labelStyle = _cachedLabelStyle;
            GUIStyle subLabelStyle = _cachedSubLabelStyle;
            GUIStyle fieldStyle = _cachedModalInputStyle;
            GUIStyle bStyle = _cachedModalBtnStyle;

            string[] tabTitles = new string[] { "网络 / Aime", "外接手台", "触控 / 手感", "音频 / 系统", "扩展 / Mod", "关于" };
            string[] portraitTabTitles = new string[] { "网络", "手台", "触控", "系统", "扩展", "关于" };
            string[] tabSubTitles = new string[] {
                "联机 · Aime · NFC",
                "USB 直连 · DLL 驱动 · 键位 · 摇杆",
                "方向 · 布局 · 摇杆手感",
                "音量 · 延迟 · 分辨率 · 帧率",
                "导入向导 · 曲包 · Mod",
                "作者 · 开源仓库 · 免责声明 · 致谢"
            };

            Rect viewRect;
            float rowH = baseFont * 2.15f;
            float gap = 14f;
            float cardPad = 16f;

            if (isLand)
            {
                // ---- LANDSCAPE FLAGSHIP SIDEBAR LAYOUT ----
                float sideW = Mathf.Clamp(panelW * 0.24f, 210f, 360f);
                float pad = 14f;
                Rect sideRect = new Rect(panelX + pad, panelY + pad, sideW, panelH - pad * 2f);
                GUI.Box(sideRect, GUIContent.none, _cachedSidebarStyle);

                // Top ONGEKI Re:Fresh brand badge inside sidebar
                float brandH = baseFont * 3.8f;
                Rect brandRect = new Rect(sideRect.x + 6f, sideRect.y + 6f, sideRect.width - 12f, brandH);
                GUI.DrawTexture(brandRect, _texModalBanner);
                // Crisp 1:1 aspect ratio Re:Fresh prism stars (never stretched!)
                float stSz = baseFont * 0.85f;
                GUI.DrawTexture(new Rect(brandRect.xMax - stSz * 1.6f, brandRect.y + stSz * 0.4f, stSz, stSz), _texSparkle);
                GUI.DrawTexture(new Rect(brandRect.xMax - stSz * 2.4f, brandRect.y + stSz * 1.4f, stSz * 0.65f, stSz * 0.65f), _texSparkle);
                GUI.Label(new Rect(brandRect.x + 14f, brandRect.y + 8f, brandRect.width - 28f, brandH * 0.50f),
                    "AkariDX", _cachedTitleStyle);
                GUI.Label(new Rect(brandRect.x + 14f, brandRect.y + brandH * 0.52f, brandRect.width - 28f, brandH * 0.34f),
                    "Android · Ver.1.50", _cachedSubTitleStyle);

                // 6 vertical thumb-friendly navigation buttons
                float closeH = rowH * 1.15f;
                float navY = brandRect.yMax + 14f;
                float navAvailH = (sideRect.yMax - closeH - 22f) - navY;
                float navGap = 7f;
                float navH = Mathf.Clamp((navAvailH - navGap * 5f) / 6.0f, rowH * 0.84f, rowH * 1.14f);
                for (int t = 0; t < 6; t++)
                {
                    Rect nr = new Rect(sideRect.x + 10f, navY + t * (navH + navGap), sideRect.width - 20f, navH);
                    bool sel = (_settingsTab == t);
                    if (GUI.Button(nr, tabTitles[t], sel ? _cachedNavActiveStyle : _cachedNavBtnStyle))
                    {
                        _settingsTab = t;
                        _settingsScroll = Vector2.zero;
                        _scrollVelY = 0f;
                        _rebindingSlot = -1;
                        if (t == 1)
                        {
                            ControllerDllManager.ScanDrivers(false);
                            _nextMouseStatPoll = 0f;
                        }
                        if (t == 4)
                        {
                            int pc, mc;
                            _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                            ModLoader.ScanMods(false);
                        }
                    }
                    if (sel)
                    {
                        DrawSolidRect(new Rect(nr.x + 5f, nr.y + nr.height * 0.22f, 4f, nr.height * 0.56f),
                            new Color(1.00f, 0.28f, 0.58f, 1f));
                    }
                }

                // Bottom-left Save & Close pill
                if (GUI.Button(new Rect(sideRect.x + 10f, sideRect.yMax - closeH - 12f, sideRect.width - 20f, closeH),
                    "保存并关闭", _cachedCloseBtnStyle))
                {
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    _showSettings = false;
                    _rebindingSlot = -1;
                    return;
                }

                // Right content area header
                float rightX = sideRect.xMax + 16f;
                float rightW = (panelX + panelW - pad) - rightX;
                float rightTop = panelY + pad;
                float pageHdrH = baseFont * 2.55f;

                GUI.DrawTexture(new Rect(rightX, rightTop + pageHdrH * 0.14f, baseFont * 0.9f, baseFont * 0.9f), _texSparkle);
                _cachedSectionTitleStyle.normal.textColor = Color.white;
                GUI.Label(new Rect(rightX + baseFont * 1.15f, rightTop, rightW - baseFont * 1.3f, pageHdrH * 0.55f),
                    tabTitles[_settingsTab], _cachedSectionTitleStyle);
                GUI.Label(new Rect(rightX + baseFont * 1.15f, rightTop + pageHdrH * 0.52f, rightW - baseFont * 1.3f, pageHdrH * 0.44f),
                    tabSubTitles[_settingsTab], subLabelStyle);
                GUI.DrawTexture(new Rect(rightX, rightTop + pageHdrH + 2f, rightW, 3f), _texHeaderGrad);

                float contentTop = rightTop + pageHdrH + 14f;
                float toastH = (Time.realtimeSinceStartup < _settingsToastUntil && !string.IsNullOrEmpty(_settingsToast)) ? (baseFont * 2.0f) : 0f;
                if (toastH > 0f)
                {
                    GUI.Box(new Rect(rightX, contentTop, rightW, toastH), GUIContent.none, _cachedToastStyle);
                    GUI.Label(new Rect(rightX + 16f, contentTop, rightW - 32f, toastH), _settingsToast, _cachedToastLabelStyle);
                    contentTop += toastH + 10f;
                }
                viewRect = new Rect(rightX, contentTop, rightW, (panelY + panelH - pad) - contentTop);
            }
            else
            {
                // ---- PORTRAIT TOP-TAB LAYOUT ----
                float headerH = baseFont * 3.10f;
                Rect banRect = new Rect(panelX + 5f, panelY + 5f, panelW - 10f, headerH);
                GUI.DrawTexture(banRect, _texModalBanner);
                float stSz = baseFont * 0.95f;
                GUI.DrawTexture(new Rect(banRect.x + banRect.width * 0.62f, banRect.y + stSz * 0.45f, stSz, stSz), _texSparkle);

                float closeW = Mathf.Clamp(panelW * 0.27f, 118f, 280f);
                float closeH = headerH * 0.58f;
                GUI.Label(new Rect(panelX + 20f, panelY + 10f, panelW - closeW - 44f, headerH * 0.52f),
                    "AkariDX", _cachedTitleStyle);
                GUI.Label(new Rect(panelX + 22f, panelY + 8f + headerH * 0.48f, panelW - closeW - 44f, headerH * 0.40f),
                    "Android · Ver.1.50", _cachedSubTitleStyle);

                if (GUI.Button(new Rect(panelX + panelW - closeW - 16f, panelY + 5f + (headerH - closeH) * 0.46f, closeW, closeH),
                    "保存并关闭", _cachedCloseBtnStyle))
                {
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    _showSettings = false;
                    _rebindingSlot = -1;
                    return;
                }

                float tabY = panelY + headerH + 12f;
                float tabH = baseFont * 2.05f;
                float tabW = (panelW - 32f) / 6.0f;
                for (int t = 0; t < 6; t++)
                {
                    Rect tr = new Rect(panelX + 16f + t * tabW, tabY, tabW - 5f, tabH);
                    if (GUI.Button(tr, portraitTabTitles[t], (_settingsTab == t) ? _cachedActiveTabStyle : bStyle))
                    {
                        _settingsTab = t;
                        _settingsScroll = Vector2.zero;
                        _scrollVelY = 0f;
                        _rebindingSlot = -1;
                        if (t == 1)
                        {
                            ControllerDllManager.ScanDrivers(false);
                            _nextMouseStatPoll = 0f;
                        }
                        if (t == 4)
                        {
                            int pc, mc;
                            _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                            ModLoader.ScanMods(false);
                        }
                    }
                }
                DrawSolidRect(new Rect(panelX + 16f, tabY + tabH + 6f, panelW - 32f, 2f), new Color(0.24f, 0.84f, 1.00f, 0.25f));

                float contentTop = tabY + tabH + 14f;
                float toastH = (Time.realtimeSinceStartup < _settingsToastUntil && !string.IsNullOrEmpty(_settingsToast)) ? (baseFont * 2.0f) : 0f;
                if (toastH > 0f)
                {
                    GUI.Box(new Rect(panelX + 16f, contentTop, panelW - 32f, toastH), GUIContent.none, _cachedToastStyle);
                    GUI.Label(new Rect(panelX + 28f, contentTop, panelW - 56f, toastH), _settingsToast, _cachedToastLabelStyle);
                    contentTop += toastH + 10f;
                }
                viewRect = new Rect(panelX + 16f, contentTop, panelW - 32f, (panelY + panelH - 16f) - contentTop);
            }

            float innerW = viewRect.width - 16f;
            float cardInnerW = innerW - cardPad * 2f;

            // Compute scrollable height per tab
            float totalH = 1200f;
            if (_settingsTab == 0) totalH = 17.5f * (rowH + gap) + 120f;
            else if (_settingsTab == 1) totalH = (KeySlotNames.Length + 22.0f + ControllerDllManager.Entries.Count * 1.15f + (string.IsNullOrEmpty(_usbDeviceListText) ? 0f : 1.4f)) * (rowH + gap) + 160f;
            else if (_settingsTab == 2) totalH = 18.6f * (rowH + gap) + 140f;
            else if (_settingsTab == 3) totalH = 17.8f * (rowH + gap) + 140f;
            else if (_settingsTab == 4) totalH = (17.6f + ModLoader.Entries.Count) * (rowH + gap) + 180f;
            else if (_settingsTab == 5) totalH = 16.8f * (rowH + gap) + 170f;

            _scrollViewRect = viewRect;
            _scrollMaxY = Mathf.Max(0f, totalH - viewRect.height);
            _settingsScroll.y = Mathf.Clamp(_settingsScroll.y, 0f, _scrollMaxY);

            // Suppress accidental button/switch taps while finger-dragging the scroll view!
            Event curEv = Event.current;
            if (Time.realtimeSinceStartup < _scrollSuppressUntil && curEv != null &&
                (curEv.type == EventType.MouseDown || curEv.type == EventType.MouseUp || curEv.type == EventType.MouseDrag) &&
                viewRect.Contains(curEv.mousePosition))
            {
                curEv.Use();
            }

            // Hide ugly desktop Unity scrollbars (use native finger drag + sleek floating neon indicator below!)
            _settingsScroll = GUI.BeginScrollView(viewRect, _settingsScroll, new Rect(0, 0, innerW, totalH),
                false, false, GUIStyle.none, GUIStyle.none);
            float y = 4f;

            Color cCyan = new Color(0.18f, 0.88f, 1.00f, 1f);
            Color cPink = new Color(1.00f, 0.30f, 0.60f, 1f);
            Color cMint = new Color(0.18f, 0.93f, 0.68f, 1f);
            Color cGold = new Color(1.00f, 0.84f, 0.24f, 1f);

            if (_settingsTab == 0)
            {
                // ---- TAB 0: NETWORK / KEYCHIP / AIME ----
                // Card 1: Connection Status & Offline Mode
                float c1H = cardPad * 2f + rowH * 0.95f + rowH * 1.1f + rowH + gap * 2f;
                DrawCardFrame(0, y, innerW, c1H, rowH, "联机状态", cCyan);
                float cy = y + cardPad + rowH * 0.95f;
                // Rounded status badge with circular live dot
                Color dotCol = OngekiSettings.ForceOffline ? cGold : (AMDaemonBackend.AllnetAuthOk ? cMint : cPink);
                GUI.Box(new Rect(cardPad, cy, cardInnerW, rowH * 1.05f), GUIContent.none, _cachedStatusBadgeStyle);
                float dotSz = Mathf.Clamp(rowH * 0.26f, 10f, 18f);
                Color prevDc = GUI.color;
                GUI.color = dotCol;
                GUI.DrawTexture(new Rect(cardPad + 14f, cy + (rowH * 1.05f - dotSz) * 0.5f, dotSz, dotSz), _texDot);
                GUI.color = prevDc;
                GUI.Label(new Rect(cardPad + 24f + dotSz, cy, cardInnerW - 36f - dotSz, rowH * 1.05f), AMDaemonBackend.NetworkStatusText, labelStyle);
                cy += rowH * 1.05f + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "强制离线模式",
                    OngekiSettings.ForceOffline, OngekiSettings.ForceOffline ? "离线" : "联网"))
                {
                    OngekiSettings.ForceOffline = !OngekiSettings.ForceOffline;
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    ShowToast(OngekiSettings.ForceOffline ? "已切换离线模式" : "已允许联网");
                }
                y += c1H + gap;

                // Card 2: Aime Card & On-Demand NFC
                EnsureNfcCapabilityChecked(false);
                float c2H = cardPad * 2f + rowH * 0.95f + rowH * 0.72f + rowH + rowH + rowH * 0.85f + gap * 2.4f;
                DrawCardFrame(0, y, innerW, c2H, rowH, "Aime 与 NFC", cPink);
                cy = y + cardPad + rowH * 0.95f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.72f), "Aime 卡号 (20 位)", subLabelStyle);
                cy += rowH * 0.72f;
                OngekiSettings.AimeAccessCode = GUI.TextField(new Rect(cardPad, cy, cardInnerW * 0.68f, rowH), OngekiSettings.AimeAccessCode ?? "", 20, fieldStyle);
                if (GUI.Button(new Rect(cardPad + cardInnerW * 0.70f, cy, cardInnerW * 0.30f, rowH), "随机生成", bStyle))
                {
                    OngekiSettings.AimeAccessCode = OngekiSettings.GenerateRandomAimeCode();
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    ShowToast("已生成新卡号: " + OngekiSettings.AimeAccessCode);
                }
                cy += rowH + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "NFC 实体刷卡",
                    OngekiSettings.NfcAimeEnabled, OngekiSettings.NfcAimeEnabled ? "开启" : "关闭"))
                {
                    OngekiSettings.NfcAimeEnabled = !OngekiSettings.NfcAimeEnabled;
                    OngekiSettings.SaveToDisk(false);
                    if (!OngekiSettings.NfcAimeEnabled) SetNfcReaderActive(false);
                    else _nextNfcEnableCheckTime = 0f;
                    ShowToast(OngekiSettings.NfcAimeEnabled ? "已开启 NFC 刷卡" : "已关闭 NFC 刷卡");
                }
                cy += rowH + 6f;
                string nfcHint;
                if (!_nfcSupported)
                    nfcHint = "当前设备无 NFC 硬件";
                else if (!OngekiSettings.NfcAimeEnabled)
                    nfcHint = "NFC 已关闭";
                else if (!_nfcEnabledCached)
                    nfcHint = "请在系统设置中开启 NFC";
                else
                    nfcHint = "NFC 已就绪（刷卡界面自动启用）";
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.85f), nfcHint, subLabelStyle);
                y += c2H + gap;

                // Card 3: Server & Machine Config
                float c3H = cardPad * 2f + rowH * 0.95f + 4f * (rowH * 0.70f + rowH + gap * 0.7f);
                DrawCardFrame(0, y, innerW, c3H, rowH, "服务器配置", cMint);
                cy = y + cardPad + rowH * 0.95f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.70f), "ALL.Net 服务器", subLabelStyle);
                cy += rowH * 0.70f;
                OngekiSettings.AllnetHost = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.AllnetHost ?? "", fieldStyle);
                cy += rowH + gap * 0.7f;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.70f), "AimeDB 服务器 (留空同上)", subLabelStyle);
                cy += rowH * 0.70f;
                OngekiSettings.AimeDbHost = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.AimeDbHost ?? "", fieldStyle);
                cy += rowH + gap * 0.7f;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.70f), "Keychip ID", subLabelStyle);
                cy += rowH * 0.70f;
                OngekiSettings.KeychipId = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.KeychipId ?? "", fieldStyle);
                cy += rowH + gap * 0.7f;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.70f), "Board ID", subLabelStyle);
                cy += rowH * 0.70f;
                OngekiSettings.BoardId = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.BoardId ?? "", fieldStyle);
                y += c3H + gap * 1.1f;

                // Action buttons: Reconnect ALL.Net & Virtual Aime Tap
                if (GUI.Button(new Rect(0, y, innerW * 0.485f, rowH * 1.18f), "保存并重连", _cachedActionCyanStyle))
                {
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.ReloadNetworkAndReconnect();
                    ShowToast("已重新发起联网认证");
                }
                if (GUI.Button(new Rect(innerW * 0.515f, y, innerW * 0.485f, rowH * 1.18f), "虚拟刷卡 (AIME)", _cachedActionMintStyle))
                {
                    OngekiSettings.SaveToDisk(true);
                    AMDaemonBackend.SyncFromSettings();
                    AimeTapRequested = true;
                    _showSettings = false;
                }
                y += rowH * 1.25f + gap;
            }
            else if (_settingsTab == 1)
            {
                // ---- TAB 1: USB ARCADE CONTROLLER, DLL DRIVER (mu3io), & EXTERNAL KEYBOARD ----
                // Card 1: USB HID Direct Connect + Root KB+Mouse Mode + Live 10-Key & Lever Tester
                bool hasUsbList = !string.IsNullOrEmpty(_usbDeviceListText);
                float usbCardH = cardPad * 2f + rowH * 0.95f + rowH * 5.65f + (hasUsbList ? rowH * 1.35f : 0f) + gap * 3.1f;
                DrawCardFrame(0, y, innerW, usbCardH, rowH, "USB 手台直连 & 实时测试", cPink);
                float ucy = y + cardPad + rowH * 0.95f;
                GUI.Box(new Rect(cardPad, ucy, cardInnerW, rowH * 0.96f), GUIContent.none, _cachedStatusBadgeStyle);
                float uDotSz = Mathf.Clamp(rowH * 0.25f, 10f, 18f);
                Color uPrevC = GUI.color;
                GUI.color = _usbHidConnected ? cMint : cGold;
                GUI.DrawTexture(new Rect(cardPad + 14f, ucy + (rowH * 0.96f - uDotSz) * 0.5f, uDotSz, uDotSz), _texDot);
                GUI.color = uPrevC;
                GUI.Label(new Rect(cardPad + 24f + uDotSz, ucy, cardInnerW - 36f - uDotSz, rowH * 0.96f),
                    _usbHidConnected ? (_usbHidStatus + " (" + _usbHidPackets + ")") : _usbHidStatus, labelStyle);
                ucy += rowH + gap * 0.55f;

                if (DrawToggleRow(cardPad, ucy, cardInnerW, rowH, "Root 直读键鼠手台 (源 Lite 等)",
                    OngekiSettings.RootHidEnabled, OngekiSettings.RootHidEnabled ? "已开启" : "已关闭"))
                {
                    OngekiSettings.RootHidEnabled = !OngekiSettings.RootHidEnabled;
                    OngekiSettings.SaveToDisk(false);
                    if (OngekiSettings.RootHidEnabled)
                    {
                        TriggerManualUsbHidConnect();
                    }
                    else
                    {
                        TriggerUsbHidDisconnect();
                        ShowToast("已关闭 Root 直读（无 Root 键鼠手台请使用下方 DLL 模式）");
                    }
                }
                ucy += rowH + gap * 0.30f;
                GUI.Label(new Rect(cardPad, ucy, cardInnerW, rowH * 0.72f),
                    OngekiSettings.RootHidEnabled
                        ? "已启用 Root 直读 /dev/input/event*（需在 Magisk/KernelSU 授予 Root）"
                        : "仅 Root 设备直插键鼠手台（如源 Lite）时开启；无 Root 请用下方 DLL 模式",
                    subLabelStyle);
                ucy += rowH * 0.78f + gap * 0.35f;

                if (GUI.Button(new Rect(cardPad, ucy, cardInnerW * 0.40f, rowH),
                    OngekiSettings.RootHidEnabled ? "Root 扫描直连" : "扫描连接", _cachedActionCyanStyle))
                    TriggerManualUsbHidConnect();
                if (GUI.Button(new Rect(cardPad + cardInnerW * 0.42f, ucy, cardInnerW * 0.34f, rowH), "查看 USB", bStyle))
                {
                    string usbList = AkariControllerApi.ListUsbDevices();
                    string inList = "";
                    if (_mouseBridge != null)
                    {
                        try { inList = _mouseBridge.CallStatic<string>("getExternalInputSummary") ?? ""; }
                        catch { inList = ""; }
                    }
                    string rootList = "";
                    if (OngekiSettings.RootHidEnabled && _usbHidBridge != null)
                    {
                        try { rootList = _usbHidBridge.CallStatic<string>("getRootEvdevSummary") ?? ""; }
                        catch { rootList = ""; }
                    }
                    _usbDeviceListText = "USB: " + usbList;
                    if (!string.IsNullOrEmpty(inList)) _usbDeviceListText += " | 输入: " + inList;
                    if (!string.IsNullOrEmpty(rootList)) _usbDeviceListText += " | Root: " + rootList;
                    ShowToast("已刷新 USB 与输入设备列表");
                }
                if (GUI.Button(new Rect(cardPad + cardInnerW * 0.78f, ucy, cardInnerW * 0.22f, rowH), "断开", bStyle))
                    TriggerUsbHidDisconnect();
                ucy += rowH + gap * 0.55f;

                if (hasUsbList)
                {
                    GUI.Label(new Rect(cardPad, ucy, cardInnerW, rowH * 1.25f), _usbDeviceListText, subLabelStyle);
                    ucy += rowH * 1.35f;
                }

                // Live 10-Key Button Monitor Strip (USB HID + DLL + Keyboard)
                string[] testLabels = new string[] { "LW", "L1", "L2", "L3", "R1", "R2", "R3", "RW", "LM", "RM" };
                Color[] testCols = new Color[] {
                    new Color(0.78f, 0.28f, 1.00f, 1f), new Color(1.00f, 0.24f, 0.36f, 1f),
                    new Color(0.14f, 0.89f, 0.44f, 1f), new Color(0.16f, 0.56f, 1.00f, 1f),
                    new Color(1.00f, 0.24f, 0.36f, 1f), new Color(0.14f, 0.89f, 0.44f, 1f),
                    new Color(0.16f, 0.56f, 1.00f, 1f), new Color(0.78f, 0.28f, 1.00f, 1f),
                    new Color(1.00f, 0.32f, 0.52f, 1f), new Color(1.00f, 0.82f, 0.22f, 1f)
                };
                float kGap = 4f;
                float kW = (cardInnerW - kGap * 9f) / 10.0f;
                float kH = rowH * 0.88f;
                for (int bi = 0; bi < 10; bi++)
                {
                    bool pressed = ((_liveTestBtnMask & (1 << bi)) != 0);
                    Rect kr = new Rect(cardPad + bi * (kW + kGap), ucy, kW, kH);
                    Color tc = testCols[bi];
                    DrawSolidRect(kr, pressed ? tc : new Color(tc.r * 0.22f, tc.g * 0.22f, tc.b * 0.28f, 0.88f));
                    DrawSolidRect(new Rect(kr.x, kr.yMax - 3f, kr.width, 3f), tc);
                    GUI.Label(kr, testLabels[bi], _cachedSideMenuStyle);
                }
                ucy += kH + gap * 0.45f;

                // Live Lever Position Bar
                float levBarH = rowH * 0.62f;
                Rect lTrack = new Rect(cardPad, ucy, cardInnerW, levBarH);
                DrawSolidRect(lTrack, new Color(0.05f, 0.08f, 0.16f, 0.94f));
                DrawSolidRect(new Rect(lTrack.x + lTrack.width * 0.5f - 1f, lTrack.y, 2f, levBarH), new Color(0.45f, 0.85f, 1f, 0.45f));
                float knobW2 = Mathf.Clamp(cardInnerW * 0.08f, 16f, 44f);
                float knobX2 = lTrack.x + ((_liveTestLever + 1.0f) * 0.5f) * (lTrack.width - knobW2);
                DrawSolidRect(new Rect(knobX2, lTrack.y + 2f, knobW2, levBarH - 4f), cCyan);
                GUI.Label(new Rect(lTrack.x + 8f, lTrack.y, lTrack.width - 16f, levBarH),
                    string.Format("摇杆实时值: {0:+0.00;-0.00;0.00}", _liveTestLever), subLabelStyle);
                y += usbCardH + gap;

                // Card 2: Controller Driver DLL (mu3io)
                int drvCount = ControllerDllManager.Entries.Count;
                float dllCardH = cardPad * 2f + rowH * 0.95f + rowH * 4.95f + (drvCount > 0 ? drvCount * (rowH + 6f) : rowH * 0.90f) + gap * 3.0f;
                DrawCardFrame(0, y, innerW, dllCardH, rowH, "手台驱动 DLL (mu3io)", cGold);
                float dcy = y + cardPad + rowH * 0.95f;

                GUI.Box(new Rect(cardPad, dcy, cardInnerW, rowH * 0.96f), GUIContent.none, _cachedStatusBadgeStyle);
                Color dPrevC = GUI.color;
                GUI.color = ControllerDllManager.IsActive ? cMint : (OngekiSettings.ControllerDllEnabled ? cGold : cPink);
                GUI.DrawTexture(new Rect(cardPad + 14f, dcy + (rowH * 0.96f - uDotSz) * 0.5f, uDotSz, uDotSz), _texDot);
                GUI.color = dPrevC;
                GUI.Label(new Rect(cardPad + 24f + uDotSz, dcy, cardInnerW - 36f - uDotSz, rowH * 0.96f),
                    ControllerDllManager.GetLiveStatusText(), labelStyle);
                dcy += rowH + gap * 0.55f;

                if (DrawToggleRow(cardPad, dcy, cardInnerW, rowH, "启用手台驱动 DLL",
                    OngekiSettings.ControllerDllEnabled, OngekiSettings.ControllerDllEnabled ? "已启用" : "已关闭"))
                {
                    OngekiSettings.ControllerDllEnabled = !OngekiSettings.ControllerDllEnabled;
                    OngekiSettings.SaveToDisk(false);
                    if (OngekiSettings.ControllerDllEnabled)
                    {
                        ControllerDllManager.ScanDrivers(true);
                        ShowToast(ControllerDllManager.IsActive ? ("已加载: " + ControllerDllManager.ActiveName) : ControllerDllManager.StatusText);
                    }
                    else
                    {
                        ControllerDllManager.Unload();
                        ShowToast("已关闭手台驱动 DLL");
                    }
                }
                dcy += rowH + gap * 0.55f;

                GUI.Label(new Rect(cardPad, dcy, cardInnerW, rowH * 0.68f), "驱动目录 (留空默认 " + OngekiSettings.GetEffectiveControllersDir() + ")", subLabelStyle);
                dcy += rowH * 0.68f;
                OngekiSettings.ControllerDllDirPath = GUI.TextField(new Rect(cardPad, dcy, cardInnerW, rowH),
                    OngekiSettings.ControllerDllDirPath ?? "", fieldStyle);
                dcy += rowH + gap * 0.55f;

                if (GUI.Button(new Rect(cardPad, dcy, cardInnerW * 0.36f, rowH), "扫描并加载", _cachedActionMintStyle))
                {
                    OngekiSettings.ControllerDllEnabled = true;
                    OngekiSettings.SaveToDisk(false);
                    ControllerDllManager.Unload();
                    ControllerDllManager.ScanDrivers(true);
                    ShowToast(ControllerDllManager.IsActive ? ("已加载: " + ControllerDllManager.ActiveName) : ControllerDllManager.StatusText);
                }
                if (GUI.Button(new Rect(cardPad + cardInnerW * 0.38f, dcy, cardInnerW * 0.24f, rowH), "卸载", bStyle))
                {
                    ControllerDllManager.Unload();
                    ShowToast("已卸载当前手台 DLL");
                }
                if (GUI.Button(new Rect(cardPad + cardInnerW * 0.64f, dcy, cardInnerW * 0.36f, rowH), "生成示例源码", _cachedActionCyanStyle))
                {
                    ShowToast(ControllerDllManager.CreateSampleControllerTemplate());
                    ControllerDllManager.ScanDrivers(false);
                }
                dcy += rowH + gap * 0.55f;

                if (drvCount == 0)
                {
                    GUI.Label(new Rect(cardPad, dcy, cardInnerW, rowH * 0.85f),
                        "未检测到驱动，请将 .dll / .so 放入 " + OngekiSettings.GetEffectiveControllersDir(), subLabelStyle);
                }
                else
                {
                    for (int di = 0; di < drvCount; di++)
                    {
                        ControllerDllManager.DriverEntry de = ControllerDllManager.Entries[di];
                        if ((di & 1) == 0)
                            DrawSolidRect(new Rect(cardPad - 4f, dcy - 2f, cardInnerW + 8f, rowH + 4f), new Color(1f, 1f, 1f, 0.03f));
                        bool isLoaded = ControllerDllManager.IsActive &&
                            string.Equals(ControllerDllManager.ActiveName, de.FileName, StringComparison.OrdinalIgnoreCase);
                        string rowTitle = de.FileName + " [" + de.Kind + "] · " + de.Status;
                        GUI.Label(new Rect(cardPad, dcy, cardInnerW * 0.74f, rowH), rowTitle, de.Compatible ? labelStyle : subLabelStyle);
                        if (de.Compatible)
                        {
                            if (GUI.Button(new Rect(cardPad + cardInnerW * 0.76f, dcy, cardInnerW * 0.24f, rowH),
                                isLoaded ? "已加载" : "加载", isLoaded ? _cachedActionMintStyle : bStyle))
                            {
                                OngekiSettings.ControllerDllEnabled = true;
                                OngekiSettings.SelectedControllerDll = de.FileName;
                                OngekiSettings.SaveToDisk(false);
                                bool ok = ControllerDllManager.LoadDriver(de.FullPath);
                                ShowToast(ok ? ("已加载: " + de.FileName) : ControllerDllManager.StatusText);
                            }
                        }
                        else
                        {
                            GUI.Label(new Rect(cardPad + cardInnerW * 0.76f, dcy, cardInnerW * 0.24f, rowH), "需C#/桥接", subLabelStyle);
                        }
                        dcy += rowH + 6f;
                    }
                }
                y += dllCardH + gap;

                float kbCardH = cardPad * 2f + rowH * 1.85f + KeySlotNames.Length * (rowH + 6f);
                DrawCardFrame(0, y, innerW, kbCardH, rowH, "键盘映射", cCyan);
                float cy = y + cardPad + rowH * 0.92f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.80f),
                    _rebindingSlot >= 0
                        ? ("请按新键【" + KeySlotNames[_rebindingSlot] + "】(ESC 取消)")
                        : "点击右侧按钮改键",
                    _rebindingSlot >= 0 ? _cachedSubTitleStyle : subLabelStyle);
                cy += rowH * 0.88f;

                for (int s = 0; s < KeySlotNames.Length; s++)
                {
                    if ((s & 1) == 0)
                        DrawSolidRect(new Rect(cardPad - 4f, cy - 2f, cardInnerW + 8f, rowH + 4f), new Color(1f, 1f, 1f, 0.03f));
                    GUI.Label(new Rect(cardPad, cy, cardInnerW * 0.56f, rowH), KeySlotNames[s], labelStyle);
                    bool active = (_rebindingSlot == s);
                    string kText = active ? "请按键..." : GetKeyBySlot(s).ToString();
                    if (GUI.Button(new Rect(cardPad + cardInnerW * 0.58f, cy, cardInnerW * 0.27f, rowH), kText,
                        active ? _cachedActionGoldStyle : bStyle))
                    {
                        _rebindingSlot = active ? -1 : s;
                    }
                    if (GUI.Button(new Rect(cardPad + cardInnerW * 0.87f, cy, cardInnerW * 0.13f, rowH), "清除", bStyle))
                    {
                        SetKeyBySlot(s, KeyCode.None);
                        OngekiSettings.SaveToDisk(false);
                    }
                    cy += rowH + 6f;
                }
                y += kbCardH + gap;

                float kmCardH = cardPad * 2f + rowH * 0.95f + rowH * 3.85f + gap * 3f;
                DrawCardFrame(0, y, innerW, kmCardH, rowH, "键盘与鼠标摇杆", cMint);
                cy = y + cardPad + rowH * 0.95f;
                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("键盘摇杆速度: {0:F1}x", OngekiSettings.KeyLeverSpeed),
                    (OngekiSettings.KeyLeverSpeed - 0.6f) / 4.4f,
                    delegate { OngekiSettings.KeyLeverSpeed = Mathf.Clamp(OngekiSettings.KeyLeverSpeed - 0.2f, 0.6f, 5.0f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.KeyLeverSpeed = Mathf.Clamp(OngekiSettings.KeyLeverSpeed + 0.2f, 0.6f, 5.0f); OngekiSettings.SaveToDisk(false); }) + gap;

                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "外接鼠标摇杆",
                    OngekiSettings.MouseLeverEnabled, OngekiSettings.MouseLeverEnabled ? "开启" : "关闭"))
                {
                    OngekiSettings.MouseLeverEnabled = !OngekiSettings.MouseLeverEnabled;
                    OngekiSettings.SaveToDisk(false);
                }
                cy += rowH + gap * 0.6f;

                string mStat = (_mouseEventCountCached > 0)
                    ? string.Format("鼠标信号: 已检测 ({0} 次{1})",
                        _mouseEventCountCached, _mouseCapturedCached ? " / 已捕获" : "")
                    : "鼠标信号: 等待移动...";
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.72f), mStat, subLabelStyle);
                cy += rowH * 0.75f + gap * 0.8f;

                if (GUI.Button(new Rect(cardPad, cy, cardInnerW * 0.48f, rowH), "恢复默认键位", _cachedCloseBtnStyle))
                {
                    OngekiSettings.ResetDefaultKeys();
                    OngekiSettings.SaveToDisk(false);
                    ShowToast("已恢复默认键位");
                }
            }
            else if (_settingsTab == 2)
            {
                // ---- TAB 2: TOUCH & LEVER FEEL ----
                // Card 1: Screen & Deck Mode
                float t1H = cardPad * 2f + rowH * 0.95f + rowH * 0.72f + 4f * (rowH + gap);
                DrawCardFrame(0, y, innerW, t1H, rowH, "画面与布局", cPink);
                float cy = y + cardPad + rowH * 0.95f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.72f), "屏幕方向", subLabelStyle);
                cy += rowH * 0.72f;
                float omW = (cardInnerW - 16f) / 3f;
                if (GUI.Button(new Rect(cardPad, cy, omW, rowH), "自动翻转",
                    OngekiSettings.AutoRotateMode ? _cachedActiveTabStyle : bStyle))
                {
                    OngekiSettings.AutoRotateMode = true;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast("已开启自动翻转");
                }
                if (GUI.Button(new Rect(cardPad + omW + 8f, cy, omW, rowH), "锁定横屏",
                    (!OngekiSettings.AutoRotateMode && OngekiSettings.LandscapeMode) ? _cachedActiveTabStyle : bStyle))
                {
                    OngekiSettings.AutoRotateMode = false;
                    OngekiSettings.LandscapeMode = true;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast("已锁定横屏");
                }
                if (GUI.Button(new Rect(cardPad + (omW + 8f) * 2f, cy, omW, rowH), "锁定竖屏",
                    (!OngekiSettings.AutoRotateMode && !OngekiSettings.LandscapeMode) ? _cachedActiveTabStyle : bStyle))
                {
                    OngekiSettings.AutoRotateMode = false;
                    OngekiSettings.LandscapeMode = false;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast("已锁定竖屏");
                }
                cy += rowH + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "侧键样式",
                    OngekiSettings.SideWallAboveKeys, OngekiSettings.SideWallAboveKeys ? "上置宽条" : "经典并排"))
                {
                    OngekiSettings.SideWallAboveKeys = !OngekiSettings.SideWallAboveKeys;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast(OngekiSettings.SideWallAboveKeys ? "已切换上置侧键" : "已切换经典并排");
                }
                cy += rowH + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "虚拟按键",
                    OngekiSettings.ShowTouchControls, OngekiSettings.ShowTouchControls ? "显示" : "隐藏"))
                {
                    OngekiSettings.ShowTouchControls = !OngekiSettings.ShowTouchControls;
                    OngekiSettings.SaveToDisk(false);
                }
                cy += rowH + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "两侧遮罩",
                    OngekiSettings.ShowPillarbox, OngekiSettings.ShowPillarbox ? "开启" : "关闭"))
                {
                    OngekiSettings.ShowPillarbox = !OngekiSettings.ShowPillarbox;
                    OngekiSettings.SaveToDisk(false);
                }
                y += t1H + gap;

                // Card 2: Lever Tuning
                float t2H = cardPad * 2f + rowH * 0.95f + 3f * (rowH + gap);
                DrawCardFrame(0, y, innerW, t2H, rowH, "摇杆调校", cCyan);
                cy = y + cardPad + rowH * 0.95f;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "摇杆模式",
                    OngekiSettings.LeverRelativeMode, OngekiSettings.LeverRelativeMode ? "相对滑动" : "绝对位置"))
                {
                    OngekiSettings.LeverRelativeMode = !OngekiSettings.LeverRelativeMode;
                    OngekiSettings.SaveToDisk(false);
                }
                cy += rowH + gap;
                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "方向反转",
                    OngekiSettings.LeverInvert, OngekiSettings.LeverInvert ? "反转" : "正常"))
                {
                    OngekiSettings.LeverInvert = !OngekiSettings.LeverInvert;
                    OngekiSettings.SaveToDisk(false);
                }
                cy += rowH + gap;
                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("灵敏度: {0:F2}x", OngekiSettings.LeverSensitivity),
                    (OngekiSettings.LeverSensitivity - 0.5f) / 2.0f,
                    delegate { OngekiSettings.LeverSensitivity = Mathf.Clamp(OngekiSettings.LeverSensitivity - 0.1f, 0.5f, 2.5f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.LeverSensitivity = Mathf.Clamp(OngekiSettings.LeverSensitivity + 0.1f, 0.5f, 2.5f); OngekiSettings.SaveToDisk(false); });
                y += t2H + gap;

                // Card 3: Pad & Safe Area Geometry
                float t3H = cardPad * 2f + rowH * 0.95f + 5f * (rowH + gap);
                DrawCardFrame(0, y, innerW, t3H, rowH, "按键与安全区", cMint);
                cy = y + cardPad + rowH * 0.95f;
                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("按键透明度: {0:F0}%", OngekiSettings.PadOpacity * 100f),
                    OngekiSettings.PadOpacity / 0.80f,
                    delegate { OngekiSettings.PadOpacity = Mathf.Clamp(OngekiSettings.PadOpacity - 0.05f, 0.0f, 0.80f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.PadOpacity = Mathf.Clamp(OngekiSettings.PadOpacity + 0.05f, 0.0f, 0.80f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("按键高度: {0:F0}%", OngekiSettings.PadHeight * 100f),
                    (OngekiSettings.PadHeight - 0.12f) / 0.14f,
                    delegate { OngekiSettings.PadHeight = Mathf.Clamp(OngekiSettings.PadHeight - 0.01f, 0.12f, 0.26f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.PadHeight = Mathf.Clamp(OngekiSettings.PadHeight + 0.01f, 0.12f, 0.26f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("摇杆高度: {0:F0}%", OngekiSettings.LeverHeight * 100f),
                    (OngekiSettings.LeverHeight - 0.05f) / 0.08f,
                    delegate { OngekiSettings.LeverHeight = Mathf.Clamp(OngekiSettings.LeverHeight - 0.01f, 0.05f, 0.13f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.LeverHeight = Mathf.Clamp(OngekiSettings.LeverHeight + 0.01f, 0.05f, 0.13f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("键缝重叠: {0:F1}%", OngekiSettings.KeyOverlapMargin * 100f),
                    OngekiSettings.KeyOverlapMargin / 0.035f,
                    delegate { OngekiSettings.KeyOverlapMargin = Mathf.Clamp(OngekiSettings.KeyOverlapMargin - 0.003f, 0.0f, 0.035f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.KeyOverlapMargin = Mathf.Clamp(OngekiSettings.KeyOverlapMargin + 0.003f, 0.0f, 0.035f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("顶部避让: {0:F1}%", OngekiSettings.TopSafeMargin * 100f),
                    OngekiSettings.TopSafeMargin / 0.06f,
                    delegate { OngekiSettings.TopSafeMargin = Mathf.Clamp(OngekiSettings.TopSafeMargin - 0.005f, 0.0f, 0.06f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.TopSafeMargin = Mathf.Clamp(OngekiSettings.TopSafeMargin + 0.005f, 0.0f, 0.06f); OngekiSettings.SaveToDisk(false); });
                y += t3H + gap;
            }
            else if (_settingsTab == 3)
            {
                // ---- TAB 3: AUDIO & SYSTEM ----
                // Card 1: Audio & Sync
                float a1H = cardPad * 2f + rowH * 0.95f + 4f * (rowH + gap);
                DrawCardFrame(0, y, innerW, a1H, rowH, "音频与延迟", cMint);
                float cy = y + cardPad + rowH * 0.95f;
                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("主音量: {0:F0}%", OngekiSettings.MasterVolume * 100f),
                    OngekiSettings.MasterVolume,
                    delegate { OngekiSettings.MasterVolume = Mathf.Clamp01(OngekiSettings.MasterVolume - 0.1f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.MasterVolume = Mathf.Clamp01(OngekiSettings.MasterVolume + 0.1f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("乐曲音量: {0:F0}%", OngekiSettings.BgmVolume * 100f),
                    OngekiSettings.BgmVolume,
                    delegate { OngekiSettings.BgmVolume = Mathf.Clamp01(OngekiSettings.BgmVolume - 0.1f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.BgmVolume = Mathf.Clamp01(OngekiSettings.BgmVolume + 0.1f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("音效语音: {0:F0}%", OngekiSettings.SfxVolume * 100f),
                    OngekiSettings.SfxVolume,
                    delegate { OngekiSettings.SfxVolume = Mathf.Clamp01(OngekiSettings.SfxVolume - 0.1f); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.SfxVolume = Mathf.Clamp01(OngekiSettings.SfxVolume + 0.1f); OngekiSettings.SaveToDisk(false); }) + gap;

                cy = DrawBarStepperRow(cardPad, cy, cardInnerW, rowH,
                    string.Format("音频偏移: {0:+#;-#;0} ms", OngekiSettings.AudioOffsetMs),
                    (OngekiSettings.AudioOffsetMs + 300f) / 600f,
                    delegate { OngekiSettings.AudioOffsetMs = Mathf.Clamp(OngekiSettings.AudioOffsetMs - 5, -300, 300); OngekiSettings.SaveToDisk(false); },
                    delegate { OngekiSettings.AudioOffsetMs = Mathf.Clamp(OngekiSettings.AudioOffsetMs + 5, -300, 300); OngekiSettings.SaveToDisk(false); });
                y += a1H + gap;

                // Card 2: Rendering & Performance Engine
                float a2H = cardPad * 2f + rowH * 0.95f + rowH * 0.78f + 2f * rowH + 8f + gap
                    + rowH * 0.78f + rowH + gap + rowH + gap + rowH + gap;
                DrawCardFrame(0, y, innerW, a2H, rowH, "画面与性能", cCyan);
                cy = y + cardPad + rowH * 0.95f;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.78f),
                    string.Format("分辨率 (当前 {0}x{1})", Screen.width, Screen.height),
                    subLabelStyle);
                cy += rowH * 0.78f;
                int[] resOpts = new int[] { 540, 720, 900, 1080, 1440, 0 };
                string[] resLabels = new string[] { "540p", "720p", "900p", "1080p", "1440p", "原生" };
                float rw = cardInnerW / 3.0f;
                for (int i = 0; i < 6; i++)
                {
                    int col = i % 3;
                    int row = i / 3;
                    float rx = cardPad + col * rw;
                    float ry = cy + row * (rowH + 8f);
                    bool sel = (OngekiSettings.RenderResolutionPreset == resOpts[i]);
                    if (GUI.Button(new Rect(rx, ry, rw - 8f, rowH), resLabels[i], sel ? _cachedActiveTabStyle : bStyle))
                    {
                        OngekiSettings.RenderResolutionPreset = resOpts[i];
                        OngekiSettings.SaveToDisk(false);
                        int tw, th;
                        OngekiSettings.ComputeTargetResolution(resOpts[i], out tw, out th);
                        ShowToast("分辨率: " + resLabels[i] + " (" + tw + "x" + th + ")");
                    }
                }
                cy += 2f * rowH + 8f + gap;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.78f), "画质预设", subLabelStyle);
                cy += rowH * 0.78f;
                string[] qLabels = new string[] { "性能", "均衡", "高画质" };
                float qw3 = cardInnerW / 3.0f;
                for (int qi = 0; qi < 3; qi++)
                {
                    bool sel = (OngekiSettings.GraphicsQuality == qi);
                    if (GUI.Button(new Rect(cardPad + qi * qw3, cy, qw3 - 8f, rowH), qLabels[qi], sel ? _cachedActiveTabStyle : bStyle))
                    {
                        OngekiSettings.GraphicsQuality = qi;
                        OngekiSettings.SaveToDisk(false);
                        ShowToast("画质: " + qLabels[qi]);
                    }
                }
                cy += rowH + gap;

                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "极速打歌 (隐藏背景)",
                    OngekiSettings.LiteBattleMode, OngekiSettings.LiteBattleMode ? "开启" : "关闭"))
                {
                    OngekiSettings.LiteBattleMode = !OngekiSettings.LiteBattleMode;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast(OngekiSettings.LiteBattleMode ? "已开启极速打歌" : "已恢复完整背景");
                }
                cy += rowH + gap;

                GUI.Label(new Rect(cardPad, cy, cardInnerW * 0.34f, rowH), "帧率上限", labelStyle);
                int[] fpsOpts = new int[] { 60, 90, 120, 0 };
                string[] fpsLabels = new string[] { "60", "90", "120", "不限" };
                float fw = (cardInnerW * 0.65f) / 4.0f;
                for (int i = 0; i < 4; i++)
                {
                    bool sel = (OngekiSettings.TargetFps == fpsOpts[i]);
                    if (GUI.Button(new Rect(cardPad + cardInnerW * 0.35f + i * fw, cy, fw - 6f, rowH), fpsLabels[i], sel ? _cachedActiveTabStyle : bStyle))
                    {
                        OngekiSettings.TargetFps = fpsOpts[i];
                        OngekiSettings.SaveToDisk(false);
                    }
                }
                y += a2H + gap;

                // Card 3: Arcade System & Diagnostics
                float a3H = cardPad * 2f + rowH * 0.95f + rowH + rowH * 0.85f + gap;
                DrawCardFrame(0, y, innerW, a3H, rowH, "维护与日志", cGold);
                cy = y + cardPad + rowH * 0.95f;
                float qw = cardInnerW / 3.0f;
                if (GUI.Button(new Rect(cardPad, cy, qw - 8f, rowH), "TEST 菜单", bStyle))
                {
                    PulseButton(ID_TEST, 0.15f);
                    _showSettings = false;
                }
                if (GUI.Button(new Rect(cardPad + qw, cy, qw - 8f, rowH), "SERVICE 投币", bStyle))
                {
                    PulseButton(ID_SERVICE, 0.15f);
                    _showSettings = false;
                }
                if (GUI.Button(new Rect(cardPad + qw * 2, cy, qw - 4f, rowH), _showDebugLog ? "隐藏日志" : "调试日志",
                    _showDebugLog ? _cachedActiveTabStyle : bStyle))
                {
                    _showDebugLog = !_showDebugLog;
                    _showSettings = false;
                }
                cy += rowH + gap * 0.6f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.85f),
                    "配置: " + OngekiSettings.SettingsPath + "  ·  " + AudioSettings.outputSampleRate + " Hz",
                    subLabelStyle);
            }
            else if (_settingsTab == 4)
            {
                // ---- TAB 4: OPTION EXPANSION PACKS & MOD LOADER ----
                if (string.IsNullOrEmpty(_optionSummaryCache))
                {
                    int pc, mc;
                    _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                }

                if (GUI.Button(new Rect(0, y, innerW, rowH * 1.15f), "打开资源导入向导", _cachedCloseBtnStyle))
                {
                    OpenAndroidSetupWizard();
                }
                y += rowH * 1.15f + gap;

                // Card 1: Option Expansion Packs
                float oCardH = cardPad * 2f + rowH * 0.95f + rowH * 1.15f + rowH + rowH * 0.72f + rowH + rowH + rowH + gap * 4.2f;
                DrawCardFrame(0, y, innerW, oCardH, rowH, "Option 扩展曲包", cCyan);
                float cy = y + cardPad + rowH * 0.95f;
                GUI.Box(new Rect(cardPad, cy, cardInnerW, rowH * 1.15f), GUIContent.none, _cachedStatusBadgeStyle);
                GUI.Label(new Rect(cardPad + 14f, cy, cardInnerW - 28f, rowH * 1.15f), _optionSummaryCache, labelStyle);
                cy += rowH * 1.15f + gap;

                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "启用 Option 曲包",
                    OngekiSettings.OptionEnabled, OngekiSettings.OptionEnabled ? "开启" : "关闭"))
                {
                    OngekiSettings.OptionEnabled = !OngekiSettings.OptionEnabled;
                    OngekiSettings.SaveToDisk(false);
                    int pc, mc;
                    _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                    ShowToast("已保存，重启后生效");
                }
                cy += rowH + gap;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.72f), "Option 目录 (留空默认)", subLabelStyle);
                cy += rowH * 0.72f;
                OngekiSettings.OptionDirPath = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.OptionDirPath ?? "", fieldStyle);
                cy += rowH + gap * 0.75f;

                float halfW = (cardInnerW - 12f) * 0.5f;
                if (GUI.Button(new Rect(cardPad, cy, halfW, rowH), "重新扫描", _cachedActionCyanStyle))
                {
                    OngekiSettings.SaveToDisk(false);
                    int pc, mc;
                    _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                    ShowToast(_optionSummaryCache);
                }
                if (GUI.Button(new Rect(cardPad + halfW + 12f, cy, halfW, rowH), "恢复默认", bStyle))
                {
                    OngekiSettings.OptionDirPath = "";
                    OngekiSettings.SaveToDisk(false);
                    int pc, mc;
                    _optionSummaryCache = OngekiSettings.ScanOptionSummary(out pc, out mc);
                    ShowToast("已恢复默认路径");
                }
                cy += rowH + gap;

                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "跳过缓存强制重扫",
                    OngekiSettings.BypassDataCache, OngekiSettings.BypassDataCache ? "开启" : "关闭"))
                {
                    OngekiSettings.BypassDataCache = !OngekiSettings.BypassDataCache;
                    OngekiSettings.SaveToDisk(false);
                    ShowToast("已保存，重启后生效");
                }
                y += oCardH + gap;

                // Card 2: Mod Loader
                float modListH = (ModLoader.Entries.Count == 0) ? (rowH * 1.05f) : (ModLoader.Entries.Count * (rowH + gap * 0.6f));
                float mCardH = cardPad * 2f + rowH * 0.95f + rowH * 1.15f + rowH + rowH * 0.72f + rowH + rowH + modListH + gap * 3.8f;
                DrawCardFrame(0, y, innerW, mCardH, rowH, "Mod 加载器", cMint);
                cy = y + cardPad + rowH * 0.95f;
                GUI.Box(new Rect(cardPad, cy, cardInnerW, rowH * 1.15f), GUIContent.none, _cachedStatusBadgeStyle);
                GUI.Label(new Rect(cardPad + 14f, cy, cardInnerW - 28f, rowH * 1.15f),
                    string.Format("已启用 {0} / 共 {1} 个", ModLoader.EnabledCount, ModLoader.Entries.Count),
                    labelStyle);
                cy += rowH * 1.15f + gap;

                if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, "启用 Mod",
                    OngekiSettings.ModsEnabled, OngekiSettings.ModsEnabled ? "开启" : "关闭"))
                {
                    OngekiSettings.ModsEnabled = !OngekiSettings.ModsEnabled;
                    OngekiSettings.SaveToDisk(false);
                    ModLoader.ScanMods(false);
                    ShowToast("已保存，重启后生效");
                }
                cy += rowH + gap;

                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.72f), "Mod 目录 (留空默认)", subLabelStyle);
                cy += rowH * 0.72f;
                OngekiSettings.ModsDirPath = GUI.TextField(new Rect(cardPad, cy, cardInnerW, rowH), OngekiSettings.ModsDirPath ?? "", fieldStyle);
                cy += rowH + gap * 0.75f;

                if (GUI.Button(new Rect(cardPad, cy, halfW, rowH), "刷新列表", _cachedActionMintStyle))
                {
                    OngekiSettings.SaveToDisk(false);
                    ModLoader.ScanMods(false);
                    ShowToast(string.Format("发现 {0} 个 Mod", ModLoader.Entries.Count));
                }
                if (GUI.Button(new Rect(cardPad + halfW + 12f, cy, halfW, rowH), "创建示例目录", bStyle))
                {
                    string res = ModLoader.CreateExampleLayout();
                    ModLoader.ScanMods(false);
                    ShowToast(res);
                }
                cy += rowH + gap;

                if (ModLoader.Entries.Count == 0)
                {
                    GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 1.0f),
                        "暂无 Mod，放入 " + OngekiSettings.GetEffectiveModsDir() + " 后重启生效。",
                        subLabelStyle);
                }
                else
                {
                    for (int mi = 0; mi < ModLoader.Entries.Count; mi++)
                    {
                        ModLoader.ModEntry me = ModLoader.Entries[mi];
                        string rowText = string.Format("[{0}] {1}  ({2})", me.Kind, me.Id, me.Status);
                        if (DrawToggleRow(cardPad, cy, cardInnerW, rowH, rowText, me.Enabled, me.Enabled ? "已启用" : "已禁用"))
                        {
                            bool nextDisabled = me.Enabled;
                            OngekiSettings.SetModDisabled(me.Id, nextDisabled);
                            OngekiSettings.SaveToDisk(false);
                            ModLoader.ScanMods(false);
                            ShowToast((nextDisabled ? "已禁用 " : "已启用 ") + me.Id + " (重启生效)");
                        }
                        cy += rowH + gap * 0.6f;
                    }
                }
            }
            else if (_settingsTab == 5)
            {
                // ---- TAB 5: ABOUT / DISCLAIMER / OPEN-SOURCE CREDITS ----
                // Card 1: App & Links
                float ab1H = cardPad * 2f + rowH * 0.95f + rowH * 1.05f + 3f * rowH + gap * 2.9f;
                DrawCardFrame(0, y, innerW, ab1H, rowH, "关于 AkariDX", cCyan);
                float cy = y + cardPad + rowH * 0.95f;
                GUI.Box(new Rect(cardPad, cy, cardInnerW, rowH * 1.05f), GUIContent.none, _cachedStatusBadgeStyle);
                GUI.Label(new Rect(cardPad + 14f, cy, cardInnerW - 28f, rowH * 1.05f),
                    "AkariDX · Android Ver.1.50 (测试版) · @Roxycrhhh", labelStyle);
                cy += rowH * 1.05f + gap * 0.8f;

                if (GUI.Button(new Rect(cardPad, cy, cardInnerW, rowH), "B站动态反馈 · 遇到问题点此反馈 ›", _cachedCloseBtnStyle))
                {
                    Application.OpenURL("https://space.bilibili.com/675277794/dynamic");
                    ShowToast("正在打开 B站动态...");
                }
                cy += rowH + gap * 0.7f;

                if (GUI.Button(new Rect(cardPad, cy, cardInnerW, rowH), "B站主页 · @Roxycrhhh (675277794) ›", _cachedActionMintStyle))
                {
                    Application.OpenURL("https://space.bilibili.com/675277794");
                    ShowToast("正在打开 B站主页...");
                }
                cy += rowH + gap * 0.7f;

                if (GUI.Button(new Rect(cardPad, cy, cardInnerW, rowH), "GitHub 开源仓库 · github.com/crhhhhhh/AkariDX ›", _cachedActionCyanStyle))
                {
                    Application.OpenURL("https://github.com/crhhhhhh/AkariDX");
                    ShowToast("正在打开 GitHub 仓库...");
                }
                y += ab1H + gap;

                // Card 2: Disclaimer
                string disclaimerText =
                    "本软件为开源移植兼容层工具，仅供技术学习与交流。\n" +
                    "本软件不提供任何游戏本体、曲库、谱面或官方素材，请使用合法获取的自备 PC 端资源。\n" +
                    "严禁将本软件及衍生构建用于任何商业或盈利用途。";
                float discTextH = Mathf.Max(rowH * 2.2f, subLabelStyle.CalcHeight(new GUIContent(disclaimerText), cardInnerW) + 12f);
                float ab2H = cardPad * 2f + rowH * 0.95f + discTextH + 6f;
                DrawCardFrame(0, y, innerW, ab2H, rowH, "免责声明", cGold);
                cy = y + cardPad + rowH * 0.95f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, discTextH), disclaimerText, subLabelStyle);
                y += ab2H + gap;

                // Card 3: Open-Source Acknowledgements
                string[,] ossItems = new string[,] {
                    { "VGAudio (MIT)", "HCA / ADX 纯 C# 音频解码参考" },
                    { "Mono.Cecil (MIT)", "IL 字节码注入与程序集补丁" },
                    { "UnityPy (MIT)", "Unity 资产与着色器离线转换" },
                    { "MonoMod (MIT)", "兼容补丁与 Mod 运行时支持" },
                    { "LZ4 (BSD)", "资产包压缩与解压" },
                    { "ZXing.Net (Apache-2.0)", "刷卡二维码生成支持" }
                };
                int ossCount = ossItems.GetLength(0);
                float ossRowH = rowH * 0.92f;
                float ab3H = cardPad * 2f + rowH * 0.95f + ossCount * (ossRowH + 4f) + rowH * 0.9f + gap * 0.8f;
                DrawCardFrame(0, y, innerW, ab3H, rowH, "开源致谢", cMint);
                cy = y + cardPad + rowH * 0.95f;
                for (int oi = 0; oi < ossCount; oi++)
                {
                    if ((oi & 1) == 0)
                        DrawSolidRect(new Rect(cardPad - 4f, cy - 2f, cardInnerW + 8f, ossRowH + 2f), new Color(1f, 1f, 1f, 0.03f));
                    GUI.Label(new Rect(cardPad, cy, cardInnerW * 0.42f, ossRowH), ossItems[oi, 0], labelStyle);
                    GUI.Label(new Rect(cardPad + cardInnerW * 0.43f, cy, cardInnerW * 0.57f, ossRowH), ossItems[oi, 1], subLabelStyle);
                    cy += ossRowH + 4f;
                }
                cy += gap * 0.4f;
                GUI.Label(new Rect(cardPad, cy, cardInnerW, rowH * 0.85f),
                    "感谢以上所有开源项目与社区贡献者。", subLabelStyle);
                y += ab3H + gap;
            }

            GUI.EndScrollView();

            // Sleek floating neon-cyan scroll indicator pill on the right edge (replaces ugly Unity desktop scrollbar!)
            if (_scrollMaxY > 4f && totalH > viewRect.height)
            {
                float barX = viewRect.xMax - 8f;
                float trackH = viewRect.height - 12f;
                float thumbH = Mathf.Clamp(trackH * (viewRect.height / totalH), 36f, trackH * 0.85f);
                float frac = Mathf.Clamp01(_settingsScroll.y / _scrollMaxY);
                float thumbY = viewRect.y + 6f + frac * (trackH - thumbH);
                DrawSolidRect(new Rect(barX + 1f, viewRect.y + 6f, 4f, trackH), new Color(0.20f, 0.45f, 0.70f, 0.18f));
                GUI.DrawTexture(new Rect(barX, thumbY, 6f, thumbH), _texScrollThumb);
            }
        }

        private void DrawBetaNoticeModal(float w, float h)
        {
            DrawSolidRect(new Rect(0, 0, w, h), new Color(0.01f, 0.03f, 0.08f, 0.84f));

            bool isLand = w > h;
            float minDim = Mathf.Min(w, h);
            int baseFont = Mathf.Max(13, (int)(minDim * (isLand ? 0.025f : 0.023f)));
            float rowH = baseFont * 2.15f;
            float pad = 22f;
            float gap = 14f;

            float cardW = isLand ? Mathf.Clamp(w * 0.54f, 520f, 960f) : Mathf.Clamp(w * 0.88f, 320f, 860f);
            float innerW = cardW - pad * 2f;

            string body =
                "AkariDX 当前处于测试阶段，部分机型或功能可能存在异常。\n" +
                "如遇到闪退、卡顿、刷卡异常或适配问题，欢迎前往 B 站动态反馈！";
            float bodyH = Mathf.Max(rowH * 1.9f, _cachedLabelStyle.CalcHeight(new GUIContent(body), innerW) + 14f);

            float hdrH = baseFont * 2.4f;
            float btnBlockH = isLand ? (rowH * 1.15f) : (rowH * 2.25f + gap * 0.65f);
            float cardH = pad * 2f + hdrH + 14f + bodyH + gap + rowH + gap + btnBlockH;
            float cardX = (w - cardW) * 0.5f;
            float cardY = (h - cardH) * 0.5f;

            GUI.Box(new Rect(cardX, cardY, cardW, cardH), GUIContent.none, _cachedPanelCardStyle);

            float cy = cardY + pad;
            if (_texSparkle != null)
                GUI.DrawTexture(new Rect(cardX + pad, cy + hdrH * 0.16f, baseFont * 0.95f, baseFont * 0.95f), _texSparkle);
            _cachedSectionTitleStyle.normal.textColor = new Color(1.00f, 0.84f, 0.24f, 1f);
            GUI.Label(new Rect(cardX + pad + baseFont * 1.25f, cy, innerW - baseFont * 1.3f, hdrH * 0.60f),
                "测试阶段提示", _cachedSectionTitleStyle);
            GUI.Label(new Rect(cardX + pad + baseFont * 1.25f, cy + hdrH * 0.56f, innerW - baseFont * 1.3f, hdrH * 0.44f),
                "AkariDX · Android Beta", _cachedSubLabelStyle);
            GUI.DrawTexture(new Rect(cardX + pad, cy + hdrH + 4f, innerW, 3f), _texHeaderGrad);
            cy += hdrH + 16f;

            GUI.Label(new Rect(cardX + pad, cy, innerW, bodyH), body, _cachedLabelStyle);
            cy += bodyH + gap;

            if (DrawToggleRow(cardX + pad, cy, innerW, rowH, "下次不再自动弹出",
                _betaDontShowAgain, _betaDontShowAgain ? "不再提示" : "每次提示"))
            {
                _betaDontShowAgain = !_betaDontShowAgain;
            }
            cy += rowH + gap;

            if (isLand)
            {
                float halfW = (innerW - 12f) * 0.5f;
                if (GUI.Button(new Rect(cardX + pad, cy, halfW, rowH * 1.15f), "前往 B 站动态反馈 ›", _cachedCloseBtnStyle))
                {
                    Application.OpenURL("https://space.bilibili.com/675277794/dynamic");
                }
                if (GUI.Button(new Rect(cardX + pad + halfW + 12f, cy, halfW, rowH * 1.15f), "进入游戏", _cachedActionCyanStyle))
                {
                    if (_betaDontShowAgain)
                    {
                        OngekiSettings.BetaNoticeDismissed = true;
                        OngekiSettings.SaveToDisk(false);
                    }
                    _showBetaNotice = false;
                }
            }
            else
            {
                if (GUI.Button(new Rect(cardX + pad, cy, innerW, rowH * 1.10f), "前往 B 站动态反馈 ›", _cachedCloseBtnStyle))
                {
                    Application.OpenURL("https://space.bilibili.com/675277794/dynamic");
                }
                cy += rowH * 1.10f + gap * 0.65f;
                if (GUI.Button(new Rect(cardX + pad, cy, innerW, rowH * 1.10f), "进入游戏", _cachedActionCyanStyle))
                {
                    if (_betaDontShowAgain)
                    {
                        OngekiSettings.BetaNoticeDismissed = true;
                        OngekiSettings.SaveToDisk(false);
                    }
                    _showBetaNotice = false;
                }
            }
        }

        private void DrawCardFrame(float x, float y, float w, float h, float rowH, string title, Color accentCol)
        {
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _cachedSectionCardStyle);
            float hdrH = rowH * 0.82f;
            float hdrY = y + 10f;
            // Vibrant ONGEKI Re:Fresh colored vertical accent strip + crisp 1:1 sparkle star
            DrawSolidRect(new Rect(x + 4f, hdrY + hdrH * 0.18f, 5f, hdrH * 0.64f), accentCol);
            float stSz = Mathf.Clamp(hdrH * 0.44f, 14f, 26f);
            Color prevC = GUI.color;
            GUI.color = accentCol;
            GUI.DrawTexture(new Rect(x + 16f, hdrY + (hdrH - stSz) * 0.5f, stSz, stSz), _texSparkle);
            GUI.color = prevC;
            _cachedSectionTitleStyle.normal.textColor = accentCol;
            GUI.Label(new Rect(x + 22f + stSz, hdrY, w - 36f - stSz, hdrH), title, _cachedSectionTitleStyle);
            // Hairline separator below card title
            DrawSolidRect(new Rect(x + 14f, hdrY + hdrH + 2f, w - 28f, 1.5f), new Color(accentCol.r, accentCol.g, accentCol.b, 0.20f));
        }

        private bool DrawToggleRow(float x, float y, float w, float rowH, string title, bool value, string stateTag)
        {
            float swH = Mathf.Min(rowH * 0.78f, 44f);
            float swW = swH * 2.15f;
            float tagW = Mathf.Clamp(w * 0.22f, 70f, 180f);
            GUI.Label(new Rect(x, y, w - swW - tagW - 14f, rowH), title, _cachedLabelStyle);

            _cachedSwitchSubStyle.normal.textColor = value
                ? new Color(0.32f, 0.96f, 0.86f, 1f)
                : new Color(0.58f, 0.68f, 0.80f, 1f);
            GUI.Label(new Rect(x + w - swW - tagW - 10f, y, tagW, rowH), stateTag, _cachedSwitchSubStyle);

            Rect swRect = new Rect(x + w - swW, y + (rowH - swH) * 0.5f, swW, swH);
            GUI.DrawTexture(swRect, value ? _texSwitchOn : _texSwitchOff);
            // Invisible full right-side hit target for comfortable mobile thumb tapping
            Rect hitRect = new Rect(x + w - swW - tagW - 10f, y, swW + tagW + 10f, rowH);
            return GUI.Button(hitRect, GUIContent.none, GUIStyle.none);
        }

        private float DrawBarStepperRow(float x, float y, float w, float rowH, string title, float norm01,
            StepAction onMinus, StepAction onPlus)
        {
            float btnW = Mathf.Clamp(w * 0.11f, 48f, 108f);
            float barW = Mathf.Clamp(w * 0.20f, 72f, 220f);
            float rightW = btnW * 2f + barW + 18f;
            GUI.Label(new Rect(x, y, w - rightW - 8f, rowH), title, _cachedLabelStyle);

            float rx = x + w - rightW;
            if (GUI.Button(new Rect(rx, y + 2f, btnW, rowH - 4f), "−", _cachedModalBtnStyle)) onMinus();

            float barH = Mathf.Clamp(rowH * 0.30f, 10f, 18f);
            Rect barRect = new Rect(rx + btnW + 9f, y + (rowH - barH) * 0.5f, barW, barH);
            GUI.DrawTexture(barRect, _texBarTrack);
            float fillW = Mathf.Clamp01(norm01) * barW;
            if (fillW > 3f)
            {
                GUI.DrawTexture(new Rect(barRect.x, barRect.y, fillW, barH), _texBarFill);
            }

            if (GUI.Button(new Rect(rx + btnW + barW + 18f, y + 2f, btnW, rowH - 4f), "+", _cachedModalBtnStyle)) onPlus();
            return y + rowH;
        }

        private void OpenAndroidSetupWizard()
        {
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject intent = new AndroidJavaObject("android.content.Intent"))
                {
                    intent.Call<AndroidJavaObject>("setClassName", act, "com.AkariDX.SetupActivity");
                    intent.Call<AndroidJavaObject>("putExtra", "force_setup", true);
                    act.Call("startActivity", intent);
                }
            }
            catch (Exception ex)
            {
                ShowToast("打开资源导入向导失败: " + ex.Message);
            }
        }

        private delegate void StepAction();
    }
}

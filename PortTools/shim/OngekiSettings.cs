using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Persistent user settings for OngekiDX Android:
    ///   - ALL.Net server host, AimeDB host, Keychip ID, Board ID, Aime 20-digit access code
    ///   - Offline mode toggle (instant Guest play vs live ALL.Net/AimeDB)
    ///   - Full custom external keyboard bindings (8 game buttons + 5 system keys + keyboard lever)
    ///   - Touch controls feel (absolute vs relative lever, sensitivity, invert, opacity, height, pillarbox)
    ///   - Audio (master/BGM/SFX volumes, audio offset ms) & target FPS
    /// Stored in /sdcard/OngekiDX/ongeki_settings.ini and synced to segatools.ini + DEVICE/aime.txt.
    /// </summary>
    public static class OngekiSettings
    {
        private static bool _loaded = false;

        // ---- Network & Machine (safe placeholders; auto-loaded from /sdcard/OngekiDX/segatools.ini & DEVICE/aime.txt) ----
        public static string AllnetHost = "localhost";
        public static string AimeDbHost = "";
        public static string KeychipId = "A63E-01A99999999";
        public static string BoardId = "A63E-01A99999999";
        public static string AimeAccessCode = "00000000000000000000";
        public static bool ForceOffline = false;
        public static bool NfcAimeEnabled = true;

        // ---- Audio ----
        public static float MasterVolume = 1.0f;
        public static float BgmVolume = 1.0f;
        public static float SfxVolume = 0.85f;
        public static int AudioOffsetMs = 0; // -150 .. +150 ms

        // ---- Touch & Lever ----
        public static bool ShowTouchControls = true;
        public static bool ShowPillarbox = true;
        public static bool LeverRelativeMode = false; // false = absolute track, true = relative drag
        public static bool LeverInvert = false;
        public static float LeverSensitivity = 1.0f;  // 0.5 .. 2.5
        public static float PadOpacity = 0.22f;       // 0.0 .. 0.80
        public static float PadHeight = 0.18f;        // 0.12 .. 0.24
        public static float LeverHeight = 0.08f;      // 0.05 .. 0.13
        public static float KeyOverlapMargin = 0.018f; // 0.000 .. 0.035 (seam overlap -> press between 2 keys triggers BOTH!)
        public static float TopSafeMargin = 0.00f;    // 0.00 .. 0.06 (for notch / punch-hole phones)
        public static bool MouseLeverEnabled = true;

        // ---- System ----
        public static int TargetFps = 60; // 60 (matches Ongeki 60Hz NotesManager chart pacing!), 90, 120, 0 (unlimited)
        // Graphics quality preset: 0=Performance (fastest), 1=Balanced (default, 60fps locked), 2=High (shadows+postfx)
        public static int GraphicsQuality = 1;
        // Render resolution preset (short-edge width in px): 540, 720, 900, 1080 (default), 1440, 0 (native)
        public static int RenderResolutionPreset = 1080;
        // Lite Battle Mode (CPU offload for 64-bit-only Tango phones like Snapdragon 8 Elite):
        // hides additive 3D stage scenery & 3D character skinning during 33_PlayMusic while keeping notes/lanes/HUD 100% intact.
        public static bool LiteBattleMode = false;
        // Screen orientation: AutoRotateMode=true follows device rotation seamlessly between Landscape & Portrait (default ON);
        // when AutoRotateMode=false, LandscapeMode locks Landscape (true) or Portrait (false).
        public static bool AutoRotateMode = true;
        public static bool LandscapeMode = true;
        // Key layout: true = LW/RW wide horizontal bars above 3 wider RGB keys; false = classic 4-key single row (LW+L1..L3 / R1..R3+RW)
        public static bool SideWallAboveKeys = true;
        // Option expansion packs (A001..A900 + custom packs)
        public static bool OptionEnabled = true;
        public static string OptionDirPath = ""; // Empty = default <RootPath>/option
        public static bool BypassDataCache = false; // Enable when adding new custom charts/options not in data_cache.bin
        // Community Mod Loader (DLL plugins, AssetBundle/Audio overrides, custom chart packs)
        public static bool ModsEnabled = true;
        public static string ModsDirPath = ""; // Empty = default <RootPath>/mods
        public static string DisabledMods = ""; // Pipe-separated disabled mod IDs
        // External Arcade Controller Driver DLL (managed C# mu3io.dll or Android ARMv7 .so)
        public static bool ControllerDllEnabled = true;
        public static string ControllerDllDirPath = ""; // Empty = default <RootPath>/controllers
        public static string SelectedControllerDll = ""; // Preferred driver filename
        public static bool RootHidEnabled = false; // Optional Root evdev direct reader for Boot-HID KB+Mouse controllers (Yuancon Lite)
        public static bool BetaNoticeDismissed = false;
        private static int _nativeScreenW = 0;
        private static int _nativeScreenH = 0;

        public static int NativeScreenW { get { return _nativeScreenW > 0 ? _nativeScreenW : Screen.width; } }
        public static int NativeScreenH { get { return _nativeScreenH > 0 ? _nativeScreenH : Screen.height; } }

        // ---- External Keyboard Bindings ----
        public static KeyCode KeyLeftWall  = KeyCode.A;
        public static KeyCode KeyLeft1     = KeyCode.S;
        public static KeyCode KeyLeft2     = KeyCode.D;
        public static KeyCode KeyLeft3     = KeyCode.F;
        public static KeyCode KeyRight1    = KeyCode.J;
        public static KeyCode KeyRight2    = KeyCode.K;
        public static KeyCode KeyRight3    = KeyCode.L;
        public static KeyCode KeyRightWall = KeyCode.Semicolon;
        public static KeyCode KeyLeftMenu  = KeyCode.Q;
        public static KeyCode KeyRightMenu = KeyCode.P;
        public static KeyCode KeyTest      = KeyCode.F1;
        public static KeyCode KeyService   = KeyCode.F2;
        public static KeyCode KeyAime      = KeyCode.Return;
        public static KeyCode KeyLeverLeft   = KeyCode.LeftArrow;
        public static KeyCode KeyLeverRight  = KeyCode.RightArrow;
        public static KeyCode KeyLeverCenter = KeyCode.Space;
        public static float KeyLeverSpeed = 2.4f; // units/sec across -1..+1

        public static string SettingsPath
        {
            get { return PathRedirect.RootPath + "/ongeki_settings.ini"; }
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;

            // Seed defaults from existing segatools.ini and DEVICE/aime.txt first
            ReadFromSegatoolsAndAime();
            // Then override with ongeki_settings.ini if present
            LoadFromDisk();
            ApplyRuntimeSettings();
        }

        private static void ReadFromSegatoolsAndAime()
        {
            try
            {
                string iniPath = PathRedirect.RootPath + "/segatools.ini";
                if (File.Exists(iniPath))
                {
                    string section = "";
                    string[] lines = File.ReadAllLines(iniPath);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i].Trim();
                        if (ln.Length == 0 || ln[0] == ';' || ln[0] == '#') continue;
                        if (ln[0] == '[' && ln[ln.Length - 1] == ']')
                        {
                            section = ln.Substring(1, ln.Length - 2).Trim().ToLowerInvariant();
                            continue;
                        }
                        int eq = ln.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = ln.Substring(0, eq).Trim().ToLowerInvariant();
                        string v = ln.Substring(eq + 1).Trim();
                        if (section == "dns" && k == "default" && !string.IsNullOrEmpty(v)) AllnetHost = v;
                        else if (section == "dns" && k == "aimedb" && !string.IsNullOrEmpty(v)) AimeDbHost = v;
                        else if (section == "keychip" && k == "id" && !string.IsNullOrEmpty(v)) KeychipId = v;
                        else if (section == "keychip" && k == "board" && !string.IsNullOrEmpty(v)) BoardId = v;
                    }
                }
            }
            catch { }

            try
            {
                string aimePath = PathRedirect.RootPath + "/DEVICE/aime.txt";
                if (File.Exists(aimePath))
                {
                    string raw = File.ReadAllText(aimePath).Trim();
                    string digits = OnlyDigits(raw);
                    if (digits.Length >= 16) AimeAccessCode = digits.PadRight(20, '0').Substring(0, 20);
                }
            }
            catch { }
        }

        public static string OnlyDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
                if (s[i] >= '0' && s[i] <= '9') sb.Append(s[i]);
            return sb.ToString();
        }

        public static string GenerateRandomAimeCode()
        {
            System.Random rng = new System.Random(Environment.TickCount ^ (int)(Time.realtimeSinceStartup * 10000f));
            StringBuilder sb = new StringBuilder(20);
            sb.Append('5'); // Standard 20-digit Aime code prefix
            for (int i = 1; i < 20; i++) sb.Append((char)('0' + rng.Next(0, 10)));
            return sb.ToString();
        }

        private static float ParseFloat(string s, float def)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static bool ParseBool(string s, bool def)
        {
            if (string.IsNullOrEmpty(s)) return def;
            string l = s.Trim().ToLowerInvariant();
            if (l == "1" || l == "true" || l == "yes" || l == "on") return true;
            if (l == "0" || l == "false" || l == "no" || l == "off") return false;
            return def;
        }

        private static KeyCode ParseKey(string s, KeyCode def)
        {
            if (string.IsNullOrEmpty(s)) return def;
            try { return (KeyCode)Enum.Parse(typeof(KeyCode), s.Trim(), true); }
            catch { return def; }
        }

        public static void LoadFromDisk()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                string[] lines = File.ReadAllLines(SettingsPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.Length == 0 || ln[0] == '#' || ln[0] == ';' || ln[0] == '[') continue;
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = ln.Substring(0, eq).Trim();
                    string v = ln.Substring(eq + 1).Trim();

                    if (k == "AllnetHost") AllnetHost = v;
                    else if (k == "AimeDbHost") AimeDbHost = v;
                    else if (k == "KeychipId") KeychipId = v;
                    else if (k == "BoardId") BoardId = v;
                    else if (k == "AimeAccessCode") { string d = OnlyDigits(v); if (d.Length > 0) AimeAccessCode = d; }
                    else if (k == "ForceOffline") ForceOffline = ParseBool(v, ForceOffline);
                    else if (k == "NfcAimeEnabled") NfcAimeEnabled = ParseBool(v, NfcAimeEnabled);
                    else if (k == "MasterVolume") MasterVolume = Mathf.Clamp01(ParseFloat(v, MasterVolume));
                    else if (k == "BgmVolume") BgmVolume = Mathf.Clamp01(ParseFloat(v, BgmVolume));
                    else if (k == "SfxVolume") SfxVolume = Mathf.Clamp01(ParseFloat(v, SfxVolume));
                    else if (k == "AudioOffsetMs") AudioOffsetMs = Mathf.Clamp(ParseInt(v, AudioOffsetMs), -300, 300);
                    else if (k == "ShowTouchControls") ShowTouchControls = ParseBool(v, ShowTouchControls);
                    else if (k == "ShowPillarbox") ShowPillarbox = ParseBool(v, ShowPillarbox);
                    else if (k == "LeverRelativeMode") LeverRelativeMode = ParseBool(v, LeverRelativeMode);
                    else if (k == "LeverInvert") LeverInvert = ParseBool(v, LeverInvert);
                    else if (k == "LeverSensitivity") LeverSensitivity = Mathf.Clamp(ParseFloat(v, LeverSensitivity), 0.4f, 3.0f);
                    else if (k == "PadOpacity") PadOpacity = Mathf.Clamp(ParseFloat(v, PadOpacity), 0.0f, 0.85f);
                    else if (k == "PadHeight") PadHeight = Mathf.Clamp(ParseFloat(v, PadHeight), 0.10f, 0.28f);
                    else if (k == "LeverHeight") LeverHeight = Mathf.Clamp(ParseFloat(v, LeverHeight), 0.05f, 0.14f);
                    else if (k == "KeyOverlapMargin") KeyOverlapMargin = Mathf.Clamp(ParseFloat(v, KeyOverlapMargin), 0.0f, 0.035f);
                    else if (k == "TopSafeMargin") TopSafeMargin = Mathf.Clamp(ParseFloat(v, TopSafeMargin), 0.0f, 0.06f);
                    else if (k == "MouseLeverEnabled") MouseLeverEnabled = ParseBool(v, MouseLeverEnabled);
                    else if (k == "TargetFps") TargetFps = ParseInt(v, TargetFps);
                    else if (k == "GraphicsQuality") GraphicsQuality = Mathf.Clamp(ParseInt(v, GraphicsQuality), 0, 2);
                    else if (k == "RenderResolutionPreset") RenderResolutionPreset = SanitizeResPreset(ParseInt(v, RenderResolutionPreset));
                    else if (k == "LiteBattleMode") LiteBattleMode = ParseBool(v, LiteBattleMode);
                    else if (k == "AutoRotateMode") AutoRotateMode = ParseBool(v, AutoRotateMode);
                    else if (k == "LandscapeMode") LandscapeMode = ParseBool(v, LandscapeMode);
                    else if (k == "SideWallAboveKeys") SideWallAboveKeys = ParseBool(v, SideWallAboveKeys);
                    else if (k == "Use1080pRender") RenderResolutionPreset = ParseBool(v, true) ? 1080 : 0;
                    else if (k == "OptionEnabled") OptionEnabled = ParseBool(v, OptionEnabled);
                    else if (k == "OptionDirPath") OptionDirPath = v;
                    else if (k == "BypassDataCache") BypassDataCache = ParseBool(v, BypassDataCache);
                    else if (k == "ModsEnabled") ModsEnabled = ParseBool(v, ModsEnabled);
                    else if (k == "ModsDirPath") ModsDirPath = v;
                    else if (k == "DisabledMods") DisabledMods = v;
                    else if (k == "ControllerDllEnabled") ControllerDllEnabled = ParseBool(v, ControllerDllEnabled);
                    else if (k == "ControllerDllDirPath") ControllerDllDirPath = v;
                    else if (k == "SelectedControllerDll") SelectedControllerDll = v;
                    else if (k == "RootHidEnabled") RootHidEnabled = ParseBool(v, RootHidEnabled);
                    else if (k == "BetaNoticeDismissed") BetaNoticeDismissed = ParseBool(v, BetaNoticeDismissed);
                    else if (k == "KeyLeftWall") KeyLeftWall = ParseKey(v, KeyLeftWall);
                    else if (k == "KeyLeft1") KeyLeft1 = ParseKey(v, KeyLeft1);
                    else if (k == "KeyLeft2") KeyLeft2 = ParseKey(v, KeyLeft2);
                    else if (k == "KeyLeft3") KeyLeft3 = ParseKey(v, KeyLeft3);
                    else if (k == "KeyRight1") KeyRight1 = ParseKey(v, KeyRight1);
                    else if (k == "KeyRight2") KeyRight2 = ParseKey(v, KeyRight2);
                    else if (k == "KeyRight3") KeyRight3 = ParseKey(v, KeyRight3);
                    else if (k == "KeyRightWall") KeyRightWall = ParseKey(v, KeyRightWall);
                    else if (k == "KeyLeftMenu") KeyLeftMenu = ParseKey(v, KeyLeftMenu);
                    else if (k == "KeyRightMenu") KeyRightMenu = ParseKey(v, KeyRightMenu);
                    else if (k == "KeyTest") KeyTest = ParseKey(v, KeyTest);
                    else if (k == "KeyService") KeyService = ParseKey(v, KeyService);
                    else if (k == "KeyAime") KeyAime = ParseKey(v, KeyAime);
                    else if (k == "KeyLeverLeft") KeyLeverLeft = ParseKey(v, KeyLeverLeft);
                    else if (k == "KeyLeverRight") KeyLeverRight = ParseKey(v, KeyLeverRight);
                    else if (k == "KeyLeverCenter") KeyLeverCenter = ParseKey(v, KeyLeverCenter);
                    else if (k == "KeyLeverSpeed") KeyLeverSpeed = Mathf.Clamp(ParseFloat(v, KeyLeverSpeed), 0.5f, 5.0f);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiSettings] Load failed: " + ex.Message);
            }
        }

        public static void ResetDefaultKeys()
        {
            KeyLeftWall = KeyCode.A;
            KeyLeft1 = KeyCode.S;
            KeyLeft2 = KeyCode.D;
            KeyLeft3 = KeyCode.F;
            KeyRight1 = KeyCode.J;
            KeyRight2 = KeyCode.K;
            KeyRight3 = KeyCode.L;
            KeyRightWall = KeyCode.Semicolon;
            KeyLeftMenu = KeyCode.Q;
            KeyRightMenu = KeyCode.P;
            KeyTest = KeyCode.F1;
            KeyService = KeyCode.F2;
            KeyAime = KeyCode.Return;
            KeyLeverLeft = KeyCode.LeftArrow;
            KeyLeverRight = KeyCode.RightArrow;
            KeyLeverCenter = KeyCode.Space;
            KeyLeverSpeed = 2.4f;
        }

        private static int SanitizeResPreset(int p)
        {
            if (p == 0 || p == 540 || p == 720 || p == 900 || p == 1080 || p == 1440) return p;
            return 1080;
        }

        public static void ComputeTargetResolution(int preset, out int outW, out int outH)
        {
            int nw = NativeScreenW; // short edge (portrait width)
            int nh = NativeScreenH; // long edge (portrait height)
            if (nw <= 0 || nh <= 0) { nw = 1080; nh = 1920; }
            int shortOut, longOut;
            if (preset > 0 && preset < nw)
            {
                shortOut = preset;
                longOut = (int)Math.Round((double)preset * nh / (double)nw);
                if ((longOut & 1) != 0) longOut++;
            }
            else
            {
                shortOut = nw;
                longOut = nh;
            }
            bool wantLand = AutoRotateMode
                ? ((Screen.width > 0 && Screen.height > 0) ? (Screen.width > Screen.height) : LandscapeMode)
                : LandscapeMode;
            if (wantLand)
            {
                outW = longOut;
                outH = shortOut;
            }
            else
            {
                outW = shortOut;
                outH = longOut;
            }
        }

        private static void SetAndroidRequestedOrientation(int requestedOrientation)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity");
                    if (act != null)
                        act.Call("setRequestedOrientation", requestedOrientation);
                }
            }
            catch { }
#endif
        }

        public static void ApplyOrientation()
        {
            try
            {
                if (AutoRotateMode)
                {
                    Screen.autorotateToPortrait = true;
                    Screen.autorotateToPortraitUpsideDown = true;
                    Screen.autorotateToLandscapeLeft = true;
                    Screen.autorotateToLandscapeRight = true;
                    Screen.orientation = ScreenOrientation.AutoRotation;
                    // ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR (10): rotates seamlessly with device orientation!
                    SetAndroidRequestedOrientation(10);
                }
                else if (LandscapeMode)
                {
                    Screen.autorotateToPortrait = false;
                    Screen.autorotateToPortraitUpsideDown = false;
                    Screen.autorotateToLandscapeLeft = true;
                    Screen.autorotateToLandscapeRight = true;
                    if (Screen.width < Screen.height)
                    {
                        Screen.orientation = ScreenOrientation.LandscapeLeft;
                    }
                    Screen.orientation = ScreenOrientation.AutoRotation;
                    // ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE (6)
                    SetAndroidRequestedOrientation(6);
                }
                else
                {
                    Screen.autorotateToPortrait = true;
                    Screen.autorotateToPortraitUpsideDown = false;
                    Screen.autorotateToLandscapeLeft = false;
                    Screen.autorotateToLandscapeRight = false;
                    Screen.orientation = ScreenOrientation.Portrait;
                    // ActivityInfo.SCREEN_ORIENTATION_PORTRAIT (1)
                    SetAndroidRequestedOrientation(1);
                }
            }
            catch { }
        }

        public static void OnScreenDimensionsChanged()
        {
            try
            {
                if (Screen.width <= 0 || Screen.height <= 0) return;
                if (AutoRotateMode)
                {
                    LandscapeMode = (Screen.width > Screen.height);
                }
                if (RenderResolutionPreset > 0)
                {
                    int targetW, targetH;
                    ComputeTargetResolution(RenderResolutionPreset, out targetW, out targetH);
                    if (targetW > 0 && targetH > 0 &&
                        (Math.Abs(Screen.width - targetW) > 4 || Math.Abs(Screen.height - targetH) > 4))
                    {
                        Screen.SetResolution(targetW, targetH, true);
                        Debug.Log("[OngekiSettings] AutoRotate Resolution -> " + targetW + "x" + targetH);
                    }
                }
                ApplyCameraOptimization(true);
            }
            catch { }
        }

        public static void ApplyRuntimeSettings()
        {
            try
            {
                if (_nativeScreenW <= 0 || _nativeScreenH <= 0)
                {
                    int rw = Screen.currentResolution.width;
                    int rh = Screen.currentResolution.height;
                    if (rw <= 0 || rh <= 0) { rw = Screen.width; rh = Screen.height; }
                    // Portrait: W < H
                    _nativeScreenW = Math.Min(rw, rh);
                    _nativeScreenH = Math.Max(rw, rh);
                }
                ApplyOrientation();
                int targetW, targetH;
                ComputeTargetResolution(RenderResolutionPreset, out targetW, out targetH);
                if (targetW > 0 && targetH > 0 && (Screen.width != targetW || Screen.height != targetH))
                {
                    Screen.SetResolution(targetW, targetH, true);
                    Debug.Log("[OngekiSettings] Resolution -> " + targetW + "x" + targetH
                        + " (preset=" + RenderResolutionPreset + ", native=" + _nativeScreenW + "x" + _nativeScreenH + ")");
                }
                // Disable VSync so Application.targetFrameRate works on 90/120/144Hz phones & tablets!
                QualitySettings.vSyncCount = 0;
                // ONGEKI has ZERO FixedUpdate() methods and ZERO Physics/Physics2D calls in Assembly-CSharp.dll.
                // Raising fixedDeltaTime from 16.6ms to 500ms cuts ~58 useless PhysX Worker Thread syncs/sec (huge win on Tango 32-bit!).
                Time.fixedDeltaTime = 0.5f;
                Time.maximumDeltaTime = 0.1f;
                if (GraphicsQuality == 0)
                {
                    QualitySettings.antiAliasing = 0;
                    QualitySettings.shadows = ShadowQuality.Disable;
                    QualitySettings.shadowCascades = 0;
                    QualitySettings.pixelLightCount = 1;
                    QualitySettings.blendWeights = BlendWeights.TwoBones;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                    QualitySettings.softParticles = false;
                    QualitySettings.lodBias = 0.7f;
                    QualitySettings.particleRaycastBudget = 16;
                }
                else if (GraphicsQuality == 1)
                {
                    QualitySettings.antiAliasing = 0;
                    QualitySettings.shadows = ShadowQuality.Disable;
                    QualitySettings.shadowCascades = 0;
                    QualitySettings.pixelLightCount = 2;
                    QualitySettings.blendWeights = BlendWeights.FourBones;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
                    QualitySettings.softParticles = false;
                    QualitySettings.lodBias = 1.0f;
                }
                else
                {
                    QualitySettings.antiAliasing = 2;
                    QualitySettings.shadows = ShadowQuality.HardOnly;
                    QualitySettings.shadowCascades = 0;
                    QualitySettings.pixelLightCount = 2;
                    QualitySettings.blendWeights = BlendWeights.FourBones;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
                    QualitySettings.softParticles = false;
                    QualitySettings.lodBias = 1.0f;
                }

                Application.targetFrameRate = (TargetFps > 0) ? TargetFps : -1;
                AudioListener.volume = MasterVolume;
                ApplyCameraOptimization();
            }
            catch { }
            CriAudioEngine.RefreshActiveVolumes();
        }

        public static void ClampBattleRenderTextureSize(ref int width, ref int height)
        {
            // Keep notes, lanes, and UI at crisp full resolution while scaling heavy 3D stage background RTs!
            int maxShort = (GraphicsQuality == 0) ? 540 : ((GraphicsQuality == 1) ? 900 : 0);
            if (maxShort <= 0 || width <= 0 || height <= 0) return;
            int shortEdge = (width < height) ? width : height;
            if (shortEdge > maxShort)
            {
                float scale = (float)maxShort / (float)shortEdge;
                width = Math.Max(16, (int)(width * scale) & ~1);
                height = Math.Max(16, (int)(height * scale) & ~1);
            }
        }

        public static int ClampRenderTextureAA(int aa)
        {
            return (GraphicsQuality <= 1) ? 1 : aa;
        }

        public static string GetEffectiveOptionDir()
        {
            string p = (OptionDirPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
                return PathRedirect.RootPath + "/option";
            return p.Replace('\\', '/').TrimEnd('/');
        }

        public static string GetEffectiveModsDir()
        {
            string p = (ModsDirPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
                return PathRedirect.RootPath + "/mods";
            return p.Replace('\\', '/').TrimEnd('/');
        }

        public static string GetEffectiveControllersDir()
        {
            string p = (ControllerDllDirPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
                return PathRedirect.RootPath + "/controllers";
            return p.Replace('\\', '/').TrimEnd('/');
        }

        public static bool IsModDisabled(string modId)
        {
            if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(DisabledMods)) return false;
            string[] parts = DisabledMods.Split('|');
            for (int i = 0; i < parts.Length; i++)
                if (string.Equals(parts[i], modId, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static void SetModDisabled(string modId, bool disabled)
        {
            if (string.IsNullOrEmpty(modId)) return;
            List<string> list = new List<string>();
            if (!string.IsNullOrEmpty(DisabledMods))
            {
                string[] parts = DisabledMods.Split('|');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!string.IsNullOrEmpty(parts[i]) && !string.Equals(parts[i], modId, StringComparison.OrdinalIgnoreCase))
                        list.Add(parts[i]);
                }
            }
            if (disabled) list.Add(modId);
            DisabledMods = string.Join("|", list.ToArray());
        }

        public static string ScanOptionSummary(out int packCount, out int musicCount)
        {
            packCount = 0;
            musicCount = 0;
            if (!OptionEnabled) return "已关闭 Option 加载（仅加载基础曲库 A000）";
            string dir = GetEffectiveOptionDir();
            if (!Directory.Exists(dir)) return "目录不存在: " + dir;
            try
            {
                string[] subs = Directory.GetDirectories(dir);
                Array.Sort(subs);
                string first = null;
                string last = null;
                for (int i = 0; i < subs.Length; i++)
                {
                    string sd = subs[i];
                    if (!File.Exists(sd + "/DataConfig.xml") && !File.Exists(sd + "/DataConfig.Xml"))
                        continue;
                    packCount++;
                    string bn = Path.GetFileName(sd);
                    if (first == null) first = bn;
                    last = bn;
                    string mdir = sd + "/music";
                    if (Directory.Exists(mdir))
                    {
                        try { musicCount += Directory.GetDirectories(mdir, "music*").Length; }
                        catch { }
                    }
                }
                if (packCount == 0) return "目录为空或未找到含 DataConfig.xml 的曲包: " + dir;
                return string.Format("已检测到 {0} 个 Option 曲包 ({1}~{2}, 约 {3} 首扩展曲目)",
                    packCount, first, last, musicCount);
            }
            catch (Exception ex)
            {
                return "扫描失败: " + ex.Message;
            }
        }

        private static float _autoCutoutTopFrac = -1f;
        private static int _autoCutoutScreenW = 0;
        private static int _autoCutoutScreenH = 0;

        /// <summary>
        /// Reads the Android top DisplayCutout safe inset (punch-hole / notch) as a fraction of screen height,
        /// scale-independent even when render resolution is scaled below native display resolution.
        /// Returns 0 on tablets/devices without a top cutout.
        /// </summary>
        public static float GetAutoTopCutoutFraction()
        {
            int sw = Screen.width, sh = Screen.height;
            if (sw <= 0 || sh <= 0) return 0f;
            if (_autoCutoutTopFrac >= 0f && _autoCutoutScreenW == sw && _autoCutoutScreenH == sh)
                return _autoCutoutTopFrac;
            _autoCutoutScreenW = sw;
            _autoCutoutScreenH = sh;
            float frac = 0f;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (AndroidJavaClass up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject win = act != null ? act.Call<AndroidJavaObject>("getWindow") : null)
                using (AndroidJavaObject decor = win != null ? win.Call<AndroidJavaObject>("getDecorView") : null)
                {
                    if (decor != null)
                    {
                        int decorW = decor.Call<int>("getWidth");
                        int decorH = decor.Call<int>("getHeight");
                        // Use physical long-edge in portrait and short-edge in landscape so mid-rotation frames never divide by the wrong axis!
                        int physH = (sh >= sw) ? Math.Max(decorW, decorH) : Math.Min(decorW, decorH);
                        if (physH <= 0) physH = sh;
                        using (AndroidJavaObject insets = decor.Call<AndroidJavaObject>("getRootWindowInsets"))
                        {
                            if (insets != null)
                            {
                                using (AndroidJavaObject cutout = insets.Call<AndroidJavaObject>("getDisplayCutout"))
                                {
                                    if (cutout != null)
                                    {
                                        int topPx = cutout.Call<int>("getSafeInsetTop");
                                        if (topPx > 0 && physH > 0)
                                            frac = Mathf.Clamp((float)topPx / (float)physH, 0f, 0.048f);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
#endif
            // Safe fallback for tall punch-hole portrait phones if WindowInsets isn't attached yet on frame 0
            if (frac <= 0f && sh > sw && ((float)sw / (float)sh) < 0.50f)
                frac = 0.036f;
            _autoCutoutTopFrac = frac;
            return frac;
        }

        /// <summary>
        /// Computes the normalized Unity Camera viewport rect (y=0 at bottom, y=1 at top):
        /// - Landscape (w > h): centered 9:16 pillarbox so wide tablets never stretch horizontally.
        /// - Tall Portrait phones (e.g. 20:9, 19.5:9): 9:16 viewport placed cleanly right below the top punch-hole/cutout,
        ///   lifting the game screen significantly upward so the bottom touch deck has generous room!
        /// </summary>
        public static Rect GetGameViewportRect()
        {
            if (Screen.width <= 0 || Screen.height <= 0)
                return new Rect(0f, 0f, 1f, 1f);
            float screenAspect = (float)Screen.width / (float)Screen.height;
            float gameAspect = 9.0f / 16.0f;
            if (Screen.width > Screen.height)
            {
                float vpW = Mathf.Clamp(gameAspect / screenAspect, 0.15f, 1.0f);
                float vpX = (1.0f - vpW) * 0.5f;
                return new Rect(vpX, 0f, vpW, 1.0f);
            }
            if (screenAspect < gameAspect - 0.01f)
            {
                float vpH = Mathf.Clamp(screenAspect / gameAspect, 0.50f, 1.0f);
                float slack = 1.0f - vpH;
                // Place 9:16 viewport right below punch-hole/notch (use Max, never double-add!)
                float topMargin = Mathf.Clamp(Mathf.Max(GetAutoTopCutoutFraction(), TopSafeMargin), 0.0f, slack);
                float vpY = Mathf.Clamp(1.0f - topMargin - vpH, 0.0f, slack);
                return new Rect(0f, vpY, 1.0f, vpH);
            }
            return new Rect(0f, 0f, 1f, 1f);
        }

        public static void ApplyCameraOptimization()
        {
            ApplyCameraOptimization(true);
        }

        public static void ApplyCameraOptimization(bool allowLiteStageToggle)
        {
            try
            {
                // Re-enforce VSync off + target FPS + disabled useless PhysX ticks after scene transitions
                QualitySettings.vSyncCount = 0;
                Time.fixedDeltaTime = 0.5f;
                Time.maximumDeltaTime = 0.1f;
                Application.targetFrameRate = (TargetFps > 0) ? TargetFps : -1;
                bool disableHeavyPostFx = (GraphicsQuality <= 1);
                bool disableHdr = (GraphicsQuality <= 1);
                bool allowMsaa = (GraphicsQuality >= 2);
                int toggledEffects = 0;

                bool inBattle = false;
                int loadedSceneCount = UnityEngine.SceneManagement.SceneManager.sceneCount;
                for (int si = 0; si < loadedSceneCount; si++)
                {
                    UnityEngine.SceneManagement.Scene sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(si);
                    if (sc.IsValid() && sc.isLoaded && sc.name != null &&
                        (sc.name == "33_PlayMusic" || sc.name.StartsWith("st_")))
                    {
                        inBattle = true;
                        break;
                    }
                }

                Rect targetGameRect = GetGameViewportRect();

                Camera[] cams = UnityEngine.Object.FindObjectsOfType<Camera>();
                if (cams != null)
                {
                    for (int i = 0; i < cams.Length; i++)
                    {
                        Camera c = cams[i];
                        if (c == null || c.gameObject.name == "OngekiClearCamera") continue;
                        c.allowMSAA = allowMsaa;
                        if (disableHdr) c.allowHDR = false;

                        // Keep all non-RT screen cameras cleanly centered at 9:16 in landscape, full-screen in portrait
                        if (c.targetTexture == null)
                        {
                            if (Mathf.Abs(c.rect.x - targetGameRect.x) > 0.002f ||
                                Mathf.Abs(c.rect.width - targetGameRect.width) > 0.002f ||
                                Mathf.Abs(c.rect.y - targetGameRect.y) > 0.002f ||
                                Mathf.Abs(c.rect.height - targetGameRect.height) > 0.002f)
                            {
                                c.rect = targetGameRect;
                            }
                        }

                        if (inBattle && allowLiteStageToggle)
                        {
                            // Disable StageCamera (layer 31, renders st_xxxx 3D scenery) and StageMergeCamera (layer 27, merges stage RT).
                            // NEVER disable _mainCamera or PostStageCamera because notes, lanes, and characters render through them!
                            bool isStageSceneryCam = (c.cullingMask == unchecked((int)0x80000000))
                                || (c.cullingMask == (1 << 27))
                                || string.Equals(c.gameObject.name, "StageMergeCamera", StringComparison.OrdinalIgnoreCase);
                            if (isStageSceneryCam)
                            {
                                bool wantCam = !LiteBattleMode;
                                if (c.enabled != wantCam)
                                {
                                    c.enabled = wantCam;
                                    toggledEffects++;
                                }
                            }
                            else if (c.targetTexture == null && c == Camera.main)
                            {
                                if (LiteBattleMode)
                                {
                                    c.clearFlags = CameraClearFlags.SolidColor;
                                    c.backgroundColor = new Color(0.03f, 0.04f, 0.08f, 1f);
                                }
                                else
                                {
                                    c.clearFlags = CameraClearFlags.Depth;
                                }
                            }
                        }
                    }
                }

                // Battle CPU optimization:
                // NEVER call SetActive(false) on st_* roots or disable Animator.enabled (PlayMusic.Execute_LoadStage & cutscenes depend on them!).
                // Instead, safely disable only Renderer components inside st_* + 3D character SkinnedMeshRenderers + CullCompletely!
                try
                {
                    if (inBattle && allowLiteStageToggle)
                    {
                        int scCount = UnityEngine.SceneManagement.SceneManager.sceneCount;
                        for (int si = 0; si < scCount; si++)
                        {
                            UnityEngine.SceneManagement.Scene sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(si);
                            if (sc.IsValid() && sc.isLoaded && sc.name != null && sc.name.StartsWith("st_"))
                            {
                                GameObject[] roots = sc.GetRootGameObjects();
                                for (int ri = 0; ri < roots.Length; ri++)
                                {
                                    // CRITICAL: PlayMusic calls SetActiveScene(st_xxxx), so Notes/Lanes/Bullets are also spawned
                                    // as sibling roots inside st_xxxx! ONLY touch the actual stage root named sc.name (e.g. "st_2016")!
                                    if (roots[ri] == null || !string.Equals(roots[ri].name, sc.name, StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    Renderer[] rends = roots[ri].GetComponentsInChildren<Renderer>(true);
                                    for (int k = 0; k < rends.Length; k++)
                                    {
                                        if (rends[k] != null && rends[k].enabled == LiteBattleMode)
                                        {
                                            rends[k].enabled = !LiteBattleMode;
                                            toggledEffects++;
                                        }
                                    }
                                }
                            }
                        }

                        // Hide ONLY StageBillboard & StageMergeBillboard (3D background scenery quads) — NEVER hide PostStageBillboard (notes/lanes!)
                        Renderer[] allBillboards = UnityEngine.Object.FindObjectsOfType<Renderer>();
                        if (allBillboards != null)
                        {
                            for (int bi = 0; bi < allBillboards.Length; bi++)
                            {
                                Renderer bbr = allBillboards[bi];
                                if (bbr == null || bbr.gameObject == null) continue;
                                string bn = bbr.gameObject.name ?? "";
                                if (string.Equals(bn, "StageBillboard", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(bn, "StageMergeBillboard", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (bbr.enabled == LiteBattleMode)
                                    {
                                        bbr.enabled = !LiteBattleMode;
                                        toggledEffects++;
                                    }
                                }
                            }
                        }

                        // Always KEEP player/enemy character SkinnedMeshRenderers VISIBLE (player needs avatar to dodge bullets & catch bells!),
                        // while optimizing bone weights & culling for maximum CPU speed.
                        SkinnedMeshRenderer[] smrs = UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>();
                        if (smrs != null)
                        {
                            for (int ri = 0; ri < smrs.Length; ri++)
                            {
                                SkinnedMeshRenderer smr = smrs[ri];
                                if (smr == null) continue;
                                smr.updateWhenOffscreen = false;
                                if (GraphicsQuality == 0 || LiteBattleMode) smr.quality = SkinQuality.Bone2;
                                if (!smr.enabled) smr.enabled = true;
                                Animator anim = smr.GetComponentInParent<Animator>();
                                if (anim != null && anim.GetComponentInParent<Canvas>() == null)
                                {
                                    anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                                }
                            }
                        }
                    }
                }
                catch { }

                // Disable heavy extra-pass scene renderers in Performance / Balanced presets:
                // - PostProcessingBehaviour: Unity PostFX Uber stack
                // - mu3.ImageEffect: SEGA's extra full-scene RenderWithShader("BloomType") camera + blur CommandBuffer
                // - MU3.MirrorReflection: Full second-pass 3D reflection camera on glossy stage floors
                // - FX_PostEffect_Blit: Full-screen blit pass (disabled in Performance preset 0 only)
                MonoBehaviour[] allMbs = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
                if (allMbs != null)
                {
                    for (int i = 0; i < allMbs.Length; i++)
                    {
                        MonoBehaviour mb = allMbs[i];
                        if (mb == null) continue;
                        string fn = mb.GetType().FullName;
                        if (fn == "UnityEngine.PostProcessing.PostProcessingBehaviour" ||
                            fn == "mu3.ImageEffect" ||
                            fn == "MU3.MirrorReflection")
                        {
                            bool want = !disableHeavyPostFx;
                            if (mb.enabled != want)
                            {
                                mb.enabled = want;
                                toggledEffects++;
                            }
                        }
                        else if (fn == "FX_PostEffect_Blit" || fn == "MU3.MU3HairHighlight")
                        {
                            bool want = (GraphicsQuality >= 1) && !LiteBattleMode;
                            if (mb.enabled != want)
                            {
                                mb.enabled = want;
                                toggledEffects++;
                            }
                        }
                    }
                }
                if (toggledEffects > 0)
                {
                    Debug.Log("[OngekiSettings] ApplyCameraOptimization(Q=" + GraphicsQuality + "): toggled " + toggledEffects + " heavy post/mirror passes");
                }
            }
            catch { }
        }

        public static void SaveToDisk(bool syncExternalFiles)
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("[Network]");
                sb.AppendLine("AllnetHost=" + (AllnetHost ?? ""));
                sb.AppendLine("AimeDbHost=" + (AimeDbHost ?? ""));
                sb.AppendLine("KeychipId=" + (KeychipId ?? ""));
                sb.AppendLine("BoardId=" + (BoardId ?? ""));
                sb.AppendLine("AimeAccessCode=" + OnlyDigits(AimeAccessCode));
                sb.AppendLine("ForceOffline=" + (ForceOffline ? "1" : "0"));
                sb.AppendLine("NfcAimeEnabled=" + (NfcAimeEnabled ? "1" : "0"));
                sb.AppendLine();
                sb.AppendLine("[Audio]");
                sb.AppendLine("MasterVolume=" + MasterVolume.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("BgmVolume=" + BgmVolume.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("SfxVolume=" + SfxVolume.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("AudioOffsetMs=" + AudioOffsetMs.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
                sb.AppendLine("[Touch]");
                sb.AppendLine("ShowTouchControls=" + (ShowTouchControls ? "1" : "0"));
                sb.AppendLine("ShowPillarbox=" + (ShowPillarbox ? "1" : "0"));
                sb.AppendLine("LeverRelativeMode=" + (LeverRelativeMode ? "1" : "0"));
                sb.AppendLine("LeverInvert=" + (LeverInvert ? "1" : "0"));
                sb.AppendLine("LeverSensitivity=" + LeverSensitivity.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("PadOpacity=" + PadOpacity.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("PadHeight=" + PadHeight.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("LeverHeight=" + LeverHeight.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("KeyOverlapMargin=" + KeyOverlapMargin.ToString("F3", CultureInfo.InvariantCulture));
                sb.AppendLine("TopSafeMargin=" + TopSafeMargin.ToString("F3", CultureInfo.InvariantCulture));
                sb.AppendLine("MouseLeverEnabled=" + (MouseLeverEnabled ? "1" : "0"));
                sb.AppendLine("TargetFps=" + TargetFps.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("GraphicsQuality=" + GraphicsQuality.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("RenderResolutionPreset=" + RenderResolutionPreset.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("LiteBattleMode=" + (LiteBattleMode ? "1" : "0"));
                sb.AppendLine("AutoRotateMode=" + (AutoRotateMode ? "1" : "0"));
                sb.AppendLine("LandscapeMode=" + (LandscapeMode ? "1" : "0"));
                sb.AppendLine("SideWallAboveKeys=" + (SideWallAboveKeys ? "1" : "0"));
                sb.AppendLine("OptionEnabled=" + (OptionEnabled ? "1" : "0"));
                sb.AppendLine("OptionDirPath=" + (OptionDirPath ?? ""));
                sb.AppendLine("BypassDataCache=" + (BypassDataCache ? "1" : "0"));
                sb.AppendLine("ModsEnabled=" + (ModsEnabled ? "1" : "0"));
                sb.AppendLine("ModsDirPath=" + (ModsDirPath ?? ""));
                sb.AppendLine("DisabledMods=" + (DisabledMods ?? ""));
                sb.AppendLine("ControllerDllEnabled=" + (ControllerDllEnabled ? "1" : "0"));
                sb.AppendLine("ControllerDllDirPath=" + (ControllerDllDirPath ?? ""));
                sb.AppendLine("SelectedControllerDll=" + (SelectedControllerDll ?? ""));
                sb.AppendLine("RootHidEnabled=" + (RootHidEnabled ? "1" : "0"));
                sb.AppendLine("BetaNoticeDismissed=" + (BetaNoticeDismissed ? "1" : "0"));
                sb.AppendLine();
                sb.AppendLine("[Keyboard]");
                sb.AppendLine("KeyLeftWall=" + KeyLeftWall);
                sb.AppendLine("KeyLeft1=" + KeyLeft1);
                sb.AppendLine("KeyLeft2=" + KeyLeft2);
                sb.AppendLine("KeyLeft3=" + KeyLeft3);
                sb.AppendLine("KeyRight1=" + KeyRight1);
                sb.AppendLine("KeyRight2=" + KeyRight2);
                sb.AppendLine("KeyRight3=" + KeyRight3);
                sb.AppendLine("KeyRightWall=" + KeyRightWall);
                sb.AppendLine("KeyLeftMenu=" + KeyLeftMenu);
                sb.AppendLine("KeyRightMenu=" + KeyRightMenu);
                sb.AppendLine("KeyTest=" + KeyTest);
                sb.AppendLine("KeyService=" + KeyService);
                sb.AppendLine("KeyAime=" + KeyAime);
                sb.AppendLine("KeyLeverLeft=" + KeyLeverLeft);
                sb.AppendLine("KeyLeverRight=" + KeyLeverRight);
                sb.AppendLine("KeyLeverCenter=" + KeyLeverCenter);
                sb.AppendLine("KeyLeverSpeed=" + KeyLeverSpeed.ToString("F2", CultureInfo.InvariantCulture));

                File.WriteAllText(SettingsPath, sb.ToString(), Encoding.UTF8);

                if (syncExternalFiles)
                {
                    SyncToDeviceAime();
                    SyncToSegatoolsIni();
                }

                ApplyRuntimeSettings();
                Debug.Log("[OngekiSettings] Saved settings to " + SettingsPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiSettings] Save failed: " + ex.Message);
            }
        }

        private static void SyncToDeviceAime()
        {
            try
            {
                string devDir = PathRedirect.RootPath + "/DEVICE";
                if (!Directory.Exists(devDir)) Directory.CreateDirectory(devDir);
                string digits = OnlyDigits(AimeAccessCode);
                if (digits.Length > 0)
                {
                    string padded = digits.Length >= 20 ? digits.Substring(0, 20) : digits.PadRight(20, '0');
                    File.WriteAllText(devDir + "/aime.txt", padded, Encoding.ASCII);
                }
            }
            catch { }
        }

        private static void SyncToSegatoolsIni()
        {
            try
            {
                string iniPath = PathRedirect.RootPath + "/segatools.ini";
                string effAimeDb = string.IsNullOrEmpty(AimeDbHost) ? AllnetHost : AimeDbHost;
                if (!File.Exists(iniPath))
                {
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("[dns]");
                    sb.AppendLine("default=" + AllnetHost);
                    sb.AppendLine("aimedb=" + effAimeDb);
                    sb.AppendLine();
                    sb.AppendLine("[keychip]");
                    sb.AppendLine("id=" + KeychipId);
                    sb.AppendLine("board=" + BoardId);
                    File.WriteAllText(iniPath, sb.ToString(), Encoding.UTF8);
                    return;
                }

                // Update existing segatools.ini in-place preserving all other sections
                string[] lines = File.ReadAllLines(iniPath);
                List<string> outLines = new List<string>(lines.Length + 8);
                string sec = "";
                bool wroteDnsDef = false, wroteDnsAime = false, wroteKc = false;

                for (int i = 0; i < lines.Length; i++)
                {
                    string raw = lines[i];
                    string tr = raw.Trim();
                    if (tr.Length > 2 && tr[0] == '[' && tr[tr.Length - 1] == ']')
                    {
                        sec = tr.Substring(1, tr.Length - 2).Trim().ToLowerInvariant();
                        outLines.Add(raw);
                        continue;
                    }
                    int eq = tr.IndexOf('=');
                    if (eq > 0 && tr[0] != ';' && tr[0] != '#')
                    {
                        string k = tr.Substring(0, eq).Trim().ToLowerInvariant();
                        if (sec == "dns" && k == "default") { outLines.Add("default=" + AllnetHost); wroteDnsDef = true; continue; }
                        if (sec == "dns" && k == "aimedb") { outLines.Add("aimedb=" + effAimeDb); wroteDnsAime = true; continue; }
                        if (sec == "keychip" && k == "id") { outLines.Add("id=" + KeychipId); wroteKc = true; continue; }
                    }
                    outLines.Add(raw);
                }

                if (!wroteDnsDef || !wroteDnsAime)
                {
                    outLines.Add("");
                    outLines.Add("[dns]");
                    if (!wroteDnsDef) outLines.Add("default=" + AllnetHost);
                    if (!wroteDnsAime) outLines.Add("aimedb=" + effAimeDb);
                }
                if (!wroteKc)
                {
                    outLines.Add("");
                    outLines.Add("[keychip]");
                    outLines.Add("id=" + KeychipId);
                }
                File.WriteAllLines(iniPath, outLines.ToArray(), Encoding.UTF8);
            }
            catch { }
        }
    }
}

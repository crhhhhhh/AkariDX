using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Path & Windows-API redirection layer for Ongeki (SDDT) on Android.
    /// Called by Mono.Cecil-patched hooks in Assembly-CSharp & Assembly-CSharp-firstpass.
    /// </summary>
    public static class PathRedirect
    {
        private static string _rootPath;
        private static bool _loggedInit;

        public static string RootPath
        {
            get
            {
                if (string.IsNullOrEmpty(_rootPath))
                {
                    string[] candidates = new string[]
                    {
                        "/sdcard/AkariDX",
                        "/storage/emulated/0/AkariDX",
                        Application.persistentDataPath + "/AkariDX",
                        "/sdcard/OngekiDX",
                        "/storage/emulated/0/OngekiDX",
                        Application.persistentDataPath + "/OngekiDX"
                    };
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        if (Directory.Exists(candidates[i]))
                        {
                            _rootPath = candidates[i];
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(_rootPath))
                    {
                        _rootPath = "/sdcard/AkariDX";
                    }
                    if (!_loggedInit)
                    {
                        _loggedInit = true;
                        Debug.Log("[OngekiDX] RootPath = " + _rootPath);
                    }
                }
                return _rootPath;
            }
            set { _rootPath = value; }
        }

        public static string GetDataPath()
        {
            return RootPath + "/mu3_Data";
        }

        public static string GetStreamingAssetsPath()
        {
            return RootPath + "/mu3_Data/StreamingAssets";
        }

        public static string GetOptionPath()
        {
            OngekiSettings.EnsureLoaded();
            if (!OngekiSettings.OptionEnabled) return "";
            return OngekiSettings.GetEffectiveOptionDir() + "/";
        }

        public static IEnumerator<string> EnumerateOptionDirectories(string optionImagePath)
        {
            OngekiSettings.EnsureLoaded();
            List<string> results = new List<string>();
            if (!OngekiSettings.OptionEnabled)
            {
                Debug.Log("[OngekiDX] Option loading disabled by user setting.");
                return results.GetEnumerator();
            }

            string optDir = OngekiSettings.GetEffectiveOptionDir();
            try
            {
                if (Directory.Exists(optDir))
                {
                    string[] subs = Directory.GetDirectories(optDir);
                    Array.Sort(subs);
                    for (int i = 0; i < subs.Length; i++)
                    {
                        string sd = subs[i];
                        if (File.Exists(sd + "/DataConfig.xml") || File.Exists(sd + "/DataConfig.Xml"))
                        {
                            results.Add(sd);
                        }
                    }
                }
                // Also mount any custom Option/Chart packs provided by enabled Mods!
                List<string> modOpts = ModLoader.GetModOptionDirs();
                for (int i = 0; i < modOpts.Count; i++)
                {
                    if (!results.Contains(modOpts[i])) results.Add(modOpts[i]);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] EnumerateOptionDirectories err (" + optDir + "): " + ex.Message);
            }
            Debug.Log("[OngekiDX] Option loader found " + results.Count + " packs in " + optDir);
            return results.GetEnumerator();
        }

        public static string GetPersistentDataPath()
        {
            return Application.persistentDataPath;
        }

        public static string ResolveDBPath(string originalPath)
        {
            string target = RootPath + "/mu3_Data/StreamingAssets/DB/";
            if (Directory.Exists(target))
            {
                Debug.Log("[OngekiDX] DBLoader path -> " + target);
                return target;
            }
            string alt = RootPath + "/Assets/StreamingAssets/DB/";
            if (Directory.Exists(alt))
            {
                Debug.Log("[OngekiDX] DBLoader path (alt) -> " + alt);
                return alt;
            }
            Debug.LogWarning("[OngekiDX] DB dir not found at " + target + ", original=" + originalPath);
            return target;
        }

        public static string ResolveIniPath(string originalFilename)
        {
            if (string.IsNullOrEmpty(originalFilename)) return RootPath + "/mu3.ini";
            if (Path.IsPathRooted(originalFilename) && File.Exists(originalFilename))
                return originalFilename;
            string leaf = Path.GetFileName(originalFilename);
            string p = RootPath + "/" + leaf;
            Debug.Log("[OngekiDX] IniFile '" + originalFilename + "' -> " + p);
            return p;
        }

        // ---- Pure C# replacement for kernel32.dll INIFile APIs ----
        public static int GetPrivateProfileString(
            string section, string key, string defaultVal,
            StringBuilder retVal, int size, string filePath)
        {
            string val = defaultVal ?? "";
            try
            {
                string resolved = ResolveIniPath(filePath);
                if (File.Exists(resolved))
                {
                    string[] lines = File.ReadAllLines(resolved);
                    bool inSection = false;
                    string secHeader = "[" + section + "]";
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i].Trim();
                        if (ln.Length == 0 || ln[0] == ';' || ln[0] == '#') continue;
                        if (ln[0] == '[')
                        {
                            inSection = string.Equals(ln, secHeader, StringComparison.OrdinalIgnoreCase);
                            continue;
                        }
                        if (!inSection) continue;
                        int eq = ln.IndexOf('=');
                        if (eq > 0)
                        {
                            string k = ln.Substring(0, eq).Trim();
                            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                            {
                                val = ln.Substring(eq + 1).Trim();
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] GetPrivateProfileString err: " + ex.Message);
            }
            if (string.Equals(section, "Extra", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(key, "CacheDir", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(val) || val == "." || !val.StartsWith("/"))
                {
                    val = RootPath + "/cache";
                    try { Directory.CreateDirectory(val); } catch { }
                }
            }
            if (retVal != null)
            {
                retVal.Length = 0;
                if (val.Length >= size && size > 0) val = val.Substring(0, size - 1);
                retVal.Append(val);
            }
            return val.Length;
        }

        public static int WritePrivateProfileString(string section, string key, string val, string filePath)
        {
            if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return 0;
            try
            {
                string resolved = ResolveIniPath(filePath);
                string dir = Path.GetDirectoryName(resolved);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var lines = File.Exists(resolved)
                    ? new System.Collections.Generic.List<string>(File.ReadAllLines(resolved))
                    : new System.Collections.Generic.List<string>();

                string secHeader = "[" + section + "]";
                int secStart = -1;
                int secEnd = lines.Count;
                for (int i = 0; i < lines.Count; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.Length > 0 && ln[0] == '[')
                    {
                        if (secStart >= 0) { secEnd = i; break; }
                        if (string.Equals(ln, secHeader, StringComparison.OrdinalIgnoreCase))
                            secStart = i;
                    }
                }

                string newLine = key + " = " + (val ?? "");
                if (secStart < 0)
                {
                    if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add("");
                    lines.Add(secHeader);
                    lines.Add(newLine);
                }
                else
                {
                    int keyIdx = -1;
                    for (int i = secStart + 1; i < secEnd; i++)
                    {
                        string ln = lines[i].Trim();
                        if (ln.Length == 0 || ln[0] == ';' || ln[0] == '#') continue;
                        int eq = ln.IndexOf('=');
                        if (eq > 0 && string.Equals(ln.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                        {
                            keyIdx = i;
                            break;
                        }
                    }
                    if (keyIdx >= 0) lines[keyIdx] = newLine;
                    else lines.Insert(secEnd, newLine);
                }

                File.WriteAllLines(resolved, lines.ToArray());
                return 1;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] WritePrivateProfileString err: " + ex.Message);
                return 0;
            }
        }

        // ---- Replacements for FileLogManager & Win32 P/Invokes ----
        public static IntPtr SetUnhandledExceptionFilter(IntPtr filter)
        {
            return IntPtr.Zero;
        }

        public static uint GetCurrentThreadId()
        {
            return (uint)System.Threading.Thread.CurrentThread.ManagedThreadId;
        }

        public static bool MiniDumpWriteDumpStub()
        {
            return false;
        }

        public static uint GetRawInputDeviceListStub(object list, ref uint numDevices, uint size)
        {
            numDevices = 0;
            return 0;
        }
    }
}

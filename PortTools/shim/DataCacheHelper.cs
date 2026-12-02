using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Formatters.Binary;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Fast XML & Fumen analysis cache loader compatible with PC Ongeki LoadBoost:
    /// - Loads /sdcard/OngekiDX/data_cache.bin once into memory (27,503 entries).
    /// - Indexes entries both by normalized lowercase suffix (for Deserialize&lt;T&gt;)
    ///   and by (normalizedSubDir | fileNameLower) -> original-case relative paths so
    ///   DataStudioManager.Loader avoids both Linux case-sensitivity bugs ("Game.Xml" vs "Game.xml")
    ///   and slow 25,000-directory FUSE scans on Android /sdcard!
    /// - Loads /sdcard/OngekiDX/data_fumen_analysis_cache.bin directly into DataManager._fumenAnalysisData.
    /// </summary>
    public static class DataCacheHelper
    {
        private static bool _initialized = false;
        private static readonly object _lock = new object();
        private static Dictionary<string, object> _bySuffix = null;
        // key: "gamedata/a000/card|card.xml" -> list of original-case relative paths under that subDir, e.g. "card000001/Card.xml"
        private static Dictionary<string, List<string>> _byDirAndFile = null;
        private static int _hits = 0;
        private static int _misses = 0;

        private static string ExtractRelAfterMarker(string rawPath, out string lowerRel)
        {
            if (string.IsNullOrEmpty(rawPath)) { lowerRel = ""; return ""; }
            string slash = rawPath.Replace('\\', '/');
            string low = slash.ToLowerInvariant();
            int idx = low.IndexOf("/gamedata/");
            if (idx >= 0)
            {
                lowerRel = low.Substring(idx + 1);
                return slash.Substring(idx + 1);
            }
            idx = low.IndexOf("/option/");
            if (idx >= 0)
            {
                lowerRel = low.Substring(idx + 1);
                return slash.Substring(idx + 1);
            }
            idx = low.IndexOf("gamedata/");
            if (idx >= 0)
            {
                lowerRel = low.Substring(idx);
                return slash.Substring(idx);
            }
            idx = low.IndexOf("option/");
            if (idx >= 0)
            {
                lowerRel = low.Substring(idx);
                return slash.Substring(idx);
            }
            lowerRel = low;
            return slash;
        }

        private static string NormalizeKey(string path)
        {
            string low;
            ExtractRelAfterMarker(path, out low);
            return low;
        }

        private static void EnsureLoaded()
        {
            if (_initialized) return;
            lock (_lock)
            {
                if (_initialized) return;
                _initialized = true;
                OngekiSettings.EnsureLoaded();
                if (OngekiSettings.BypassDataCache)
                {
                    Debug.Log("[OngekiDX] BypassDataCache=ON: skipping data_cache.bin (parsing all XML/Option files directly)");
                    return;
                }
                string[] candidates = new string[]
                {
                    PathRedirect.RootPath + "/data_cache.bin",
                    Application.persistentDataPath + "/data_cache.bin"
                };
                string cacheFile = null;
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (File.Exists(candidates[i])) { cacheFile = candidates[i]; break; }
                }
                if (cacheFile == null)
                {
                    Debug.Log("[OngekiDX] data_cache.bin not found (will parse XMLs directly)");
                    return;
                }
                try
                {
                    Debug.Log("[OngekiDX] Loading data_cache.bin from " + cacheFile + " ...");
                    using (FileStream fs = File.OpenRead(cacheFile))
                    {
                        BinaryFormatter bf = new BinaryFormatter();
                        Dictionary<string, object> raw = bf.Deserialize(fs) as Dictionary<string, object>;
                        if (raw != null)
                        {
                            Dictionary<string, object> map = new Dictionary<string, object>(raw.Count);
                            Dictionary<string, List<string>> dirMap = new Dictionary<string, List<string>>(512);
                            foreach (KeyValuePair<string, object> kv in raw)
                            {
                                string lowRel;
                                string origRel = ExtractRelAfterMarker(kv.Key, out lowRel);
                                map[lowRel] = kv.Value;

                                // Index entries of form: (gamedata|option)/Axxx/subDir/.../FileName.xml
                                // Split first 3 segments: [0]=gamedata|option, [1]=a000, [2]=subDir, rest=relUnderSubDir
                                int s1 = origRel.IndexOf('/');
                                if (s1 > 0)
                                {
                                    int s2 = origRel.IndexOf('/', s1 + 1);
                                    if (s2 > s1)
                                    {
                                        int s3 = origRel.IndexOf('/', s2 + 1);
                                        if (s3 > s2)
                                        {
                                            string dirKey = lowRel.Substring(0, s3); // e.g. "gamedata/a000/game"
                                            string relUnderSub = origRel.Substring(s3 + 1); // e.g. "game000000/Game.xml"
                                            int lastSlash = relUnderSub.LastIndexOf('/');
                                            string fileLow = (lastSlash >= 0 ? relUnderSub.Substring(lastSlash + 1) : relUnderSub).ToLowerInvariant();
                                            string compositeKey = dirKey + "|" + fileLow;
                                            List<string> list;
                                            if (!dirMap.TryGetValue(compositeKey, out list))
                                            {
                                                list = new List<string>();
                                                dirMap[compositeKey] = list;
                                            }
                                            list.Add(relUnderSub);
                                        }
                                    }
                                }
                            }
                            _bySuffix = map;
                            _byDirAndFile = dirMap;
                            raw.Clear();
                            raw = null;
                            Debug.Log("[OngekiDX] Loaded data_cache.bin OK: " + _bySuffix.Count + " entries, " + _byDirAndFile.Count + " dir buckets!");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[OngekiDX] Failed to load data_cache.bin: " + ex.GetType().Name + ": " + ex.Message);
                    _bySuffix = null;
                    _byDirAndFile = null;
                }
            }
        }

        /// <summary>
        /// Releases the 57,000+ cached XML objects once DataManager finishes booting (saves ~350-450 MB of 32-bit RAM!).
        /// </summary>
        public static void ReleaseCache()
        {
            lock (_lock)
            {
                if (_bySuffix == null && _byDirAndFile == null) return;
                int cnt = _bySuffix != null ? _bySuffix.Count : 0;
                _bySuffix = null;
                _byDirAndFile = null;
                GC.Collect();
                Debug.Log("[OngekiDX] Released DataCacheHelper (" + cnt + " XML entries freed from RAM)");
            }
        }

        public static bool TryGet(string filePath, out object value)
        {
            EnsureLoaded();
            if (_bySuffix != null)
            {
                string nk = NormalizeKey(filePath);
                if (_bySuffix.TryGetValue(nk, out value) && value != null)
                {
                    _hits++;
                    return true;
                }
            }
            _misses++;
            value = null;
            return false;
        }

        /// <summary>
        /// Drop-in replacement for Directory.GetFiles(path, searchPattern, searchOption) inside
        /// DataStudioManager.Loader. Fixes Linux/Android case sensitivity ("Game.Xml" vs "Game.xml")
        /// and serves cached file lists directly from data_cache.bin in &lt; 0.1 ms!
        /// </summary>
        public static string[] GetFilesCaseInsensitive(string path, string searchPattern, SearchOption searchOption)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(path)) return new string[0];

            // Fast path: serve from data_cache.bin directory index (0 FUSE syscalls!)
            if (_byDirAndFile != null && !string.IsNullOrEmpty(searchPattern) &&
                searchPattern.IndexOf('*') < 0 && searchPattern.IndexOf('?') < 0)
            {
                string cleanPath = path.Replace('\\', '/').TrimEnd('/');
                string lowRel;
                ExtractRelAfterMarker(cleanPath, out lowRel);
                string compositeKey = lowRel + "|" + searchPattern.ToLowerInvariant();
                List<string> rels;
                if (_byDirAndFile.TryGetValue(compositeKey, out rels) && rels.Count > 0)
                {
                    string[] result = new string[rels.Count];
                    for (int i = 0; i < rels.Count; i++)
                    {
                        result[i] = cleanPath + "/" + rels[i];
                    }
                    return result;
                }
            }

            // Fallback: real filesystem walk with case-insensitive filename matching
            if (!Directory.Exists(path)) return new string[0];
            try
            {
                if (string.IsNullOrEmpty(searchPattern) || searchPattern == "*")
                {
                    return Directory.GetFiles(path, "*", searchOption);
                }
                bool isLiteral = (searchPattern.IndexOf('*') < 0 && searchPattern.IndexOf('?') < 0);
                if (isLiteral)
                {
                    string[] all = Directory.GetFiles(path, "*", searchOption);
                    List<string> matched = new List<string>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        string fn = Path.GetFileName(all[i]);
                        if (string.Equals(fn, searchPattern, StringComparison.OrdinalIgnoreCase))
                            matched.Add(all[i]);
                    }
                    return matched.ToArray();
                }
                return Directory.GetFiles(path, searchPattern, searchOption);
            }
            catch
            {
                return new string[0];
            }
        }

        /// <summary>
        /// Fast-populates MU3.Data.DataManager._fumenAnalysisData from LoadBoost's
        /// /sdcard/OngekiDX/data_fumen_analysis_cache.bin (takes ~0.02s instead of parsing thousands of .ogkr files).
        /// </summary>
        public static bool TryPopulateFumenAnalysisCache(object dataManager)
        {
            if (dataManager == null) return false;
            OngekiSettings.EnsureLoaded();
            if (OngekiSettings.BypassDataCache)
            {
                Debug.Log("[OngekiDX] BypassDataCache=ON: skipping data_fumen_analysis_cache.bin (scanning .ogkr directly)");
                return false;
            }
            string cachePath = PathRedirect.RootPath + "/data_fumen_analysis_cache.bin";
            if (!File.Exists(cachePath))
            {
                Debug.Log("[OngekiDX] data_fumen_analysis_cache.bin not found, falling back to .ogkr scan");
                return false;
            }
            try
            {
                Type dmType = dataManager.GetType();
                FieldInfo dictField = dmType.GetField("_fumenAnalysisData", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (dictField == null) return false;

                Type dictType = dictField.FieldType; // Dictionary<int, FumenAnalysisData>
                Type[] genArgs = dictType.GetGenericArguments();
                if (genArgs.Length != 2) return false;
                Type valType = genArgs[1]; // MU3.Data.FumenAnalysisData

                FieldInfo fIsExist = valType.GetField("isExist");
                FieldInfo fBpm = valType.GetField("bpm");
                FieldInfo fPlat = valType.GetField("platinumScoreMax");
                FieldInfo fDesigner = valType.GetField("notesDesignerName");

                System.Collections.IDictionary dict = (System.Collections.IDictionary)Activator.CreateInstance(dictType);
                int count = 0;
                using (FileStream fs = File.OpenRead(cachePath))
                using (BinaryReader br = new BinaryReader(fs))
                {
                    while (br.BaseStream.Position < br.BaseStream.Length)
                    {
                        int key = br.ReadInt32();
                        bool isExist = br.ReadBoolean();
                        int bpm = br.ReadInt32();
                        int platMax = br.ReadInt32();
                        string designer = br.ReadString();

                        object entry = Activator.CreateInstance(valType);
                        fIsExist.SetValue(entry, isExist);
                        fBpm.SetValue(entry, bpm);
                        fPlat.SetValue(entry, platMax);
                        fDesigner.SetValue(entry, designer);
                        dict[key] = entry;
                        count++;
                    }
                }
                dictField.SetValue(dataManager, dict);
                Debug.Log("[OngekiDX] Loaded data_fumen_analysis_cache.bin OK: " + count + " charts! (XML cache hits=" + _hits + ", misses=" + _misses + ")");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] Failed to load fumen cache: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }
    }
}

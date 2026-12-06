using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AMDaemon;
using AMDaemon.Allnet;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Full managed C# backend for AMDaemon.Api on Android (inspired by KanadeDX).
    /// Methods here match AMDaemon.Api P/Invoke names and are wired automatically
    /// by OngekiPatcher via Mono.Cecil.
    /// </summary>
    public static class AMDaemonBackend
    {
        // Cached native UTF-16 string pointers for Marshal.PtrToStringUni()
        private static readonly Dictionary<string, IntPtr> _strCache = new Dictionary<string, IntPtr>();

        private static IntPtr StrPtr(string s)
        {
            if (s == null) s = "";
            IntPtr p;
            if (!_strCache.TryGetValue(s, out p))
            {
                p = Marshal.StringToHGlobalUni(s);
                _strCache[s] = p;
            }
            return p;
        }

        // Fixed dummy object handles (non-zero so AMDaemon.NET wrappers treat them as valid)
        private static readonly IntPtr PTR_DUMMY_1       = new IntPtr(0x1001);
        private static readonly IntPtr PTR_INPUT_SYS     = new IntPtr(0x2000);
        private static readonly IntPtr PTR_INPUT_P0      = new IntPtr(0x2001);
        private static readonly IntPtr PTR_OUTPUT_SYS    = new IntPtr(0x3000);
        private static readonly IntPtr PTR_OUTPUT_P0     = new IntPtr(0x3001);
        private static readonly IntPtr PTR_AIME_UNIT0    = new IntPtr(0x4001);
        private static readonly IntPtr PTR_AIME_RESULT   = new IntPtr(0x4002);
        private static readonly IntPtr PTR_CREDIT_UNIT0  = new IntPtr(0x5001);
        private static readonly IntPtr PTR_CREDIT_CFG    = new IntPtr(0x5002);
        private static readonly IntPtr PTR_NET_PROP      = new IntPtr(0x6001);
        private static readonly IntPtr PTR_KEYCHIP_ID    = new IntPtr(0x7001);
        private static readonly IntPtr PTR_BOARD_ID      = new IntPtr(0x7002);
        private static readonly IntPtr PTR_REQ_DONE_OK   = new IntPtr(0x8001);

        // Runtime config (loaded from OngekiSettings / segatools.ini + live ALL.Net PowerOn / AimeDB)
        private static bool _configLoaded = false;
        private static string _allnetHost = "localhost";
        private static string _aimedbHost = "";
        private static string _serverHost = "localhost";
        private static string _serverUri = "http://localhost/";
        private static string _locationName = "OngekiDX";
        private static uint _locationId = 1u;
        private static string _keychipId = "A63E-01A99999999";
        private static string _boardId = "A63E-01A99999999";
        private static string _aimeAccessCode = "00000000000000000000";
        private static uint _aimeId = 1000001u;
        private static bool _aimeIdResolved = false;
        public static volatile string NetworkStatusText = "未认证 (离线/访客可用)";
        public static volatile bool AllnetAuthOk = false;

        // Option list
        private static List<string> _optionNames;

        // Backup state
        private static bool _backupAsync = false;
        private static bool _backupSetupOk = false;
        private static int _backupCount = 0;
        private static readonly List<IntPtr> _backupBufs = new List<IntPtr>();
        private static readonly List<int> _backupSizes = new List<int>();
        private static readonly List<BackupRecordStatus> _backupStatuses = new List<BackupRecordStatus>();

        // Sequence state
        private static bool _isPlaying = false;
        private static bool _isTest = false;
        private static uint _playingAimeId = 0;

        // Aime state
        private static bool _aimeBusy = false;
        private static AimeCommand _aimeCmd = 0;
        private static bool _aimeHasResult = false;
        private static float _aimeScanStartTime = 0f;
        private static bool _nfcOverrodeAccessCode = false;
        private static volatile bool _aimeResolveInFlight = false;
        private static float _virtualTapQueuedUntil = 0f;
        private static readonly object _nfcPendingLock = new object();
        private static bool _nfcPendingReady = false;
        private static string _nfcPendingCode = null;
        private static uint _nfcPendingAimeId = 0u;
        private static bool _nfcPendingHasAimeId = false;
        private static bool _nfcPendingIsVirtual = false;
        private static long _nfcPendingTimestampTicks = 0L;

        public static bool IsAimeScanning
        {
            get { return _aimeBusy; }
        }

        private static byte[] ZlibCompress(byte[] raw)
        {
            return PureDeflateStream.ZlibCompress(raw);
        }

        private static byte[] ZlibDecompress(byte[] zdata)
        {
            return PureDeflateStream.ZlibDecompress(zdata);
        }

        private static void ParseSegatoolsIni()
        {
            try
            {
                string iniPath = PathRedirect.RootPath + "/segatools.ini";
                if (!File.Exists(iniPath)) return;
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
                    if (section == "dns" && k == "default" && !string.IsNullOrEmpty(v)) _allnetHost = v;
                    else if (section == "dns" && k == "aimedb" && !string.IsNullOrEmpty(v)) _aimedbHost = v;
                    else if (section == "keychip" && k == "id" && !string.IsNullOrEmpty(v)) _keychipId = v;
                }
            }
            catch { }
        }

        private static void DoAllnetPowerOn()
        {
            if (string.IsNullOrEmpty(_allnetHost) || _allnetHost.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                AllnetAuthOk = false;
                NetworkStatusText = "离线/访客模式 (未配置联机服务器)";
                return;
            }
            try
            {
                // Extract 11-char keychip serial without hyphen (e.g. A63E-01A99999999 -> A63E01A9999)
                string cleanKc = _keychipId.Replace("-", "");
                string serial11 = cleanKc.Length >= 11 ? cleanKc.Substring(0, 11) : cleanKc;
                string payloadStr = "game_id=SDDT&ver=1.50&serial=" + serial11 +
                    "&ip=192.168.162.11&firm_ver=1&boot_ver=1&encode=UTF-8&format_ver=3&hops=1&token=123456\r\n";
                byte[] body = Encoding.ASCII.GetBytes(Convert.ToBase64String(ZlibCompress(Encoding.ASCII.GetBytes(payloadStr))));

                string url = "http://" + _allnetHost + "/sys/servlet/PowerOn";
                Debug.Log("[OngekiDX] ALL.Net PowerOn -> " + url + " (serial=" + serial11 + ")");
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = 16;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ServicePoint.Expect100Continue = false;
                req.KeepAlive = false;
                req.UserAgent = "ALL.Net";
                req.Headers["Pragma"] = "DFI";
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.ContentLength = body.Length;
                using (Stream rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[4096];
                    int n;
                    while (s != null && (n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    string rawText = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                    string decText = rawText;
                    if (!rawText.Contains("stat="))
                    {
                        try { decText = Encoding.UTF8.GetString(ZlibDecompress(Convert.FromBase64String(rawText))).Trim(); }
                        catch { }
                    }
                    Debug.Log("[OngekiDX] ALL.Net PowerOn resp: " + decText);
                    if (decText.Contains("stat=1"))
                    {
                        AllnetAuthOk = true;
                        NativeShims.ClearOfflineCooldown();
                        string[] parts = decText.Split('&');
                        for (int i = 0; i < parts.Length; i++)
                        {
                            int eq = parts[i].IndexOf('=');
                            if (eq <= 0) continue;
                            string k = parts[i].Substring(0, eq);
                            string v = parts[i].Substring(eq + 1);
                            if (k == "uri" && !string.IsNullOrEmpty(v)) _serverUri = v;
                            else if (k == "host" && !string.IsNullOrEmpty(v)) _serverHost = v;
                            else if (k == "name" && !string.IsNullOrEmpty(v)) _locationName = v;
                            else if (k == "place_id") { uint pid; if (uint.TryParse(v, out pid)) _locationId = pid; }
                        }
                        try
                        {
                            Uri u = new Uri(_serverUri);
                            if (!string.IsNullOrEmpty(u.Host)) _serverHost = u.Host;
                        }
                        catch { }
                        NetworkStatusText = "ALL.Net 在线: " + _serverHost + " (" + _locationName + ")";
                    }
                    else
                    {
                        AllnetAuthOk = false;
                        NetworkStatusText = "ALL.Net 返回异常: " + (decText.Length > 40 ? decText.Substring(0, 40) : decText);
                    }
                }
            }
            catch (Exception ex)
            {
                AllnetAuthOk = false;
                NetworkStatusText = "离线/连接失败: " + ex.Message;
                Debug.LogWarning("[OngekiDX] ALL.Net PowerOn failed (offline fallback): " + ex.Message);
            }
        }

        private static byte[] HexToBytes(string hex, int expectedBytes)
        {
            byte[] res = new byte[expectedBytes];
            if (string.IsNullOrEmpty(hex)) return res;
            int n = Math.Min(expectedBytes, hex.Length / 2);
            for (int i = 0; i < n; i++)
            {
                try
                {
                    res[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                }
                catch { res[i] = 0; }
            }
            return res;
        }

        private static string DecodeBcd10(byte[] buf, int offset)
        {
            if (buf == null || offset + 10 > buf.Length) return null;
            StringBuilder sb = new StringBuilder(20);
            bool anyNonZero = false;
            for (int i = 0; i < 10; i++)
            {
                int b = buf[offset + i];
                int hi = (b >> 4) & 0x0F;
                int lo = b & 0x0F;
                if (hi > 9 || lo > 9) return null;
                if (hi != 0 || lo != 0) anyNonZero = true;
                sb.Append((char)('0' + hi));
                sb.Append((char)('0' + lo));
            }
            return anyNonZero ? sb.ToString() : null;
        }

        private static byte[] SendAimeDbPacket(byte[] pkt, int minRespBytes)
        {
            if (OngekiSettings.ForceOffline || string.IsNullOrEmpty(_aimedbHost) ||
                _aimedbHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                byte[] key = Encoding.ASCII.GetBytes("Copyright(C)SEGA");
                byte[] enc;
                using (RijndaelManaged aes = new RijndaelManaged())
                {
                    aes.KeySize = 128; aes.BlockSize = 128; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
                    aes.Key = key;
                    using (ICryptoTransform t = aes.CreateEncryptor()) enc = t.TransformFinalBlock(pkt, 0, pkt.Length);
                }

                int timeoutMs = AllnetAuthOk ? 5000 : 2500;
                using (TcpClient tcp = new TcpClient())
                {
                    IAsyncResult ar = tcp.BeginConnect(_aimedbHost, 22345, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
                    {
                        try { tcp.Close(); } catch { }
                        return null;
                    }
                    tcp.EndConnect(ar);
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    NetworkStream ns = tcp.GetStream();
                    ns.Write(enc, 0, enc.Length);
                    byte[] respEnc = new byte[320];
                    int total = 0;
                    while (total < minRespBytes)
                    {
                        int r = ns.Read(respEnc, total, respEnc.Length - total);
                        if (r <= 0) break;
                        total += r;
                    }
                    int decLen = total - (total % 16);
                    if (decLen < minRespBytes) return null;
                    using (RijndaelManaged aes = new RijndaelManaged())
                    {
                        aes.KeySize = 128; aes.BlockSize = 128; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
                        aes.Key = key;
                        using (ICryptoTransform t = aes.CreateDecryptor())
                            return t.TransformFinalBlock(respEnc, 0, decLen);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] AimeDB request failed: " + ex.Message);
                return null;
            }
        }

        private static byte[] BuildAimeDbHeader(ushort cmd, int len)
        {
            byte[] pkt = new byte[len];
            pkt[0] = 0x3E; pkt[1] = 0xA1;
            pkt[2] = 0x87; pkt[3] = 0x30;
            pkt[4] = (byte)(cmd & 0xFF); pkt[5] = (byte)((cmd >> 8) & 0xFF);
            pkt[6] = (byte)(len & 0xFF); pkt[7] = (byte)((len >> 8) & 0xFF);
            byte[] gid = Encoding.ASCII.GetBytes("SDDT");
            Array.Copy(gid, 0, pkt, 0x0A, 4);
            string cleanKc = (_keychipId ?? "").Replace("-", "");
            byte[] kcb = Encoding.ASCII.GetBytes(cleanKc.Length >= 11 ? cleanKc.Substring(0, 11) : cleanKc);
            Array.Copy(kcb, 0, pkt, 0x14, Math.Min(kcb.Length, 11));
            return pkt;
        }

        private static uint ComputeFallbackAimeId(string code20)
        {
            if (string.IsNullOrEmpty(code20)) return 1000001u;
            uint h = 2166136261u;
            for (int ci = 0; ci < code20.Length; ci++)
                h = (h ^ (uint)code20[ci]) * 16777619u;
            return 1000000u + (h % 8999999u);
        }

        private static bool LookupAimeIdByAccessCode(string accessCode20, out uint outAimeId)
        {
            outAimeId = 0u;
            if (OngekiSettings.ForceOffline || string.IsNullOrEmpty(_aimedbHost) ||
                _aimedbHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
            byte[] pkt = BuildAimeDbHeader(0x000F, 48); // lookup2
            byte[] bcd = new byte[10];
            AccessCode_make(accessCode20, "", bcd, 10);
            Array.Copy(bcd, 0, pkt, 0x20, 10);

            byte[] respDec = SendAimeDbPacket(pkt, 32);
            if (respDec != null && respDec.Length >= 36)
            {
                ushort status = (ushort)(respDec[8] | (respDec[9] << 8));
                uint uid = (uint)(respDec[0x20] | (respDec[0x21] << 8) | (respDec[0x22] << 16) | (respDec[0x23] << 24));
                Debug.Log("[OngekiDX] AimeDB lookup (" + _aimedbHost + "): status=" + status + " aimeId=" + uid);
                if (status == 1 && uid != 0u && uid != 0xFFFFFFFFu)
                {
                    outAimeId = uid;
                    return true;
                }
                // Card not yet registered on server -> auto-register via AimeDB register (0x0005)
                if (status == 1 && (uid == 0u || uid == 0xFFFFFFFFu))
                {
                    byte[] regPkt = BuildAimeDbHeader(0x0005, 48);
                    Array.Copy(bcd, 0, regPkt, 0x20, 10);
                    byte[] regResp = SendAimeDbPacket(regPkt, 36);
                    if (regResp != null && regResp.Length >= 36)
                    {
                        ushort rStatus = (ushort)(regResp[8] | (regResp[9] << 8));
                        uint rUid = (uint)(regResp[0x20] | (regResp[0x21] << 8) | (regResp[0x22] << 16) | (regResp[0x23] << 24));
                        Debug.Log("[OngekiDX] AimeDB register (" + _aimedbHost + "): status=" + rStatus + " aimeId=" + rUid);
                        if (rStatus == 1 && rUid != 0u && rUid != 0xFFFFFFFFu)
                        {
                            outAimeId = rUid;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Resolves a FeliCa / Amusement IC card's 8-byte IDm + 8-byte PMm to a 20-digit Aime Access Code
        /// via AimeDB felica_lookup2 (0x0011) / felica_lookup (0x0001), with a deterministic offline fallback.
        /// Call from a background thread to avoid blocking the render thread.
        /// </summary>
        public static string ResolveFeliCaAccessCode(string idmHex, string pmmHex, out uint outAimeId, out bool hasAimeId)
        {
            EnsureConfig();
            outAimeId = 0u;
            hasAimeId = false;

            // Deterministic offline 20-digit fallback derived from 8-byte IDm (never starts with '3')
            string fallbackCode = "00000000000000000000";
            try
            {
                ulong idmVal;
                if (ulong.TryParse(idmHex, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out idmVal))
                {
                    string dec = idmVal.ToString("D20", System.Globalization.CultureInfo.InvariantCulture);
                    fallbackCode = "0" + dec.Substring(dec.Length - 19, 19);
                }
            }
            catch { }

            if (OngekiSettings.ForceOffline || string.IsNullOrEmpty(_aimedbHost))
                return fallbackCode;

            byte[] idmBytes = HexToBytes(idmHex, 8);
            byte[] pmmBytes = HexToBytes(pmmHex, 8);

            // 1. Try felica_lookup2 (cmd 0x0011) -> returns both aimeId and 20-digit BCD accessCode
            byte[] pkt2 = BuildAimeDbHeader(0x0011, 48);
            Array.Copy(idmBytes, 0, pkt2, 0x20, 8);
            Array.Copy(pmmBytes, 0, pkt2, 0x28, 8);
            byte[] resp2 = SendAimeDbPacket(pkt2, 48);
            if (resp2 != null && resp2.Length >= 48)
            {
                ushort status = (ushort)(resp2[8] | (resp2[9] << 8));
                uint uid = (uint)(resp2[0x20] | (resp2[0x21] << 8) | (resp2[0x22] << 16) | (resp2[0x23] << 24));
                string code = DecodeBcd10(resp2, 0x24);
                Debug.Log("[OngekiDX] AimeDB felica_lookup2: status=" + status + " aimeId=" + uid + " codeOk=" + (!string.IsNullOrEmpty(code)));
                if (status == 1 && !string.IsNullOrEmpty(code))
                {
                    if (uid != 0u && uid != 0xFFFFFFFFu)
                    {
                        outAimeId = uid;
                        hasAimeId = true;
                    }
                    return code;
                }
            }

            // 2. Fallback to legacy felica_lookup (cmd 0x0001) -> returns 20-digit BCD accessCode at 0x24
            byte[] pkt1 = BuildAimeDbHeader(0x0001, 48);
            Array.Copy(idmBytes, 0, pkt1, 0x20, 8);
            Array.Copy(pmmBytes, 0, pkt1, 0x28, 8);
            byte[] resp1 = SendAimeDbPacket(pkt1, 48);
            if (resp1 != null && resp1.Length >= 48)
            {
                ushort status = (ushort)(resp1[8] | (resp1[9] << 8));
                string code = DecodeBcd10(resp1, 0x24);
                Debug.Log("[OngekiDX] AimeDB felica_lookup: status=" + status + " codeOk=" + (!string.IsNullOrEmpty(code)));
                if (status == 1 && !string.IsNullOrEmpty(code))
                    return code;
            }

            return fallbackCode;
        }

        /// <summary>
        /// Queues a physically scanned NFC card for AMDaemonBackend.Core_execute() without blocking the main thread.
        /// </summary>
        public static void PresentNfcCardAsync(string accessCode20, uint preResolvedAimeId, bool hasPreResolvedAimeId)
        {
            string digits = OngekiSettings.OnlyDigits(accessCode20);
            if (digits.Length == 0) return;
            string normalized = digits.Length >= 20 ? digits.Substring(0, 20) : digits.PadRight(20, '0');

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                if (!OngekiSettings.ForceOffline && !AllnetAuthOk)
                    DoAllnetPowerOn();
                uint resolvedId = preResolvedAimeId;
                bool resolvedOk = hasPreResolvedAimeId && resolvedId != 0u && resolvedId != 0xFFFFFFFFu;
                if (!resolvedOk)
                {
                    uint lookedUp;
                    if (LookupAimeIdByAccessCode(normalized, out lookedUp))
                    {
                        resolvedId = lookedUp;
                        resolvedOk = true;
                    }
                }
                lock (_nfcPendingLock)
                {
                    _nfcPendingCode = normalized;
                    _nfcPendingAimeId = resolvedId;
                    _nfcPendingHasAimeId = resolvedOk;
                    _nfcPendingIsVirtual = false;
                    _nfcPendingTimestampTicks = DateTime.UtcNow.Ticks;
                    _nfcPendingReady = true;
                }
            });
        }

        private static void ResolveAimeIdFromServer()
        {
            if (_aimeIdResolved) return;
            uint uid;
            if (LookupAimeIdByAccessCode(_aimeAccessCode, out uid))
            {
                _aimeId = uid;
                _aimeIdResolved = true;
            }
        }

        public static void SyncFromSettings()
        {
            OngekiSettings.EnsureLoaded();
            if (!string.IsNullOrEmpty(OngekiSettings.AllnetHost))
            {
                _allnetHost = OngekiSettings.AllnetHost.Trim();
                _serverHost = _allnetHost;
                _serverUri = _allnetHost.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             _allnetHost.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? _allnetHost
                    : ("http://" + _allnetHost + "/");
            }
            _aimedbHost = string.IsNullOrEmpty(OngekiSettings.AimeDbHost) ? _allnetHost : OngekiSettings.AimeDbHost.Trim();
            if (!string.IsNullOrEmpty(OngekiSettings.KeychipId)) _keychipId = OngekiSettings.KeychipId.Trim();
            if (!string.IsNullOrEmpty(OngekiSettings.BoardId)) _boardId = OngekiSettings.BoardId.Trim();
            string digits = OngekiSettings.OnlyDigits(OngekiSettings.AimeAccessCode);
            if (digits.Length > 0)
                _aimeAccessCode = digits.Length >= 20 ? digits.Substring(0, 20) : digits.PadRight(20, '0');
            _aimeIdResolved = false;
        }

        public static void ReloadNetworkAndReconnect()
        {
            SyncFromSettings();
            NativeShims.ClearOfflineCooldown();
            if (OngekiSettings.ForceOffline)
            {
                AllnetAuthOk = false;
                NetworkStatusText = "强制离线模式 (访客游玩)";
                return;
            }
            NetworkStatusText = "正在连接 ALL.Net (" + _allnetHost + ")...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                DoAllnetPowerOn();
                ResolveAimeIdFromServer();
                if (AllnetAuthOk)
                    NetworkStatusText = "已连接 " + _serverHost + " | AimeID=" + _aimeId;
            });
        }

        private static void EnsureConfig()
        {
            if (_configLoaded) return;
            _configLoaded = true;
            SyncFromSettings();
            if (OngekiSettings.ForceOffline)
            {
                AllnetAuthOk = false;
                NetworkStatusText = "强制离线模式 (访客游玩)";
            }
            else
            {
                DoAllnetPowerOn();
            }
            Debug.Log("[OngekiDX] AMDaemonBackend initialized: server=" + _serverUri + " host=" + _serverHost + " keychip=" + _keychipId + " aime=" + _aimeAccessCode + " offline=" + OngekiSettings.ForceOffline);
        }

        private static void EnsureOptions()
        {
            if (_optionNames != null) return;
            _optionNames = new List<string>();
            OngekiSettings.EnsureLoaded();
            if (!OngekiSettings.OptionEnabled)
            {
                Debug.Log("[OngekiDX] AMDaemonBackend: Option disabled by user setting.");
                return;
            }
            try
            {
                string optRoot = OngekiSettings.GetEffectiveOptionDir();
                if (Directory.Exists(optRoot))
                {
                    string[] dirs = Directory.GetDirectories(optRoot);
                    Array.Sort(dirs);
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        if (File.Exists(dirs[i] + "/DataConfig.xml") || File.Exists(dirs[i] + "/DataConfig.Xml"))
                            _optionNames.Add(Path.GetFileName(dirs[i]));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] Option scan err: " + ex.Message);
            }
            Debug.Log("[OngekiDX] Found " + _optionNames.Count + " option directories");
        }

        // =================== CORE ===================
        public static IntPtr Core_getLibraryVersion() { return StrPtr("3.3.0"); }
        public static bool Core_isReady() { EnsureConfig(); return true; }
        public static bool Core_isExited() { return false; }
        public static int Core_getPlayerCount() { return 1; }
        public static IntPtr Core_getLanguage() { return StrPtr("ja"); }
        public static bool Core_changeLanguage(string language) { return true; }
        public static void Core_kill(NextProcess nextProcess) { }
        public static void Core_reboot() { }
        public static IntPtr Core_preloadDataSection() { return PTR_REQ_DONE_OK; }

        public static void Core_execute()
        {
            EnsureConfig();
            OngekiTouchUI.PollInputFrame();

            // Process physical NFC or async virtual Aime card result (with 3s grace window if scan started slightly later)
            bool hasPending = false;
            string pCode = null;
            uint pId = 0u;
            bool pHasId = false;
            bool pIsVirtual = false;
            lock (_nfcPendingLock)
            {
                if (_nfcPendingReady)
                {
                    if (_aimeBusy)
                    {
                        hasPending = true;
                        pCode = _nfcPendingCode;
                        pId = _nfcPendingAimeId;
                        pHasId = _nfcPendingHasAimeId;
                        pIsVirtual = _nfcPendingIsVirtual;
                        _nfcPendingReady = false;
                        _nfcPendingCode = null;
                    }
                    else if ((DateTime.UtcNow.Ticks - _nfcPendingTimestampTicks) > TimeSpan.TicksPerSecond * 3L)
                    {
                        _nfcPendingReady = false;
                        _nfcPendingCode = null;
                    }
                }
            }
            if (hasPending && _aimeBusy && !string.IsNullOrEmpty(pCode))
            {
                _aimeAccessCode = pCode;
                _nfcOverrodeAccessCode = !pIsVirtual;
                if (pHasId)
                {
                    _aimeId = pId;
                    _aimeIdResolved = true;
                }
                else
                {
                    _aimeId = ComputeFallbackAimeId(pCode);
                    _aimeIdResolved = OngekiSettings.ForceOffline;
                }
                _aimeResolveInFlight = false;
                _aimeBusy = false;
                _aimeHasResult = true;
                Debug.Log("[OngekiDX] " + (pIsVirtual ? "Virtual" : "Physical NFC") + " Aime card presented! aimeId=" + _aimeId);
            }

            // Process virtual Aime tap asynchronously (never blocks Unity main thread; 3s grace if tapped slightly early)
            if (OngekiTouchUI.AimeTapRequested)
            {
                OngekiTouchUI.AimeTapRequested = false;
                _virtualTapQueuedUntil = Time.realtimeSinceStartup + 3.0f;
            }
            if (_aimeBusy && !_aimeResolveInFlight && _virtualTapQueuedUntil > Time.realtimeSinceStartup)
            {
                _virtualTapQueuedUntil = 0f;
                if (_nfcOverrodeAccessCode)
                {
                    _nfcOverrodeAccessCode = false;
                    SyncFromSettings();
                }
                if (OngekiSettings.ForceOffline || (_aimeIdResolved && AllnetAuthOk))
                {
                    if (!_aimeIdResolved) _aimeId = ComputeFallbackAimeId(_aimeAccessCode);
                    _aimeBusy = false;
                    _aimeHasResult = true;
                    Debug.Log("[OngekiDX] Virtual Aime card presented (fast-path)! aimeId=" + _aimeId);
                }
                else
                {
                    _aimeResolveInFlight = true;
                    string targetCode = _aimeAccessCode;
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            if (!AllnetAuthOk) DoAllnetPowerOn();
                            uint uid = 0u;
                            bool ok = LookupAimeIdByAccessCode(targetCode, out uid);
                            lock (_nfcPendingLock)
                            {
                                _nfcPendingCode = targetCode;
                                _nfcPendingAimeId = ok ? uid : ComputeFallbackAimeId(targetCode);
                                _nfcPendingHasAimeId = ok;
                                _nfcPendingIsVirtual = true;
                                _nfcPendingTimestampTicks = DateTime.UtcNow.Ticks;
                                _nfcPendingReady = true;
                            }
                        }
                        finally
                        {
                            _aimeResolveInFlight = false;
                        }
                    });
                }
            }
            // Auto-complete scan if user tapped just before busy
            if (_aimeBusy && _aimeScanStartTime > 0f && (Time.realtimeSinceStartup - _aimeScanStartTime) > 120f)
            {
                _aimeScanStartTime = Time.realtimeSinceStartup;
            }
        }

        // =================== VERSION ===================
        public static uint Version_MajorLimit_get() { return 999u; }
        public static uint Version_MinorLimit_get() { return 999u; }
        public static uint Version_PatchLimit_get() { return 999u; }
        public static uint Version_make_fromParts(uint major, uint minor, uint patch)
        {
            return ((major & 0xFFu) << 16) | ((minor & 0xFFu) << 8) | (patch & 0xFFu);
        }
        public static uint Version_major(uint value) { return (value >> 16) & 0xFFu; }
        public static uint Version_minor(uint value) { return (value >> 8) & 0xFFu; }
        public static uint Version_patch(uint value) { return value & 0xFFu; }
        public static IntPtr Version_toString(uint value, bool withoutPatch)
        {
            uint ma = Version_major(value), mi = Version_minor(value), pa = Version_patch(value);
            return StrPtr(withoutPatch ? string.Format("{0}.{1:00}", ma, mi) : string.Format("{0}.{1:00}.{2:00}", ma, mi, pa));
        }

        // =================== APPIMAGE ===================
        public static uint AppImage_getCurrentVersion()
        {
            // ONGEKI Re:Fresh 1.50.00 from RomConfig.xml
            return Version_make_fromParts(1u, 50u, 0u);
        }
        public static ulong AppImage_getCreationTime() { return 1700000000UL; }
        public static IntPtr AppImage_getOptionMountRootPath() { return StrPtr(PathRedirect.GetOptionPath()); }
        public static int AppImage_getOptionCount() { EnsureOptions(); return _optionNames.Count; }
        public static IntPtr AppImage_getOptionInfo(int index)
        {
            EnsureOptions();
            if (index < 0 || index >= _optionNames.Count) return IntPtr.Zero;
            return new IntPtr(0x9000 + index);
        }
        public static bool AppImage_existsOption(string optionName)
        {
            EnsureOptions();
            return _optionNames.Contains(optionName);
        }
        public static IntPtr AppImage_makeOptionMountPath(string optionName)
        {
            return StrPtr(OngekiSettings.GetEffectiveOptionDir() + "/" + optionName);
        }
        public static ulong OptionImageInfo_creationTime_get(IntPtr info) { return 1700000000UL; }
        public static IntPtr OptionImageInfo_name_get(IntPtr info)
        {
            EnsureOptions();
            int idx = info.ToInt32() - 0x9000;
            if (idx >= 0 && idx < _optionNames.Count) return StrPtr(_optionNames[idx]);
            return StrPtr("");
        }

        // =================== SYSTEM & SERIALID ===================
        public static IntPtr System_getGameId() { return StrPtr("SDDT"); }
        public static RegionCode System_getRegionCode() { return RegionCode.Japan; }
        public static uint System_getModelType() { return 0u; }
        public static bool System_isDevelop() { return false; }
        public static IntPtr System_getAppRootPath() { return StrPtr(PathRedirect.RootPath + "/"); }
        public static IntPtr System_getKeychipId() { EnsureConfig(); return PTR_KEYCHIP_ID; }
        public static IntPtr System_getBoardId() { EnsureConfig(); return PTR_BOARD_ID; }

        public static IntPtr SerialId_id_value(IntPtr serialId)
        {
            EnsureConfig();
            return StrPtr(serialId == PTR_BOARD_ID ? _boardId : _keychipId);
        }
        public static IntPtr SerialId_shortId_value(IntPtr serialId)
        {
            EnsureConfig();
            string full = (serialId == PTR_BOARD_ID ? _boardId : _keychipId).Replace("-", "");
            return StrPtr(full.Length > 11 ? full.Substring(0, 11) : full);
        }
        public static bool SerialId_empty(IntPtr serialId) { return false; }
        public static IntPtr SerialId_toString(IntPtr serialId, bool useShort)
        {
            return useShort ? SerialId_shortId_value(serialId) : SerialId_id_value(serialId);
        }
        public static bool SerialId_operator_equals(IntPtr a, IntPtr b) { return a == b; }

        // =================== REQUEST STATE ===================
        public static bool RequestState_isSent(IntPtr state) { return state != IntPtr.Zero; }
        public static bool RequestState_isDone(IntPtr state) { return state != IntPtr.Zero; }
        public static bool RequestState_isSucceeded(IntPtr state) { return state != IntPtr.Zero; }

        // =================== BACKUP (Real file persistence!) ===================
        public static int Backup_getMaxRecordCount() { return 16; }
        public static bool Backup_isAsync() { return _backupAsync; }
        public static void Backup_setAsync(bool async) { _backupAsync = async; }
        public static bool Backup_isBusy() { return false; }
        public static bool Backup_isSetupSucceeded() { return _backupSetupOk; }
        public static int Backup_getRecordCount() { return _backupCount; }

        private static string BackupFilePath(int idx)
        {
            string dir = Path.Combine(Application.persistentDataPath, "am_backup");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return Path.Combine(dir, "record_" + idx + ".bin");
        }

        // Called via OngekiPatcher passing object (Api.BackupRecord[])
        public static IntPtr Backup_setupRecords(Array records, int count, string gameId)
        {
            _backupBufs.Clear();
            _backupSizes.Clear();
            _backupStatuses.Clear();
            _backupCount = 0;

            if (records != null)
            {
                int n = Math.Min(count, records.Length);
                for (int i = 0; i < n; i++)
                {
                    object rec = records.GetValue(i);
                    Type rt = rec.GetType();
                    IntPtr addr = (IntPtr)rt.GetField("Address").GetValue(rec);
                    IntPtr szPtr = (IntPtr)rt.GetField("Size").GetValue(rec);
                    int sz = szPtr.ToInt32();
                    _backupBufs.Add(addr);
                    _backupSizes.Add(sz);

                    string fpath = BackupFilePath(i);
                    if (File.Exists(fpath))
                    {
                        try
                        {
                            byte[] data = File.ReadAllBytes(fpath);
                            if (data.Length == sz && addr != IntPtr.Zero)
                            {
                                Marshal.Copy(data, 0, addr, sz);
                                _backupStatuses.Add(BackupRecordStatus.Valid);
                                continue;
                            }
                        }
                        catch { }
                    }
                    _backupStatuses.Add(BackupRecordStatus.BrokenData);
                }
                _backupCount = n;
            }
            _backupSetupOk = true;
            Debug.Log("[OngekiDX] Backup_setupRecords count=" + _backupCount);
            return PTR_REQ_DONE_OK;
        }

        public static BackupRecordStatus Backup_getRecordStatus(int recordIndex)
        {
            if (recordIndex >= 0 && recordIndex < _backupStatuses.Count)
                return _backupStatuses[recordIndex];
            return BackupRecordStatus.BrokenData;
        }

        public static IntPtr Backup_saveRecord(int recordIndex)
        {
            SaveRecordToDisk(recordIndex);
            return PTR_REQ_DONE_OK;
        }

        public static IntPtr Backup_saveAllRecords()
        {
            for (int i = 0; i < _backupCount; i++) SaveRecordToDisk(i);
            return PTR_REQ_DONE_OK;
        }

        public static bool Backup_executeSave()
        {
            for (int i = 0; i < _backupCount; i++) SaveRecordToDisk(i);
            return true;
        }

        private static void SaveRecordToDisk(int idx)
        {
            if (idx < 0 || idx >= _backupBufs.Count) return;
            try
            {
                IntPtr addr = _backupBufs[idx];
                int sz = _backupSizes[idx];
                if (addr != IntPtr.Zero && sz > 0)
                {
                    byte[] data = new byte[sz];
                    Marshal.Copy(addr, data, 0, sz);
                    File.WriteAllBytes(BackupFilePath(idx), data);
                    _backupStatuses[idx] = BackupRecordStatus.Valid;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] Backup save err: " + ex.Message);
            }
        }

        // =================== NETWORK & ALL.NET ===================
        public static bool Network_isAvailable() { return true; }
        public static bool Network_isLanAvailable() { return true; }
        public static bool Network_isLocationLanAvailable() { return true; }
        public static bool Network_isWanAvailable() { return true; }
        public static IntPtr Network_getProperty() { return PTR_NET_PROP; }
        public static IntPtr Network_getPowerOnTestInfo() { return PTR_DUMMY_1; }
        public static IntPtr Network_getTestInfo() { return PTR_DUMMY_1; }
        public static bool Network_canStartTest() { return false; }
        public static bool Network_startTest() { return false; }

        public static bool NetworkTestInfo_isRunning(IntPtr info) { return false; }
        public static bool NetworkTestInfo_isCompleted(IntPtr info) { return true; }
        public static bool NetworkTestInfo_isAvailableItem(IntPtr info, NetworkTestItem item) { return false; }
        public static int NetworkTestInfo_getAvailableItemCount(IntPtr info) { return 0; }
        public static NetworkTestItem NetworkTestInfo_getAvailableItem(IntPtr info, int index) { return (NetworkTestItem)0; }
        public static NetworkTestState NetworkTestInfo_getState(IntPtr info, NetworkTestItem item) { return (NetworkTestState)2; }
        public static bool NetworkTestInfo_isBusy(IntPtr info, NetworkTestItem item) { return false; }
        public static bool NetworkTestInfo_isDone(IntPtr info, NetworkTestItem item) { return true; }
        public static TestResult NetworkTestInfo_getResult(IntPtr info, NetworkTestItem item) { return TestResult.Good; }
        public static int NetworkTestInfo_getHops(IntPtr info) { return 1; }
        public static IntPtr NetworkTestInfo_getStatusText(IntPtr info, NetworkTestItem item, bool blinkBusy) { return StrPtr("GOOD"); }
        public static IntPtr NetworkTestInfo_getBusyStatusText(bool blink) { return StrPtr("GOOD"); }

        public static bool LanInstall_isAvailable() { return true; }
        public static bool LanInstall_isClient() { return false; }
        public static bool LanInstall_isServer() { return true; }
        public static bool LanInstall_isExitNeeded() { return false; }
        public static int LanInstall_getServerCount() { return 1; }

        public static bool NetworkProperty_valid(IntPtr prop) { return true; }
        public static bool NetworkProperty_isDhcpEnabled(IntPtr prop) { return true; }
        public static IntPtr NetworkProperty_getAddress(IntPtr prop) { return StrPtr("192.168.162.11"); }
        public static IntPtr NetworkProperty_getSubnetMask(IntPtr prop) { return StrPtr("255.255.255.0"); }
        public static IntPtr NetworkProperty_getGateway(IntPtr prop) { return StrPtr("192.168.162.254"); }
        public static IntPtr NetworkProperty_getPrimaryDns(IntPtr prop) { return StrPtr("8.8.8.8"); }
        public static IntPtr NetworkProperty_getSecondaryDns(IntPtr prop) { return StrPtr("1.1.1.1"); }

        public static bool allnet_Auth_isAvailable() { return true; }
        public static bool allnet_Auth_isGood() { return true; }
        public static ulong allnet_Auth_getAuthTime() { return 1700000000UL; }
        public static bool allnet_Auth_isDevelop() { return false; }
        public static LineType allnet_Auth_getLineType() { return LineType.Broadband; }
        public static IntPtr allnet_Auth_getGameServerUri() { EnsureConfig(); return StrPtr(_serverUri); }
        public static IntPtr allnet_Auth_getGameServerHost() { EnsureConfig(); return StrPtr(_serverHost); }
        public static uint allnet_Auth_getLocationId() { EnsureConfig(); return _locationId; }
        public static IntPtr allnet_Auth_getLocationName() { EnsureConfig(); return StrPtr(_locationName); }
        public static int allnet_Auth_getLocationNicknamePartCount() { return 1; }
        public static IntPtr allnet_Auth_getLocationNickname(int idx) { EnsureConfig(); return StrPtr(_locationName); }
        public static int allnet_Auth_getRegionCode() { return 1; }
        public static int allnet_Auth_getRegionNamePartCount() { return 1; }
        public static IntPtr allnet_Auth_getRegionName(int idx) { return StrPtr("TOKYO"); }
        public static IntPtr allnet_Auth_getCountryCode() { return StrPtr("JPN"); }

        public static bool allnet_Accounting_isAvailable() { return true; }
        public static bool allnet_Accounting_isPlayable() { return true; }
        public static bool allnet_Accounting_isReporting() { return false; }
        public static bool allnet_Accounting_isLogFull() { return false; }
        public static int allnet_Accounting_getPlayerCount() { return 1; }
        public static IntPtr allnet_Accounting_getPlayer(int idx) { return PTR_DUMMY_1; }

        // =================== CREDIT (FreePlay) ===================
        public static bool Credit_isAvailable() { return true; }
        public static int Credit_getPlayerCount() { return 1; }
        public static IntPtr Credit_getPlayer(int idx) { return PTR_CREDIT_UNIT0; }
        public static IntPtr Credit_getConfig() { return PTR_CREDIT_CFG; }
        public static IntPtr Credit_getBookkeeping() { return PTR_DUMMY_1; }
        public static IntPtr Credit_getSpecialDevice() { return PTR_DUMMY_1; }
        public static int CreditConfig_MaxCoinChuteCount_get() { return 2; }
        public static int CreditConfig_MaxGameCostCount_get() { return 2; }
        public static bool CreditConfig_freePlay_get(IntPtr cfg) { return true; }
        public static uint CreditConfig_coinToCredit_get(IntPtr cfg) { return 1u; }
        public static uint CreditConfig_gameCosts_get(IntPtr cfg, int idx) { return 1u; }
        public static uint CreditUnit_getCredit(IntPtr unit) { return 99u; }
        public static uint CreditUnit_getRemain(IntPtr unit) { return 0u; }
        public static bool CreditUnit_isZero(IntPtr unit) { return false; }
        public static uint CreditUnit_getAddableCoin(IntPtr unit) { return 99u; }
        public static uint CreditUnit_getCoinToCredit(IntPtr unit) { return 1u; }
        public static bool CreditUnit_isFreePlay(IntPtr unit) { return true; }
        public static IntPtr CreditUnit_toString(IntPtr unit) { return StrPtr("FREE PLAY"); }
        public static uint CreditUnit_getGameCost(IntPtr unit, int idx) { return 1u; }
        public static bool CreditUnit_isGameCostEnough(IntPtr unit, int idx, int count) { return true; }
        public static bool CreditUnit_payGameCost(IntPtr unit, int idx, int count) { return true; }

        // =================== SEQUENCE ===================
        public static int Sequence_getPlayerCount() { return 1; }
        public static IntPtr Sequence_getBookkeeping() { return PTR_DUMMY_1; }
        public static bool Sequence_isPlaying(int playerIndex) { return _isPlaying; }
        public static bool Sequence_isPlayingAny() { return _isPlaying; }
        public static bool Sequence_isAccountingPlaying(int playerIndex) { return false; }
        public static uint Sequence_getPlayingAimeId(int playerIndex) { return _playingAimeId; }
        public static bool Sequence_isTest() { return _isTest; }
        public static bool Sequence_beginTest() { _isTest = true; return true; }
        public static bool Sequence_endTest() { _isTest = false; return true; }
        public static bool Sequence_beginPlay(int playerIndex, int gameCostIndex, int gameCostCount,
            bool accBegValid, int accBegKind, int accBegStat, bool accEndValid, int accEndKind, int accEndStat,
            int accEndItem, uint aimeId, out PlayErrorId errorId)
        {
            _isPlaying = true;
            _playingAimeId = aimeId;
            errorId = PlayErrorId.None;
            return true;
        }
        public static bool Sequence_continuePlay(int playerIndex, int gameCostIndex, int gameCostCount,
            bool accBegValid, int accBegKind, int accBegStat, bool accEndValid, int accEndKind, int accEndStat,
            int accEndItem, out PlayErrorId errorId)
        {
            _isPlaying = true;
            errorId = PlayErrorId.None;
            return true;
        }
        public static bool Sequence_endPlay(int playerIndex, bool accBegValid, int accBegKind, int accBegStat,
            bool accEndValid, int accEndKind, int accEndStat, int accEndItem, bool cancel, out PlayErrorId errorId)
        {
            _isPlaying = false;
            _playingAimeId = 0;
            errorId = PlayErrorId.None;
            return true;
        }

        // =================== INPUT (JVS Buttons + Horizontal Lever!) ===================
        public static int InputId_MaxSize_get() { return 32; }
        public static IntPtr Input_getSystem() { return PTR_INPUT_SYS; }
        public static int Input_getPlayerCount() { return 1; }
        public static IntPtr Input_getPlayer(int idx) { return PTR_INPUT_P0; }
        public static bool InputUnit_exists(IntPtr unit, string idValue) { return true; }
        public static long InputUnit_getMinValue(IntPtr unit, string idValue) { return 0L; }
        public static long InputUnit_getMaxValue(IntPtr unit, string idValue) { return 65535L; }

        public static long InputUnit_getDirectValue(IntPtr unit, string idValue)
        {
            if (idValue == "analog_00")
            {
                // Invert because Config.isRevertAnalog defaults to true in Ongeki!
                float v = -OngekiTouchUI.LeverValue;
                return (long)Mathf.Clamp((v + 1.0f) * 0.5f * 65535.0f, 0f, 65535f);
            }
            return GetEffectiveSwitch(idValue, false) ? 1L : 0L;
        }

        public static long InputUnit_getValue(IntPtr unit, string idValue)
        {
            return InputUnit_getDirectValue(unit, idValue);
        }

        private static bool IsActiveLowWall(string idValue)
        {
            // Config.isInvertWallButtonL / R default to true -> Jvs inverts LeftWall & RightWall!
            return idValue == OngekiTouchUI.ID_LEFT_WALL || idValue == OngekiTouchUI.ID_RIGHT_WALL;
        }

        private static bool GetEffectiveSwitch(string idValue, bool prev)
        {
            if (string.IsNullOrEmpty(idValue)) return false;
            bool raw = false;
            if (prev) OngekiTouchUI.PrevButtons.TryGetValue(idValue, out raw);
            else OngekiTouchUI.CurrentButtons.TryGetValue(idValue, out raw);
            return IsActiveLowWall(idValue) ? !raw : raw;
        }

        public static bool SwitchInput_isOn(IntPtr unit, string idValue) { return GetEffectiveSwitch(idValue, false); }
        public static bool SwitchInput_isOnNow(IntPtr unit, string idValue) { return GetEffectiveSwitch(idValue, false) && !GetEffectiveSwitch(idValue, true); }
        public static bool SwitchInput_isOffNow(IntPtr unit, string idValue) { return !GetEffectiveSwitch(idValue, false) && GetEffectiveSwitch(idValue, true); }
        public static bool SwitchInput_isFlipNow(IntPtr unit, string idValue) { return GetEffectiveSwitch(idValue, false) != GetEffectiveSwitch(idValue, true); }
        public static bool SwitchInput_hasOnNow(IntPtr unit, string idValue) { return SwitchInput_isOnNow(unit, idValue); }
        public static bool SwitchInput_hasOffNow(IntPtr unit, string idValue) { return SwitchInput_isOffNow(unit, idValue); }
        public static bool SwitchInput_hasFlipNow(IntPtr unit, string idValue) { return SwitchInput_isFlipNow(unit, idValue); }
        public static int SwitchInput_getFlipDelta(IntPtr unit, string idValue, bool toOn)
        {
            return (toOn ? SwitchInput_isOnNow(unit, idValue) : SwitchInput_isOffNow(unit, idValue)) ? 1 : 0;
        }

        public static double AnalogInput_getValue(IntPtr unit, string idValue, double minValue, double maxValue)
        {
            // Negate because MU3.Sys.Config.isRevertAnalog defaults to true
            double norm01 = (-OngekiTouchUI.LeverValue + 1.0) * 0.5;
            return minValue + norm01 * (maxValue - minValue);
        }

        public static double AnalogInput_getDelta(IntPtr unit, string idValue, double minValue, double maxValue)
        {
            double cur = (-OngekiTouchUI.LeverValue + 1.0) * 0.5;
            double prv = (-OngekiTouchUI.PrevLeverValue + 1.0) * 0.5;
            return (cur - prv) * (maxValue - minValue);
        }

        // =================== OUTPUT ===================
        public static int OutputId_MaxSize_get() { return 32; }
        public static IntPtr Output_getSystem() { return PTR_OUTPUT_SYS; }
        public static int Output_getPlayerCount() { return 1; }
        public static IntPtr Output_getPlayer(int idx) { return PTR_OUTPUT_P0; }
        public static bool OutputUnit_exists(IntPtr unit, string idValue) { return true; }

        // =================== AIME (Virtual Card Reader) ===================
        public static bool Aime_isAvailable() { return true; }
        public static bool Aime_isFirmUpdating() { return false; }
        public static bool Aime_isDBAlive() { return true; }
        public static int Aime_getUnitCount() { return 1; }
        public static IntPtr Aime_getUnit(int idx) { return PTR_AIME_UNIT0; }
        public static IntPtr Aime_sendLog(uint aimeId, AimeLogStatus status, int gci, int gcc) { return PTR_REQ_DONE_OK; }
        public static IntPtr Aime_sendLogWithCredit(uint aimeId, AimeLogStatus status, uint credit) { return PTR_REQ_DONE_OK; }

        public static bool AimeUnit_canStart(IntPtr unit) { return !_aimeBusy; }
        public static bool AimeUnit_start(IntPtr unit, AimeCommand cmd)
        {
            _aimeBusy = true;
            _aimeCmd = cmd;
            _aimeHasResult = false;
            _aimeResolveInFlight = false;
            _aimeScanStartTime = Time.realtimeSinceStartup;
            return true;
        }
        public static bool AimeUnit_cancel(IntPtr unit) { _aimeBusy = false; _aimeHasResult = false; _aimeResolveInFlight = false; return true; }
        public static bool AimeUnit_isBusy(IntPtr unit) { return _aimeBusy; }
        public static AimeCommand AimeUnit_getBusyCommand(IntPtr unit) { return _aimeCmd; }
        public static bool AimeUnit_hasResult(IntPtr unit) { return _aimeHasResult; }
        // IMPORTANT: AMDaemon.AimeUnit::.ctor caches Result = new AimeResult(AimeUnit_getResult(ptr)) ONCE at boot!
        // Always return non-zero PTR_AIME_RESULT here; AimeResult_valid() reflects _aimeHasResult dynamically.
        public static IntPtr AimeUnit_getResult(IntPtr unit) { return PTR_AIME_RESULT; }
        public static bool AimeUnit_hasError(IntPtr unit) { return false; }
        public static bool AimeUnit_hasConfirm(IntPtr unit) { return false; }
        public static bool AimeUnit_acceptConfirm(IntPtr unit) { return true; }
        public static bool AimeUnit_setLedStatus(IntPtr unit, AimeLedStatus st) { return true; }
        public static bool AimeUnit_setLed(IntPtr unit, bool r, bool g, bool b) { return true; }

        public static bool AimeResult_valid(IntPtr res) { return res != IntPtr.Zero && _aimeHasResult; }
        public static bool AimeResult_isReaderDetected(IntPtr res) { return true; }
        public static IntPtr AimeResult_getHardVersion(IntPtr res) { return StrPtr("TN32MSEC003S"); }
        public static IntPtr AimeResult_getFirmVersion(IntPtr res) { return StrPtr("94"); }
        public static bool AimeResult_isMobile(IntPtr res) { return false; }
        public static uint AimeResult_getAimeId(IntPtr res) { return _aimeId; }
        public static bool AimeResult_isSegaIdRegistered(IntPtr res) { return false; }
        public static IntPtr AimeResult_getSegaIdAuthKey(IntPtr res) { return StrPtr(""); }
        public static int AimeResult_getRelatedAimeIdCount(IntPtr res) { return 0; }
        public static void AimeResult_getAccessCode(IntPtr res, byte[] dest, int destSize)
        {
            EnsureConfig();
            AccessCode_make(_aimeAccessCode, "", dest, destSize);
        }
        public static void AimeResult_getOfflineId(IntPtr res, byte[] dest, int destSize)
        {
            EnsureConfig();
            if (dest == null || destSize < 12) return;
            Array.Clear(dest, 0, destSize);
            dest[0] = (byte)AimeOfflineIdType.AccessCode;
            byte[] bcd = new byte[10];
            AccessCode_make(_aimeAccessCode, "", bcd, 10);
            Array.Copy(bcd, 0, dest, 2, 10);
        }

        public static int AimeOfflineId_Size_get() { return 12; }
        public static void AimeOfflineId_make_AccessCode(byte[] src, int srcSize, byte[] dest, int destSize)
        {
            if (dest == null || destSize < 12) return;
            Array.Clear(dest, 0, destSize);
            dest[0] = (byte)AimeOfflineIdType.AccessCode;
            if (src != null && srcSize > 0)
                Array.Copy(src, 0, dest, 2, Math.Min(10, srcSize));
        }
        public static bool AimeOfflineId_valid(byte[] src, int srcSize)
        {
            return src != null && srcSize >= 12 && src[0] != 0;
        }
        public static AimeOfflineIdType AimeOfflineId_getType(byte[] src, int srcSize)
        {
            return (src != null && srcSize >= 1) ? (AimeOfflineIdType)src[0] : AimeOfflineIdType.None;
        }
        public static void AimeOfflineId_getData_accessCode_get(byte[] src, int srcSize, byte[] dest, int destSize)
        {
            if (dest == null || destSize <= 0) return;
            Array.Clear(dest, 0, destSize);
            if (src != null && srcSize >= 12 && src[0] == (byte)AimeOfflineIdType.AccessCode)
                Array.Copy(src, 2, dest, 0, Math.Min(10, destSize));
        }
        public static IntPtr AimeOfflineId_toString(byte[] src, int srcSize)
        {
            if (src == null || srcSize < 12 || src[0] != (byte)AimeOfflineIdType.AccessCode) return StrPtr("");
            byte[] bcd = new byte[10];
            Array.Copy(src, 2, bcd, 0, 10);
            return AccessCode_toString(bcd, 10, "");
        }

        public static uint AimeId_makeInvalid() { return 0xFFFFFFFFu; }
        public static bool AimeId_valid(uint id) { return id != 0u && id != 0xFFFFFFFFu; }

        public static int AccessCode_DigitCount_get() { return 20; }
        public static int AccessCode_Size_get() { return 10; }
        public static bool AccessCode_canMake(string src, string sep) { return !string.IsNullOrEmpty(src); }
        public static void AccessCode_make(string src, string sep, byte[] dest, int destSize)
        {
            if (dest == null || destSize <= 0) return;
            Array.Clear(dest, 0, destSize);
            if (string.IsNullOrEmpty(src)) return;
            string digits = "";
            for (int i = 0; i < src.Length; i++)
                if (src[i] >= '0' && src[i] <= '9') digits += src[i];
            for (int i = 0; i < destSize && (i * 2 + 1) < digits.Length; i++)
            {
                int hi = digits[i * 2] - '0';
                int lo = digits[i * 2 + 1] - '0';
                dest[i] = (byte)((hi << 4) | lo);
            }
        }
        public static void AccessCode_makeInvalid(byte[] dest, int destSize)
        {
            if (dest != null && destSize > 0) Array.Clear(dest, 0, destSize);
        }
        public static bool AccessCode_valid(byte[] src, int srcSize)
        {
            if (src == null || srcSize < 10) return false;
            for (int i = 0; i < 10; i++) if (src[i] != 0) return true;
            return false;
        }
        public static bool AccessCode_operator_equals(byte[] a, int aSize, byte[] b, int bSize)
        {
            if (a == null || b == null || aSize < 10 || bSize < 10) return false;
            for (int i = 0; i < 10; i++) if (a[i] != b[i]) return false;
            return true;
        }
        public static bool AccessCode_operator_less(byte[] a, int aSize, byte[] b, int bSize)
        {
            if (a == null || b == null || aSize < 10 || bSize < 10) return false;
            for (int i = 0; i < 10; i++)
            {
                if (a[i] != b[i]) return a[i] < b[i];
            }
            return false;
        }
        public static int AccessCode_getDigit(byte[] src, int srcSize, int digitIndex)
        {
            int bi = digitIndex / 2;
            if (src == null || bi < 0 || bi >= srcSize) return 0;
            return (digitIndex % 2 == 0) ? ((src[bi] >> 4) & 0xF) : (src[bi] & 0xF);
        }
        public static IntPtr AccessCode_toString(byte[] src, int srcSize, string sep)
        {
            if (src == null) return StrPtr("");
            string s = "";
            for (int i = 0; i < 20; i++)
            {
                if (i > 0 && (i % 4 == 0) && !string.IsNullOrEmpty(sep)) s += sep;
                s += AccessCode_getDigit(src, srcSize, i).ToString();
            }
            return StrPtr(s);
        }

        // =================== ERROR ===================
        public static IntPtr Error_getInfo() { return PTR_DUMMY_1; }
        public static IntPtr Error_getLog() { return PTR_DUMMY_1; }
        public static bool Error_canReset() { return true; }
        public static bool Error_set(int number, int subNumber)
        {
            Debug.LogWarning("[OngekiDX] AMDaemon.Error.Set suppressed: " + number + "-" + subNumber);
            return true;
        }
        public static bool Error_reset() { return true; }
        public static bool Error_clearLog() { return true; }
    }
}

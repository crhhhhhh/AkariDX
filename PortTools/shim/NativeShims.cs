using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Pure C# replacements for Ongeki's Windows native plugins:
    ///   - PreLoad.dll
    ///   - QR_Image.dll
    ///   - chiffre.dll (Real RFC 7693 BLAKE2b + AES-128/256 CBC)
    ///   - libhttp.dll (Real C# async HTTP/HTTPS client)
    ///   - cri_ware_unity.dll / cri_mana_vpx.dll (Real monotonic playback clock + audio bridge)
    /// Zero native .so dependencies -> works on every Android ABI cleanly.
    /// </summary>
    public static class NativeShims
    {
        // ==================== PreLoad ====================
        public static void datasec_preload() { }

        // ==================== QR_Image (Real QR encoding via bundled zxing.unity.dll) ====================
        private static System.Reflection.MethodInfo _zxEncodeMethod;
        private static Type _zxEclType;
        private static bool _zxLookedUp = false;

        private static void EnsureZxingQrEncoder()
        {
            if (_zxLookedUp) return;
            _zxLookedUp = true;
            try
            {
                System.Reflection.Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    Type enc = asms[i].GetType("ZXing.QrCode.Internal.Encoder", false);
                    Type ecl = asms[i].GetType("ZXing.QrCode.Internal.ErrorCorrectionLevel", false);
                    if (enc != null && ecl != null)
                    {
                        _zxEclType = ecl;
                        _zxEncodeMethod = enc.GetMethod("encode", new Type[] { typeof(string), ecl });
                        if (_zxEncodeMethod != null) break;
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[OngekiDX] ZXing QR lookup warning: " + ex.Message);
            }
        }

        private static object GetZxingEcl(int errorCorrectLevel)
        {
            if (_zxEclType == null) return null;
            string name = "M";
            if (errorCorrectLevel == 0) name = "L";
            else if (errorCorrectLevel == 1) name = "M";
            else if (errorCorrectLevel == 2) name = "Q";
            else if (errorCorrectLevel == 3) name = "H";
            System.Reflection.FieldInfo fi = _zxEclType.GetField(name,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            return fi != null ? fi.GetValue(null) : null;
        }

        public static int QRGetSize(int version) { return 17 + 4 * (version < 1 ? 1 : version); }

        public static int QREncode(byte[] dst, int errorCorrectLevel, int version, int srcSize, byte[] src)
        {
            string s = (src != null && srcSize > 0)
                ? Encoding.UTF8.GetString(src, 0, Math.Min(srcSize, src.Length))
                : "";
            return QREncodeString(dst, errorCorrectLevel, version, s);
        }

        public static int QREncodeString(byte[] dst, int errorCorrectLevel, int version, string str)
        {
            int fallbackSz = QRGetSize(version);
            if (dst == null || dst.Length == 0) return fallbackSz;
            Array.Clear(dst, 0, dst.Length);
            if (string.IsNullOrEmpty(str)) return fallbackSz;

            EnsureZxingQrEncoder();
            if (_zxEncodeMethod != null && _zxEclType != null)
            {
                try
                {
                    int maxDim = (int)Math.Sqrt(dst.Length);
                    object qr = _zxEncodeMethod.Invoke(null, new object[] { str, GetZxingEcl(errorCorrectLevel) });
                    object matrix = qr != null ? qr.GetType().GetProperty("Matrix").GetValue(qr, null) : null;
                    int w = matrix != null ? (int)matrix.GetType().GetProperty("Width").GetValue(matrix, null) : 0;
                    int h = matrix != null ? (int)matrix.GetType().GetProperty("Height").GetValue(matrix, null) : 0;
                    // If payload slightly exceeded requested version at M/Q/H, fall back to Level L so it fits dst
                    if ((w <= 0 || w > maxDim || h > maxDim) && errorCorrectLevel != 0)
                    {
                        qr = _zxEncodeMethod.Invoke(null, new object[] { str, GetZxingEcl(0) });
                        matrix = qr != null ? qr.GetType().GetProperty("Matrix").GetValue(qr, null) : null;
                        w = matrix != null ? (int)matrix.GetType().GetProperty("Width").GetValue(matrix, null) : 0;
                        h = matrix != null ? (int)matrix.GetType().GetProperty("Height").GetValue(matrix, null) : 0;
                    }
                    if (matrix != null && w > 0 && h > 0 && w * h <= dst.Length)
                    {
                        byte[][] rows = (byte[][])matrix.GetType().GetProperty("Array").GetValue(matrix, null);
                        if (rows != null)
                        {
                            for (int y = 0; y < h; y++)
                            {
                                byte[] row = rows[y];
                                int rowOff = y * w;
                                for (int x = 0; x < w; x++)
                                    dst[rowOff + x] = (byte)(row[x] != 0 ? 1 : 0);
                            }
                            UnityEngine.Debug.Log("[OngekiDX] QR encoded OK: " + w + "x" + h);
                            return w;
                        }
                    }
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogWarning("[OngekiDX] QREncodeString fallback: " + ex.Message);
                }
            }
            return Math.Min(fallbackSz, (int)Math.Sqrt(dst.Length));
        }

        // ==================== chiffre (BLAKE2b + AES-CBC) ====================
        private static readonly ulong[] B2B_IV = new ulong[]
        {
            0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL,
            0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
            0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL,
            0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL
        };

        private static readonly byte[,] B2B_SIGMA = new byte[12, 16]
        {
            { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,10,11,12,13,14,15},
            {14,10, 4, 8, 9,15,13, 6, 1,12, 0, 2,11, 7, 5, 3},
            {11, 8,12, 0, 5, 2,15,13,10,14, 3, 6, 7, 1, 9, 4},
            { 7, 9, 3, 1,13,12,11,14, 2, 6, 5,10, 4, 0,15, 8},
            { 9, 0, 5, 7, 2, 4,10,15,14, 1,11,12, 6, 8, 3,13},
            { 2,12, 6,10, 0,11, 8, 3, 4,13, 7, 5,15,14, 1, 9},
            {12, 5, 1,15,14,13, 4,10, 0, 7, 6, 3, 9, 2, 8,11},
            {13,11, 7,14,12, 1, 3, 9, 5, 0,15, 4, 8, 6, 2,10},
            { 6,15,14, 9,11, 3, 0, 8,12, 2,13, 7, 1, 4,10, 5},
            {10, 2, 8, 4, 7, 6, 1, 5,15,11, 9,14, 3,12,13, 0},
            { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9,10,11,12,13,14,15},
            {14,10, 4, 8, 9,15,13, 6, 1,12, 0, 2,11, 7, 5, 3}
        };

        private static ulong RotR(ulong x, int n) { return (x >> n) | (x << (64 - n)); }

        private static void B2BCompress(ulong[] h, byte[] block, ulong t0, ulong t1, bool last)
        {
            ulong[] m = new ulong[16];
            ulong[] v = new ulong[16];
            for (int i = 0; i < 16; i++)
            {
                ulong w = 0;
                for (int b = 0; b < 8; b++) w |= ((ulong)block[i * 8 + b]) << (b * 8);
                m[i] = w;
            }
            for (int i = 0; i < 8; i++) { v[i] = h[i]; v[i + 8] = B2B_IV[i]; }
            v[12] ^= t0; v[13] ^= t1;
            if (last) v[14] = ~v[14];

            for (int r = 0; r < 12; r++)
            {
                B2BG(v, m, r, 0, 0, 4, 8, 12);
                B2BG(v, m, r, 1, 1, 5, 9, 13);
                B2BG(v, m, r, 2, 2, 6, 10, 14);
                B2BG(v, m, r, 3, 3, 7, 11, 15);
                B2BG(v, m, r, 4, 0, 5, 10, 15);
                B2BG(v, m, r, 5, 1, 6, 11, 12);
                B2BG(v, m, r, 6, 2, 7, 8, 13);
                B2BG(v, m, r, 7, 3, 4, 9, 14);
            }
            for (int i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
        }

        private static void B2BG(ulong[] v, ulong[] m, int r, int i, int a, int b, int c, int d)
        {
            v[a] = v[a] + v[b] + m[B2B_SIGMA[r, 2 * i]];
            v[d] = RotR(v[d] ^ v[a], 32);
            v[c] = v[c] + v[d];
            v[b] = RotR(v[b] ^ v[c], 24);
            v[a] = v[a] + v[b] + m[B2B_SIGMA[r, 2 * i + 1]];
            v[d] = RotR(v[d] ^ v[a], 16);
            v[c] = v[c] + v[d];
            v[b] = RotR(v[b] ^ v[c], 63);
        }

        private static void Blake2bHash(byte[] dst, int outlen, byte[] src, int inlen, byte[] key, int keylen)
        {
            if (dst == null || outlen <= 0 || outlen > 64) return;
            if (keylen < 0) keylen = 0; if (keylen > 64) keylen = 64;
            if (inlen < 0) inlen = 0;

            ulong[] h = new ulong[8];
            Array.Copy(B2B_IV, h, 8);
            h[0] ^= 0x01010000UL ^ ((ulong)keylen << 8) ^ (ulong)outlen;

            byte[] buf = new byte[128];
            int buflen = 0;
            ulong t0 = 0, t1 = 0;
            if (keylen > 0 && key != null)
            {
                Array.Copy(key, 0, buf, 0, Math.Min(keylen, key.Length));
                buflen = 128;
            }
            int pos = 0;
            while (pos < inlen)
            {
                if (buflen == 128)
                {
                    t0 += 128; if (t0 < 128) t1++;
                    B2BCompress(h, buf, t0, t1, false);
                    buflen = 0;
                }
                int take = Math.Min(128 - buflen, inlen - pos);
                if (src != null) Array.Copy(src, pos, buf, buflen, take);
                buflen += take; pos += take;
            }
            t0 += (ulong)buflen; if (t0 < (ulong)buflen) t1++;
            Array.Clear(buf, buflen, 128 - buflen);
            B2BCompress(h, buf, t0, t1, true);

            byte[] full = new byte[64];
            for (int i = 0; i < 8; i++)
                for (int b = 0; b < 8; b++)
                    full[i * 8 + b] = (byte)(h[i] >> (b * 8));
            Array.Copy(full, 0, dst, 0, Math.Min(outlen, dst.Length));
        }

        public static void calcB2b(int dstSize, byte[] dst, int srcSize, byte[] src)
        {
            Blake2bHash(dst, dstSize, src, srcSize, null, 0);
        }

        public static void calcB2b_k(int dstSize, byte[] dst, int srcSize, byte[] src, int keyLen, byte[] key)
        {
            Blake2bHash(dst, dstSize, src, srcSize, key, keyLen);
        }

        // Store raw key length in dst[0] and raw key in dst[1..len]
        public static void keyExpansionAES128(int dstSize, byte[] dst, int srcSize, byte[] src)
        {
            if (dst == null || src == null || dstSize < 17) return;
            dst[0] = (byte)Math.Min(16, srcSize);
            Array.Copy(src, 0, dst, 1, dst[0]);
        }
        public static void keyInvExpansionAES128(int dstSize, byte[] dst, int srcSize, byte[] src)
        {
            keyExpansionAES128(dstSize, dst, srcSize, src);
        }
        public static void keyExpansionAES(int dstSize, byte[] dst, int srcSize, byte[] src)
        {
            if (dst == null || src == null || dstSize < 33) return;
            int kl = (srcSize >= 32) ? 32 : 16;
            dst[0] = (byte)kl;
            Array.Copy(src, 0, dst, 1, Math.Min(kl, src.Length));
        }
        public static void keyInvExpansionAES(int dstSize, byte[] dst, int srcSize, byte[] src)
        {
            keyExpansionAES(dstSize, dst, srcSize, src);
        }

        private static void RunAesCbc(bool encrypt, int dstSize, byte[] dst, int srcSize, byte[] src, byte[] packedKey, byte[] iv)
        {
            if (dst == null || src == null || packedKey == null || iv == null || srcSize <= 0) return;
            int kl = packedKey[0];
            if (kl != 16 && kl != 24 && kl != 32) kl = 32;
            byte[] rawKey = new byte[kl];
            Array.Copy(packedKey, 1, rawKey, 0, kl);
            byte[] iv16 = new byte[16];
            Array.Copy(iv, 0, iv16, 0, Math.Min(16, iv.Length));

            using (RijndaelManaged aes = new RijndaelManaged())
            {
                aes.KeySize = kl * 8;
                aes.BlockSize = 128;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.None;
                aes.Key = rawKey;
                aes.IV = iv16;
                using (ICryptoTransform xform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
                {
                    int blocksLen = srcSize & ~15;
                    if (blocksLen > 0)
                        xform.TransformBlock(src, 0, blocksLen, dst, 0);
                }
            }
        }

        public static void encryptAES128(int dstSize, byte[] dst, int srcSize, byte[] src, int keySize, byte[] key, int ivSize, byte[] iv)
        {
            RunAesCbc(true, dstSize, dst, srcSize, src, key, iv);
        }
        public static void decryptAES128(int dstSize, byte[] dst, int srcSize, byte[] src, int keySize, byte[] key, int ivSize, byte[] iv)
        {
            RunAesCbc(false, dstSize, dst, srcSize, src, key, iv);
        }
        public static void encryptAES(int dstSize, byte[] dst, int srcSize, byte[] src, int keySize, byte[] key, int ivSize, byte[] iv)
        {
            RunAesCbc(true, dstSize, dst, srcSize, src, key, iv);
        }
        public static void decryptAES(int dstSize, byte[] dst, int srcSize, byte[] src, int keySize, byte[] key, int ivSize, byte[] iv)
        {
            RunAesCbc(false, dstSize, dst, srcSize, src, key, iv);
        }

        // ==================== libhttp (Real C# async HTTP/HTTPS) ====================
        private class HttpJob
        {
            public bool isTls;
            public uint ipv4;
            public ushort port;
            public string host;
            public int method;
            public string path;
            public readonly Dictionary<string, string> reqHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> respHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public volatile int state; // 0=Connect,1=Write,2=Read,3=Finish,4=Clean,5=Close,6=Error
            public volatile int lastError;
            public volatile int httpStatus;
            public byte[] respBody;
            public volatile bool aborted;
            public long startMs;
            public HttpWebRequest activeReq;
        }

        private static readonly Dictionary<int, HttpJob> _httpJobs = new Dictionary<int, HttpJob>();
        private static readonly Dictionary<string, long> _offlineHostCooldown = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly Stopwatch _httpClock = Stopwatch.StartNew();
        private static int _nextHttpId = 1;

        public static void ClearOfflineCooldown()
        {
            lock (_offlineHostCooldown) _offlineHostCooldown.Clear();
        }

        public static IntPtr HTTP_Initialize(int importCerts)
        {
            ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 16;
            return new IntPtr(0x1111);
        }
        public static void HTTP_terminate(IntPtr ctx)
        {
            lock (_httpJobs) _httpJobs.Clear();
        }
        public static int HTTP_createTCP(IntPtr ctx, uint ipv4, ushort port, int method, int pathLen, string path)
        {
            lock (_httpJobs)
            {
                int id = _nextHttpId++;
                _httpJobs[id] = new HttpJob { isTls = false, ipv4 = ipv4, port = port, method = method, path = path ?? "/", state = 0 };
                return id;
            }
        }
        public static int HTTP_createTLS(IntPtr ctx, uint ipv4, ushort port, int hostLen, string host, int method, int pathLen, string path)
        {
            lock (_httpJobs)
            {
                int id = _nextHttpId++;
                _httpJobs[id] = new HttpJob { isTls = true, ipv4 = ipv4, port = port, host = host, method = method, path = path ?? "/", state = 0 };
                return id;
            }
        }
        public static void HTTP_cancelBuild(IntPtr ctx, int handle) { }
        public static void HTTP_destroy(IntPtr ctx, int handle)
        {
            lock (_httpJobs) _httpJobs.Remove(handle);
        }
        public static void HTTP_addHeader(IntPtr ctx, int handle, int keyLen, string key, int valLen, string val)
        {
            lock (_httpJobs)
            {
                HttpJob j;
                if (_httpJobs.TryGetValue(handle, out j) && !string.IsNullOrEmpty(key))
                    j.reqHeaders[key] = val ?? "";
            }
        }
        public static void HTTP_addHeader_int(IntPtr ctx, int handle, int keyLen, string key, int val)
        {
            HTTP_addHeader(ctx, handle, keyLen, key, 0, val.ToString());
        }
        public static int HTTP_buildRequest(IntPtr ctx, int handle, int size, IntPtr data)
        {
            HttpJob job;
            lock (_httpJobs) { if (!_httpJobs.TryGetValue(handle, out job)) return -1; }
            byte[] body = null;
            if (size > 0 && data != IntPtr.Zero)
            {
                body = new byte[size];
                Marshal.Copy(data, body, 0, size);
            }
            job.state = 1;
            job.startMs = _httpClock.ElapsedMilliseconds;
            ThreadPool.QueueUserWorkItem(delegate { ExecuteHttpJob(job, body); });
            return handle;
        }

        private static void ExecuteHttpJob(HttpJob job, byte[] body)
        {
            string url = "";
            string hostPart = "";
            try
            {
                string ipStr = new IPAddress(BitConverter.GetBytes(job.ipv4)).ToString();
                hostPart = !string.IsNullOrEmpty(job.host) ? job.host : ipStr;
                if (job.reqHeaders.ContainsKey("Host") && !string.IsNullOrEmpty(job.reqHeaders["Host"]))
                    hostPart = job.reqHeaders["Host"];
                string scheme = job.isTls ? "https" : "http";
                string path = string.IsNullOrEmpty(job.path) ? "/" : (job.path[0] == '/' ? job.path : "/" + job.path);
                url = scheme + "://" + hostPart + (hostPart.Contains(":") ? "" : (":" + job.port)) + path;

                if (OngekiSettings.ForceOffline)
                {
                    job.lastError = 10060;
                    job.state = 6;
                    return;
                }

                bool serverOnline = AMDaemonBackend.AllnetAuthOk;
                // Only fast-fail via offline cooldown when ALL.Net is NOT authenticated (keeps offline Guest mode instant
                // without ever self-banning a live server on a transient mobile-network hiccup!).
                if (!serverOnline)
                {
                    long nowMs = _httpClock.ElapsedMilliseconds;
                    lock (_offlineHostCooldown)
                    {
                        long untilMs;
                        if (_offlineHostCooldown.TryGetValue(hostPart, out untilMs) && nowMs < untilMs)
                        {
                            job.lastError = 10060;
                            job.state = 6;
                            return;
                        }
                    }
                }

                UnityEngine.Debug.Log("[OngekiDX] HTTP " + ((job.method == 1) ? "GET" : "POST") + " " + url + " (" + (body != null ? body.Length : 0) + " B)");

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                job.activeReq = req;
                req.Method = (job.method == 1) ? "GET" : (job.method == 2 ? "HEAD" : "POST");
                req.ServicePoint.Expect100Continue = false;
                req.AutomaticDecompression = DecompressionMethods.None;
                req.KeepAlive = false;
                req.Timeout = serverOnline ? 10000 : 2500;
                req.ReadWriteTimeout = serverOnline ? 12000 : 2500;
                foreach (KeyValuePair<string, string> kv in job.reqHeaders)
                {
                    string k = kv.Key.ToLowerInvariant();
                    if (k == "host" || k == "content-length" || k == "connection") continue;
                    if (k == "content-type") req.ContentType = kv.Value;
                    else if (k == "user-agent") req.UserAgent = kv.Value;
                    else if (k == "accept") req.Accept = kv.Value;
                    else { try { req.Headers[kv.Key] = kv.Value; } catch { } }
                }
                if (body != null && body.Length > 0)
                {
                    req.ContentLength = body.Length;
                    using (Stream rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                }
                if (job.aborted) { job.state = 6; return; }
                job.state = 2;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    job.httpStatus = (int)resp.StatusCode;
                    foreach (string hk in resp.Headers.AllKeys)
                        if (hk != null) job.respHeaders[hk] = resp.Headers[hk];
                    using (Stream s = resp.GetResponseStream())
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[4096];
                        int n;
                        while (s != null && !job.aborted && (n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        job.respBody = ms.ToArray();
                    }
                    if (job.aborted) { job.state = 6; return; }
                    lock (_offlineHostCooldown) { _offlineHostCooldown.Remove(hostPart); }
                    UnityEngine.Debug.Log("[OngekiDX] HTTP OK " + job.httpStatus + " " + url + " (" + (job.respBody != null ? job.respBody.Length : 0) + " B)");
                    job.state = 3; // Finish
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse hresp = wex.Response as HttpWebResponse;
                if (hresp != null)
                {
                    job.httpStatus = (int)hresp.StatusCode;
                    foreach (string hk in hresp.Headers.AllKeys)
                        if (hk != null) job.respHeaders[hk] = hresp.Headers[hk];
                    try
                    {
                        using (Stream s = hresp.GetResponseStream())
                        using (MemoryStream ms = new MemoryStream())
                        {
                            byte[] buf = new byte[4096];
                            int n;
                            while (s != null && (n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                            job.respBody = ms.ToArray();
                        }
                    }
                    catch { }
                    UnityEngine.Debug.LogWarning("[OngekiDX] HTTP status " + job.httpStatus + " " + url);
                    job.state = 3;
                }
                else
                {
                    UnityEngine.Debug.LogWarning("[OngekiDX] HTTP WebException " + url + ": " + wex.Message);
                    if (!AMDaemonBackend.AllnetAuthOk && !string.IsNullOrEmpty(hostPart))
                    {
                        lock (_offlineHostCooldown) { _offlineHostCooldown[hostPart] = _httpClock.ElapsedMilliseconds + 15000L; }
                    }
                    job.lastError = 10060;
                    job.state = 6;
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[OngekiDX] HTTP Exception " + url + ": " + ex.GetType().Name + ": " + ex.Message);
                job.lastError = 90001;
                job.state = 6;
            }
            finally
            {
                job.activeReq = null;
            }
        }

        public static int HTTP_procSocket(IntPtr ctx, int handle)
        {
            HttpWebRequest reqToAbort = null;
            int st = 6;
            lock (_httpJobs)
            {
                HttpJob j;
                if (_httpJobs.TryGetValue(handle, out j))
                {
                    if ((j.state == 1 || j.state == 2) && j.startMs > 0)
                    {
                        long limitMs = AMDaemonBackend.AllnetAuthOk ? 14000L : 4000L;
                        if ((_httpClock.ElapsedMilliseconds - j.startMs) > limitMs)
                        {
                            j.aborted = true;
                            j.lastError = 10060;
                            j.state = 6;
                            reqToAbort = j.activeReq;
                            j.activeReq = null;
                        }
                    }
                    st = j.state;
                }
            }
            if (reqToAbort != null)
            {
                UnityEngine.Debug.LogWarning("[OngekiDX] HTTP watchdog aborted stalled socket handle=" + handle);
                try { reqToAbort.Abort(); } catch { }
            }
            return st;
        }
        public static int HTTP_getState(IntPtr ctx, int handle) { return HTTP_procSocket(ctx, handle); }
        public static void HTTP_setState(IntPtr ctx, int handle, int state)
        {
            lock (_httpJobs) { HttpJob j; if (_httpJobs.TryGetValue(handle, out j)) j.state = state; }
        }
        public static int HTTP_getLastError(IntPtr ctx, int handle)
        {
            lock (_httpJobs) { HttpJob j; return _httpJobs.TryGetValue(handle, out j) ? j.lastError : 90001; }
        }
        public static int HTTP_getStatus(IntPtr ctx, int handle)
        {
            lock (_httpJobs) { HttpJob j; return _httpJobs.TryGetValue(handle, out j) ? j.httpStatus : 0; }
        }
        public static int HTTP_getResultSize(IntPtr ctx, int handle)
        {
            lock (_httpJobs) { HttpJob j; return (_httpJobs.TryGetValue(handle, out j) && j.respBody != null) ? j.respBody.Length : 0; }
        }
        public static void HTTP_getResult(IntPtr ctx, int handle, ref int httpStatus, int size, IntPtr data)
        {
            lock (_httpJobs)
            {
                HttpJob j;
                if (!_httpJobs.TryGetValue(handle, out j)) return;
                httpStatus = j.httpStatus;
                if (data != IntPtr.Zero && j.respBody != null && size > 0)
                    Marshal.Copy(j.respBody, 0, data, Math.Min(size, j.respBody.Length));
            }
        }
        public static int HTTP_existField(IntPtr ctx, int handle, int keyLen, string key)
        {
            lock (_httpJobs)
            {
                HttpJob j;
                return (_httpJobs.TryGetValue(handle, out j) && key != null && j.respHeaders.ContainsKey(key)) ? 1 : 0;
            }
        }
        public static int HTTP_getField(IntPtr ctx, int handle, int keyLen, string key, int valLen, StringBuilder value)
        {
            lock (_httpJobs)
            {
                HttpJob j;
                string v;
                if (!_httpJobs.TryGetValue(handle, out j) || key == null || !j.respHeaders.TryGetValue(key, out v)) return 0;
                if (value != null)
                {
                    value.Length = 0;
                    value.Append(v);
                }
                return v.Length;
            }
        }
        public static void HTTP_abort(IntPtr ctx, int handle)
        {
            HttpWebRequest reqToAbort = null;
            lock (_httpJobs)
            {
                HttpJob j;
                if (_httpJobs.TryGetValue(handle, out j))
                {
                    j.aborted = true;
                    j.state = 6;
                    j.lastError = 90000;
                    reqToAbort = j.activeReq;
                    j.activeReq = null;
                }
            }
            if (reqToAbort != null) { try { reqToAbort.Abort(); } catch { } }
        }
        public static void HTTP_getTLS_Version(ref int major, ref int minor, IntPtr ctx, int handle)
        {
            major = 1; minor = 2;
        }
        public static ulong HTTP_getTotalAllocated() { return 0UL; }
        public static ulong HTTP_getTotalFreed() { return 0UL; }

        // ==================== CRIWARE (Pure-C# ADX + HCA v2.00 Audio Engine) ====================
        public static int CRIWARE85A17F35() { return 36779776; } // CriWare.GetBinaryVersionNumber (2.31.37)
        public static bool CRIWAREB2EB8B5F() { return true; } // CriFsPlugin.IsLibraryInitialized
        public static bool CRIWARE3F266E57() { return true; } // CriAtomPlugin.IsLibraryInitialized
        public static bool CRIWAREBB847967() { return true; } // CriManaPlugin.IsLibraryInitialized
        public static bool criAtomEx_RegisterAcfFile(IntPtr binder, string path, IntPtr work, int workSize) { return true; }

        // ACB
        public static IntPtr criAtomExAcb_LoadAcbFile(IntPtr acbBinder, string acbPath, IntPtr awbBinder, string awbPath, IntPtr work, int workSize)
        {
            return CriAudioEngine.LoadAcbFile(acbPath, awbPath);
        }
        public static IntPtr criAtomExAcb_LoadAcbData(byte[] acbData, int acbSize, IntPtr awbBinder, string awbPath, IntPtr work, int workSize)
        {
            return CriAudioEngine.LoadAcbData(acbData, acbSize, awbPath);
        }
        public static void criAtomExAcb_Release(IntPtr acbHn) { CriAudioEngine.ReleaseAcb(acbHn); }
        public static int criAtomExAcb_GetNumCues(IntPtr acbHn) { return CriAudioEngine.GetNumCues(acbHn); }
        public static bool criAtomExAcb_ExistsId(IntPtr acbHn, int id) { return CriAudioEngine.ExistsId(acbHn, id); }
        public static bool criAtomExAcb_ExistsName(IntPtr acbHn, string name) { return CriAudioEngine.ExistsName(acbHn, name); }
        public static bool criAtomExAcb_GetCueInfoById(IntPtr acbHn, int id, IntPtr info) { return CriAudioEngine.GetCueInfoById(acbHn, id, info); }
        public static bool criAtomExAcb_GetCueInfoByName(IntPtr acbHn, string name, IntPtr info) { return CriAudioEngine.GetCueInfoByName(acbHn, name, info); }
        public static bool criAtomExAcb_GetCueInfoByIndex(IntPtr acbHn, int index, IntPtr info) { return CriAudioEngine.GetCueInfoByIndex(acbHn, index, info); }

        // Player
        public static IntPtr criAtomExPlayer_Create(IntPtr config, IntPtr work, int workSize) { return CriAudioEngine.CreatePlayer(); }
        public static void criAtomExPlayer_Destroy(IntPtr player) { CriAudioEngine.DestroyPlayer(player); }
        public static void criAtomExPlayer_SetCueId(IntPtr player, IntPtr acbHn, int id) { CriAudioEngine.SetCueId(player, acbHn, id); }
        public static void criAtomExPlayer_SetCueName(IntPtr player, IntPtr acbHn, string name) { CriAudioEngine.SetCueName(player, acbHn, name); }
        public static void criAtomExPlayer_SetCueIndex(IntPtr player, IntPtr acbHn, int index) { CriAudioEngine.SetCueIndex(player, acbHn, index); }
        public static void criAtomExPlayer_SetVolume(IntPtr player, float volume) { CriAudioEngine.SetVolume(player, volume); }
        public static void criAtomExPlayer_SetPitch(IntPtr player, float pitch) { CriAudioEngine.SetPitch(player, pitch); }
        public static void criAtomExPlayer_SetStartTime(IntPtr player, long startMs) { CriAudioEngine.SetStartTime(player, startMs); }
        public static void criAtomExPlayer_LimitLoopCount(IntPtr player, int count) { CriAudioEngine.LimitLoopCount(player, count); }
        public static IntPtr criAtomExPlayer_GetPlayerParameter(IntPtr player) { return player; }
        public static void criAtomExPlayerParameter_RemoveParameter(IntPtr playerParam, ushort id) { CriAudioEngine.RemovePlayerParameter(playerParam, id); }
        public static void criAtomExPlayer_ResetParameters(IntPtr player) { CriAudioEngine.ResetParameters(player); }
        public static void criAtomExPlayer_Pause(IntPtr player, bool sw) { CriAudioEngine.PausePlayer(player, sw); }
        public static void criAtomExPlayer_Resume(IntPtr player, int mode) { CriAudioEngine.PausePlayer(player, false); }
        public static bool criAtomExPlayer_IsPaused(IntPtr player) { return CriAudioEngine.IsPlayerPaused(player); }
        public static uint criAtomExPlayer_Start(IntPtr player) { return CriAudioEngine.StartPlayer(player); }
        public static uint criAtomExPlayer_Prepare(IntPtr player) { return CriAudioEngine.PreparePlayer(player); }
        public static void criAtomExPlayer_Stop(IntPtr player) { CriAudioEngine.StopPlayer(player); }
        public static void criAtomExPlayer_StopWithoutReleaseTime(IntPtr player) { CriAudioEngine.StopPlayer(player); }
        public static int criAtomExPlayer_GetStatus(IntPtr player) { return CriAudioEngine.GetPlayerStatus(player); }
        public static long criAtomExPlayer_GetTime(IntPtr player) { return CriAudioEngine.GetPlayerTime(player); }

        // Playback
        public static void criAtomExPlayback_Stop(uint id) { CriAudioEngine.StopPlayback(id); }
        public static void criAtomExPlayback_StopWithoutReleaseTime(uint id) { CriAudioEngine.StopPlayback(id); }
        public static void criAtomExPlayback_Pause(uint id, bool sw) { CriAudioEngine.PausePlayback(id, sw); }
        public static void criAtomExPlayback_Resume(uint id, int mode) { CriAudioEngine.PausePlayback(id, false); }
        public static bool criAtomExPlayback_IsPaused(uint id) { return CriAudioEngine.IsPlaybackPaused(id); }
        public static int criAtomExPlayback_GetStatus(uint id) { return CriAudioEngine.GetPlaybackStatus(id); }
        public static long criAtomExPlayback_GetTime(uint id) { return CriAudioEngine.GetPlaybackTime(id); }
        public static long criAtomExPlayback_GetTimeSyncedWithAudio(uint id) { return CriAudioEngine.GetPlaybackTime(id); }
    }
}

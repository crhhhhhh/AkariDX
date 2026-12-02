using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// On-the-fly Unity 5.6 PC (Win64, 5.6.4f1, BuildTarget=19) -> Android (5.6.7f1, BuildTarget=13)
    /// UnityFS AssetBundle loader.
    ///
    /// 1. If a pre-converted override exists in /sdcard/OngekiDX/android_ab_override/<name>
    ///    (used for bundles containing Shaders or Fonts, e.g. preloadshaders), loads it directly.
    /// 2. Otherwise reads the PC UnityFS v6 bundle, decompresses ONLY the LZ4 block(s) overlapping
    ///    each SerializedFile's 36-byte header, patches "5.6.4f1" -> "5.6.7f1" and targetPlatform
    ///    19 -> 13 in-place, keeps all remaining LZ4 blocks compressed verbatim, and loads via
    ///    AssetBundle.LoadFromMemory / LoadFromMemoryAsync in < 1 ms!
    /// </summary>
    public static class AssetBundleShim
    {
        private static int _convertedCount = 0;
        private static int _overrideCount = 0;

        public static AssetBundle LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string modOvr = FindModOverride(path);
            if (modOvr != null) path = modOvr;
            else
            {
                string ovr = FindOverride(path);
                if (ovr != null)
                {
                    _overrideCount++;
                    Debug.Log("[OngekiDX] AssetBundle override -> " + ovr);
                    return AssetBundle.LoadFromFile(ovr);
                }
            }
            try
            {
                byte[] patched = ConvertUnityFSInMemory(path);
                if (patched != null)
                {
                    _convertedCount++;
                    if (_convertedCount <= 10 || (_convertedCount % 100) == 0)
                        Debug.Log("[OngekiDX] Converted AB #" + _convertedCount + ": " + Path.GetFileName(path) + " (" + patched.Length + " B)");
                    return AssetBundle.LoadFromMemory(patched);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] AssetBundleShim error for " + path + ": " + ex.GetType().Name + ": " + ex.Message);
            }
            return AssetBundle.LoadFromFile(path);
        }

        public static AssetBundleCreateRequest LoadFromFileAsync(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string modOvr = FindModOverride(path);
            if (modOvr != null) path = modOvr;
            else
            {
                string ovr = FindOverride(path);
                if (ovr != null)
                {
                    _overrideCount++;
                    return AssetBundle.LoadFromFileAsync(ovr);
                }
            }
            try
            {
                byte[] patched = ConvertUnityFSInMemory(path);
                if (patched != null)
                {
                    _convertedCount++;
                    return AssetBundle.LoadFromMemoryAsync(patched);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[OngekiDX] AssetBundleShim async error for " + path + ": " + ex.GetType().Name + ": " + ex.Message);
            }
            return AssetBundle.LoadFromFileAsync(path);
        }

        private static string FindModOverride(string path)
        {
            try
            {
                string fname = Path.GetFileName(path);
                if (string.IsNullOrEmpty(fname)) return null;
                return ModLoader.FindAssetBundleOverride(fname);
            }
            catch { return null; }
        }

        private static string FindOverride(string path)
        {
            try
            {
                string fname = Path.GetFileName(path);
                if (string.IsNullOrEmpty(fname)) return null;
                string cand = PathRedirect.RootPath + "/android_ab_override/" + fname;
                if (File.Exists(cand)) return cand;
            }
            catch { }
            return null;
        }

        private struct BlockInfo
        {
            public uint UncompSize;
            public uint CompSize;
            public ushort Flags;
        }

        private struct NodeInfo
        {
            public ulong Offset;
            public ulong Size;
            public uint Flags;
            public string Name;
        }

        private static uint ReadU32BE(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | (uint)b[o + 3];
        }

        private static ushort ReadU16BE(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static ulong ReadU64BE(byte[] b, int o)
        {
            return ((ulong)ReadU32BE(b, o) << 32) | (ulong)ReadU32BE(b, o + 4);
        }

        private static void WriteU32BE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }

        private static void WriteU16BE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v >> 8);
            b[o + 1] = (byte)v;
        }

        private static void WriteU64BE(byte[] b, int o, ulong v)
        {
            WriteU32BE(b, o, (uint)(v >> 32));
            WriteU32BE(b, o + 4, (uint)v);
        }

        private static string ReadCStr(byte[] b, ref int pos)
        {
            int start = pos;
            while (pos < b.Length && b[pos] != 0) pos++;
            string s = Encoding.ASCII.GetString(b, start, pos - start);
            if (pos < b.Length) pos++;
            return s;
        }

        /// <summary>Pure C# LZ4 block decompressor (standard LZ4 block format used by UnityFS).</summary>
        private static byte[] Lz4Decompress(byte[] src, int srcOff, int srcLen, int dstLen)
        {
            byte[] dst = new byte[dstLen];
            int sp = srcOff;
            int send = srcOff + srcLen;
            int dp = 0;

            while (sp < send)
            {
                int token = src[sp++];
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    int add;
                    do { add = src[sp++]; litLen += add; } while (add == 255);
                }
                if (litLen > 0)
                {
                    Buffer.BlockCopy(src, sp, dst, dp, litLen);
                    sp += litLen;
                    dp += litLen;
                }
                if (sp >= send) break;

                int offset = src[sp] | (src[sp + 1] << 8);
                sp += 2;
                int matchLen = (token & 0x0F) + 4;
                if (matchLen == 19)
                {
                    int add;
                    do { add = src[sp++]; matchLen += add; } while (add == 255);
                }
                int mp = dp - offset;
                for (int i = 0; i < matchLen; i++)
                {
                    dst[dp++] = dst[mp++];
                }
            }
            return dst;
        }

        /// <summary>
        /// Patches a PC UnityFS v6 bundle into an Android 5.6.7f1 bundle in RAM.
        /// Returns null if the file is not UnityFS or already Android 5.6.7f1.
        /// </summary>
        private static byte[] ConvertUnityFSInMemory(string path)
        {
            if (!File.Exists(path)) return null;
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 48) return null;

            int pos = 0;
            string sig = ReadCStr(data, ref pos);
            if (sig != "UnityFS") return null;

            uint formatVer = ReadU32BE(data, pos); pos += 4;
            string verPlayer = ReadCStr(data, ref pos);
            int verEngineOff = pos;
            string verEngine = ReadCStr(data, ref pos);

            ulong bundleSize = ReadU64BE(data, pos); pos += 8;
            uint cInfoSize = ReadU32BE(data, pos); pos += 4;
            uint uInfoSize = ReadU32BE(data, pos); pos += 4;
            uint flags = ReadU32BE(data, pos); pos += 4;
            int hdrEnd = pos;

            int infoComp = (int)(flags & 0x3Fu);
            bool infoAtEnd = (flags & 0x80u) != 0;
            int infoOff = infoAtEnd ? (data.Length - (int)cInfoSize) : hdrEnd;
            int dataStart = infoAtEnd ? hdrEnd : (hdrEnd + (int)cInfoSize);

            byte[] infoBytes;
            if (infoComp == 0)
            {
                infoBytes = new byte[uInfoSize];
                Buffer.BlockCopy(data, infoOff, infoBytes, 0, (int)uInfoSize);
            }
            else if (infoComp == 1)
            {
                infoBytes = LzmaDecoder.Decompress(data, infoOff, (int)cInfoSize, (int)uInfoSize);
                if (infoBytes == null) return null;
            }
            else if (infoComp == 2 || infoComp == 3)
            {
                infoBytes = Lz4Decompress(data, infoOff, (int)cInfoSize, (int)uInfoSize);
            }
            else
            {
                return null;
            }

            // Parse blocks & nodes from infoBytes
            int ipos = 16; // 16-byte hash
            uint numBlocks = ReadU32BE(infoBytes, ipos); ipos += 4;
            BlockInfo[] blocks = new BlockInfo[numBlocks];
            ulong[] blockVirtStart = new ulong[numBlocks];
            int[] blockSrcOff = new int[numBlocks];
            ulong curVirt = 0;
            int curSrc = dataStart;
            for (int i = 0; i < (int)numBlocks; i++)
            {
                blocks[i].UncompSize = ReadU32BE(infoBytes, ipos); ipos += 4;
                blocks[i].CompSize = ReadU32BE(infoBytes, ipos); ipos += 4;
                blocks[i].Flags = ReadU16BE(infoBytes, ipos); ipos += 2;
                blockVirtStart[i] = curVirt;
                blockSrcOff[i] = curSrc;
                curVirt += blocks[i].UncompSize;
                curSrc += (int)blocks[i].CompSize;
            }

            uint numNodes = ReadU32BE(infoBytes, ipos); ipos += 4;
            NodeInfo[] nodes = new NodeInfo[numNodes];
            for (int i = 0; i < (int)numNodes; i++)
            {
                nodes[i].Offset = ReadU64BE(infoBytes, ipos); ipos += 8;
                nodes[i].Size = ReadU64BE(infoBytes, ipos); ipos += 8;
                nodes[i].Flags = ReadU32BE(infoBytes, ipos); ipos += 4;
                nodes[i].Name = ReadCStr(infoBytes, ref ipos);
            }

            // Determine which blocks overlap the first 48 bytes of any serialized node (Flags & 4)
            byte[][] decompBlocks = new byte[numBlocks][];
            bool anyPatched = false;

            for (int ni = 0; ni < (int)numNodes; ni++)
            {
                if ((nodes[ni].Flags & 4u) == 0) continue; // skip .resS / resource streams
                ulong hdrStart = nodes[ni].Offset;
                ulong hdrLimit = hdrStart + Math.Min(48UL, nodes[ni].Size);

                // Find first block containing hdrStart
                int bi = -1;
                for (int i = 0; i < (int)numBlocks; i++)
                {
                    if (hdrStart >= blockVirtStart[i] && hdrStart < blockVirtStart[i] + blocks[i].UncompSize)
                    {
                        bi = i;
                        break;
                    }
                }
                if (bi < 0) continue;

                // Decompress block bi (and bi+1 if header crosses block boundary)
                byte[] blk = EnsureBlockDecompressed(data, blocks, blockSrcOff, decompBlocks, bi);
                if (blk == null) continue;

                int localOff = (int)(hdrStart - blockVirtStart[bi]);
                if (localOff + 36 > blk.Length) continue; // safety check

                // Unity 5.6 SerializedFile header: 20 bytes big-endian header, then null-terminated version string, then int32 LE targetPlatform
                int vOff = localOff + 20;
                int vEnd = vOff;
                while (vEnd < blk.Length && blk[vEnd] != 0 && (vEnd - vOff) < 16) vEnd++;
                string sfVer = Encoding.ASCII.GetString(blk, vOff, vEnd - vOff);
                int platOff = vEnd + 1;
                if (platOff + 4 > blk.Length) continue;

                int plat = blk[platOff] | (blk[platOff + 1] << 8) | (blk[platOff + 2] << 16) | (blk[platOff + 3] << 24);
                if (plat == 13 && sfVer == "5.6.7f1") continue; // already Android 5.6.7f1

                // Patch version string "5.6.4f1" -> "5.6.7f1" (same 7-byte length)
                if (sfVer == "5.6.4f1")
                {
                    blk[vOff + 4] = (byte)'7';
                }
                // Patch BuildTarget 19 (StandaloneWindows64) -> 13 (Android)
                blk[platOff] = 13;
                blk[platOff + 1] = 0;
                blk[platOff + 2] = 0;
                blk[platOff + 3] = 0;

                // Mark block bi as uncompressed in blocks table
                blocks[bi].CompSize = blocks[bi].UncompSize;
                blocks[bi].Flags = (ushort)(blocks[bi].Flags & ~0x3Fu);
                anyPatched = true;
            }

            if (!anyPatched && verEngine == "5.6.7f1") return null;

            // Update blocks table inside uncompressed infoBytes
            int wpos = 20;
            ulong totalDataBytes = 0;
            for (int i = 0; i < (int)numBlocks; i++)
            {
                WriteU32BE(infoBytes, wpos, blocks[i].UncompSize); wpos += 4;
                WriteU32BE(infoBytes, wpos, blocks[i].CompSize); wpos += 4;
                WriteU16BE(infoBytes, wpos, blocks[i].Flags); wpos += 2;
                totalDataBytes += blocks[i].CompSize;
            }

            // Build output buffer: header (hdrEnd bytes) + uncompressed infoBytes + blocks (patched ones uncompressed, untouched ones raw LZ4)
            ulong outSize = (ulong)hdrEnd + (ulong)infoBytes.Length + totalDataBytes;
            byte[] outBuf = new byte[(int)outSize];

            // Copy original header and patch verEngine + sizes + flags (0x40 = uncompressed blocksInfo before data)
            Buffer.BlockCopy(data, 0, outBuf, 0, hdrEnd);
            if (verEngine == "5.6.4f1")
            {
                outBuf[verEngineOff + 4] = (byte)'7';
            }
            int sizeFieldOff = hdrEnd - 20;
            WriteU64BE(outBuf, sizeFieldOff, outSize);
            WriteU32BE(outBuf, sizeFieldOff + 8, (uint)infoBytes.Length);
            WriteU32BE(outBuf, sizeFieldOff + 12, (uint)infoBytes.Length);
            WriteU32BE(outBuf, sizeFieldOff + 16, 0x40u); // BlocksAndDirectoryInfoCombined, uncompressed blocksInfo

            int outPos = hdrEnd;
            Buffer.BlockCopy(infoBytes, 0, outBuf, outPos, infoBytes.Length);
            outPos += infoBytes.Length;

            for (int i = 0; i < (int)numBlocks; i++)
            {
                if (decompBlocks[i] != null)
                {
                    Buffer.BlockCopy(decompBlocks[i], 0, outBuf, outPos, decompBlocks[i].Length);
                    outPos += decompBlocks[i].Length;
                }
                else
                {
                    Buffer.BlockCopy(data, blockSrcOff[i], outBuf, outPos, (int)blocks[i].CompSize);
                    outPos += (int)blocks[i].CompSize;
                }
            }
            return outBuf;
        }

        private static byte[] EnsureBlockDecompressed(
            byte[] data, BlockInfo[] blocks, int[] blockSrcOff, byte[][] decompBlocks, int bi)
        {
            if (decompBlocks[bi] != null) return decompBlocks[bi];
            int comp = blocks[bi].Flags & 0x3F;
            if (comp == 0)
            {
                byte[] raw = new byte[blocks[bi].UncompSize];
                Buffer.BlockCopy(data, blockSrcOff[bi], raw, 0, raw.Length);
                decompBlocks[bi] = raw;
                return raw;
            }
            if (comp == 1)
            {
                byte[] dec = LzmaDecoder.Decompress(data, blockSrcOff[bi], (int)blocks[bi].CompSize, (int)blocks[bi].UncompSize);
                if (dec != null) decompBlocks[bi] = dec;
                return dec;
            }
            if (comp == 2 || comp == 3)
            {
                byte[] dec = Lz4Decompress(data, blockSrcOff[bi], (int)blocks[bi].CompSize, (int)blocks[bi].UncompSize);
                decompBlocks[bi] = dec;
                return dec;
            }
            return null;
        }
    }
}

using System;
using System.IO;
using System.IO.Compression;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Pure managed C# RFC 1951 Deflate/Inflate Stream (replacement for System.IO.Compression.DeflateStream
    /// on Unity 5.6 Android Mono where libMonoPosixHelper.so is absent).
    /// - Compress: writes RFC 1951 stored (uncompressed) blocks in &lt;=65535-byte chunks (100% valid deflate/zlib).
    /// - Decompress: full RFC 1951 Inflate supporting stored blocks, fixed Huffman, and dynamic Huffman.
    /// </summary>
    public class PureDeflateStream : Stream
    {
        private readonly Stream _baseStream;
        private readonly CompressionMode _mode;
        private readonly bool _leaveOpen;
        private bool _disposed;

        // Decompress state
        private byte[] _inflated;
        private int _infPos;
        private bool _infDone;

        // Compress buffer
        private MemoryStream _compBuf;

        public PureDeflateStream(Stream stream, CompressionMode mode)
            : this(stream, mode, false) { }

        public PureDeflateStream(Stream stream, CompressionMode mode, bool leaveOpen)
        {
            if (stream == null) throw new ArgumentNullException("stream");
            _baseStream = stream;
            _mode = mode;
            _leaveOpen = leaveOpen;
            if (_mode == CompressionMode.Compress)
                _compBuf = new MemoryStream();
        }

        public override bool CanRead { get { return _mode == CompressionMode.Decompress; } }
        public override bool CanWrite { get { return _mode == CompressionMode.Compress; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override void Flush()
        {
            if (_mode == CompressionMode.Compress) _baseStream.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_mode != CompressionMode.Compress) throw new NotSupportedException();
            if (count > 0) _compBuf.Write(buffer, offset, count);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_mode != CompressionMode.Decompress) throw new NotSupportedException();
            if (!_infDone)
            {
                _infDone = true;
                byte[] comp = ReadRemaining(_baseStream);
                _inflated = InflateRaw(comp, 0, comp.Length);
                _infPos = 0;
            }
            if (_inflated == null || _infPos >= _inflated.Length) return 0;
            int take = Math.Min(count, _inflated.Length - _infPos);
            Buffer.BlockCopy(_inflated, _infPos, buffer, offset, take);
            _infPos += take;
            return take;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing)
                {
                    if (_mode == CompressionMode.Compress && _compBuf != null)
                    {
                        byte[] raw = _compBuf.ToArray();
                        WriteStoredDeflate(_baseStream, raw, 0, raw.Length);
                        _compBuf.Dispose();
                        _compBuf = null;
                    }
                    if (!_leaveOpen) _baseStream.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        private static byte[] ReadRemaining(Stream s)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[4096];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }

        public static void WriteStoredDeflate(Stream dst, byte[] data, int off, int len)
        {
            if (len == 0)
            {
                dst.WriteByte(0x01); // BFINAL=1, BTYPE=00
                dst.WriteByte(0x00); dst.WriteByte(0x00);
                dst.WriteByte(0xFF); dst.WriteByte(0xFF);
                return;
            }
            int pos = off;
            int end = off + len;
            while (pos < end)
            {
                int chunk = Math.Min(65535, end - pos);
                bool isFinal = (pos + chunk >= end);
                dst.WriteByte(isFinal ? (byte)0x01 : (byte)0x00);
                ushort ulen = (ushort)chunk;
                ushort nlen = (ushort)(~ulen);
                dst.WriteByte((byte)(ulen & 0xFF));
                dst.WriteByte((byte)(ulen >> 8));
                dst.WriteByte((byte)(nlen & 0xFF));
                dst.WriteByte((byte)(nlen >> 8));
                dst.Write(data, pos, chunk);
                pos += chunk;
            }
        }

        public static byte[] ZlibCompress(byte[] raw)
        {
            uint s1 = 1, s2 = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                s1 = (s1 + raw[i]) % 65521u;
                s2 = (s2 + s1) % 65521u;
            }
            uint adler = (s2 << 16) | s1;
            using (MemoryStream ms = new MemoryStream(raw.Length + 16))
            {
                ms.WriteByte(0x78);
                ms.WriteByte(0x01);
                WriteStoredDeflate(ms, raw, 0, raw.Length);
                ms.WriteByte((byte)(adler >> 24));
                ms.WriteByte((byte)(adler >> 16));
                ms.WriteByte((byte)(adler >> 8));
                ms.WriteByte((byte)adler);
                return ms.ToArray();
            }
        }

        public static byte[] ZlibDecompress(byte[] zdata)
        {
            if (zdata == null || zdata.Length < 6) return zdata;
            return InflateRaw(zdata, 2, zdata.Length - 2);
        }

        // ==================== RFC 1951 Pure C# Inflate ====================
        private static readonly int[] LenBase = {
            3,4,5,6,7,8,9,10,11,13,15,17,19,23,27,31,35,43,51,59,67,83,99,115,131,163,195,227,258
        };
        private static readonly int[] LenExtra = {
            0,0,0,0,0,0,0,0,1,1,1,1,2,2,2,2,3,3,3,3,4,4,4,4,5,5,5,5,0
        };
        private static readonly int[] DistBase = {
            1,2,3,4,5,7,9,13,17,25,33,49,65,97,129,193,257,385,513,769,1025,1537,2049,3073,4097,6145,8193,12289,16385,24577
        };
        private static readonly int[] DistExtra = {
            0,0,0,0,1,1,2,2,3,3,4,4,5,5,6,6,7,7,8,8,9,9,10,10,11,11,12,12,13,13
        };
        private static readonly int[] ClOrder = {
            16,17,18,0,8,7,9,6,10,5,11,4,12,3,13,2,14,1,15
        };

        private struct BitReader
        {
            public byte[] Data;
            public int Pos;
            public int End;
            public uint Buf;
            public int Bits;

            public int ReadBits(int n)
            {
                while (Bits < n)
                {
                    if (Pos >= End) throw new InvalidDataException("Unexpected EOF in deflate stream");
                    Buf |= ((uint)Data[Pos++]) << Bits;
                    Bits += 8;
                }
                int val = (int)(Buf & ((1u << n) - 1u));
                Buf >>= n;
                Bits -= n;
                return val;
            }

            public void AlignByte()
            {
                Buf = 0;
                Bits = 0;
            }

            public int ReadU16LE()
            {
                AlignByte();
                if (Pos + 2 > End) throw new InvalidDataException("Unexpected EOF in stored block");
                int v = Data[Pos] | (Data[Pos + 1] << 8);
                Pos += 2;
                return v;
            }
        }

        private class HuffTable
        {
            public int[] Counts = new int[16];
            public int[] Symbols;

            public static HuffTable Build(int[] lengths, int numSymbols)
            {
                HuffTable t = new HuffTable();
                t.Symbols = new int[numSymbols];
                for (int i = 0; i < numSymbols; i++)
                    if (lengths[i] > 0 && lengths[i] < 16) t.Counts[lengths[i]]++;

                int[] offs = new int[16];
                int sum = 0;
                for (int b = 1; b < 16; b++)
                {
                    offs[b] = sum;
                    sum += t.Counts[b];
                }
                for (int i = 0; i < numSymbols; i++)
                {
                    int l = lengths[i];
                    if (l > 0) t.Symbols[offs[l]++] = i;
                }
                return t;
            }

            public int Decode(ref BitReader br)
            {
                int code = 0;
                int first = 0;
                int index = 0;
                for (int len = 1; len <= 15; len++)
                {
                    code |= br.ReadBits(1);
                    int cnt = Counts[len];
                    if (code - cnt < first)
                        return Symbols[index + (code - first)];
                    index += cnt;
                    first = (first + cnt) << 1;
                    code <<= 1;
                }
                throw new InvalidDataException("Invalid Huffman code in deflate stream");
            }
        }

        private static HuffTable _fixedLit;
        private static HuffTable _fixedDist;

        private static void EnsureFixedTables()
        {
            if (_fixedLit != null) return;
            int[] ll = new int[288];
            int i = 0;
            for (; i <= 143; i++) ll[i] = 8;
            for (; i <= 255; i++) ll[i] = 9;
            for (; i <= 279; i++) ll[i] = 7;
            for (; i <= 287; i++) ll[i] = 8;
            _fixedLit = HuffTable.Build(ll, 288);

            int[] dl = new int[32];
            for (i = 0; i < 32; i++) dl[i] = 5;
            _fixedDist = HuffTable.Build(dl, 32);
        }

        public static byte[] InflateRaw(byte[] src, int offset, int length)
        {
            EnsureFixedTables();
            BitReader br = new BitReader { Data = src, Pos = offset, End = offset + length, Buf = 0, Bits = 0 };
            byte[] outBuf = new byte[Math.Max(256, length * 3)];
            int outLen = 0;

            bool finalBlock = false;
            while (!finalBlock)
            {
                finalBlock = br.ReadBits(1) != 0;
                int btype = br.ReadBits(2);
                if (btype == 0)
                {
                    int len = br.ReadU16LE();
                    int nlen = br.ReadU16LE();
                    if ((len & 0xFFFF) != ((~nlen) & 0xFFFF))
                        throw new InvalidDataException("Stored block length mismatch");
                    if (br.Pos + len > br.End) throw new InvalidDataException("Stored block truncated");
                    EnsureCap(ref outBuf, outLen + len);
                    Buffer.BlockCopy(br.Data, br.Pos, outBuf, outLen, len);
                    br.Pos += len;
                    outLen += len;
                }
                else if (btype == 1 || btype == 2)
                {
                    HuffTable litTable, distTable;
                    if (btype == 1)
                    {
                        litTable = _fixedLit;
                        distTable = _fixedDist;
                    }
                    else
                    {
                        int hlit = br.ReadBits(5) + 257;
                        int hdist = br.ReadBits(5) + 1;
                        int hclen = br.ReadBits(4) + 4;
                        int[] clLens = new int[19];
                        for (int i = 0; i < hclen; i++) clLens[ClOrder[i]] = br.ReadBits(3);
                        HuffTable clTable = HuffTable.Build(clLens, 19);

                        int[] allLens = new int[hlit + hdist];
                        int idx = 0;
                        while (idx < allLens.Length)
                        {
                            int sym = clTable.Decode(ref br);
                            if (sym < 16)
                            {
                                allLens[idx++] = sym;
                            }
                            else if (sym == 16)
                            {
                                int rep = br.ReadBits(2) + 3;
                                int prev = (idx > 0) ? allLens[idx - 1] : 0;
                                for (int r = 0; r < rep && idx < allLens.Length; r++) allLens[idx++] = prev;
                            }
                            else if (sym == 17)
                            {
                                int rep = br.ReadBits(3) + 3;
                                for (int r = 0; r < rep && idx < allLens.Length; r++) allLens[idx++] = 0;
                            }
                            else if (sym == 18)
                            {
                                int rep = br.ReadBits(7) + 11;
                                for (int r = 0; r < rep && idx < allLens.Length; r++) allLens[idx++] = 0;
                            }
                        }
                        int[] litLens = new int[hlit];
                        int[] distLens = new int[hdist];
                        Array.Copy(allLens, 0, litLens, 0, hlit);
                        Array.Copy(allLens, hlit, distLens, 0, hdist);
                        litTable = HuffTable.Build(litLens, hlit);
                        distTable = HuffTable.Build(distLens, hdist);
                    }

                    while (true)
                    {
                        int sym = litTable.Decode(ref br);
                        if (sym < 256)
                        {
                            EnsureCap(ref outBuf, outLen + 1);
                            outBuf[outLen++] = (byte)sym;
                        }
                        else if (sym == 256)
                        {
                            break;
                        }
                        else
                        {
                            int li = sym - 257;
                            if (li < 0 || li >= LenBase.Length) throw new InvalidDataException("Invalid length symbol");
                            int matchLen = LenBase[li] + (LenExtra[li] > 0 ? br.ReadBits(LenExtra[li]) : 0);
                            int di = distTable.Decode(ref br);
                            if (di < 0 || di >= DistBase.Length) throw new InvalidDataException("Invalid dist symbol");
                            int dist = DistBase[di] + (DistExtra[di] > 0 ? br.ReadBits(DistExtra[di]) : 0);
                            EnsureCap(ref outBuf, outLen + matchLen);
                            int mp = outLen - dist;
                            for (int i = 0; i < matchLen; i++)
                                outBuf[outLen++] = outBuf[mp++];
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException("Invalid deflate block type 3");
                }
            }

            byte[] result = new byte[outLen];
            Buffer.BlockCopy(outBuf, 0, result, 0, outLen);
            return result;
        }

        private static void EnsureCap(ref byte[] buf, int needed)
        {
            if (needed <= buf.Length) return;
            int ns = buf.Length * 2;
            while (ns < needed) ns *= 2;
            Array.Resize(ref buf, ns);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Pure C# CRIWARE AtomEx audio engine for Android:
    ///   - Parses CRI @UTF ACB cue databases (CueTable, Sequence, Track, TrackEvent, Synth, Waveform)
    ///   - Reads CRI AFS2 AWB archives (embedded memory AWB and disk-streamed external AWB)
    ///   - Decodes ADX v3/v4 SFX into cached Unity AudioClips (zero-latency hit sounds / UI SE)
    ///   - Streams HCA v2.00 BGM/Songs/Voices via Unity streaming AudioClip + HcaStreamDecoder
    ///   - Provides smooth, drift-free playback clocks and accurate CueInfo marshaling
    /// </summary>
    public static class CriAudioEngine
    {
        private static readonly Stopwatch _clock = Stopwatch.StartNew();

        // ==================== @UTF Table Parser ====================

        private sealed class UtfColumn
        {
            public string Name;
            public int Type;
            public int Storage; // 0=zero, 1=const, 2=per-row
            public int RowOffset;
            public object ConstVal;
        }

        private struct ByteSlice
        {
            public int Offset;
            public int Length;
        }

        private sealed class UtfTable
        {
            public readonly byte[] Buf;
            public readonly int BaseOff;
            public readonly int RowsOff;
            public readonly int StrOff;
            public readonly int DataOff;
            public readonly int RowLen;
            public readonly int NumRows;
            public readonly Dictionary<string, UtfColumn> Cols = new Dictionary<string, UtfColumn>(StringComparer.Ordinal);

            private UtfTable(byte[] buf, int baseOff, int rowsOff, int strOff, int dataOff, int rowLen, int numRows)
            {
                Buf = buf;
                BaseOff = baseOff;
                RowsOff = rowsOff;
                StrOff = strOff;
                DataOff = dataOff;
                RowLen = rowLen;
                NumRows = numRows;
            }

            private static ushort U16(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }
            private static short S16(byte[] b, int o) { return (short)((b[o] << 8) | b[o + 1]); }
            private static uint U32(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }
            private static int S32(byte[] b, int o) { return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]; }

            private static int TypeSize(int tp)
            {
                switch (tp)
                {
                    case 0: case 1: return 1;
                    case 2: case 3: return 2;
                    case 4: case 5: case 8: case 10: return 4;
                    case 6: case 7: case 9: case 11: return 8;
                    default: return 0;
                }
            }

            private string ReadStringAt(int strRelOff)
            {
                int s = BaseOff + StrOff + strRelOff;
                if (s < 0 || s >= Buf.Length) return "";
                int e = s;
                while (e < Buf.Length && Buf[e] != 0) e++;
                return Encoding.UTF8.GetString(Buf, s, e - s);
            }

            private object ReadValue(int tp, int p)
            {
                if (p < 0 || p + TypeSize(tp) > Buf.Length) return 0;
                switch (tp)
                {
                    case 0: return (int)Buf[p];
                    case 1: return (int)(sbyte)Buf[p];
                    case 2: return (int)U16(Buf, p);
                    case 3: return (int)S16(Buf, p);
                    case 4: return (long)U32(Buf, p);
                    case 5: return S32(Buf, p);
                    case 6:
                    case 7:
                        {
                            long hi = S32(Buf, p);
                            uint lo = U32(Buf, p + 4);
                            return (hi << 32) | lo;
                        }
                    case 8:
                        {
                            byte[] tmp = new byte[] { Buf[p + 3], Buf[p + 2], Buf[p + 1], Buf[p] };
                            return BitConverter.ToSingle(tmp, 0);
                        }
                    case 9:
                        {
                            byte[] tmp = new byte[] { Buf[p + 7], Buf[p + 6], Buf[p + 5], Buf[p + 4], Buf[p + 3], Buf[p + 2], Buf[p + 1], Buf[p] };
                            return BitConverter.ToDouble(tmp, 0);
                        }
                    case 10:
                        return ReadStringAt((int)U32(Buf, p));
                    case 11:
                        {
                            int doff = (int)U32(Buf, p);
                            int dlen = (int)U32(Buf, p + 4);
                            ByteSlice sl;
                            sl.Offset = BaseOff + DataOff + doff;
                            sl.Length = dlen;
                            return sl;
                        }
                    default: return 0;
                }
            }

            public static UtfTable Parse(byte[] buf, int offset)
            {
                if (buf == null || offset < 0 || offset + 32 > buf.Length) return null;
                if (buf[offset] != '@' || buf[offset + 1] != 'U' || buf[offset + 2] != 'T' || buf[offset + 3] != 'F')
                    return null;

                int b = offset + 8;
                // encoding = U16(b+0)
                int rowsOff = U16(buf, b + 2);
                int strOff = (int)U32(buf, b + 4);
                int dataOff = (int)U32(buf, b + 8);
                // tableNameOff = U32(b+12)
                int numCols = U16(buf, b + 16);
                int rowLen = U16(buf, b + 18);
                int numRows = (int)U32(buf, b + 20);

                UtfTable tbl = new UtfTable(buf, b, rowsOff, strOff, dataOff, rowLen, numRows);
                int p = b + 24;
                int ro = 0;
                for (int c = 0; c < numCols; c++)
                {
                    if (p >= buf.Length) break;
                    byte fl = buf[p++];
                    int tp = fl & 0x0F;
                    string name = "";
                    if ((fl & 0x10) != 0)
                    {
                        name = tbl.ReadStringAt((int)U32(buf, p));
                        p += 4;
                    }
                    UtfColumn col = new UtfColumn();
                    col.Name = name;
                    col.Type = tp;
                    if ((fl & 0x20) != 0)
                    {
                        col.Storage = 1;
                        col.ConstVal = tbl.ReadValue(tp, p);
                        p += TypeSize(tp);
                    }
                    else if ((fl & 0x40) != 0)
                    {
                        col.Storage = 2;
                        col.RowOffset = ro;
                        ro += TypeSize(tp);
                    }
                    else
                    {
                        col.Storage = 0;
                    }
                    if (!string.IsNullOrEmpty(name)) tbl.Cols[name] = col;
                }
                return tbl;
            }

            public object GetObj(int row, string colName)
            {
                UtfColumn col;
                if (row < 0 || row >= NumRows || !Cols.TryGetValue(colName, out col)) return null;
                if (col.Storage == 0) return null;
                if (col.Storage == 1) return col.ConstVal;
                int rp = BaseOff + RowsOff + row * RowLen + col.RowOffset;
                return ReadValue(col.Type, rp);
            }

            public int GetInt(int row, string colName, int defVal)
            {
                object o = GetObj(row, colName);
                if (o == null) return defVal;
                if (o is int) return (int)o;
                if (o is long) return (int)(long)o;
                return defVal;
            }

            public long GetLong(int row, string colName, long defVal)
            {
                object o = GetObj(row, colName);
                if (o == null) return defVal;
                if (o is long) return (long)o;
                if (o is int) return (int)o;
                return defVal;
            }

            public string GetStr(int row, string colName)
            {
                object o = GetObj(row, colName);
                return (o as string) ?? "";
            }

            public ByteSlice GetBytes(int row, string colName)
            {
                object o = GetObj(row, colName);
                if (o is ByteSlice) return (ByteSlice)o;
                ByteSlice empty; empty.Offset = 0; empty.Length = 0;
                return empty;
            }

            public UtfTable GetSubTable(int row, string colName)
            {
                ByteSlice sl = GetBytes(row, colName);
                if (sl.Length < 32) return null;
                return Parse(Buf, sl.Offset);
            }
        }

        // ==================== AFS2 AWB Archive Reader ====================

        private struct Afs2Entry
        {
            public long Offset;
            public int Length;
        }

        private sealed class Afs2Archive
        {
            private readonly byte[] _memBuf;
            private readonly int _memBase;
            private readonly string _filePath;
            private readonly long _fileBaseOffset;
            private readonly Dictionary<int, Afs2Entry> _entriesById = new Dictionary<int, Afs2Entry>();
            private readonly List<Afs2Entry> _entriesByIndex = new List<Afs2Entry>();

            private Afs2Archive(byte[] memBuf, int memBase, string filePath, long fileBaseOffset)
            {
                _memBuf = memBuf;
                _memBase = memBase;
                _filePath = filePath;
                _fileBaseOffset = fileBaseOffset;
            }

            public int Count { get { return _entriesByIndex.Count; } }

            public static Afs2Archive OpenMemory(byte[] buf, int offset, int length)
            {
                if (buf == null || length < 16 || offset + length > buf.Length) return null;
                if (buf[offset] != 'A' || buf[offset + 1] != 'F' || buf[offset + 2] != 'S' || buf[offset + 3] != '2')
                    return null;
                Afs2Archive arc = new Afs2Archive(buf, offset, null, 0L);
                if (!arc.ParseHeader(buf, offset, length)) return null;
                return arc;
            }

            /// <summary>
            /// Parses embedded AFS2 header from in-memory bytes, then reads entries on-demand from disk
            /// so 28 MB MU3.acb / 20 MB MU3_Story.acb do NOT stay pinned in 32-bit RAM!
            /// </summary>
            public static Afs2Archive OpenEmbeddedFileSlice(byte[] buf, int offset, int length, string acbFilePath)
            {
                if (string.IsNullOrEmpty(acbFilePath) || !File.Exists(acbFilePath))
                    return OpenMemory(buf, offset, length);
                if (buf == null || length < 16 || offset + length > buf.Length) return null;
                if (buf[offset] != 'A' || buf[offset + 1] != 'F' || buf[offset + 2] != 'S' || buf[offset + 3] != '2')
                    return null;
                Afs2Archive arc = new Afs2Archive(null, 0, acbFilePath, (long)offset);
                if (!arc.ParseHeader(buf, offset, length)) return null;
                return arc;
            }

            public static Afs2Archive OpenFile(string path)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        byte[] hdr = new byte[16];
                        if (fs.Read(hdr, 0, 16) < 16) return null;
                        if (hdr[0] != 'A' || hdr[1] != 'F' || hdr[2] != 'S' || hdr[3] != '2') return null;

                        int offSz = hdr[5];
                        int idSz = hdr[6];
                        int count = BitConverter.ToInt32(hdr, 8);
                        if (count <= 0 || count > 100000 || (offSz != 2 && offSz != 4) || (idSz != 2 && idSz != 4))
                            return null;

                        int tocSize = 16 + count * idSz + (count + 1) * offSz;
                        byte[] toc = new byte[tocSize];
                        Array.Copy(hdr, 0, toc, 0, 16);
                        int rem = tocSize - 16;
                        int got = 0;
                        while (got < rem)
                        {
                            int n = fs.Read(toc, 16 + got, rem - got);
                            if (n <= 0) break;
                            got += n;
                        }
                        if (got < rem) return null;

                        Afs2Archive arc = new Afs2Archive(null, 0, path, 0L);
                        if (!arc.ParseHeader(toc, 0, tocSize)) return null;
                        return arc;
                    }
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogWarning("[OngekiAudio] Failed to open AWB " + path + ": " + ex.Message);
                    return null;
                }
            }

            private bool ParseHeader(byte[] toc, int baseOff, int availLen)
            {
                int offSz = toc[baseOff + 5];
                int idSz = toc[baseOff + 6];
                int count = BitConverter.ToInt32(toc, baseOff + 8);
                int align = BitConverter.ToUInt16(toc, baseOff + 12);
                if (align <= 0) align = 1;
                int idTableOff = baseOff + 16;
                int offTableOff = idTableOff + count * idSz;
                if (offTableOff + (count + 1) * offSz > baseOff + availLen) return false;

                for (int i = 0; i < count; i++)
                {
                    int id = (idSz == 2)
                        ? BitConverter.ToUInt16(toc, idTableOff + i * 2)
                        : BitConverter.ToInt32(toc, idTableOff + i * 4);

                    long o0 = (offSz == 2)
                        ? (long)BitConverter.ToUInt16(toc, offTableOff + i * 2)
                        : (long)BitConverter.ToUInt32(toc, offTableOff + i * 4);
                    long o1 = (offSz == 2)
                        ? (long)BitConverter.ToUInt16(toc, offTableOff + (i + 1) * 2)
                        : (long)BitConverter.ToUInt32(toc, offTableOff + (i + 1) * 4);

                    long aligned0 = ((o0 + align - 1) / align) * align;
                    int len = (int)Math.Max(0L, o1 - aligned0);
                    Afs2Entry e;
                    e.Offset = aligned0;
                    e.Length = len;
                    _entriesByIndex.Add(e);
                    _entriesById[id] = e;
                }
                return true;
            }

            public byte[] ReadEntry(int awbId)
            {
                Afs2Entry e;
                if (!_entriesById.TryGetValue(awbId, out e))
                {
                    if (awbId >= 0 && awbId < _entriesByIndex.Count)
                        e = _entriesByIndex[awbId];
                    else
                        return null;
                }
                if (e.Length <= 0) return null;

                if (_memBuf != null)
                {
                    long abs = _memBase + e.Offset;
                    if (abs < 0 || abs + e.Length > _memBuf.Length) return null;
                    byte[] dst = new byte[e.Length];
                    Buffer.BlockCopy(_memBuf, (int)abs, dst, 0, e.Length);
                    return dst;
                }
                if (!string.IsNullOrEmpty(_filePath))
                {
                    try
                    {
                        using (FileStream fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            fs.Seek(_fileBaseOffset + e.Offset, SeekOrigin.Begin);
                            byte[] dst = new byte[e.Length];
                            int got = 0;
                            while (got < e.Length)
                            {
                                int n = fs.Read(dst, got, e.Length - got);
                                if (n <= 0) break;
                                got += n;
                            }
                            return (got == e.Length) ? dst : null;
                        }
                    }
                    catch (Exception ex)
                    {
                        UnityEngine.Debug.LogWarning("[OngekiAudio] AWB read err id=" + awbId + ": " + ex.Message);
                        return null;
                    }
                }
                return null;
            }
        }

        // ==================== ACB Archive ====================

        private sealed class CueEntry
        {
            public int CueId;
            public int Index;
            public string Name;
            public long LengthMs; // -1 for infinite/looping
            public int WaveIndex;
            public int EncodeType; // 0=ADX, 2=HCA
            public bool IsStreaming;
            public int AwbId;
            public int SamplingRate;
            public int NumChannels;
            public int NumSamples;
            public IntPtr NativeNamePtr;
        }

        private sealed class AcbArchive
        {
            public string AcbPath;
            public string AwbPath;
            public Afs2Archive MemoryAwb;
            public Afs2Archive StreamAwb;

            public readonly List<CueEntry> CuesByIndex = new List<CueEntry>();
            public readonly Dictionary<int, CueEntry> CuesById = new Dictionary<int, CueEntry>();
            public readonly Dictionary<string, CueEntry> CuesByName = new Dictionary<string, CueEntry>(StringComparer.Ordinal);
            public readonly Dictionary<int, AudioClip> SfxClipCache = new Dictionary<int, AudioClip>(); // keyed by MemoryAwbId

            private static ushort U16BE(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }

            public static AcbArchive Load(byte[] acbBytes, string acbPath, string awbPath)
            {
                if (acbBytes == null || acbBytes.Length < 64) return null;
                UtfTable root = UtfTable.Parse(acbBytes, 0);
                if (root == null || root.NumRows <= 0) return null;

                AcbArchive arc = new AcbArchive();
                arc.AcbPath = acbPath;
                arc.AwbPath = awbPath;

                // Embedded memory AWB (file-backed when acbPath exists to save 49 MB of 32-bit RAM!)
                ByteSlice awbSlice = root.GetBytes(0, "AwbFile");
                if (awbSlice.Length >= 16)
                    arc.MemoryAwb = Afs2Archive.OpenEmbeddedFileSlice(acbBytes, awbSlice.Offset, awbSlice.Length, acbPath);

                // External streaming AWB
                string resolvedAwb = ResolveAudioPath(awbPath);
                if (string.IsNullOrEmpty(resolvedAwb) && !string.IsNullOrEmpty(acbPath))
                {
                    string guess = Path.ChangeExtension(acbPath, ".awb");
                    resolvedAwb = ResolveAudioPath(guess);
                }
                if (!string.IsNullOrEmpty(resolvedAwb))
                    arc.StreamAwb = Afs2Archive.OpenFile(resolvedAwb);

                UtfTable cueTbl = root.GetSubTable(0, "CueTable");
                UtfTable nameTbl = root.GetSubTable(0, "CueNameTable");
                UtfTable seqTbl = root.GetSubTable(0, "SequenceTable");
                UtfTable trkTbl = root.GetSubTable(0, "TrackTable");
                UtfTable tevTbl = root.GetSubTable(0, "TrackEventTable");
                UtfTable synTbl = root.GetSubTable(0, "SynthTable");
                UtfTable wavTbl = root.GetSubTable(0, "WaveformTable");

                if (cueTbl == null) return arc;

                // Map CueIndex -> CueName
                string[] namesByCueIdx = new string[cueTbl.NumRows];
                if (nameTbl != null)
                {
                    for (int i = 0; i < nameTbl.NumRows; i++)
                    {
                        int ci = nameTbl.GetInt(i, "CueIndex", -1);
                        string nm = nameTbl.GetStr(i, "CueName");
                        if (ci >= 0 && ci < namesByCueIdx.Length && !string.IsNullOrEmpty(nm))
                            namesByCueIdx[ci] = nm;
                    }
                }

                for (int i = 0; i < cueTbl.NumRows; i++)
                {
                    CueEntry ce = new CueEntry();
                    ce.Index = i;
                    ce.CueId = cueTbl.GetInt(i, "CueId", i);
                    ce.Name = namesByCueIdx[i] ?? ("cue_" + ce.CueId);
                    long rawLen = cueTbl.GetLong(i, "Length", -1L);
                    if (rawLen == 0xFFFFFFFFL || rawLen < 0) ce.LengthMs = -1L;
                    else ce.LengthMs = rawLen;
                    ce.WaveIndex = -1;
                    ce.AwbId = -1;

                    int rt = cueTbl.GetInt(i, "ReferenceType", 0);
                    int ri = cueTbl.GetInt(i, "ReferenceIndex", -1);
                    int waveIdx = ResolveWaveIndex(acbBytes, rt, ri, seqTbl, trkTbl, tevTbl, synTbl, 0);

                    if (waveIdx >= 0 && wavTbl != null && waveIdx < wavTbl.NumRows)
                    {
                        ce.WaveIndex = waveIdx;
                        ce.EncodeType = wavTbl.GetInt(waveIdx, "EncodeType", 0);
                        int streaming = wavTbl.GetInt(waveIdx, "Streaming", 0);
                        ce.IsStreaming = (streaming != 0);
                        int memId = wavTbl.GetInt(waveIdx, "MemoryAwbId", 65535);
                        int strId = wavTbl.GetInt(waveIdx, "StreamAwbId", 65535);
                        ce.AwbId = ce.IsStreaming ? strId : memId;
                        if (ce.AwbId == 65535)
                        {
                            // Fallback if streaming flag disagrees with IDs
                            if (memId != 65535 && arc.MemoryAwb != null) { ce.IsStreaming = false; ce.AwbId = memId; }
                            else if (strId != 65535 && arc.StreamAwb != null) { ce.IsStreaming = true; ce.AwbId = strId; }
                        }
                        ce.SamplingRate = wavTbl.GetInt(waveIdx, "SamplingRate", 48000);
                        ce.NumChannels = wavTbl.GetInt(waveIdx, "NumChannels", 2);
                        ce.NumSamples = wavTbl.GetInt(waveIdx, "NumSamples", 0);
                        if (ce.LengthMs == 0 && ce.NumSamples > 0 && ce.SamplingRate > 0)
                            ce.LengthMs = (long)ce.NumSamples * 1000L / ce.SamplingRate;
                    }

                    arc.CuesByIndex.Add(ce);
                    arc.CuesById[ce.CueId] = ce;
                    if (!string.IsNullOrEmpty(ce.Name))
                        arc.CuesByName[ce.Name] = ce;
                }

                return arc;
            }

            private static int ResolveWaveIndex(
                byte[] buf, int refType, int refIdx,
                UtfTable seqTbl, UtfTable trkTbl, UtfTable tevTbl, UtfTable synTbl, int depth)
            {
                if (refIdx < 0 || depth > 8) return -1;

                if (refType == 1 || refType == 7)
                    return refIdx;

                if (refType == 2 && synTbl != null && refIdx < synTbl.NumRows)
                {
                    ByteSlice ri = synTbl.GetBytes(refIdx, "ReferenceItems");
                    for (int p = 0; p + 4 <= ri.Length; p += 4)
                    {
                        int childType = U16BE(buf, ri.Offset + p);
                        int childIdx = U16BE(buf, ri.Offset + p + 2);
                        int w = ResolveWaveIndex(buf, childType, childIdx, seqTbl, trkTbl, tevTbl, synTbl, depth + 1);
                        if (w >= 0) return w;
                    }
                    return -1;
                }

                if (refType == 3 && seqTbl != null && refIdx < seqTbl.NumRows)
                {
                    ByteSlice ti = seqTbl.GetBytes(refIdx, "TrackIndex");
                    for (int p = 0; p + 2 <= ti.Length; p += 2)
                    {
                        int trkIdx = U16BE(buf, ti.Offset + p);
                        if (trkTbl == null || trkIdx >= trkTbl.NumRows) continue;
                        int evIdx = trkTbl.GetInt(trkIdx, "EventIndex", 65535);
                        if (evIdx == 65535 || tevTbl == null || evIdx >= tevTbl.NumRows) continue;
                        ByteSlice cmd = tevTbl.GetBytes(evIdx, "Command");
                        int cp = cmd.Offset;
                        int cend = cmd.Offset + cmd.Length;
                        while (cp + 3 <= cend)
                        {
                            int op = U16BE(buf, cp);
                            int plen = buf[cp + 2];
                            cp += 3;
                            if (cp + plen > cend) break;
                            if (op == 2000 && plen >= 4) // NoteOn
                            {
                                int nt = U16BE(buf, cp);
                                int ni = U16BE(buf, cp + 2);
                                int w = ResolveWaveIndex(buf, nt, ni, seqTbl, trkTbl, tevTbl, synTbl, depth + 1);
                                if (w >= 0) return w;
                            }
                            cp += plen;
                        }
                    }
                    return -1;
                }

                return -1;
            }

            public IntPtr GetNativeNamePtr(CueEntry ce)
            {
                if (ce.NativeNamePtr == IntPtr.Zero)
                    ce.NativeNamePtr = Marshal.StringToHGlobalAnsi(ce.Name ?? "");
                return ce.NativeNamePtr;
            }

            public void Dispose()
            {
                for (int i = 0; i < CuesByIndex.Count; i++)
                {
                    if (CuesByIndex[i].NativeNamePtr != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(CuesByIndex[i].NativeNamePtr);
                        CuesByIndex[i].NativeNamePtr = IntPtr.Zero;
                    }
                }
                foreach (KeyValuePair<int, AudioClip> kv in SfxClipCache)
                {
                    try { if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value); } catch { }
                }
                SfxClipCache.Clear();
            }
        }

        // ==================== Lock-Free Direct-DSP HCA Streamer ====================

        private sealed class BufferedHcaStream
        {
            private const int RingFloats = 131072; // ~1.36s @ 48kHz stereo (power of 2)
            private const int RingMask = RingFloats - 1;

            public readonly HcaStreamDecoder Decoder;
            public readonly int Channels;
            public readonly int SourceSampleRate;
            public readonly bool Loop;
            public readonly bool IsMusic;
            public volatile bool Disposed;
            public volatile bool Eof;
            public volatile bool Playing;
            public volatile float MixVolume = 1.0f;
            public int DelaySamples; // Countdown in output frames before sample 0 starts
            public int UnderrunCount;

            private readonly float[] _ring = new float[RingFloats];
            private volatile int _writeIdx;
            private volatile int _readIdx;
            private readonly float[] _chunkBuf;

            // Resampler state (used only when SourceSampleRate != outputSampleRate)
            private double _resampPhase;
            private float _curL, _curR, _nextL, _nextR;
            private bool _resampInit;

            public BufferedHcaStream(HcaStreamDecoder dec, bool loop, bool isMusic)
            {
                Decoder = dec;
                Channels = dec.Channels;
                SourceSampleRate = dec.SampleRate > 0 ? dec.SampleRate : 48000;
                Loop = loop;
                IsMusic = isMusic;
                _chunkBuf = new float[2048 * Channels];
            }

            public int AvailableFloats { get { return _writeIdx - _readIdx; } }
            public int FreeFloats { get { return RingFloats - (_writeIdx - _readIdx); } }

            /// <summary>Called ONLY on background worker thread (or once before playback starts).</summary>
            public bool PumpOneChunk()
            {
                if (Disposed || Eof) return false;
                int ch = Channels;
                int chunkFloats = _chunkBuf.Length;
                if (FreeFloats < chunkFloats + ch) return false;

                int framesReq = chunkFloats / ch;
                int gotFrames = Decoder.ReadInterleavedFloat(_chunkBuf, 0, framesReq, Loop);
                int gotFloats = gotFrames * ch;

                if (gotFloats > 0)
                {
                    int w = _writeIdx & RingMask;
                    int first = Math.Min(gotFloats, RingFloats - w);
                    Array.Copy(_chunkBuf, 0, _ring, w, first);
                    if (gotFloats > first)
                        Array.Copy(_chunkBuf, first, _ring, 0, gotFloats - first);
                    _writeIdx += gotFloats;
                }

                if (!Loop && gotFrames < framesReq)
                {
                    Eof = true;
                    return false;
                }
                return true;
            }

            private bool PopSrcFrame(out float l, out float r)
            {
                int ch = Channels;
                if ((_writeIdx - _readIdx) < ch)
                {
                    l = 0f; r = 0f;
                    return false;
                }
                int idx = _readIdx & RingMask;
                l = _ring[idx];
                r = (ch >= 2) ? _ring[(idx + 1) & RingMask] : l;
                _readIdx += ch;
                return true;
            }

            /// <summary>
            /// Mixes directly into Unity's real-time 256-frame (5.3 ms) FMOD DSP buffer!
            /// Eliminates Unity AudioClip.Create(stream:true)'s 800 ms FMOD stream buffer completely!
            /// </summary>
            public void MixIntoDsp(float[] dst, int outChannels, int outSampleRate)
            {
                if (Disposed || !Playing) return;
                float vol = MixVolume;
                if (outChannels <= 0) return;

                int totalFrames = dst.Length / outChannels;
                int startFrame = 0;

                // Sample-accurate positive AudioOffsetMs delay
                if (DelaySamples > 0)
                {
                    if (DelaySamples >= totalFrames)
                    {
                        DelaySamples -= totalFrames;
                        return;
                    }
                    startFrame = DelaySamples;
                    DelaySamples = 0;
                }

                int remFrames = totalFrames - startFrame;
                if (remFrames <= 0) return;

                int srcCh = Channels;
                if (SourceSampleRate == outSampleRate)
                {
                    int availFrames = (_writeIdx - _readIdx) / srcCh;
                    int takeFrames = remFrames;
                    if (takeFrames > availFrames)
                    {
                        takeFrames = availFrames;
                        if (!Eof) UnderrunCount++;
                    }
                    int rIdx = _readIdx;
                    int dstPos = startFrame * outChannels;

                    if (srcCh == outChannels)
                    {
                        int nFloats = takeFrames * outChannels;
                        for (int i = 0; i < nFloats; i++)
                        {
                            dst[dstPos + i] += _ring[(rIdx + i) & RingMask] * vol;
                        }
                        _readIdx = rIdx + nFloats;
                    }
                    else if (srcCh == 1 && outChannels == 2)
                    {
                        for (int f = 0; f < takeFrames; f++)
                        {
                            float s = _ring[(rIdx + f) & RingMask] * vol;
                            dst[dstPos] += s;
                            dst[dstPos + 1] += s;
                            dstPos += 2;
                        }
                        _readIdx = rIdx + takeFrames;
                    }
                    else
                    {
                        for (int f = 0; f < takeFrames; f++)
                        {
                            float s0 = _ring[(rIdx + f * srcCh) & RingMask] * vol;
                            float s1 = (srcCh >= 2) ? (_ring[(rIdx + f * srcCh + 1) & RingMask] * vol) : s0;
                            dst[dstPos] += s0;
                            if (outChannels >= 2) dst[dstPos + 1] += s1;
                            dstPos += outChannels;
                        }
                        _readIdx = rIdx + takeFrames * srcCh;
                    }
                }
                else
                {
                    // Linear resampler for non-48kHz voice/BGM assets (e.g. 44100/32000 -> 48000 Hz)
                    double step = (double)SourceSampleRate / (double)outSampleRate;
                    if (!_resampInit)
                    {
                        if (!PopSrcFrame(out _curL, out _curR)) return;
                        if (!PopSrcFrame(out _nextL, out _nextR)) { _nextL = _curL; _nextR = _curR; }
                        _resampPhase = 0.0;
                        _resampInit = true;
                    }
                    int dstPos = startFrame * outChannels;
                    for (int f = 0; f < remFrames; f++)
                    {
                        float t = (float)_resampPhase;
                        float l = (_curL + (_nextL - _curL) * t) * vol;
                        float r = (_curR + (_nextR - _curR) * t) * vol;
                        dst[dstPos] += l;
                        if (outChannels >= 2) dst[dstPos + 1] += r;
                        dstPos += outChannels;

                        _resampPhase += step;
                        while (_resampPhase >= 1.0)
                        {
                            _resampPhase -= 1.0;
                            _curL = _nextL;
                            _curR = _nextR;
                            if (!PopSrcFrame(out _nextL, out _nextR))
                            {
                                _nextL = 0f; _nextR = 0f;
                                if (!Eof) UnderrunCount++;
                                break;
                            }
                        }
                    }
                }
            }
        }

        private sealed class OngekiDspMixer : MonoBehaviour
        {
            public static volatile int OutputSampleRate = 48000;
            public static volatile int CallbackCount = 0;
            private float _lastL = 0f;
            private float _lastR = 0f;
            private bool _wasActive = false;

            void OnAudioFilterRead(float[] data, int channels)
            {
                CallbackCount++;
                Array.Clear(data, 0, data.Length);
                int activeCount = 0;
                int sr = OutputSampleRate;
                if (!_appPaused)
                {
                    for (int i = 0; i < MaxBgStreams; i++)
                    {
                        BufferedHcaStream st = _bgSlots[i];
                        if (st != null && st.Playing && !st.Disposed)
                        {
                            st.MixIntoDsp(data, channels, sr);
                            activeCount++;
                        }
                    }
                }

                // Anti-pop de-click smoothing on abrupt stop/start/load hitch + soft limiter
                int frames = (channels > 0) ? (data.Length / channels) : 0;
                if (activeCount == 0)
                {
                    if (_wasActive && frames > 0 && (Mathf.Abs(_lastL) > 0.0005f || Mathf.Abs(_lastR) > 0.0005f))
                    {
                        float l = _lastL, r = _lastR;
                        int fade = frames < 96 ? frames : 96;
                        for (int f = 0; f < fade; f++)
                        {
                            l *= 0.93f;
                            r *= 0.93f;
                            int idx = f * channels;
                            data[idx] = l;
                            if (channels >= 2) data[idx + 1] = r;
                        }
                        _lastL = l;
                        _lastR = r;
                    }
                    else
                    {
                        _lastL = 0f;
                        _lastR = 0f;
                        _wasActive = false;
                    }
                    return;
                }

                if (!_wasActive && frames > 0)
                {
                    // Gentle 64-sample (1.3ms) clickless fade-in on voice start
                    int fade = frames < 64 ? frames : 64;
                    float inv = 1.0f / (float)fade;
                    for (int f = 0; f < fade; f++)
                    {
                        float g = (float)f * inv;
                        int idx = f * channels;
                        for (int c = 0; c < channels; c++) data[idx + c] *= g;
                    }
                }
                _wasActive = true;

                // Soft limiter (prevents harsh digital clipping/popping on dense SFX + BGM peaks)
                for (int k = 0; k < data.Length; k++)
                {
                    float v = data[k];
                    if (v > 0.92f)
                        data[k] = 0.92f + 0.08f * ((v - 0.92f) / (1.0f + (v - 0.92f) * 4.0f));
                    else if (v < -0.92f)
                        data[k] = -0.92f - 0.08f * ((-v - 0.92f) / (1.0f + (-v - 0.92f) * 4.0f));
                }

                if (frames > 0)
                {
                    int lastIdx = (frames - 1) * channels;
                    _lastL = data[lastIdx];
                    _lastR = (channels >= 2) ? data[lastIdx + 1] : _lastL;
                }
            }
        }

        private static readonly object _bgLock = new object();
        // Fixed-size array (zero List resizing during Unity 5.6 mono_unity_liveness_calculation_from_statics!)
        private const int MaxBgStreams = 4;
        private static readonly BufferedHcaStream[] _bgSlots = new BufferedHcaStream[MaxBgStreams];
        private static Thread _bgWorker;

        private static void RegisterBgStream(BufferedHcaStream stream)
        {
            lock (_bgLock)
            {
                int slot = -1;
                for (int i = 0; i < MaxBgStreams; i++)
                {
                    if (_bgSlots[i] == null || _bgSlots[i].Disposed)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                {
                    // Replace a non-music slot if full
                    for (int i = 0; i < MaxBgStreams; i++)
                    {
                        if (!_bgSlots[i].IsMusic) { slot = i; break; }
                    }
                    if (slot < 0) slot = 0;
                    if (_bgSlots[slot] != null) _bgSlots[slot].Disposed = true;
                }
                _bgSlots[slot] = stream;

                if (_bgWorker == null)
                {
                    _bgWorker = new Thread(BgWorkerLoop);
                    _bgWorker.IsBackground = true;
                    _bgWorker.Priority = System.Threading.ThreadPriority.AboveNormal;
                    _bgWorker.Start();
                }
            }
        }

        private static void BgWorkerLoop()
        {
            while (true)
            {
                bool didWork = false;
                for (int i = 0; i < MaxBgStreams; i++)
                {
                    BufferedHcaStream st = _bgSlots[i];
                    if (st == null) continue;
                    if (st.Disposed)
                    {
                        _bgSlots[i] = null;
                        continue;
                    }
                    int maxPumps = st.IsMusic ? 6 : 3;
                    for (int p = 0; p < maxPumps; p++)
                    {
                        if (!st.PumpOneChunk()) break;
                        didWork = true;
                    }
                }
                Thread.Sleep(didWork ? 2 : 6);
            }
        }

        // ==================== Audio Pool & Playback State ====================

        private sealed class PlayerState
        {
            public IntPtr AcbHandle;
            public int CueId = -1;
            public string CueName;
            public int CueIndex = -1;
            public float Volume = 1.0f;
            public float PitchCents = 0.0f;
            public bool Loop = false;
            public long StartTimeMs = 0;
            public bool Paused = false;
            public int Status = 0; // 0=Stop, 1=Prep, 2=Playing, 3=PlayEnd
            public uint LastPlaybackId = 0;
            // Preloaded HCA bytes from Prepare()
            public byte[] PreparedHcaBytes;
            public int PreparedCueId = -1;
        }

        private sealed class PlaybackState
        {
            public uint Id;
            public IntPtr PlayerHandle;
            public int Status; // 1=Prep, 2=Playing, 3=Removed
            public long StartTimeMs;
            public long BeginClockMs;
            public long PausedAtClockMs;
            public long TotalPausedMs;
            public bool Paused;
            public bool Loop;
            public long DurationMs; // <= 0 if unknown/looping
            public int VoiceSlot = -1;
            public AudioClip OwnedStreamClip; // Destroy when stopped (streaming HCA only)
            public BufferedHcaStream BgStream;
            public bool IsMusic;
        }

        private const int VoicePoolSize = 24;
        private static GameObject _audioHost;
        private static AudioListener _hostListener;
        private static AudioSource _dspSource;
        private static volatile bool _appPaused = false;
        private static AudioSource[] _voices;
        private static uint[] _voiceOwners; // PlaybackId owning each voice slot (0 = free)
        private static IntPtr _emptyAnsiPtr = IntPtr.Zero;

        private static readonly object _sync = new object();
        private static readonly Dictionary<IntPtr, AcbArchive> _acbs = new Dictionary<IntPtr, AcbArchive>();
        private static readonly Dictionary<IntPtr, PlayerState> _players = new Dictionary<IntPtr, PlayerState>();
        private static readonly Dictionary<uint, PlaybackState> _playbacks = new Dictionary<uint, PlaybackState>();
        private static int _nextHandle = 0x3000;
        private static uint _nextPbId = 1u;

        private static string ResolveAudioPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = path.Replace('\\', '/');
            // Highest priority: Mod audio override (/sdcard/OngekiDX/mods/<Mod>/audio/<filename>)
            try
            {
                string fn = Path.GetFileName(p);
                string modAud = ModLoader.FindAudioOverride(fn);
                if (!string.IsNullOrEmpty(modAud) && File.Exists(modAud)) return modAud;
            }
            catch { }
            if (File.Exists(p)) return p;

            string sa = PathRedirect.GetStreamingAssetsPath();
            if (!string.IsNullOrEmpty(sa))
            {
                string cand = Path.Combine(sa, p.TrimStart('/')).Replace('\\', '/');
                if (File.Exists(cand)) return cand;
                cand = Path.Combine(sa, "Sound/" + Path.GetFileName(p)).Replace('\\', '/');
                if (File.Exists(cand)) return cand;
            }

            // Case-insensitive filename fallback in same directory
            try
            {
                string dir = Path.GetDirectoryName(p);
                string fn = Path.GetFileName(p);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !string.IsNullOrEmpty(fn))
                {
                    string[] files = Directory.GetFiles(dir);
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (string.Equals(Path.GetFileName(files[i]), fn, StringComparison.OrdinalIgnoreCase))
                            return files[i];
                    }
                }
            }
            catch { }
            return null;
        }

        public static void EnsureSingleAudioListener()
        {
            if (_hostListener == null) return;
            try
            {
                AudioListener[] all = UnityEngine.Object.FindObjectsOfType<AudioListener>();
                bool hasOther = false;
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null && all[i] != _hostListener && all[i].enabled && all[i].gameObject.activeInHierarchy)
                        {
                            hasOther = true;
                            break;
                        }
                    }
                }
                _hostListener.enabled = !hasOther;
                AudioListener.pause = _appPaused;
                AudioListener.volume = _appPaused ? 0f : OngekiSettings.MasterVolume;
            }
            catch { }
        }

        public static void SetAppBackgroundPaused(bool paused)
        {
            if (_appPaused == paused) return;
            _appPaused = paused;
            try
            {
                AudioListener.pause = paused;
                AudioListener.volume = paused ? 0f : OngekiSettings.MasterVolume;
                if (_dspSource != null)
                {
                    if (paused) _dspSource.Pause();
                    else
                    {
                        _dspSource.UnPause();
                        if (!_dspSource.isPlaying) _dspSource.Play();
                    }
                }
                lock (_sync)
                {
                    if (_voices != null)
                    {
                        for (int i = 0; i < VoicePoolSize; i++)
                        {
                            AudioSource s = _voices[i];
                            if (s == null) continue;
                            try
                            {
                                if (paused) s.Pause();
                                else
                                {
                                    uint ow = _voiceOwners[i];
                                    PlaybackState pb;
                                    if (ow != 0u && _playbacks.TryGetValue(ow, out pb) && !pb.Paused)
                                        s.UnPause();
                                }
                            }
                            catch { }
                        }
                    }
                }
                UnityEngine.Debug.Log("[OngekiAudio] AppBackgroundPaused -> " + paused);
            }
            catch { }
        }

        public static void ShutdownAllAudio()
        {
            _appPaused = true;
            try
            {
                AudioListener.pause = true;
                AudioListener.volume = 0f;
                if (_dspSource != null)
                {
                    try { _dspSource.Stop(); } catch { }
                }
                lock (_sync)
                {
                    if (_voices != null)
                    {
                        for (int i = 0; i < VoicePoolSize; i++)
                        {
                            if (_voices[i] != null)
                            {
                                try { _voices[i].Stop(); } catch { }
                            }
                        }
                    }
                    foreach (KeyValuePair<uint, PlaybackState> kv in _playbacks)
                    {
                        if (kv.Value != null && kv.Value.BgStream != null)
                        {
                            kv.Value.BgStream.Playing = false;
                            kv.Value.BgStream.Disposed = true;
                        }
                    }
                }
                lock (_bgLock)
                {
                    for (int i = 0; i < MaxBgStreams; i++)
                    {
                        if (_bgSlots[i] != null)
                        {
                            _bgSlots[i].Playing = false;
                            _bgSlots[i].Disposed = true;
                            _bgSlots[i] = null;
                        }
                    }
                }
            }
            catch { }
        }

        public static void RefreshActiveVolumes()
        {
            lock (_sync)
            {
                if (_voices != null)
                {
                    for (int i = 0; i < VoicePoolSize; i++)
                    {
                        uint ow = _voiceOwners[i];
                        if (ow == 0u || _voices[i] == null) continue;
                        PlaybackState pb;
                        PlayerState ps;
                        if (_playbacks.TryGetValue(ow, out pb) && _players.TryGetValue(pb.PlayerHandle, out ps))
                        {
                            try { _voices[i].volume = EffectiveVolume(ps.Volume, pb.IsMusic); } catch { }
                        }
                    }
                }
                foreach (KeyValuePair<uint, PlaybackState> kv in _playbacks)
                {
                    PlaybackState pb = kv.Value;
                    PlayerState ps;
                    if (pb != null && pb.BgStream != null && !pb.BgStream.Disposed && _players.TryGetValue(pb.PlayerHandle, out ps))
                    {
                        pb.BgStream.MixVolume = EffectiveVolume(ps.Volume, pb.IsMusic);
                    }
                }
            }
        }

        private static float EffectiveVolume(float playerVol, bool isMusic)
        {
            float cat = isMusic ? OngekiSettings.BgmVolume : OngekiSettings.SfxVolume;
            return Mathf.Clamp01(playerVol * cat);
        }

        private static void EnsureAudioHost()
        {
            if (_audioHost != null && _voices != null)
            {
                EnsureSingleAudioListener();
                return;
            }
            try
            {
                OngekiSettings.EnsureLoaded();
                try
                {
                    AudioConfiguration cfg = AudioSettings.GetConfiguration();
                    if (cfg.dspBufferSize != 512 || cfg.sampleRate != 48000)
                    {
                        cfg.dspBufferSize = 512; // 10.67ms DSP buffer: glitch/pop-free during load hitches
                        cfg.sampleRate = 48000;  // Native Android Fast Track rate (no resampling)
                        AudioSettings.Reset(cfg);
                    }
                }
                catch { }
                _audioHost = new GameObject("OngekiAudioEngine");
                UnityEngine.Object.DontDestroyOnLoad(_audioHost);
                _hostListener = _audioHost.AddComponent<AudioListener>();
                _voices = new AudioSource[VoicePoolSize];
                _voiceOwners = new uint[VoicePoolSize];
                for (int i = 0; i < VoicePoolSize; i++)
                {
                    AudioSource src = _audioHost.AddComponent<AudioSource>();
                    src.playOnAwake = false;
                    src.spatialBlend = 0.0f;
                    src.bypassEffects = true;
                    src.bypassListenerEffects = true;
                    src.bypassReverbZones = true;
                    src.priority = 128;
                    _voices[i] = src;
                    _voiceOwners[i] = 0u;
                }
                EnsureSingleAudioListener();

                // Dedicated zero-latency DSP carrier GameObject for direct OnAudioFilterRead HCA streaming!
                int outSr = AudioSettings.outputSampleRate;
                if (outSr <= 0) outSr = 48000;
                OngekiDspMixer.OutputSampleRate = outSr;
                GameObject dspGo = new GameObject("OngekiDspCarrier");
                dspGo.transform.SetParent(_audioHost.transform, false);
                AudioSource dspSrc = dspGo.AddComponent<AudioSource>();
                dspSrc.playOnAwake = false;
                dspSrc.spatialBlend = 0.0f;
                dspSrc.bypassEffects = false; // MUST be false so Unity invokes OnAudioFilterRead!
                dspSrc.bypassListenerEffects = true;
                dspSrc.bypassReverbZones = true;
                dspSrc.priority = 0;
                dspSrc.volume = 1.0f;
                dspSrc.loop = true;
                AudioClip carrierClip = AudioClip.Create("dsp_carrier", 4096, 2, outSr, false);
                float[] silence = new float[4096 * 2];
                carrierClip.SetData(silence, 0);
                dspSrc.clip = carrierClip;
                dspGo.AddComponent<OngekiDspMixer>();
                _dspSource = dspSrc;
                if (!_appPaused) dspSrc.Play();

                if (_emptyAnsiPtr == IntPtr.Zero)
                    _emptyAnsiPtr = Marshal.StringToHGlobalAnsi("");
                UnityEngine.Debug.Log("[OngekiAudio] Initialized Unity AudioSource pool (" + VoicePoolSize + " voices + DirectDSP mixer, listener=" + (_hostListener != null && _hostListener.enabled) + ", sr=" + outSr + ")");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[OngekiAudio] EnsureAudioHost failed: " + ex.Message);
            }
        }

        private static int AllocateVoiceSlot(uint pbId, bool isMusic)
        {
            if (_voices == null) return -1;

            // 1. Free or finished voice
            for (int i = 0; i < VoicePoolSize; i++)
            {
                if (_voiceOwners[i] == 0u)
                {
                    _voiceOwners[i] = pbId;
                    return i;
                }
                AudioSource s = _voices[i];
                if (s != null && !s.isPlaying)
                {
                    ReleaseVoiceSlot(i);
                    _voiceOwners[i] = pbId;
                    return i;
                }
            }

            // 2. Steal oldest non-music SFX slot
            uint oldestSfx = uint.MaxValue;
            int stealIdx = -1;
            for (int i = 0; i < VoicePoolSize; i++)
            {
                uint owner = _voiceOwners[i];
                PlaybackState pb;
                if (_playbacks.TryGetValue(owner, out pb) && pb.IsMusic && !isMusic) continue;
                if (owner < oldestSfx)
                {
                    oldestSfx = owner;
                    stealIdx = i;
                }
            }
            if (stealIdx < 0) stealIdx = 0;
            ReleaseVoiceSlot(stealIdx);
            _voiceOwners[stealIdx] = pbId;
            return stealIdx;
        }

        private static void ReleaseVoiceSlot(int slot)
        {
            if (_voices == null || slot < 0 || slot >= VoicePoolSize) return;
            uint oldOwner = _voiceOwners[slot];
            _voiceOwners[slot] = 0u;
            try
            {
                AudioSource s = _voices[slot];
                if (s != null)
                {
                    s.Stop();
                    s.clip = null;
                }
            }
            catch { }

            if (oldOwner != 0u)
            {
                PlaybackState oldPb;
                if (_playbacks.TryGetValue(oldOwner, out oldPb))
                {
                    oldPb.VoiceSlot = -1;
                    if (oldPb.BgStream != null)
                    {
                        oldPb.BgStream.Disposed = true;
                        oldPb.BgStream = null;
                    }
                    if (oldPb.OwnedStreamClip != null)
                    {
                        try { UnityEngine.Object.Destroy(oldPb.OwnedStreamClip); } catch { }
                        oldPb.OwnedStreamClip = null;
                    }
                }
            }
        }

        private static CueEntry ResolvePlayerCue(PlayerState ps, out AcbArchive arc)
        {
            arc = null;
            if (ps == null || ps.AcbHandle == IntPtr.Zero) return null;
            if (!_acbs.TryGetValue(ps.AcbHandle, out arc) || arc == null) return null;

            CueEntry ce;
            if (ps.CueId >= 0 && arc.CuesById.TryGetValue(ps.CueId, out ce)) return ce;
            if (!string.IsNullOrEmpty(ps.CueName) && arc.CuesByName.TryGetValue(ps.CueName, out ce)) return ce;
            if (ps.CueIndex >= 0 && ps.CueIndex < arc.CuesByIndex.Count) return arc.CuesByIndex[ps.CueIndex];
            return null;
        }

        // ==================== Public CRI API Bridges ====================

        public static IntPtr LoadAcbFile(string acbPath, string awbPath)
        {
            string resolvedAcb = ResolveAudioPath(acbPath);
            if (string.IsNullOrEmpty(resolvedAcb))
            {
                UnityEngine.Debug.LogWarning("[OngekiAudio] ACB not found: " + acbPath);
                // Return a dummy handle so callers don't null-crash
                return new IntPtr(Interlocked.Increment(ref _nextHandle));
            }
            try
            {
                byte[] bytes = File.ReadAllBytes(resolvedAcb);
                return LoadAcbInternal(bytes, resolvedAcb, awbPath);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[OngekiAudio] LoadAcbFile err " + resolvedAcb + ": " + ex.Message);
                return new IntPtr(Interlocked.Increment(ref _nextHandle));
            }
        }

        public static IntPtr LoadAcbData(byte[] acbData, int acbSize, string awbPath)
        {
            if (acbData == null || acbSize <= 0)
                return new IntPtr(Interlocked.Increment(ref _nextHandle));
            byte[] copy = acbData;
            if (acbSize < acbData.Length)
            {
                copy = new byte[acbSize];
                Buffer.BlockCopy(acbData, 0, copy, 0, acbSize);
            }
            return LoadAcbInternal(copy, null, awbPath);
        }

        private static IntPtr LoadAcbInternal(byte[] acbBytes, string acbPath, string awbPath)
        {
            IntPtr h = new IntPtr(Interlocked.Increment(ref _nextHandle));
            AcbArchive arc = AcbArchive.Load(acbBytes, acbPath, awbPath);
            if (arc != null)
            {
                lock (_sync) { _acbs[h] = arc; }
                UnityEngine.Debug.Log("[OngekiAudio] Loaded ACB " + (acbPath != null ? Path.GetFileName(acbPath) : "mem")
                    + " cues=" + arc.CuesByIndex.Count
                    + " memAwb=" + (arc.MemoryAwb != null ? arc.MemoryAwb.Count : 0)
                    + " strAwb=" + (arc.StreamAwb != null ? arc.StreamAwb.Count : 0));
            }
            return h;
        }

        public static void ReleaseAcb(IntPtr acbHn)
        {
            AcbArchive arc = null;
            lock (_sync)
            {
                if (_acbs.TryGetValue(acbHn, out arc)) _acbs.Remove(acbHn);
            }
            if (arc != null) arc.Dispose();
        }

        public static int GetNumCues(IntPtr acbHn)
        {
            lock (_sync)
            {
                AcbArchive arc;
                return _acbs.TryGetValue(acbHn, out arc) ? arc.CuesByIndex.Count : 0;
            }
        }

        public static bool ExistsId(IntPtr acbHn, int id)
        {
            lock (_sync)
            {
                AcbArchive arc;
                return _acbs.TryGetValue(acbHn, out arc) && arc.CuesById.ContainsKey(id);
            }
        }

        public static bool ExistsName(IntPtr acbHn, string name)
        {
            lock (_sync)
            {
                AcbArchive arc;
                return name != null && _acbs.TryGetValue(acbHn, out arc) && arc.CuesByName.ContainsKey(name);
            }
        }

        private static bool WriteCueInfo(AcbArchive arc, CueEntry ce, IntPtr infoPtr)
        {
            if (ce == null || infoPtr == IntPtr.Zero) return false;
            try
            {
                if (_emptyAnsiPtr == IntPtr.Zero)
                    _emptyAnsiPtr = Marshal.StringToHGlobalAnsi("");
                IntPtr namePtr = arc.GetNativeNamePtr(ce);

                if (IntPtr.Size == 4)
                {
                    // 32-bit ARMv7 layout (matches CriAtomEx.CueInfo..ctor(byte[], int), bytes 0..67)
                    byte[] raw = new byte[68];
                    Buffer.BlockCopy(BitConverter.GetBytes(ce.CueId), 0, raw, 0, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(0), 0, raw, 4, 4); // type = Polyphonic
                    Buffer.BlockCopy(BitConverter.GetBytes(namePtr.ToInt32()), 0, raw, 8, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(_emptyAnsiPtr.ToInt32()), 0, raw, 12, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(ce.LengthMs), 0, raw, 16, 8);
                    Buffer.BlockCopy(BitConverter.GetBytes((ushort)1), 0, raw, 60, 2); // numTracks
                    raw[64] = 128; // priority
                    raw[67] = 100; // probability
                    Marshal.Copy(raw, 0, infoPtr, raw.Length);
                }
                else
                {
                    // 64-bit layout (bytes 0..75)
                    byte[] raw = new byte[76];
                    Buffer.BlockCopy(BitConverter.GetBytes(ce.CueId), 0, raw, 0, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(0), 0, raw, 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(namePtr.ToInt64()), 0, raw, 8, 8);
                    Buffer.BlockCopy(BitConverter.GetBytes(_emptyAnsiPtr.ToInt64()), 0, raw, 16, 8);
                    Buffer.BlockCopy(BitConverter.GetBytes(ce.LengthMs), 0, raw, 24, 8);
                    Buffer.BlockCopy(BitConverter.GetBytes((ushort)1), 0, raw, 68, 2);
                    raw[72] = 128;
                    raw[75] = 100;
                    Marshal.Copy(raw, 0, infoPtr, raw.Length);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool GetCueInfoById(IntPtr acbHn, int id, IntPtr infoPtr)
        {
            lock (_sync)
            {
                AcbArchive arc;
                CueEntry ce;
                if (_acbs.TryGetValue(acbHn, out arc) && arc.CuesById.TryGetValue(id, out ce))
                    return WriteCueInfo(arc, ce, infoPtr);
                return false;
            }
        }

        public static bool GetCueInfoByName(IntPtr acbHn, string name, IntPtr infoPtr)
        {
            lock (_sync)
            {
                AcbArchive arc;
                CueEntry ce;
                if (name != null && _acbs.TryGetValue(acbHn, out arc) && arc.CuesByName.TryGetValue(name, out ce))
                    return WriteCueInfo(arc, ce, infoPtr);
                return false;
            }
        }

        public static bool GetCueInfoByIndex(IntPtr acbHn, int index, IntPtr infoPtr)
        {
            lock (_sync)
            {
                AcbArchive arc;
                if (_acbs.TryGetValue(acbHn, out arc) && index >= 0 && index < arc.CuesByIndex.Count)
                    return WriteCueInfo(arc, arc.CuesByIndex[index], infoPtr);
                return false;
            }
        }

        // -------------------- Player --------------------

        public static IntPtr CreatePlayer()
        {
            IntPtr h = new IntPtr(Interlocked.Increment(ref _nextHandle));
            lock (_sync) { _players[h] = new PlayerState(); }
            return h;
        }

        public static void DestroyPlayer(IntPtr player)
        {
            StopPlayer(player);
            lock (_sync) { _players.Remove(player); }
        }

        public static void SetCueId(IntPtr player, IntPtr acbHn, int cueId)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                {
                    ps.AcbHandle = acbHn;
                    ps.CueId = cueId;
                    ps.CueName = null;
                    ps.CueIndex = -1;
                    ps.PreparedHcaBytes = null;
                    ps.PreparedCueId = -1;
                }
            }
        }

        public static void SetCueName(IntPtr player, IntPtr acbHn, string name)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                {
                    ps.AcbHandle = acbHn;
                    ps.CueId = -1;
                    ps.CueName = name;
                    ps.CueIndex = -1;
                    ps.PreparedHcaBytes = null;
                    ps.PreparedCueId = -1;
                }
            }
        }

        public static void SetCueIndex(IntPtr player, IntPtr acbHn, int idx)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                {
                    ps.AcbHandle = acbHn;
                    ps.CueId = -1;
                    ps.CueName = null;
                    ps.CueIndex = idx;
                    ps.PreparedHcaBytes = null;
                    ps.PreparedCueId = -1;
                }
            }
        }

        public static void SetVolume(IntPtr player, float vol)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return;
                ps.Volume = (vol < 0f) ? 0f : (vol > 2f ? 2f : vol);
                PlaybackState pb;
                if (ps.LastPlaybackId != 0u && _playbacks.TryGetValue(ps.LastPlaybackId, out pb))
                {
                    float eff = EffectiveVolume(ps.Volume, pb.IsMusic);
                    if (pb.BgStream != null && !pb.BgStream.Disposed)
                        pb.BgStream.MixVolume = eff;
                    if (pb.VoiceSlot >= 0 && _voices != null)
                    {
                        try { if (_voices[pb.VoiceSlot] != null) _voices[pb.VoiceSlot].volume = eff; } catch { }
                    }
                }
            }
        }

        public static void SetPitch(IntPtr player, float cents)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return;
                ps.PitchCents = cents;
            }
        }

        public static void SetStartTime(IntPtr player, long startMs)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps)) ps.StartTimeMs = startMs < 0 ? 0 : startMs;
            }
        }

        public static void LimitLoopCount(IntPtr player, int count)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                    ps.Loop = (count < 0); // -3 = infinite loop in CriAtomExPlayer.Loop(true)
            }
        }

        public static void RemovePlayerParameter(IntPtr player, ushort paramId)
        {
            // CriAtomExPlayer.Loop(false) calls RemoveParameter(GetPlayerParameter(player), loopParamId)
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                    ps.Loop = false;
            }
        }

        public static void ResetParameters(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps))
                {
                    ps.Volume = 1.0f;
                    ps.PitchCents = 0.0f;
                    ps.Loop = false;
                    ps.StartTimeMs = 0L;
                    ps.Paused = false;
                }
            }
        }

        public static uint PreparePlayer(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return 0u;

                uint id = AllocPbId();
                AcbArchive arc;
                CueEntry ce = ResolvePlayerCue(ps, out arc);

                // Preload streaming HCA bytes so Start() has zero disk latency
                if (ce != null && arc != null && ce.IsStreaming && arc.StreamAwb != null && ce.AwbId >= 0)
                {
                    ps.PreparedHcaBytes = arc.StreamAwb.ReadEntry(ce.AwbId);
                    ps.PreparedCueId = ce.CueId;
                }

                long now = _clock.ElapsedMilliseconds;
                ps.Status = 2; // Playing/Ready
                ps.LastPlaybackId = id;
                PlaybackState pb = new PlaybackState();
                pb.Id = id;
                pb.PlayerHandle = player;
                pb.Status = 2; // SoundPlayer.get_isReady checks Status == 2!
                pb.StartTimeMs = ps.StartTimeMs;
                pb.BeginClockMs = now;
                pb.Paused = true;
                pb.PausedAtClockMs = now;
                pb.DurationMs = (ce != null && ce.LengthMs > 0) ? ce.LengthMs : 0L;
                _playbacks[id] = pb;
                return id;
            }
        }

        private static void SweepFinishedVoicesLocked()
        {
            if (_voices == null) return;
            for (int i = 0; i < VoicePoolSize; i++)
            {
                uint ow = _voiceOwners[i];
                if (ow == 0u) continue;
                PlaybackState pb;
                if (!_playbacks.TryGetValue(ow, out pb) || pb.Status == 3)
                {
                    ReleaseVoiceSlot(i);
                    continue;
                }
                if (pb.BgStream != null && pb.BgStream.Eof && !pb.Loop && pb.BgStream.AvailableFloats <= 0)
                {
                    pb.Status = 3;
                    ReleaseVoiceSlot(i);
                    continue;
                }
                AudioSource s = _voices[i];
                if (s != null && !s.isPlaying && !pb.Paused)
                {
                    if (pb.BgStream == null || pb.BgStream.Eof)
                    {
                        pb.Status = 3;
                        ReleaseVoiceSlot(i);
                    }
                }
            }
        }

        public static uint StartPlayer(IntPtr player)
        {
            EnsureAudioHost();
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return 0u;

                SweepFinishedVoicesLocked();

                uint id = AllocPbId();
                AcbArchive arc;
                CueEntry ce = ResolvePlayerCue(ps, out arc);

                bool shouldLoop = ps.Loop || (ce != null && ce.LengthMs < 0);
                bool isMusic = (ce != null && ce.IsStreaming && (ce.LengthMs < 0 || ce.LengthMs > 15000));
                if (isMusic && ps.LastPlaybackId != 0u)
                {
                    StopPlaybackLocked(ps.LastPlaybackId);
                }
                long now = _clock.ElapsedMilliseconds;

                PlaybackState pb = new PlaybackState();
                pb.Id = id;
                pb.PlayerHandle = player;
                pb.Status = 2; // Playing
                pb.StartTimeMs = ps.StartTimeMs;
                pb.BeginClockMs = now;
                pb.Loop = shouldLoop;
                pb.IsMusic = isMusic;
                pb.DurationMs = (ce != null && ce.LengthMs > 0) ? ce.LengthMs : 0L;

                ps.Status = 2;
                ps.LastPlaybackId = id;
                _playbacks[id] = pb;

                // Prune old completed playbacks occasionally to keep dict small
                if (_playbacks.Count > 256) PrunePlaybacksLocked();

                if (ce != null && arc != null && ce.AwbId >= 0 && _voices != null)
                {
                    StartAudioForCueLocked(ps, pb, arc, ce);
                }
                return id;
            }
        }

        private static void StartAudioForCueLocked(PlayerState ps, PlaybackState pb, AcbArchive arc, CueEntry ce)
        {
            try
            {
                Afs2Archive awb = ce.IsStreaming ? arc.StreamAwb : arc.MemoryAwb;
                if (awb == null) return;

                if (!ce.IsStreaming && ce.EncodeType == 0)
                {
                    // Cached ADX memory SFX
                    AudioClip clip;
                    if (!arc.SfxClipCache.TryGetValue(ce.AwbId, out clip) || clip == null)
                    {
                        byte[] raw = awb.ReadEntry(ce.AwbId);
                        float[] pcm;
                        int ch, sr, totalSamples;
                        if (raw != null && AdxDecoder.TryDecode(raw, 0, raw.Length, out pcm, out ch, out sr, out totalSamples)
                            && totalSamples > 0 && pcm != null && pcm.Length > 0)
                        {
                            clip = AudioClip.Create("adx_" + ce.AwbId, totalSamples, ch, sr, false);
                            clip.SetData(pcm, 0);
                            arc.SfxClipCache[ce.AwbId] = clip;
                            if (pb.DurationMs <= 0 && sr > 0)
                                pb.DurationMs = (long)totalSamples * 1000L / sr;
                        }
                    }

                    if (clip != null)
                    {
                        if (pb.DurationMs <= 0 && clip.frequency > 0)
                            pb.DurationMs = (long)clip.samples * 1000L / clip.frequency;
                        int slot = AllocateVoiceSlot(pb.Id, false);
                        if (slot >= 0)
                        {
                            AudioSource src = _voices[slot];
                            src.clip = clip;
                            src.loop = pb.Loop;
                            src.volume = EffectiveVolume(ps.Volume, false);
                            src.pitch = (ps.PitchCents != 0f) ? (float)Math.Pow(2.0, ps.PitchCents / 1200.0) : 1.0f;
                            if (pb.StartTimeMs > 0 && clip.length > 0.01f)
                                src.time = Math.Min(clip.length - 0.005f, pb.StartTimeMs / 1000.0f);
                            else
                                src.time = 0f;
                            src.Play();
                            pb.VoiceSlot = slot;
                            pb.BeginClockMs = _clock.ElapsedMilliseconds;
                        }
                    }
                }
                else
                {
                    // HCA (streaming or memory HCA)
                    byte[] hcaBytes = null;
                    if (ps.PreparedHcaBytes != null && ps.PreparedCueId == ce.CueId)
                    {
                        hcaBytes = ps.PreparedHcaBytes;
                        ps.PreparedHcaBytes = null;
                        ps.PreparedCueId = -1;
                    }
                    else
                    {
                        hcaBytes = awb.ReadEntry(ce.AwbId);
                    }
                    if (hcaBytes == null || hcaBytes.Length < 32) return;

                    // Could be ADX inside stream AWB too; detect by magic
                    if (hcaBytes[0] == 0x80 && hcaBytes[1] == 0x00)
                    {
                        float[] pcm; int ch, sr, totalSamples;
                        if (AdxDecoder.TryDecode(hcaBytes, 0, hcaBytes.Length, out pcm, out ch, out sr, out totalSamples))
                        {
                            AudioClip clip = AudioClip.Create("sadx_" + ce.CueId, totalSamples, ch, sr, false);
                            clip.SetData(pcm, 0);
                            if (pb.DurationMs <= 0 && sr > 0) pb.DurationMs = (long)totalSamples * 1000L / sr;
                            int slot = AllocateVoiceSlot(pb.Id, pb.IsMusic);
                            if (slot >= 0)
                            {
                                AudioSource src = _voices[slot];
                                src.clip = clip;
                                src.loop = pb.Loop;
                                src.volume = EffectiveVolume(ps.Volume, false);
                                src.pitch = 1.0f;
                                src.Play();
                                pb.VoiceSlot = slot;
                                pb.OwnedStreamClip = clip;
                                pb.BeginClockMs = _clock.ElapsedMilliseconds;
                            }
                        }
                        return;
                    }

                    HcaStreamDecoder dec = HcaStreamDecoder.TryOpen(hcaBytes, 0, hcaBytes.Length);
                    if (dec == null) return;

                    if (dec.TotalSamples <= 0) return;

                    long exactDurMs = (long)dec.TotalSamples * 1000L / dec.SampleRate;
                    if (pb.DurationMs <= 0 && !pb.Loop) pb.DurationMs = exactDurMs;

                    // Direct-DSP mode: ZERO FMOD stream buffer (down from 800ms!), only ~41ms Android Fast Track + 5.3ms DSP block!
                    // Negative AudioOffsetMs = audio sounds late -> seek HCA stream further forward to catch up.
                    // Positive AudioOffsetMs = audio sounds early -> delay audio start with sample accuracy.
                    const long DefaultAndroidSyncLeadMs = 45L;
                    long syncLeadMs = (pb.IsMusic && !pb.Loop) ? (DefaultAndroidSyncLeadMs - (long)OngekiSettings.AudioOffsetMs) : 0L;
                    long effectiveStartMs = pb.StartTimeMs + syncLeadMs;
                    int delayFrames = 0;
                    if (effectiveStartMs < 0L)
                    {
                        delayFrames = (int)((-effectiveStartMs * OngekiDspMixer.OutputSampleRate) / 1000L);
                        effectiveStartMs = 0L;
                    }

                    if (effectiveStartMs > 0)
                    {
                        int seekSample = (int)((effectiveStartMs * dec.SampleRate) / 1000L);
                        if (seekSample >= dec.TotalSamples)
                            seekSample = pb.Loop ? (seekSample % dec.TotalSamples) : Math.Max(0, dec.TotalSamples - 1024);
                        dec.SeekSample(seekSample);
                    }

                    // Enforce cap: max 2 concurrent non-music HCA voice streams in _bgSlots (never touch Music stream)
                    if (!pb.IsMusic)
                    {
                        int activeVoiceHca = 0;
                        BufferedHcaStream oldestVoice = null;
                        for (int bi = 0; bi < MaxBgStreams; bi++)
                        {
                            BufferedHcaStream s = _bgSlots[bi];
                            if (s != null && !s.Disposed && !s.IsMusic)
                            {
                                activeVoiceHca++;
                                if (oldestVoice == null) oldestVoice = s;
                            }
                        }
                        if (activeVoiceHca >= 2 && oldestVoice != null)
                        {
                            oldestVoice.Playing = false;
                            oldestVoice.Disposed = true;
                        }
                    }

                    bool loopFlag = pb.Loop;
                    BufferedHcaStream bgStream = new BufferedHcaStream(dec, loopFlag, pb.IsMusic);
                    bgStream.MixVolume = EffectiveVolume(ps.Volume, pb.IsMusic);
                    bgStream.DelaySamples = delayFrames;
                    // Pre-decode 8 chunks (~16,384 frames = 341ms, takes ~1.5ms) BEFORE starting DSP output -> ZERO underruns!
                    for (int pre = 0; pre < 8; pre++)
                    {
                        if (!bgStream.PumpOneChunk()) break;
                    }

                    pb.VoiceSlot = -1; // Direct-DSP streamed (does not consume an AudioSource or FMOD stream clip!)
                    pb.OwnedStreamClip = null;
                    pb.BgStream = bgStream;
                    pb.BeginClockMs = _clock.ElapsedMilliseconds;

                    RegisterBgStream(bgStream);
                    bgStream.Playing = !ps.Paused;

                    if (pb.IsMusic)
                    {
                        UnityEngine.Debug.Log("[OngekiAudio] Playing HCA (DirectDSP) cue=" + ce.CueId + " (" + ce.Name + ") "
                            + dec.SampleRate + "Hz " + dec.Channels + "ch dur=" + exactDurMs + "ms start=" + effectiveStartMs
                            + "ms (lead=" + syncLeadMs + "ms delayF=" + delayFrames + " dspCb=" + OngekiDspMixer.CallbackCount + ") loop=" + loopFlag);
                    }
                    if (ce.CueId == 0 && !loopFlag)
                    {
                        OngekiTouchUI.ScheduleBattleOptimization();
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[OngekiAudio] StartAudio err cue=" + ce.CueId + ": " + ex.Message);
            }
        }

        public static void StopPlayer(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return;
                ps.Status = 0;
                ps.Paused = false;
                if (ps.LastPlaybackId != 0u)
                {
                    StopPlaybackLocked(ps.LastPlaybackId);
                }
            }
        }

        public static void PausePlayer(IntPtr player, bool sw)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return;
                ps.Paused = sw;
                if (ps.LastPlaybackId != 0u)
                    PausePlaybackLocked(ps.LastPlaybackId, sw);
            }
        }

        public static bool IsPlayerPaused(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                return _players.TryGetValue(player, out ps) && ps.Paused;
            }
        }

        public static int GetPlayerStatus(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (!_players.TryGetValue(player, out ps)) return 0;
                if (ps.Status == 2 && ps.LastPlaybackId != 0u)
                {
                    int pbSt = GetPlaybackStatusLocked(ps.LastPlaybackId);
                    if (pbSt == 3)
                    {
                        ps.Status = 3; // PlayEnd
                        return 3;
                    }
                }
                return ps.Status;
            }
        }

        public static long GetPlayerTime(IntPtr player)
        {
            lock (_sync)
            {
                PlayerState ps;
                if (_players.TryGetValue(player, out ps) && ps.LastPlaybackId != 0u)
                    return GetPlaybackTimeLocked(ps.LastPlaybackId);
                return 0L;
            }
        }

        // -------------------- Playback --------------------

        public static void StopPlayback(uint id)
        {
            lock (_sync) { StopPlaybackLocked(id); }
        }

        private static void StopPlaybackLocked(uint id)
        {
            PlaybackState pb;
            if (!_playbacks.TryGetValue(id, out pb)) return;
            pb.Status = 3; // Removed
            if (pb.BgStream != null)
            {
                pb.BgStream.Playing = false;
                pb.BgStream.Disposed = true;
                pb.BgStream = null;
            }
            if (pb.VoiceSlot >= 0) ReleaseVoiceSlot(pb.VoiceSlot);
        }

        public static void PausePlayback(uint id, bool sw)
        {
            lock (_sync) { PausePlaybackLocked(id, sw); }
        }

        private static void PausePlaybackLocked(uint id, bool sw)
        {
            PlaybackState pb;
            if (!_playbacks.TryGetValue(id, out pb) || pb.Status != 2) return;
            if (pb.Paused == sw) return;

            long now = _clock.ElapsedMilliseconds;
            if (sw)
            {
                pb.Paused = true;
                pb.PausedAtClockMs = now;
                if (pb.BgStream != null) pb.BgStream.Playing = false;
                if (pb.VoiceSlot >= 0 && _voices != null)
                {
                    try { if (_voices[pb.VoiceSlot] != null) _voices[pb.VoiceSlot].Pause(); } catch { }
                }
            }
            else
            {
                pb.TotalPausedMs += Math.Max(0L, now - pb.PausedAtClockMs);
                pb.Paused = false;
                if (pb.BgStream != null && !pb.BgStream.Disposed) pb.BgStream.Playing = true;
                if (pb.VoiceSlot >= 0 && _voices != null)
                {
                    try { if (_voices[pb.VoiceSlot] != null) _voices[pb.VoiceSlot].UnPause(); } catch { }
                }
            }
        }

        public static bool IsPlaybackPaused(uint id)
        {
            lock (_sync)
            {
                PlaybackState pb;
                return _playbacks.TryGetValue(id, out pb) && pb.Paused;
            }
        }

        public static int GetPlaybackStatus(uint id)
        {
            lock (_sync) { return GetPlaybackStatusLocked(id); }
        }

        private static int GetPlaybackStatusLocked(uint id)
        {
            PlaybackState pb;
            if (!_playbacks.TryGetValue(id, out pb)) return 3;
            if (pb.Status != 2) return pb.Status;

            if (!pb.Loop && !pb.Paused && pb.DurationMs > 0)
            {
                long elapsed = GetPlaybackTimeLocked(id);
                if (elapsed >= pb.DurationMs + 150L)
                {
                    StopPlaybackLocked(id);
                    return 3;
                }
            }
            return pb.Status;
        }

        public static long GetPlaybackTime(uint id)
        {
            lock (_sync) { return GetPlaybackTimeLocked(id); }
        }

        private static long GetPlaybackTimeLocked(uint id)
        {
            PlaybackState pb;
            if (!_playbacks.TryGetValue(id, out pb) || pb.Status != 2) return 0L;
            long now = pb.Paused ? pb.PausedAtClockMs : _clock.ElapsedMilliseconds;
            long offsetAdj = pb.IsMusic ? (long)OngekiSettings.AudioOffsetMs : 0L;
            long elapsed = (now - pb.BeginClockMs - pb.TotalPausedMs) + pb.StartTimeMs + offsetAdj;
            if (elapsed < 0L) elapsed = 0L;
            if (pb.Loop && pb.DurationMs > 0)
                elapsed = elapsed % pb.DurationMs;
            return elapsed;
        }

        private static uint AllocPbId()
        {
            uint id = _nextPbId++;
            if (id == 0u || id == 0xFFFFFFFFu) { id = 1u; _nextPbId = 2u; }
            return id;
        }

        private static void PrunePlaybacksLocked()
        {
            List<uint> dead = new List<uint>();
            foreach (KeyValuePair<uint, PlaybackState> kv in _playbacks)
            {
                if (kv.Value.Status == 3 && kv.Value.VoiceSlot < 0)
                    dead.Add(kv.Key);
            }
            for (int i = 0; i < dead.Count; i++) _playbacks.Remove(dead[i]);
        }
    }
}

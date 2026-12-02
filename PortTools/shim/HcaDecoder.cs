using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Pure C# (C# 3.0 / Unity 5.6 Mono compatible) decoders for CRIWARE ADX (v3/v4)
    /// and HCA (v2.00) unencrypted audio streams. Zero native library dependencies.
    /// HCA algorithm &amp; tables derived from MIT-licensed VGAudio (Thealexbarney/VGAudio).
    /// </summary>
    public static class AdxDecoder
    {
        private static readonly short[][] FixedCoefs = new short[][]
        {
            new short[] { 0, 0 },
            new short[] { 0x0F00, 0 },
            new short[] { 0x1CC0, unchecked((short)0xF300) },
            new short[] { 0x1880, unchecked((short)0xF240) }
        };

        private static readonly int[] SignedNibble = new int[]
        {
            0, 1, 2, 3, 4, 5, 6, 7, -8, -7, -6, -5, -4, -3, -2, -1
        };

        private static ushort ReadU16BE(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static short ReadS16BE(byte[] b, int o)
        {
            return (short)((b[o] << 8) | b[o + 1]);
        }

        private static int ReadS32BE(byte[] b, int o)
        {
            return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        }

        private static short Clamp16(int v)
        {
            if (v > 32767) return 32767;
            if (v < -32768) return -32768;
            return (short)v;
        }

        private static short[] CalcCoefs(int highpassFreq, int sampleRate)
        {
            double sqrt2 = Math.Sqrt(2.0);
            double a = sqrt2 - Math.Cos(2.0 * Math.PI * highpassFreq / sampleRate);
            double b = sqrt2 - 1.0;
            double c = (a - Math.Sqrt((a + b) * (a - b))) / b;
            return new short[] { (short)(c * 8192.0), (short)(c * c * -4096.0) };
        }

        public static bool TryDecode(
            byte[] data, int offset, int length,
            out float[] interleavedPcm, out int channels, out int sampleRate, out int totalSamples)
        {
            interleavedPcm = null;
            channels = 0;
            sampleRate = 0;
            totalSamples = 0;

            if (data == null || length < 24 || offset < 0 || offset + length > data.Length)
                return false;
            if (data[offset] != 0x80 || data[offset + 1] != 0x00)
                return false;

            int headerSize = ReadU16BE(data, offset + 2);
            int audioOffset = headerSize + 4;
            if (audioOffset <= 0 || audioOffset >= length)
                return false;

            int encodingType = data[offset + 4]; // 2=Fixed, 3=Linear, 4=Exponential
            int frameSize = data[offset + 5];
            int bitDepth = data[offset + 6];
            channels = data[offset + 7];
            sampleRate = ReadS32BE(data, offset + 8);
            int rawSampleCount = ReadS32BE(data, offset + 12);
            int highpassFreq = ReadS16BE(data, offset + 16);
            int version = data[offset + 18];
            // byte revision = data[offset + 19]; // 0 = unencrypted

            if (frameSize < 3 || bitDepth != 4 || channels < 1 || channels > 8 || sampleRate <= 0 || rawSampleCount <= 0)
                return false;

            int[] hist = new int[channels];
            int pos = offset + 20;
            if (version >= 4 && pos + 4 + channels * 4 <= offset + headerSize)
            {
                pos += 4;
                for (int c = 0; c < channels; c++)
                {
                    hist[c] = ReadS16BE(data, pos);
                    pos += 4;
                }
                if (channels == 1) pos += 4;
            }

            int insertedSamples = 0;
            if (pos + 24 <= offset + headerSize)
            {
                insertedSamples = ReadS16BE(data, pos);
                if (insertedSamples < 0 || insertedSamples >= rawSampleCount) insertedSamples = 0;
            }

            totalSamples = rawSampleCount - insertedSamples;
            if (totalSamples <= 0) return false;

            int samplesPerFrame = (frameSize - 2) * 2;
            int totalFrames = (rawSampleCount + samplesPerFrame - 1) / samplesPerFrame;
            short[][] coefs = (encodingType == 2) ? FixedCoefs : new short[][] { CalcCoefs(highpassFreq, sampleRate) };

            interleavedPcm = new float[totalSamples * channels];
            int[] hist1 = new int[channels];
            int[] hist2 = new int[channels];
            for (int c = 0; c < channels; c++)
            {
                hist1[c] = hist[c];
                hist2[c] = hist[c];
            }

            int dataBase = offset + audioOffset;
            int dataEnd = offset + length;
            int stride = frameSize * channels;
            const float invScale = 1.0f / 32768.0f;

            for (int f = 0; f < totalFrames; f++)
            {
                int frameBase = dataBase + f * stride;
                if (frameBase + stride > dataEnd) break;

                int sampleBase = f * samplesPerFrame;
                int count = Math.Min(samplesPerFrame, rawSampleCount - sampleBase);

                for (int c = 0; c < channels; c++)
                {
                    int inIdx = frameBase + c * frameSize;
                    int b0 = data[inIdx];
                    int b1 = data[inIdx + 1];
                    int filterNum = (encodingType == 2) ? ((b0 >> 5) & 3) : 0;
                    int rawScale = ((b0 << 8) | b1) & 0x1FFF;
                    int scale = (encodingType == 4)
                        ? ((rawScale <= 12) ? (1 << (12 - rawScale)) : 1)
                        : (rawScale + 1);

                    int c0 = coefs[filterNum][0];
                    int c1 = coefs[filterNum][1];
                    int h1 = hist1[c];
                    int h2 = hist2[c];
                    inIdx += 2;

                    for (int s = 0; s < count; s++)
                    {
                        byte packed = data[inIdx + (s >> 1)];
                        int nib = ((s & 1) == 0) ? SignedNibble[packed >> 4] : SignedNibble[packed & 0xF];
                        int sample;
                        if (version == 4)
                            sample = scale * nib + ((h1 * c0 + h2 * c1) >> 12);
                        else
                            sample = scale * nib + ((h1 * c0) >> 12) + ((h2 * c1) >> 12);

                        short clamped = Clamp16(sample);
                        h2 = h1;
                        h1 = clamped;

                        int outIdx = sampleBase + s - insertedSamples;
                        if (outIdx >= 0 && outIdx < totalSamples)
                        {
                            interleavedPcm[outIdx * channels + c] = clamped * invScale;
                        }
                    }

                    hist1[c] = h1;
                    hist2[c] = h2;
                }
            }

            return true;
        }
    }

    // ==================== CRI HCA v2.00 Streaming Decoder ====================

    internal static class HcaTables
    {
        public static readonly float[] DequantizerScalingTable;
        public static readonly float[] QuantizerStepSize;
        public static readonly float[] IntensityRatioTable;
        public static readonly float[] ScaleConversionTable;

        public static readonly byte[] ScaleToResolutionCurve;
        public static readonly byte[] QuantizedSpectrumMaxBits;
        public static readonly byte[][] QuantizedSpectrumBits;
        public static readonly sbyte[][] QuantizedSpectrumValue;
        public static readonly byte[] AthCurve;
        public static readonly float[] MdctWindow;

        public static readonly float[][] MdctSinTables;
        public static readonly float[][] MdctCosTables;
        public static readonly int[][] MdctShuffleTables;

        static HcaTables()
        {
            DequantizerScalingTable = new float[64];
            for (int i = 0; i < 64; i++)
                DequantizerScalingTable[i] = (float)(Math.Sqrt(128.0) * Math.Pow(Math.Pow(2.0, 53.0 / 128.0), i - 63));

            QuantizerStepSize = new float[16];
            for (int i = 0; i < 16; i++)
            {
                if (i == 0) QuantizerStepSize[i] = 0.0f;
                else
                {
                    int maxVal = (i < 8) ? i : ((1 << (i - 4)) - 1);
                    QuantizerStepSize[i] = (float)(1.0 / (maxVal + 0.5));
                }
            }

            IntensityRatioTable = new float[15];
            for (int i = 0; i < 15; i++)
                IntensityRatioTable[i] = (float)((28 - i * 2) / 14.0);

            ScaleConversionTable = new float[128];
            for (int i = 0; i < 128; i++)
                ScaleConversionTable[i] = (i > 1 && i < 127) ? (float)Math.Pow(Math.Pow(2.0, 53.0 / 128.0), i - 64) : 0.0f;

            Array[] unpacked = UnpackArrays(PackedTables);
            QuantizedSpectrumBits = (byte[][])unpacked[2];
            QuantizedSpectrumMaxBits = (byte[])unpacked[3];
            QuantizedSpectrumValue = (sbyte[][])unpacked[4];
            ScaleToResolutionCurve = (byte[])unpacked[5];
            AthCurve = (byte[])unpacked[6];
            double[] winD = (double[])unpacked[7];
            MdctWindow = new float[winD.Length];
            for (int i = 0; i < winD.Length; i++) MdctWindow[i] = (float)winD[i];

            // Precompute MDCT trig & shuffle tables for bits 0..7
            MdctSinTables = new float[8][];
            MdctCosTables = new float[8][];
            MdctShuffleTables = new int[8][];
            for (int bits = 0; bits <= 7; bits++)
            {
                int sz = 1 << bits;
                float[] sin = new float[sz];
                float[] cos = new float[sz];
                for (int i = 0; i < sz; i++)
                {
                    double ang = Math.PI * (4 * i + 1) / (4 * sz);
                    sin[i] = (float)Math.Sin(ang);
                    cos[i] = (float)Math.Cos(ang);
                }
                MdctSinTables[bits] = sin;
                MdctCosTables[bits] = cos;

                int[] shuf = new int[sz];
                for (int i = 0; i < sz; i++)
                    shuf[i] = BitReverse(i ^ (i >> 1), bits);
                MdctShuffleTables[bits] = shuf;
            }
        }

        private static int BitReverse(int v, int bits)
        {
            int r = 0;
            for (int i = 0; i < bits; i++)
            {
                r = (r << 1) | (v & 1);
                v >>= 1;
            }
            return r;
        }

        private static readonly Type[] TypeLookup = new Type[]
        {
            typeof(byte), typeof(sbyte), typeof(char), typeof(short), typeof(ushort),
            typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double)
        };

        private static readonly int[] TypeSizes = new int[] { 1, 1, 2, 2, 2, 4, 4, 8, 8, 4, 8 };

        private static Type MakeJaggedType(Type elemType, int rank)
        {
            Type t = elemType;
            for (int i = 0; i < rank; i++) t = t.MakeArrayType();
            return t;
        }

        private static Array[] UnpackArrays(byte[] packed)
        {
            byte[] raw = packed;
            if (packed[0] == 1)
            {
                int outLen = BitConverter.ToInt32(packed, 1);
                raw = new byte[outLen];
                using (MemoryStream ms = new MemoryStream(packed, 5, packed.Length - 5))
                using (PureDeflateStream ds = new PureDeflateStream(ms, CompressionMode.Decompress))
                {
                    int total = 0;
                    while (total < outLen)
                    {
                        int n = ds.Read(raw, total, outLen - total);
                        if (n <= 0) break;
                        total += n;
                    }
                }
            }

            using (MemoryStream ms = new MemoryStream(raw))
            using (BinaryReader br = new BinaryReader(ms))
            {
                int comp = br.ReadByte();
                int ver = br.ReadByte();
                if (comp != 0 || ver != 0) throw new InvalidDataException("Invalid HCA packed tables");
                int count = br.ReadUInt16();
                Array[] arrays = new Array[count];
                for (int i = 0; i < count; i++)
                {
                    byte id = br.ReadByte();
                    byte typeInfo = br.ReadByte();
                    int outTypeIdx = (typeInfo >> 4) & 0xF;
                    int rank = typeInfo & 0xF;
                    arrays[id] = UnpackArray(br, outTypeIdx, rank);
                }
                return arrays;
            }
        }

        private static Array UnpackArray(BinaryReader br, int outTypeIdx, int rank)
        {
            byte modeType = br.ReadByte();
            if (modeType == 0xFF) return null;
            int mode = (modeType >> 4) & 0xF;
            int storedTypeIdx = modeType & 0xF;
            Type outType = TypeLookup[outTypeIdx];
            Type elemType = MakeJaggedType(outType, rank - 1);

            if (mode == 0)
            {
                int len = br.ReadUInt16();
                if (rank == 1) return ReadTypedArray(br, storedTypeIdx, outTypeIdx, len);
                Array arr = Array.CreateInstance(elemType, len);
                for (int i = 0; i < len; i++) arr.SetValue(UnpackArray(br, outTypeIdx, rank - 1), i);
                return arr;
            }
            if (mode == 1)
            {
                int[] dims = new int[rank];
                for (int d = 0; d < rank; d++) dims[d] = br.ReadUInt16();
                return UnpackRect(elemType, storedTypeIdx, outTypeIdx, br, 0, dims);
            }
            if (mode == 2)
            {
                int len = br.ReadUInt16();
                int[] lens = new int[len];
                for (int i = 0; i < len; i++) lens[i] = br.ReadUInt16();
                Array arr = Array.CreateInstance(elemType, len);
                for (int i = 0; i < len; i++) arr.SetValue(ReadTypedArray(br, storedTypeIdx, outTypeIdx, lens[i]), i);
                return arr;
            }
            throw new InvalidDataException("Unknown packed array mode: " + mode);
        }

        private static Array UnpackRect(Type elemType, int storedTypeIdx, int outTypeIdx, BinaryReader br, int depth, int[] dims)
        {
            if (depth == dims.Length - 1)
                return ReadTypedArray(br, storedTypeIdx, outTypeIdx, dims[depth]);
            Array arr = Array.CreateInstance(elemType, dims[depth]);
            Type subType = elemType.GetElementType();
            for (int i = 0; i < dims[depth]; i++)
                arr.SetValue(UnpackRect(subType, storedTypeIdx, outTypeIdx, br, depth + 1, dims), i);
            return arr;
        }

        private static Array ReadTypedArray(BinaryReader br, int storedTypeIdx, int outTypeIdx, int len)
        {
            if (len == 0xFFFF) return null;
            int byteLen = len * TypeSizes[storedTypeIdx];
            byte[] raw = br.ReadBytes(byteLen);
            Array stored = Array.CreateInstance(TypeLookup[storedTypeIdx], len);
            if (byteLen > 0) Buffer.BlockCopy(raw, 0, stored, 0, byteLen);
            if (storedTypeIdx == outTypeIdx) return stored;

            Type outType = TypeLookup[outTypeIdx];
            Array dst = Array.CreateInstance(outType, len);
            for (int i = 0; i < len; i++)
                dst.SetValue(Convert.ChangeType(stored.GetValue(i), outType), i);
            return dst;
        }

        private static readonly byte[] PackedTables = new byte[]
        {
            0x01, 0x62, 0x07, 0x00, 0x00, 0x7C, 0xD0, 0x85, 0x71, 0x03, 0x41, 0x0C, 0x85, 0x61, 0xC1, 0xB2,
            0xD9, 0xED, 0xA4, 0xC7, 0xD4, 0x6B, 0x3C, 0xD0, 0x3B, 0x52, 0xF0, 0x1F, 0xD2, 0x77, 0xA8, 0x59,
            0xA2, 0x46, 0x2C, 0xE7, 0x42, 0x67, 0xFA, 0x23, 0x25, 0xF1, 0xCC, 0x42, 0x9C, 0x1C, 0xA3, 0x92,
            0x84, 0xB4, 0xF0, 0x94, 0x82, 0x10, 0x6B, 0x3C, 0xCE, 0x3C, 0xEC, 0xE0, 0xB6, 0x3F, 0xCE, 0xAC,
            0x78, 0xBF, 0xE0, 0x02, 0x88, 0xF7, 0x71, 0x41, 0x7E, 0x5F, 0x83, 0x59, 0xC4, 0x5B, 0x90, 0xEA,
            0x66, 0x45, 0x8B, 0xD5, 0xA7, 0x21, 0xB8, 0x19, 0xB9, 0x19, 0xF9, 0x19, 0x66, 0x5B, 0x42, 0xA6,
            0xCB, 0x31, 0xE5, 0x52, 0xDB, 0x6E, 0x4F, 0xFF, 0x1E, 0x91, 0xB0, 0x78, 0xAA, 0xED, 0xE7, 0xA8,
            0x2A, 0x6E, 0xBF, 0xB0, 0x6C, 0x33, 0x33, 0x84, 0x65, 0x21, 0xD0, 0x32, 0x5A, 0x46, 0x64, 0x44,
            0xD7, 0xCB, 0xEF, 0x6B, 0x70, 0xFF, 0xCD, 0xDC, 0xF7, 0xD2, 0x39, 0x8F, 0xD2, 0xF7, 0xB7, 0xFB,
            0xD2, 0x75, 0xAA, 0xEF, 0x77, 0x78, 0x39, 0x8F, 0x8A, 0xCF, 0xD9, 0xB3, 0xD2, 0x63, 0xB4, 0x53,
            0xBE, 0x57, 0x3B, 0x8D, 0x42, 0xC4, 0x84, 0x78, 0xFB, 0x2A, 0xF1, 0x64, 0x0C, 0x66, 0xD0, 0x3D,
            0xE2, 0x5D, 0x98, 0xAA, 0x8D, 0x81, 0x58, 0xB3, 0x46, 0xA6, 0x0F, 0x3A, 0x1D, 0xD1, 0x01, 0xED,
            0xD1, 0x0E, 0xB5, 0xA9, 0x8A, 0x0A, 0xCA, 0x29, 0xC5, 0xE9, 0xB0, 0x64, 0x8C, 0x13, 0xD3, 0xA7,
            0x0C, 0x84, 0xC1, 0x83, 0x01, 0x42, 0x01, 0x14, 0x00, 0xC0, 0xC1, 0xFA, 0xB6, 0x6D, 0x8F, 0xD1,
            0xF8, 0x3D, 0x65, 0xDD, 0x9D, 0xF7, 0xAE, 0xCC, 0x92, 0x38, 0x0C, 0x02, 0xDF, 0xF3, 0x5C, 0xD7,
            0x75, 0x80, 0x4D, 0x2C, 0x61, 0xDE, 0x18, 0x57, 0xFA, 0x13, 0x8D, 0xA8, 0x4C, 0x11, 0xA7, 0x3F,
            0x14, 0xA1, 0x0A, 0x8D, 0xE9, 0x9F, 0x18, 0x9F, 0x98, 0x3F, 0x59, 0x1F, 0xD9, 0xAF, 0x9C, 0x27,
            0xEE, 0x03, 0xEF, 0xC6, 0xBF, 0x09, 0x44, 0x28, 0x22, 0x11, 0xB3, 0x84, 0xA4, 0x24, 0x23, 0x39,
            0x29, 0x50, 0x89, 0x2A, 0x54, 0x83, 0x06, 0xB5, 0xA0, 0x03, 0x3D, 0x1A, 0x86, 0x61, 0x04, 0x13,
            0x98, 0xC1, 0xB2, 0x2C, 0x2B, 0xD8, 0xB6, 0x6D, 0xDF, 0xF7, 0xE3, 0x38, 0x2E, 0x0C, 0xC1, 0x83,
            0x01, 0xC0, 0x30, 0x00, 0x00, 0xB0, 0x57, 0x6B, 0xDB, 0xBE, 0x7D, 0x4B, 0xE0, 0x0F, 0x21, 0x84,
            0x31, 0x26, 0x84, 0x50, 0xCA, 0x18, 0xE3, 0x9C, 0x0B, 0x21, 0xA4, 0x54, 0x4A, 0x69, 0xAD, 0x8D,
            0xB1, 0xD6, 0x3A, 0xE7, 0x7D, 0x08, 0x21, 0xC6, 0x94, 0x72, 0xCE, 0xA5, 0xD4, 0xDA, 0x5A, 0xEF,
            0x63, 0x8C, 0x39, 0xD7, 0xDA, 0xFB, 0x9C, 0x7B, 0xDF, 0xFB, 0x08, 0x82, 0x07, 0x03, 0x80, 0x61,
            0x00, 0x00, 0x60, 0x9F, 0xAF, 0xB6, 0xED, 0x5F, 0x97, 0x00, 0x00, 0x21, 0x42, 0x98, 0x10, 0x4A,
            0x19, 0xE3, 0x5C, 0x48, 0xA9, 0x94, 0xD6, 0xC6, 0x5A, 0xE7, 0x7C, 0x08, 0x31, 0xA6, 0x9C, 0x4B,
            0xAD, 0xAD, 0xF5, 0x31, 0xE6, 0x5A, 0xFB, 0x9C, 0xFB, 0xDE, 0x0F, 0xD5, 0x00, 0x2A, 0xFF, 0x9E,
            0x9F, 0xA0, 0xA0, 0xA1, 0xA2, 0xA2, 0xA3, 0xA4, 0xA5, 0xA5, 0xA6, 0xA7, 0xA7, 0xA8, 0xA9, 0xAA,
            0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAE, 0xAF, 0xB0, 0xB1, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB6,
            0xB7, 0xB8, 0xB9, 0xBA, 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0, 0xC1, 0xC1, 0xC2, 0xC3, 0xC4,
            0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD, 0xCE, 0xCF, 0xD0, 0xD1, 0xD2, 0xD3,
            0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xDB, 0xDC, 0xDD, 0xDE, 0xDF, 0xE0, 0xE1, 0xE2, 0xE3,
            0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xEB, 0xED, 0xEE, 0xEF, 0xF0, 0xF1, 0xF2, 0xF3, 0xF4,
            0xF5, 0xF7, 0xF8, 0xF9, 0xFA, 0xFB, 0xFC, 0xFD, 0x07, 0xA1, 0x09, 0x80, 0x00, 0xF0, 0x04, 0x35,
            0x3A, 0xB8, 0x83, 0x01, 0x3B, 0x38, 0xC5, 0x70, 0x3B, 0x68, 0x92, 0xBB, 0x3B, 0x09, 0xA8, 0x04,
            0x3C, 0x00, 0x82, 0x30, 0x3C, 0x4C, 0x28, 0x61, 0x3C, 0x17, 0x3F, 0x8B, 0x3C, 0x92, 0x39, 0xA8,
            0x3C, 0xBD, 0x7F, 0xC7, 0x3C, 0x10, 0x11, 0xE9, 0x3C, 0xCD, 0x77, 0x06, 0x3D, 0xC4, 0x8F, 0x19,
            0x3D, 0x5C, 0xD3, 0x2D, 0x3D, 0x43, 0x46, 0x43, 0x3D, 0xC1, 0xEC, 0x59, 0x3D, 0xA8, 0xCB, 0x71,
            0x3D, 0x1E, 0x74, 0x85, 0x3D, 0x13, 0xA4, 0x92, 0x3D, 0xB4, 0x78, 0xA0, 0x3D, 0x22, 0xF5, 0xAE,
            0x3D, 0x9E, 0x1C, 0xBE, 0x3D, 0x7B, 0xF2, 0xCD, 0x3D, 0x1D, 0x7A, 0xDE, 0x3D, 0xED, 0xB6, 0xEF,
            0x3D, 0x2B, 0xD6, 0x00, 0x0D, 0x83, 0x03, 0xB4, 0x10, 0x01, 0x10, 0x00, 0xB3, 0x6D, 0xDB, 0xB6,
            0xDB, 0xC9, 0xB6, 0x6D, 0xDB, 0xBC, 0xBB, 0xCD, 0xB6, 0x6D, 0xDB, 0x7A, 0xCA, 0xD6, 0xB7, 0x6D,
            0xDB, 0x1E, 0x88, 0x6B, 0x8B, 0x22, 0xD2, 0x24, 0xA8, 0xAC, 0x3C, 0xCD, 0x55, 0x43, 0x62, 0x8D,
            0x46, 0x32, 0x76, 0x6A, 0x5B, 0xA9, 0x7D, 0x5D, 0x64, 0xED, 0xF0, 0x41, 0xC2, 0xEC, 0x71, 0xD2,
            0xD1, 0x6B, 0x96, 0xD8, 0x7C, 0x5A, 0x2E, 0x9D, 0x4A, 0x9B, 0x72, 0x6D, 0xF6, 0x4E, 0x79, 0xBD,
            0xEA, 0x80, 0xCC, 0x7C, 0x79, 0x5C, 0xA2, 0x9A, 0x9C, 0x97, 0xE5, 0xB6, 0xD7, 0xE4, 0xFE, 0xBD,
            0x7B, 0x52, 0xE7, 0xD9, 0x33, 0x29, 0x10, 0xF4, 0x4E, 0x3A, 0xF6, 0xFF, 0x24, 0xDD, 0xFF, 0xFF,
            0x92, 0x7E, 0x6A, 0x2F, 0x8D, 0x46, 0x7A, 0xC8, 0x94, 0x5E, 0x81, 0x92, 0x35, 0x2C, 0x4A, 0x9C,
            0x56, 0x25, 0xCB, 0x5D, 0xFB, 0x5C, 0xFC, 0x5C, 0x97, 0x9F, 0xAE, 0xD5, 0x8B, 0x30, 0xE0, 0x4B,
            0x09, 0xEA, 0x2F, 0x29, 0x4B, 0x6C, 0x89, 0x4A, 0x7C, 0xBC, 0x57, 0x8D, 0x6B, 0xDD, 0x6A, 0x73,
            0xF3, 0x43, 0x7D, 0x82, 0x3A, 0x34, 0xE1, 0xCC, 0xD9, 0x16, 0xE4, 0x0F, 0x6A, 0xC3, 0xA5, 0x6A,
            0x1D, 0xC9, 0xEC, 0xD8, 0x95, 0xD8, 0x0E, 0xB0, 0xA5, 0x62, 0x6F, 0x02, 0x9D, 0xFA, 0x71, 0x63,
            0xDD, 0x20, 0x8C, 0xD8, 0xA1, 0x2C, 0x1F, 0x34, 0x92, 0x2F, 0xE6, 0x18, 0xF2, 0x1E, 0x18, 0x4F,
            0xE4, 0x9A, 0x49, 0xEC, 0xEE, 0x34, 0x95, 0x82, 0x4E, 0xD3, 0x71, 0x1D, 0x31, 0x8B, 0xB3, 0xB7,
            0xE6, 0x50, 0xC8, 0x65, 0x1E, 0x25, 0x42, 0x16, 0xF0, 0xD4, 0x69, 0x11, 0xA5, 0x6F, 0x2D, 0x61,
            0xD6, 0xD8, 0x65, 0x04, 0x05, 0x2E, 0x27, 0x6A, 0xF2, 0x4A, 0x6C, 0x5E, 0xAE, 0x22, 0x30, 0x61,
            0x35, 0x7B, 0xAB, 0xAF, 0xA5, 0x6C, 0x8B, 0x75, 0x38, 0x35, 0x5A, 0x4F, 0xAD, 0x92, 0x1B, 0x68,
            0xE7, 0xBB, 0x81, 0x21, 0xD7, 0x37, 0x72, 0x7A, 0xF4, 0x26, 0x3A, 0xC7, 0x6F, 0x62, 0xC0, 0xAE,
            0xCD, 0xFC, 0x2D, 0x62, 0xF0, 0x7D, 0x9B, 0x41, 0x83, 0x28, 0x83, 0x5F, 0x23, 0x4C, 0x0E, 0xDD,
            0x31, 0xE9, 0x98, 0x64, 0xB2, 0xAB, 0xBB, 0x45, 0x13, 0xC3, 0xE2, 0xF7, 0x73, 0x8B, 0x82, 0x01,
            0x16, 0x4B, 0x4A, 0x29, 0xDB, 0x3B, 0x28, 0x3F, 0xC7, 0x2B, 0xAF, 0xD6, 0xE4, 0x7C, 0x50, 0x69,
            0x71, 0x5D, 0xD9, 0xFC, 0x52, 0x49, 0xFC, 0xAC, 0x44, 0xD8, 0x28, 0x0F, 0xDD, 0x95, 0x8D, 0x01,
            0xCA, 0x91, 0x70, 0xA5, 0x45, 0xAC, 0xB2, 0x27, 0x51, 0xF9, 0x9F, 0xA2, 0xB4, 0x49, 0x57, 0x5C,
            0x33, 0x94, 0x88, 0x4C, 0xE5, 0x70, 0x96, 0xE2, 0x95, 0x73, 0x7A, 0xCE, 0xD9
        };
    }

    public sealed class HcaStreamDecoder
    {
        private const int SubframesPerFrame = 8;
        private const int SubFrameBits = 7;
        private const int SamplesPerSubFrame = 128;
        private const int SamplesPerFrame = 1024;

        private const int ChDiscrete = 0;
        private const int ChStereoPrimary = 1;
        private const int ChStereoSecondary = 2;

        // Parsed header info
        public int Channels { get; private set; }
        public int SampleRate { get; private set; }
        public int FrameCount { get; private set; }
        public int FrameSize { get; private set; }
        public int InsertedSamples { get; private set; }
        public int AppendedSamples { get; private set; }
        public int TotalSamples { get; private set; }
        public int HeaderSize { get; private set; }

        public int TrackCount { get; private set; }
        public int ChannelConfig { get; private set; }
        public int TotalBandCount { get; private set; }
        public int BaseBandCount { get; private set; }
        public int StereoBandCount { get; private set; }
        public int HfrBandCount { get; private set; }
        public int BandsPerHfrGroup { get; private set; }
        public int HfrGroupCount { get; private set; }
        public bool UseAthCurve { get; private set; }
        public bool Looping { get; private set; }
        public int LoopStartFrame { get; private set; }
        public int LoopEndFrame { get; private set; }
        public int PreLoopSamples { get; private set; }
        public int PostLoopSamples { get; private set; }
        public int LoopStartSample { get; private set; }
        public int LoopEndSample { get; private set; }
        public float Volume { get; private set; }

        private byte[] _data;
        private int _dataBase;
        private int _dataLength;

        private byte[] _athCurve;
        private int _acceptableNoiseLevel;
        private int _evaluationBoundary;

        private sealed class ChannelState
        {
            public int Type;
            public int CodedScaleFactorCount;
            public readonly float[][] Spectra = new float[SubframesPerFrame][];
            public readonly int[][] QuantizedSpectra = new int[SubframesPerFrame][];
            public readonly float[] Gain = new float[SamplesPerSubFrame];
            public readonly int[] Intensity = new int[SubframesPerFrame];
            public readonly int[] HfrScales = new int[8];
            public readonly int[] ScaleFactors = new int[SamplesPerSubFrame];
            public readonly int[] Resolution = new int[SamplesPerSubFrame];
            public int ScaleFactorDeltaBits;

            // IMDCT state (128 samples)
            public readonly float[] ImdctPrev = new float[SamplesPerSubFrame];
            public readonly float[] ScratchMdct = new float[SamplesPerSubFrame];
            public readonly float[] ScratchDct = new float[SamplesPerSubFrame];

            public ChannelState()
            {
                for (int sf = 0; sf < SubframesPerFrame; sf++)
                {
                    Spectra[sf] = new float[SamplesPerSubFrame];
                    QuantizedSpectra[sf] = new int[SamplesPerSubFrame];
                }
            }

            public void ResetImdct()
            {
                Array.Clear(ImdctPrev, 0, SamplesPerSubFrame);
            }
        }

        private ChannelState[] _channels;
        private float[] _framePcm;       // interleaved float[SamplesPerFrame * Channels]
        private int _decodedFrameIndex;  // which HCA frame is currently in _framePcm (-1 = none)
        private int _sampleCursor;       // logical output sample cursor [0..TotalSamples]
        private readonly object _lock = new object();

        // Bit reader state (avoid per-frame allocations)
        private int _bitBaseByte;
        private int _bitLenBits;
        private int _bitPos;

        private static readonly float ImdctScale = (float)Math.Sqrt(2.0 / SamplesPerSubFrame);

        private HcaStreamDecoder()
        {
            Volume = 1.0f;
            _decodedFrameIndex = -1;
        }

        private static ushort ReadU16BE(byte[] b, int o) { return (ushort)((b[o] << 8) | b[o + 1]); }
        private static short ReadS16BE(byte[] b, int o) { return (short)((b[o] << 8) | b[o + 1]); }
        private static int ReadS32BE(byte[] b, int o) { return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]; }

        private static float ReadF32BE(byte[] b, int o)
        {
            byte[] tmp = new byte[4];
            tmp[0] = b[o + 3]; tmp[1] = b[o + 2]; tmp[2] = b[o + 1]; tmp[3] = b[o];
            return BitConverter.ToSingle(tmp, 0);
        }

        private static string ReadChunkId(byte[] b, int o)
        {
            char c0 = (char)(b[o] & 0x7F);
            char c1 = (char)(b[o + 1] & 0x7F);
            char c2 = (char)(b[o + 2] & 0x7F);
            char c3 = (char)(b[o + 3] & 0x7F);
            return new string(new char[] { c0, c1, c2, c3 });
        }

        public static HcaStreamDecoder TryOpen(byte[] hcaBytes, int offset, int length)
        {
            if (hcaBytes == null || length < 32 || offset < 0 || offset + length > hcaBytes.Length)
                return null;

            string sig = ReadChunkId(hcaBytes, offset);
            if (sig != "HCA\0") return null;

            HcaStreamDecoder d = new HcaStreamDecoder();
            d._data = hcaBytes;
            d._dataBase = offset;
            d._dataLength = length;

            int version = ReadU16BE(hcaBytes, offset + 4);
            d.HeaderSize = ReadU16BE(hcaBytes, offset + 6);
            if (d.HeaderSize < 16 || d.HeaderSize > length) return null;

            int p = offset + 8;
            int headerEnd = offset + d.HeaderSize;
            bool hasAth = false;

            while (p + 4 <= headerEnd)
            {
                string id = ReadChunkId(hcaBytes, p);
                p += 4;
                if (id == "fmt\0")
                {
                    if (p + 12 > headerEnd) return null;
                    d.Channels = hcaBytes[p];
                    d.SampleRate = (hcaBytes[p + 1] << 16) | ReadU16BE(hcaBytes, p + 2);
                    d.FrameCount = ReadS32BE(hcaBytes, p + 4);
                    d.InsertedSamples = ReadU16BE(hcaBytes, p + 8);
                    d.AppendedSamples = ReadU16BE(hcaBytes, p + 10);
                    d.TotalSamples = d.FrameCount * SamplesPerFrame - d.InsertedSamples - d.AppendedSamples;
                    p += 12;
                }
                else if (id == "comp")
                {
                    if (p + 12 > headerEnd) return null;
                    d.FrameSize = ReadU16BE(hcaBytes, p);
                    // minRes = p+2, maxRes = p+3
                    d.TrackCount = hcaBytes[p + 4];
                    d.ChannelConfig = hcaBytes[p + 5];
                    d.TotalBandCount = hcaBytes[p + 6];
                    d.BaseBandCount = hcaBytes[p + 7];
                    d.StereoBandCount = hcaBytes[p + 8];
                    d.BandsPerHfrGroup = hcaBytes[p + 9];
                    p += 12;
                }
                else if (id == "dec\0")
                {
                    if (p + 8 > headerEnd) return null;
                    d.FrameSize = ReadU16BE(hcaBytes, p);
                    d.TotalBandCount = hcaBytes[p + 4] + 1;
                    d.BaseBandCount = hcaBytes[p + 5] + 1;
                    byte a = hcaBytes[p + 6];
                    d.TrackCount = (a >> 4) & 0xF;
                    d.ChannelConfig = a & 0xF;
                    int decStereoType = hcaBytes[p + 7];
                    if (decStereoType == 0)
                    {
                        d.BaseBandCount = d.TotalBandCount;
                        d.StereoBandCount = 0;
                    }
                    else
                    {
                        d.StereoBandCount = d.TotalBandCount - d.BaseBandCount;
                    }
                    p += 8;
                }
                else if (id == "loop")
                {
                    if (p + 12 > headerEnd) return null;
                    d.Looping = true;
                    d.LoopStartFrame = ReadS32BE(hcaBytes, p);
                    d.LoopEndFrame = ReadS32BE(hcaBytes, p + 4);
                    d.PreLoopSamples = ReadU16BE(hcaBytes, p + 8);
                    d.PostLoopSamples = ReadU16BE(hcaBytes, p + 10);
                    d.LoopStartSample = d.LoopStartFrame * SamplesPerFrame + d.PreLoopSamples - d.InsertedSamples;
                    d.LoopEndSample = (d.LoopEndFrame + 1) * SamplesPerFrame - d.PostLoopSamples - d.InsertedSamples;
                    if (d.LoopEndSample > 0 && d.LoopEndSample < d.TotalSamples)
                        d.TotalSamples = d.LoopEndSample;
                    p += 12;
                }
                else if (id == "ath\0")
                {
                    if (p + 2 > headerEnd) return null;
                    d.UseAthCurve = (ReadU16BE(hcaBytes, p) == 1);
                    hasAth = true;
                    p += 2;
                }
                else if (id == "vbr\0")
                {
                    p += 4;
                }
                else if (id == "ciph")
                {
                    if (p + 2 > headerEnd) return null;
                    int enc = ReadU16BE(hcaBytes, p);
                    if (enc != 0) return null; // Encrypted HCA not expected in SDDT
                    p += 2;
                }
                else if (id == "rva\0")
                {
                    if (p + 4 > headerEnd) return null;
                    float v = ReadF32BE(hcaBytes, p);
                    if (v > 0.0f && v <= 4.0f) d.Volume = v;
                    p += 4;
                }
                else if (id == "comm" || id == "pad\0")
                {
                    break;
                }
                else
                {
                    break;
                }
            }

            if (d.Channels < 1 || d.Channels > 8 || d.SampleRate <= 0 || d.FrameSize < 8 || d.FrameCount <= 0 || d.TotalSamples <= 0)
                return null;

            if (version < 0x0200 && !hasAth) d.UseAthCurve = true;
            if (d.TrackCount < 1) d.TrackCount = 1;
            if (d.BandsPerHfrGroup > 0)
            {
                d.HfrBandCount = d.TotalBandCount - d.BaseBandCount - d.StereoBandCount;
                if (d.HfrBandCount < 0) d.HfrBandCount = 0;
                d.HfrGroupCount = (d.HfrBandCount + d.BandsPerHfrGroup - 1) / d.BandsPerHfrGroup;
                if (d.HfrGroupCount > 8) d.HfrGroupCount = 8;
            }

            d.InitChannelStates();
            return d;
        }

        private void InitChannelStates()
        {
            int[] chTypes = GetChannelTypes();
            _channels = new ChannelState[Channels];
            for (int i = 0; i < Channels; i++)
            {
                ChannelState cs = new ChannelState();
                cs.Type = chTypes[i];
                cs.CodedScaleFactorCount = (cs.Type == ChStereoSecondary)
                    ? BaseBandCount
                    : (BaseBandCount + StereoBandCount);
                if (cs.CodedScaleFactorCount > SamplesPerSubFrame)
                    cs.CodedScaleFactorCount = SamplesPerSubFrame;
                _channels[i] = cs;
            }

            _athCurve = UseAthCurve ? ScaleAthCurve(SampleRate) : new byte[SamplesPerSubFrame];
            _framePcm = new float[SamplesPerFrame * Channels];
            _decodedFrameIndex = -1;
            _sampleCursor = 0;
        }

        private int[] GetChannelTypes()
        {
            int cpt = Channels / TrackCount;
            if (StereoBandCount == 0 || cpt <= 1) return new int[Math.Max(8, Channels)];
            switch (cpt)
            {
                case 2: return new int[] { ChStereoPrimary, ChStereoSecondary };
                case 3: return new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete };
                case 4:
                    return (ChannelConfig != 0)
                        ? new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChDiscrete }
                        : new int[] { ChStereoPrimary, ChStereoSecondary, ChStereoPrimary, ChStereoSecondary };
                case 5:
                    return (ChannelConfig > 2)
                        ? new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChDiscrete, ChDiscrete }
                        : new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChStereoPrimary, ChStereoSecondary };
                case 6: return new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChDiscrete, ChStereoPrimary, ChStereoSecondary };
                case 7: return new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChDiscrete, ChStereoPrimary, ChStereoSecondary, ChDiscrete };
                case 8: return new int[] { ChStereoPrimary, ChStereoSecondary, ChDiscrete, ChDiscrete, ChStereoPrimary, ChStereoSecondary, ChStereoPrimary, ChStereoSecondary };
                default: return new int[Math.Max(8, Channels)];
            }
        }

        private static byte[] ScaleAthCurve(int frequency)
        {
            byte[] ath = new byte[SamplesPerSubFrame];
            int acc = 0;
            int i;
            for (i = 0; i < SamplesPerSubFrame; i++)
            {
                acc += frequency;
                int idx = acc >> 13;
                if (idx >= HcaTables.AthCurve.Length) break;
                ath[i] = HcaTables.AthCurve[idx];
            }
            for (; i < SamplesPerSubFrame; i++) ath[i] = 0xFF;
            return ath;
        }

        public int CurrentSample
        {
            get { lock (_lock) { return _sampleCursor; } }
        }

        public void SeekSample(int samplePos)
        {
            lock (_lock)
            {
                if (samplePos < 0) samplePos = 0;
                if (samplePos > TotalSamples) samplePos = TotalSamples;
                _sampleCursor = samplePos;
                _decodedFrameIndex = -1;
                for (int c = 0; c < Channels; c++) _channels[c].ResetImdct();

                int targetFrame = (samplePos + InsertedSamples) / SamplesPerFrame;
                if (targetFrame > 0 && targetFrame < FrameCount)
                {
                    // Warm up MDCT overlap-add state with previous frame
                    DecodeFrameInternal(targetFrame - 1);
                }
            }
        }

        /// <summary>
        /// Reads interleaved float samples into dst (length must be multiple of Channels).
        /// Returns number of sample-frames read (before any EOF zero-fill).
        /// </summary>
        public int ReadInterleavedFloat(float[] dst, int dstOffset, int sampleFramesToRead, bool loop)
        {
            lock (_lock)
            {
                int written = 0;
                int ch = Channels;

                while (written < sampleFramesToRead)
                {
                    if (_sampleCursor >= TotalSamples)
                    {
                        if (loop)
                        {
                            int loopTarget = (Looping && LoopStartSample >= 0 && LoopStartSample < TotalSamples)
                                ? LoopStartSample
                                : 0;
                            SeekSample(loopTarget);
                        }
                        else
                        {
                            // Zero-fill remaining
                            int remFloats = (sampleFramesToRead - written) * ch;
                            Array.Clear(dst, dstOffset + written * ch, remFloats);
                            return written;
                        }
                    }

                    int rawSamplePos = _sampleCursor + InsertedSamples;
                    int frameIdx = rawSamplePos / SamplesPerFrame;
                    int inFrameOff = rawSamplePos % SamplesPerFrame;

                    if (frameIdx >= FrameCount)
                    {
                        int remFloats = (sampleFramesToRead - written) * ch;
                        Array.Clear(dst, dstOffset + written * ch, remFloats);
                        return written;
                    }

                    if (_decodedFrameIndex != frameIdx)
                    {
                        DecodeFrameInternal(frameIdx);
                    }

                    int availInFrame = SamplesPerFrame - inFrameOff;
                    int availInSong = TotalSamples - _sampleCursor;
                    int take = sampleFramesToRead - written;
                    if (take > availInFrame) take = availInFrame;
                    if (take > availInSong) take = availInSong;

                    Array.Copy(_framePcm, inFrameOff * ch, dst, dstOffset + written * ch, take * ch);
                    written += take;
                    _sampleCursor += take;
                }

                return written;
            }
        }

        // -------------------- Frame Decoding --------------------

        private void InitBitReader(int frameOffsetBytes, int frameSizeBytes)
        {
            _bitBaseByte = frameOffsetBytes;
            _bitLenBits = frameSizeBytes * 8;
            _bitPos = 0;
        }

        private int PeekBits(int bitCount)
        {
            if (bitCount <= 0) return 0;
            int rem = _bitLenBits - _bitPos;
            if (bitCount > rem)
            {
                if (rem <= 0) return 0;
                int extra = bitCount - rem;
                return PeekBitsFallback(rem) << extra;
            }

            int byteIdx = _bitBaseByte + (_bitPos >> 3);
            int bitIdx = _bitPos & 7;
            byte[] buf = _data;

            if (bitCount <= 9 && rem >= 16)
            {
                int v = (buf[byteIdx] << 8) | buf[byteIdx + 1];
                v &= 0xFFFF >> bitIdx;
                return v >> (16 - bitCount - bitIdx);
            }
            if (bitCount <= 17 && rem >= 24)
            {
                int v = (buf[byteIdx] << 16) | (buf[byteIdx + 1] << 8) | buf[byteIdx + 2];
                v &= 0xFFFFFF >> bitIdx;
                return v >> (24 - bitCount - bitIdx);
            }
            if (bitCount <= 25 && rem >= 32)
            {
                int v = (buf[byteIdx] << 24) | (buf[byteIdx + 1] << 16) | (buf[byteIdx + 2] << 8) | buf[byteIdx + 3];
                v &= (int)(0xFFFFFFFFu >> bitIdx);
                return (int)((uint)v >> (32 - bitCount - bitIdx));
            }
            return PeekBitsFallback(bitCount);
        }

        private int PeekBitsFallback(int bitCount)
        {
            int val = 0;
            int byteIdx = _bitBaseByte + (_bitPos >> 3);
            int bitIdx = _bitPos & 7;
            byte[] buf = _data;

            while (bitCount > 0)
            {
                if (bitIdx >= 8) { bitIdx = 0; byteIdx++; }
                int take = Math.Min(bitCount, 8 - bitIdx);
                int mask = 0xFF >> bitIdx;
                int cur = (mask & buf[byteIdx]) >> (8 - bitIdx - take);
                val = (val << take) | cur;
                bitIdx += take;
                bitCount -= take;
            }
            return val;
        }

        private int ReadBits(int bitCount)
        {
            int v = PeekBits(bitCount);
            _bitPos += bitCount;
            return v;
        }

        private int ReadOffsetBinaryPositive(int bitCount)
        {
            int offset = (1 << (bitCount - 1)) - 1;
            int v = PeekBits(bitCount) - offset;
            _bitPos += bitCount;
            return v;
        }

        private static int CalculateResolution(int scaleFactor, int noiseLevel)
        {
            if (scaleFactor == 0) return 0;
            int pos = noiseLevel - (5 * scaleFactor) / 2 + 2;
            if (pos < 0) pos = 0;
            else if (pos > 58) pos = 58;
            return HcaTables.ScaleToResolutionCurve[pos];
        }

        private void DecodeFrameInternal(int frameIdx)
        {
            _decodedFrameIndex = frameIdx;
            int frameOff = _dataBase + HeaderSize + frameIdx * FrameSize;
            if (frameOff + FrameSize > _dataBase + _dataLength)
            {
                Array.Clear(_framePcm, 0, _framePcm.Length);
                return;
            }

            InitBitReader(frameOff, FrameSize);

            if (!UnpackFrame())
            {
                Array.Clear(_framePcm, 0, _framePcm.Length);
                return;
            }

            DequantizeFrame();
            ReconstructHighFrequency();
            ApplyIntensityStereo();
            RunImdctAndInterleave();
        }

        private bool UnpackFrame()
        {
            int sync = ReadBits(16);
            if (sync != 0xFFFF) return false;

            _acceptableNoiseLevel = ReadBits(9);
            _evaluationBoundary = ReadBits(7);
            if (_evaluationBoundary > SamplesPerSubFrame) _evaluationBoundary = SamplesPerSubFrame;

            for (int c = 0; c < Channels; c++)
            {
                ChannelState ch = _channels[c];
                if (!ReadScaleFactors(ch)) return false;

                int coded = ch.CodedScaleFactorCount;
                int eb = Math.Min(_evaluationBoundary, coded);
                for (int i = 0; i < eb; i++)
                    ch.Resolution[i] = CalculateResolution(ch.ScaleFactors[i], _athCurve[i] + _acceptableNoiseLevel - 1);
                for (int i = eb; i < coded; i++)
                    ch.Resolution[i] = CalculateResolution(ch.ScaleFactors[i], _athCurve[i] + _acceptableNoiseLevel);

                if (ch.Type == ChStereoSecondary)
                {
                    for (int i = 0; i < SubframesPerFrame; i++)
                        ch.Intensity[i] = ReadBits(4);
                }
                else if (HfrGroupCount > 0)
                {
                    for (int i = 0; i < HfrGroupCount; i++)
                        ch.HfrScales[i] = ReadBits(6);
                }
            }

            byte[] maxBitsTable = HcaTables.QuantizedSpectrumMaxBits;
            byte[][] specBitsTable = HcaTables.QuantizedSpectrumBits;
            sbyte[][] specValTable = HcaTables.QuantizedSpectrumValue;

            for (int sf = 0; sf < SubframesPerFrame; sf++)
            {
                for (int c = 0; c < Channels; c++)
                {
                    ChannelState ch = _channels[c];
                    int coded = ch.CodedScaleFactorCount;
                    int[] resArr = ch.Resolution;
                    int[] qSpec = ch.QuantizedSpectra[sf];

                    for (int s = 0; s < coded; s++)
                    {
                        int res = resArr[s];
                        int bits = maxBitsTable[res];
                        int code = PeekBits(bits);
                        if (res < 8)
                        {
                            bits = specBitsTable[res][code];
                            qSpec[s] = specValTable[res][code];
                        }
                        else
                        {
                            int q = (code >> 1) * (1 - ((code & 1) << 1));
                            if (q == 0) bits--;
                            qSpec[s] = q;
                        }
                        _bitPos += bits;
                    }

                    if (coded < SamplesPerSubFrame)
                        Array.Clear(ch.Spectra[sf], coded, SamplesPerSubFrame - coded);
                }
            }

            return true;
        }

        private bool ReadScaleFactors(ChannelState ch)
        {
            int deltaBits = ReadBits(3);
            ch.ScaleFactorDeltaBits = deltaBits;
            if (deltaBits == 0)
            {
                Array.Clear(ch.ScaleFactors, 0, SamplesPerSubFrame);
                return true;
            }

            int count = ch.CodedScaleFactorCount;
            if (deltaBits >= 6)
            {
                for (int i = 0; i < count; i++) ch.ScaleFactors[i] = ReadBits(6);
                return true;
            }

            ch.ScaleFactors[0] = ReadBits(6);
            int maxDelta = 1 << (deltaBits - 1);
            for (int i = 1; i < count; i++)
            {
                int delta = ReadOffsetBinaryPositive(deltaBits);
                if (delta < maxDelta)
                {
                    int val = ch.ScaleFactors[i - 1] + delta;
                    if (val < 0 || val > 63) return false;
                    ch.ScaleFactors[i] = val;
                }
                else
                {
                    ch.ScaleFactors[i] = ReadBits(6);
                }
            }
            return true;
        }

        private void DequantizeFrame()
        {
            float[] scaleTbl = HcaTables.DequantizerScalingTable;
            float[] stepTbl = HcaTables.QuantizerStepSize;

            for (int c = 0; c < Channels; c++)
            {
                ChannelState ch = _channels[c];
                int coded = ch.CodedScaleFactorCount;
                for (int i = 0; i < coded; i++)
                    ch.Gain[i] = scaleTbl[ch.ScaleFactors[i]] * stepTbl[ch.Resolution[i]];
            }

            for (int sf = 0; sf < SubframesPerFrame; sf++)
            {
                for (int c = 0; c < Channels; c++)
                {
                    ChannelState ch = _channels[c];
                    int coded = ch.CodedScaleFactorCount;
                    float[] spec = ch.Spectra[sf];
                    int[] qSpec = ch.QuantizedSpectra[sf];
                    float[] gain = ch.Gain;
                    for (int s = 0; s < coded; s++)
                        spec[s] = qSpec[s] * gain[s];
                }
            }
        }

        private void ReconstructHighFrequency()
        {
            if (HfrGroupCount <= 0) return;
            int totalBands = Math.Min(TotalBandCount, 127);
            int hfrStart = BaseBandCount + StereoBandCount;
            int hfrBands = Math.Min(HfrBandCount, totalBands - HfrBandCount);
            if (hfrBands <= 0) return;

            float[] convTbl = HcaTables.ScaleConversionTable;

            for (int c = 0; c < Channels; c++)
            {
                ChannelState ch = _channels[c];
                if (ch.Type == ChStereoSecondary) continue;

                int band = 0;
                for (int g = 0; g < HfrGroupCount; g++)
                {
                    for (int i = 0; i < BandsPerHfrGroup && band < hfrBands; i++, band++)
                    {
                        int highBand = hfrStart + band;
                        int lowBand = hfrStart - band - 1;
                        if (lowBand < 0 || highBand >= SamplesPerSubFrame) break;
                        int idx = ch.HfrScales[g] - ch.ScaleFactors[lowBand] + 64;
                        if (idx < 0) idx = 0;
                        else if (idx > 127) idx = 127;
                        float scale = convTbl[idx];
                        for (int sf = 0; sf < SubframesPerFrame; sf++)
                            ch.Spectra[sf][highBand] = scale * ch.Spectra[sf][lowBand];
                    }
                }
            }
        }

        private void ApplyIntensityStereo()
        {
            if (StereoBandCount <= 0) return;
            float[] ratioTbl = HcaTables.IntensityRatioTable;
            int bStart = BaseBandCount;
            int bEnd = Math.Min(TotalBandCount, SamplesPerSubFrame);

            for (int c = 0; c + 1 < Channels; c++)
            {
                if (_channels[c].Type != ChStereoPrimary) continue;
                ChannelState left = _channels[c];
                ChannelState right = _channels[c + 1];

                for (int sf = 0; sf < SubframesPerFrame; sf++)
                {
                    float[] l = left.Spectra[sf];
                    float[] r = right.Spectra[sf];
                    int intensity = right.Intensity[sf];
                    if (intensity < 0) intensity = 0;
                    else if (intensity >= ratioTbl.Length) intensity = ratioTbl.Length - 1;
                    float ratioL = ratioTbl[intensity];
                    float ratioR = ratioL - 2.0f;
                    for (int b = bStart; b < bEnd; b++)
                    {
                        r[b] = l[b] * ratioR;
                        l[b] *= ratioL;
                    }
                }
            }
        }

        private void RunImdctAndInterleave()
        {
            float[] win = HcaTables.MdctWindow;
            int[] shuf = HcaTables.MdctShuffleTables[SubFrameBits];
            float[] sinTop = HcaTables.MdctSinTables[SubFrameBits];
            float[] cosTop = HcaTables.MdctCosTables[SubFrameBits];
            int chCount = Channels;
            float vol = Volume;
            float imdctScale = ImdctScale;

            for (int sf = 0; sf < SubframesPerFrame; sf++)
            {
                int sfOutBase = sf * SamplesPerSubFrame * chCount;
                for (int c = 0; c < chCount; c++)
                {
                    ChannelState ch = _channels[c];
                    float[] input = ch.Spectra[sf];
                    float[] dctTemp = ch.ScratchDct;
                    float[] dctOut = ch.ScratchMdct;
                    float[] prev = ch.ImdctPrev;

                    const int size = SamplesPerSubFrame;
                    const int half = size / 2;
                    const int last = size - 1;

                    // Stage 0 pre-twiddle
                    for (int i = 0; i < half; i++)
                    {
                        int i2 = i << 1;
                        float a = input[i2];
                        float b = input[last - i2];
                        float s = sinTop[i];
                        float cs = cosTop[i];
                        dctTemp[i2] = a * cs + b * s;
                        dctTemp[i2 + 1] = a * s - b * cs;
                    }

                    // Butterfly stages (SubFrameBits - 1 = 6 stages)
                    const int stageCount = SubFrameBits - 1;
                    for (int stage = 0; stage < stageCount; stage++)
                    {
                        int blockCount = 1 << stage;
                        int blockSizeBits = stageCount - stage;
                        int blockHalfBits = blockSizeBits - 1;
                        int blockSize = 1 << blockSizeBits;
                        int blockHalf = 1 << blockHalfBits;
                        float[] sinTbl = HcaTables.MdctSinTables[blockHalfBits];
                        float[] cosTbl = HcaTables.MdctCosTables[blockHalfBits];

                        for (int block = 0; block < blockCount; block++)
                        {
                            int blockOff = block * blockSize;
                            for (int i = 0; i < blockHalf; i++)
                            {
                                int front = (blockOff + i) << 1;
                                int back = front + blockSize;
                                float a = dctTemp[front] - dctTemp[back];
                                float b = dctTemp[front + 1] - dctTemp[back + 1];
                                float s = sinTbl[i];
                                float cs = cosTbl[i];
                                dctTemp[front] += dctTemp[back];
                                dctTemp[front + 1] += dctTemp[back + 1];
                                dctTemp[back] = a * cs + b * s;
                                dctTemp[back + 1] = a * s - b * cs;
                            }
                        }
                    }

                    for (int i = 0; i < size; i++)
                        dctOut[i] = dctTemp[shuf[i]] * imdctScale;

                    // Windowing + overlap-add directly into interleaved float output
                    for (int i = 0; i < half; i++)
                    {
                        float s0 = win[i] * dctOut[i + half] + prev[i];
                        float s1 = win[i + half] * -dctOut[last - i] - prev[i + half];
                        prev[i] = win[last - i] * -dctOut[half - i - 1];
                        prev[i + half] = win[half - i - 1] * dctOut[i];

                        float f0 = s0 * vol;
                        if (f0 > 1.0f) f0 = 1.0f; else if (f0 < -1.0f) f0 = -1.0f;
                        float f1 = s1 * vol;
                        if (f1 > 1.0f) f1 = 1.0f; else if (f1 < -1.0f) f1 = -1.0f;

                        _framePcm[sfOutBase + i * chCount + c] = f0;
                        _framePcm[sfOutBase + (i + half) * chCount + c] = f1;
                    }
                }
            }
        }
    }
}

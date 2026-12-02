using System;

namespace OngekiAndroidShim
{
    /// <summary>
    /// Pure C# 3.0 (.NET 2.0 / Unity 5.6 gmcs) LZMA1 block decoder for UnityFS AssetBundles
    /// (comp == 1, 5-byte props header [lclppb + uint32 LE dictSize] + raw range-coded stream).
    /// Enables zero-preconversion on-the-fly loading of all ONGEKI option/A001..A900 jackets,
    /// character cards, userplates, and custom mod AssetBundles on Android!
    /// </summary>
    public static class LzmaDecoder
    {
        private const int kNumPosBitsMax = 4;
        private const int kNumStates = 12;
        private const int kNumLenToPosStates = 4;
        private const int kNumAlignBits = 4;
        private const int kStartPosModelIndex = 4;
        private const int kEndPosModelIndex = 14;
        private const int kNumFullDistances = 1 << (kEndPosModelIndex >> 1);
        private const int kNumLowLenBits = 3;
        private const int kNumMidLenBits = 3;
        private const int kNumHighLenBits = 8;
        private const int kNumLowLenSymbols = 1 << kNumLowLenBits;
        private const int kNumMidLenSymbols = 1 << kNumMidLenBits;
        private const int kMatchMinLen = 2;

        private const int kBitModelTotalBits = 11;
        private const uint kBitModelTotal = 1u << kBitModelTotalBits;
        private const int kNumMoveBits = 5;
        private const uint kTopValue = 1u << 24;

        private struct RangeDecoder
        {
            public byte[] Buf;
            public int Pos;
            public int End;
            public uint Range;
            public uint Code;

            public void Init(byte[] buf, int off, int len)
            {
                Buf = buf;
                Pos = off;
                End = off + len;
                Range = 0xFFFFFFFFu;
                Code = 0u;
                for (int i = 0; i < 5; i++)
                    Code = (Code << 8) | ReadByte();
            }

            public byte ReadByte()
            {
                return (Pos < End) ? Buf[Pos++] : (byte)0;
            }

            public void Normalize()
            {
                if (Range < kTopValue)
                {
                    Range <<= 8;
                    Code = (Code << 8) | ReadByte();
                }
            }

            public uint DecodeDirectBits(int numBits)
            {
                uint res = 0u;
                for (int i = numBits; i > 0; i--)
                {
                    Range >>= 1;
                    uint t = (Code - Range) >> 31;
                    Code -= Range & (t - 1u);
                    res = (res << 1) | (1u - t);
                    if (Range < kTopValue)
                    {
                        Range <<= 8;
                        Code = (Code << 8) | ReadByte();
                    }
                }
                return res;
            }

            public int DecodeBit(ushort[] probs, int index)
            {
                uint prob = probs[index];
                uint bound = (Range >> kBitModelTotalBits) * prob;
                if (Code < bound)
                {
                    Range = bound;
                    probs[index] = (ushort)(prob + ((kBitModelTotal - prob) >> kNumMoveBits));
                    Normalize();
                    return 0;
                }
                else
                {
                    Range -= bound;
                    Code -= bound;
                    probs[index] = (ushort)(prob - (prob >> kNumMoveBits));
                    Normalize();
                    return 1;
                }
            }

            public int DecodeBitTree(ushort[] probs, int baseIdx, int numBits)
            {
                int m = 1;
                for (int i = 0; i < numBits; i++)
                    m = (m << 1) + DecodeBit(probs, baseIdx + m);
                return m - (1 << numBits);
            }

            public int DecodeReverseBitTree(ushort[] probs, int baseIdx, int numBits)
            {
                int m = 1;
                int symbol = 0;
                for (int i = 0; i < numBits; i++)
                {
                    int bit = DecodeBit(probs, baseIdx + m);
                    m = (m << 1) + bit;
                    symbol |= (bit << i);
                }
                return symbol;
            }
        }

        private class LenDecoder
        {
            private readonly ushort[] _choice = new ushort[2];
            private readonly ushort[] _low = new ushort[(1 << kNumPosBitsMax) * (1 << kNumLowLenBits)];
            private readonly ushort[] _mid = new ushort[(1 << kNumPosBitsMax) * (1 << kNumMidLenBits)];
            private readonly ushort[] _high = new ushort[1 << kNumHighLenBits];

            public LenDecoder()
            {
                InitProbs(_choice);
                InitProbs(_low);
                InitProbs(_mid);
                InitProbs(_high);
            }

            public int Decode(ref RangeDecoder rd, int posState)
            {
                if (rd.DecodeBit(_choice, 0) == 0)
                    return rd.DecodeBitTree(_low, posState << kNumLowLenBits, kNumLowLenBits);
                if (rd.DecodeBit(_choice, 1) == 0)
                    return kNumLowLenSymbols + rd.DecodeBitTree(_mid, posState << kNumMidLenBits, kNumMidLenBits);
                return kNumLowLenSymbols + kNumMidLenSymbols + rd.DecodeBitTree(_high, 0, kNumHighLenBits);
            }
        }

        private static void InitProbs(ushort[] p)
        {
            for (int i = 0; i < p.Length; i++) p[i] = (ushort)(kBitModelTotal >> 1);
        }

        public static byte[] Decompress(byte[] src, int srcOff, int srcLen, int dstLen)
        {
            if (srcLen < 10 || dstLen < 0) return null;
            int prop = src[srcOff];
            if (prop >= 9 * 5 * 5) return null;
            int lc = prop % 9;
            int rem = prop / 9;
            int lp = rem % 5;
            int pb = rem / 5;
            // Bytes [srcOff+1..srcOff+4] are dictSize LE (not needed separately since dst holds full output)

            byte[] dst = new byte[dstLen];
            if (dstLen == 0) return dst;

            int posStateMask = (1 << pb) - 1;
            int litPosMask = (1 << lp) - 1;

            ushort[] isMatch = new ushort[kNumStates << kNumPosBitsMax];
            ushort[] isRep = new ushort[kNumStates];
            ushort[] isRepG0 = new ushort[kNumStates];
            ushort[] isRepG1 = new ushort[kNumStates];
            ushort[] isRepG2 = new ushort[kNumStates];
            ushort[] isRep0Long = new ushort[kNumStates << kNumPosBitsMax];
            ushort[] posSlot = new ushort[kNumLenToPosStates * 64];
            ushort[] posSpecial = new ushort[kNumFullDistances - kEndPosModelIndex + 2];
            ushort[] posAlign = new ushort[1 << kNumAlignBits];
            ushort[] literalProbs = new ushort[0x300 << (lc + lp)];

            InitProbs(isMatch);
            InitProbs(isRep);
            InitProbs(isRepG0);
            InitProbs(isRepG1);
            InitProbs(isRepG2);
            InitProbs(isRep0Long);
            InitProbs(posSlot);
            InitProbs(posSpecial);
            InitProbs(posAlign);
            InitProbs(literalProbs);

            LenDecoder lenDec = new LenDecoder();
            LenDecoder repLenDec = new LenDecoder();

            RangeDecoder rd = new RangeDecoder();
            rd.Init(src, srcOff + 5, srcLen - 5);

            int state = 0;
            uint rep0 = 0u, rep1 = 0u, rep2 = 0u, rep3 = 0u;
            int outPos = 0;
            byte prevByte = 0;

            while (outPos < dstLen)
            {
                int posState = outPos & posStateMask;
                if (rd.DecodeBit(isMatch, (state << kNumPosBitsMax) + posState) == 0)
                {
                    int litState = ((outPos & litPosMask) << lc) + (prevByte >> (8 - lc));
                    int baseIdx = litState * 0x300;
                    int sym = 1;
                    if (state >= 7)
                    {
                        int matchPos = outPos - (int)rep0 - 1;
                        byte matchByte = (matchPos >= 0) ? dst[matchPos] : (byte)0;
                        do
                        {
                            int matchBit = (matchByte >> 7) & 1;
                            matchByte <<= 1;
                            int bit = rd.DecodeBit(literalProbs, baseIdx + ((1 + matchBit) << 8) + sym);
                            sym = (sym << 1) | bit;
                            if (matchBit != bit) break;
                        }
                        while (sym < 0x100);
                    }
                    while (sym < 0x100)
                    {
                        sym = (sym << 1) | rd.DecodeBit(literalProbs, baseIdx + sym);
                    }
                    prevByte = (byte)sym;
                    dst[outPos++] = prevByte;
                    state = (state < 4) ? 0 : ((state < 10) ? (state - 3) : (state - 6));
                }
                else
                {
                    int len;
                    if (rd.DecodeBit(isRep, state) == 1)
                    {
                        if (rd.DecodeBit(isRepG0, state) == 0)
                        {
                            if (rd.DecodeBit(isRep0Long, (state << kNumPosBitsMax) + posState) == 0)
                            {
                                state = (state < 7) ? 9 : 11;
                                int sp = outPos - (int)rep0 - 1;
                                prevByte = (sp >= 0) ? dst[sp] : (byte)0;
                                dst[outPos++] = prevByte;
                                continue;
                            }
                        }
                        else
                        {
                            uint dist;
                            if (rd.DecodeBit(isRepG1, state) == 0)
                            {
                                dist = rep1;
                            }
                            else
                            {
                                if (rd.DecodeBit(isRepG2, state) == 0)
                                {
                                    dist = rep2;
                                }
                                else
                                {
                                    dist = rep3;
                                    rep3 = rep2;
                                }
                                rep2 = rep1;
                            }
                            rep1 = rep0;
                            rep0 = dist;
                        }
                        len = repLenDec.Decode(ref rd, posState) + kMatchMinLen;
                        state = (state < 7) ? 8 : 11;
                    }
                    else
                    {
                        rep3 = rep2;
                        rep2 = rep1;
                        rep1 = rep0;
                        len = lenDec.Decode(ref rd, posState) + kMatchMinLen;
                        state = (state < 7) ? 7 : 10;

                        int lenState = len - kMatchMinLen;
                        if (lenState >= kNumLenToPosStates) lenState = kNumLenToPosStates - 1;
                        int slot = rd.DecodeBitTree(posSlot, lenState * 64, 6);
                        if (slot >= kStartPosModelIndex)
                        {
                            int numDirectBits = (slot >> 1) - 1;
                            uint d = (uint)((2 | (slot & 1)) << numDirectBits);
                            if (slot < kEndPosModelIndex)
                            {
                                d += (uint)rd.DecodeReverseBitTree(posSpecial, (int)d - slot, numDirectBits);
                            }
                            else
                            {
                                d += rd.DecodeDirectBits(numDirectBits - kNumAlignBits) << kNumAlignBits;
                                d += (uint)rd.DecodeReverseBitTree(posAlign, 0, kNumAlignBits);
                            }
                            rep0 = d;
                        }
                        else
                        {
                            rep0 = (uint)slot;
                        }
                        if (rep0 == 0xFFFFFFFFu) break; // End-of-stream marker
                    }

                    int copyPos = outPos - (int)rep0 - 1;
                    if (copyPos < 0) return null;
                    for (int i = 0; i < len && outPos < dstLen; i++)
                    {
                        prevByte = dst[copyPos++];
                        dst[outPos++] = prevByte;
                    }
                }
            }
            return dst;
        }
    }
}

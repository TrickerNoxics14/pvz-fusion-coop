using System;
using System.IO;

namespace FusionMP.Core.Bundle
{
    /// <summary>
    /// A plain LZMA decoder (the LZMA1 format Unity uses for compressed asset bundles: 5 property bytes, then the range-coded
    /// stream, with the unpacked size known from elsewhere). Written from the public LZMA specification. Used once per bundle
    /// to make a cache copy the game can stream, never in the game's own loading path.
    /// </summary>
    public static class LzmaDecoder
    {
        const int NumStates = 12, PosStatesMax = 16, LenToPosStates = 4, EndPosModelIndex = 14, NumFullDistances = 1 << (EndPosModelIndex >> 1), NumAlignBits = 4;
        const uint Top = 1u << 24;
        const int BitModelTotalBits = 11, NumMoveBits = 5;
        const ushort ProbInit = 1 << (BitModelTotalBits - 1);

        sealed class Range
        {
            readonly byte[] _in; int _pos; uint _range = 0xFFFFFFFF, _code;
            public Range(byte[] data, int pos)
            {
                _in = data; _pos = pos;
                if (Next() != 0) throw new InvalidDataException("bad LZMA stream start");
                for (int i = 0; i < 4; i++) _code = (_code << 8) | Next();
                if (_code == _range) throw new InvalidDataException("bad LZMA stream start");
            }
            byte Next() { if (_pos >= _in.Length) throw new InvalidDataException("LZMA stream ends early"); return _in[_pos++]; }
            void Normalize() { if (_range < Top) { _range <<= 8; _code = (_code << 8) | Next(); } }
            public uint Direct(int bits)
            {
                uint r = 0;
                for (int i = 0; i < bits; i++)
                {
                    _range >>= 1; _code -= _range;
                    uint t = 0u - (_code >> 31);
                    _code += _range & t;
                    if (_code == _range) throw new InvalidDataException("corrupt LZMA stream");
                    Normalize();
                    r = (r << 1) + t + 1;
                }
                return r;
            }
            public uint Bit(ushort[] p, int i)
            {
                uint v = p[i], bound = (_range >> BitModelTotalBits) * v, sym;
                if (_code < bound) { v += ((1u << BitModelTotalBits) - v) >> NumMoveBits; _range = bound; sym = 0; }
                else { v -= v >> NumMoveBits; _code -= bound; _range -= bound; sym = 1; }
                p[i] = (ushort)v;
                Normalize();
                return sym;
            }
            public uint Tree(ushort[] p, int offset, int bits)
            {
                uint m = 1;
                for (int i = 0; i < bits; i++) m = (m << 1) + Bit(p, offset + (int)m);
                return m - (1u << bits);
            }
            public uint TreeReverse(ushort[] p, int offset, int bits)
            {
                uint m = 1, sym = 0;
                for (int i = 0; i < bits; i++) { uint b = Bit(p, offset + (int)m); m = (m << 1) + b; sym |= b << i; }
                return sym;
            }
        }

        sealed class LenDecoder
        {
            readonly ushort[] _choice = new ushort[2], _low = new ushort[PosStatesMax << 3], _mid = new ushort[PosStatesMax << 3], _high = new ushort[256];
            public LenDecoder() { Fill(_choice); Fill(_low); Fill(_mid); Fill(_high); }
            public uint Decode(Range rc, int posState)
            {
                if (rc.Bit(_choice, 0) == 0) return rc.Tree(_low, posState << 3, 3);
                if (rc.Bit(_choice, 1) == 0) return 8 + rc.Tree(_mid, posState << 3, 3);
                return 16 + rc.Tree(_high, 0, 8);
            }
        }

        static void Fill(ushort[] a) { for (int i = 0; i < a.Length; i++) a[i] = ProbInit; }

        /// <summary>Unpacks <paramref name="outSize"/> bytes from an LZMA stream that begins with the 5 property bytes at <paramref name="offset"/>.</summary>
        public static byte[] Decode(byte[] data, int offset, int outSize)
        {
            if (offset < 0 || offset + 5 > data.Length) throw new InvalidDataException("LZMA header missing");
            int d = data[offset];
            if (d >= 9 * 5 * 5) throw new InvalidDataException("bad LZMA properties");
            int lc = d % 9; d /= 9; int lp = d % 5, pb = d / 5;
            uint dictSize = BitConverter.ToUInt32(data, offset + 1);
            var rc = new Range(data, offset + 5);
            var output = new byte[outSize];
            var literal = new ushort[0x300 << (lc + lp)];
            var posSlot = new ushort[LenToPosStates << 6]; var posDecoders = new ushort[1 + NumFullDistances - EndPosModelIndex]; var align = new ushort[1 << NumAlignBits];
            var isMatch = new ushort[NumStates << 4]; var isRep = new ushort[NumStates]; var isRepG0 = new ushort[NumStates]; var isRepG1 = new ushort[NumStates]; var isRepG2 = new ushort[NumStates]; var isRep0Long = new ushort[NumStates << 4];
            Fill(literal); Fill(posSlot); Fill(posDecoders); Fill(align); Fill(isMatch); Fill(isRep); Fill(isRepG0); Fill(isRepG1); Fill(isRepG2); Fill(isRep0Long);
            var lenDec = new LenDecoder(); var repLenDec = new LenDecoder();
            uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0; int state = 0, pos = 0;
            uint pbMask = (1u << pb) - 1, lpMask = (1u << lp) - 1;
            while (pos < outSize)
            {
                int posState = (int)((uint)pos & pbMask);
                if (rc.Bit(isMatch, (state << 4) + posState) == 0)
                {
                    uint prev = pos > 0 ? output[pos - 1] : 0u;
                    int litState = (int)(((((uint)pos & lpMask) << lc) + (prev >> (8 - lc))));
                    int baseIndex = 0x300 * litState;
                    uint symbol = 1;
                    if (state >= 7)
                    {
                        uint matchByte = output[pos - (int)rep0 - 1];
                        do
                        {
                            uint matchBit = (matchByte >> 7) & 1; matchByte <<= 1;
                            uint bit = rc.Bit(literal, baseIndex + (int)(((1 + matchBit) << 8) + symbol));
                            symbol = (symbol << 1) | bit;
                            if (matchBit != bit) break;
                        } while (symbol < 0x100);
                    }
                    while (symbol < 0x100) symbol = (symbol << 1) | rc.Bit(literal, baseIndex + (int)symbol);
                    output[pos++] = (byte)symbol;
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                    continue;
                }
                uint len;
                if (rc.Bit(isRep, state) != 0)
                {
                    if (pos == 0) throw new InvalidDataException("corrupt LZMA stream");
                    if (rc.Bit(isRepG0, state) == 0)
                    {
                        if (rc.Bit(isRep0Long, (state << 4) + posState) == 0)
                        {
                            state = state < 7 ? 9 : 11;
                            output[pos] = output[pos - (int)rep0 - 1]; pos++;
                            continue;
                        }
                    }
                    else
                    {
                        uint dist;
                        if (rc.Bit(isRepG1, state) == 0) dist = rep1;
                        else
                        {
                            if (rc.Bit(isRepG2, state) == 0) dist = rep2;
                            else { dist = rep3; rep3 = rep2; }
                            rep2 = rep1;
                        }
                        rep1 = rep0; rep0 = dist;
                    }
                    len = repLenDec.Decode(rc, posState);
                    state = state < 7 ? 8 : 11;
                }
                else
                {
                    rep3 = rep2; rep2 = rep1; rep1 = rep0;
                    len = lenDec.Decode(rc, posState);
                    state = state < 7 ? 7 : 10;
                    uint lenState = len < LenToPosStates - 1 ? len : LenToPosStates - 1;
                    uint slot = rc.Tree(posSlot, (int)(lenState << 6), 6);
                    if (slot < 4) rep0 = slot;
                    else
                    {
                        int numDirect = (int)((slot >> 1) - 1);
                        uint dist = (2 | (slot & 1)) << numDirect;
                        if (slot < EndPosModelIndex) dist += rc.TreeReverse(posDecoders, (int)(dist - slot), numDirect);
                        else { dist += rc.Direct(numDirect - NumAlignBits) << NumAlignBits; dist += rc.TreeReverse(align, 0, NumAlignBits); }
                        rep0 = dist;
                        if (rep0 == 0xFFFFFFFF) break;   // end marker
                    }
                    if (rep0 >= (uint)pos || rep0 >= dictSize && dictSize != 0 && rep0 >= (uint)outSize) throw new InvalidDataException("corrupt LZMA stream");
                }
                len += 2;
                int n = (int)Math.Min(len, (uint)(outSize - pos));
                int from = pos - (int)rep0 - 1;
                if (from < 0) throw new InvalidDataException("corrupt LZMA stream");
                for (int i = 0; i < n; i++) output[pos + i] = output[from + i];
                pos += n;
            }
            if (pos != outSize) throw new InvalidDataException("LZMA stream is shorter than announced");
            return output;
        }
    }
}

using System;
using System.IO;

namespace FusionMP.Core.Bundle
{
    /// <summary>LZ4 block format (the compression Unity streams asset bundle chunks with): a greedy compressor and a decoder.</summary>
    public static class Lz4
    {
        const int MinMatch = 4, LastLiterals = 5, MfLimit = 12, HashBits = 16;

        static uint Read32(byte[] s, int i) => (uint)(s[i] | s[i + 1] << 8 | s[i + 2] << 16 | s[i + 3] << 24);
        static int Hash(uint v) => (int)((v * 2654435761u) >> (32 - HashBits));

        /// <summary>The worst case size of a compressed block of <paramref name="n"/> bytes.</summary>
        public static int MaxCompressed(int n) => n + n / 255 + 16;

        /// <summary>Compresses src[off..off+len) into a new array (an LZ4 block, no frame).</summary>
        public static byte[] Compress(byte[] src, int off, int len)
        {
            var dst = new byte[MaxCompressed(len)];
            int d = 0, anchor = off, end = off + len;
            if (len >= MfLimit + 1)
            {
                var table = new int[1 << HashBits];
                for (int i = 0; i < table.Length; i++) table[i] = -1;
                int mfLimit = end - MfLimit, matchLimit = end - LastLiterals, ip = off;
                while (ip < mfLimit)
                {
                    uint seq = Read32(src, ip);
                    int h = Hash(seq), cand = table[h];
                    table[h] = ip;
                    if (cand >= 0 && ip - cand <= 65535 && Read32(src, cand) == seq)
                    {
                        int matchLen = MinMatch;
                        while (ip + matchLen < matchLimit && src[cand + matchLen] == src[ip + matchLen]) matchLen++;
                        d = Sequence(dst, d, src, anchor, ip - anchor, ip - cand, matchLen);
                        ip += matchLen; anchor = ip;
                    }
                    else ip++;
                }
            }
            d = Literals(dst, d, src, anchor, end - anchor);
            var result = new byte[d];
            Array.Copy(dst, result, d);
            return result;
        }

        static int Extend(byte[] dst, int d, int n) { while (n >= 255) { dst[d++] = 255; n -= 255; } dst[d++] = (byte)n; return d; }

        static int Sequence(byte[] dst, int d, byte[] src, int lit, int litLen, int offset, int matchLen)
        {
            int token = d++;
            dst[token] = (byte)((Math.Min(litLen, 15) << 4) | Math.Min(matchLen - MinMatch, 15));
            if (litLen >= 15) d = Extend(dst, d, litLen - 15);
            Array.Copy(src, lit, dst, d, litLen); d += litLen;
            dst[d++] = (byte)offset; dst[d++] = (byte)(offset >> 8);
            if (matchLen - MinMatch >= 15) d = Extend(dst, d, matchLen - MinMatch - 15);
            return d;
        }

        static int Literals(byte[] dst, int d, byte[] src, int lit, int litLen)
        {
            dst[d++] = (byte)(Math.Min(litLen, 15) << 4);
            if (litLen >= 15) d = Extend(dst, d, litLen - 15);
            Array.Copy(src, lit, dst, d, litLen);
            return d + litLen;
        }

        /// <summary>Unpacks an LZ4 block that must come to exactly <paramref name="outSize"/> bytes.</summary>
        public static byte[] Decompress(byte[] src, int off, int len, int outSize)
        {
            var dst = new byte[outSize];
            int i = off, end = off + len, o = 0;
            while (i < end)
            {
                int token = src[i++], lit = token >> 4;
                if (lit == 15) { int b; do { if (i >= end) throw new InvalidDataException("LZ4 data ends early"); b = src[i++]; lit += b; } while (b == 255); }
                if (i + lit > end || o + lit > outSize) throw new InvalidDataException("LZ4 literals run past the data");
                Array.Copy(src, i, dst, o, lit); i += lit; o += lit;
                if (i >= end) break;
                if (i + 2 > end) throw new InvalidDataException("LZ4 data ends early");
                int offset = src[i] | src[i + 1] << 8; i += 2;
                int ml = token & 15;
                if (ml == 15) { int b; do { if (i >= end) throw new InvalidDataException("LZ4 data ends early"); b = src[i++]; ml += b; } while (b == 255); }
                ml += MinMatch;
                if (offset == 0 || offset > o || o + ml > outSize) throw new InvalidDataException("LZ4 match is outside the data");
                for (int k = 0; k < ml; k++) { dst[o] = dst[o - offset]; o++; }
            }
            if (o != outSize) throw new InvalidDataException("LZ4 block is shorter than announced");
            return dst;
        }
    }
}

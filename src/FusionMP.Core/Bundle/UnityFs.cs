using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FusionMP.Core.Bundle
{
    /// <summary>
    /// Unity asset bundles (UnityFS). A bundle packed as one LZMA block must be unpacked completely into memory when the game
    /// loads it; the same bundle in 128 KB LZ4 chunks is read from disk piece by piece. Recompress makes that copy. It only
    /// rearranges how the same bytes are stored: the bundle's contents are untouched. Anything it does not fully understand
    /// is refused (null), and the game then loads the original as before.
    /// </summary>
    public static class UnityFs
    {
        public const int ChunkSize = 128 * 1024;
        const int CompNone = 0, CompLzma = 1, CompLz4 = 2, CompLz4Hc = 3, FlagCombined = 0x40, FlagInfoAtEnd = 0x80, FlagPadAfterInfo = 0x200;
        const long MaxUnpacked = 1L << 31;

        sealed class Reader
        {
            readonly byte[] _d; public int Pos;
            public Reader(byte[] d) { _d = d; }
            public uint U32() { uint v = (uint)(_d[Pos] << 24 | _d[Pos + 1] << 16 | _d[Pos + 2] << 8 | _d[Pos + 3]); Pos += 4; return v; }
            public ulong U64() { ulong hi = U32(), lo = U32(); return hi << 32 | lo; }
            public ushort U16() { ushort v = (ushort)(_d[Pos] << 8 | _d[Pos + 1]); Pos += 2; return v; }
            public string Str() { int s = Pos; while (_d[Pos] != 0) Pos++; var r = Encoding.UTF8.GetString(_d, s, Pos - s); Pos++; return r; }
        }

        static void W32(MemoryStream m, uint v) { m.WriteByte((byte)(v >> 24)); m.WriteByte((byte)(v >> 16)); m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        static void W64(MemoryStream m, ulong v) { W32(m, (uint)(v >> 32)); W32(m, (uint)v); }
        static void WStr(MemoryStream m, string s) { var b = Encoding.UTF8.GetBytes(s); m.Write(b, 0, b.Length); m.WriteByte(0); }

        static byte[] Unpack(byte[] data, int off, int packed, int size, int type)
        {
            switch (type)
            {
                case CompNone: { if (packed != size) throw new InvalidDataException("block sizes differ"); var r = new byte[size]; Array.Copy(data, off, r, 0, size); return r; }
                case CompLzma: return LzmaDecoder.Decode(Slice(data, off, packed), 0, size);
                case CompLz4: case CompLz4Hc: return Lz4.Decompress(data, off, packed, size);
                default: throw new InvalidDataException("unknown compression " + type);
            }
        }

        static byte[] Slice(byte[] d, int off, int len) { var r = new byte[len]; Array.Copy(d, off, r, 0, len); return r; }

        /// <summary>The same bundle in streamable chunks, or null when this one is not a bundle we handle (or is already chunked).</summary>
        public static byte[]? Recompress(byte[] src)
        {
            try { return Rewrite(src); }
            catch (Exception ex) when (ex is InvalidDataException || ex is IndexOutOfRangeException || ex is ArgumentException || ex is OverflowException || ex is OutOfMemoryException) { return null; }
        }

        static byte[]? Rewrite(byte[] src)
        {
            if (src.Length < 64 || Encoding.ASCII.GetString(src, 0, 7) != "UnityFS" || src[7] != 0) return null;
            var r = new Reader(src) { Pos = 8 };
            uint version = r.U32(); string unityVersion = r.Str(), revision = r.Str();
            ulong size = r.U64(); uint infoPacked = r.U32(), infoSize = r.U32(), flags = r.U32();
            if (version < 6 || version > 8 || size != (ulong)src.Length) return null;
            if ((flags & FlagInfoAtEnd) != 0 || (flags & FlagCombined) == 0 && version < 7) return null;
            int headerEnd = r.Pos; if (version >= 7) headerEnd = (headerEnd + 15) & ~15;
            if (infoSize > (1 << 24) || (long)headerEnd + infoPacked > src.Length) return null;
            byte[] info = Unpack(src, headerEnd, (int)infoPacked, (int)infoSize, (int)(flags & 0x3F));
            var ir = new Reader(info) { Pos = 16 };
            byte[] hash = Slice(info, 0, 16);
            uint blockCount = ir.U32();
            if (blockCount == 0 || blockCount > 100000) return null;
            var blocks = new List<(uint Size, uint Packed, ushort Flags)>();
            long total = 0, packedTotal = 0; bool anyLzma = false;
            for (uint i = 0; i < blockCount; i++) { var b = (ir.U32(), ir.U32(), ir.U16()); blocks.Add(b); total += b.Item1; packedTotal += b.Item2; if ((b.Item3 & 0x3F) == CompLzma) anyLzma = true; }
            if (!anyLzma || total > MaxUnpacked) return null;   // already in a streamable form, or too big to be one we trust
            int rest = info.Length - ir.Pos;
            byte[] tail = Slice(info, ir.Pos, rest);   // the file list, kept as it is

            long dataStart = (long)headerEnd + infoPacked;
            if ((flags & FlagPadAfterInfo) != 0) dataStart = (dataStart + 15) & ~15L;   // the blocks begin on a 16 byte boundary
            if (dataStart + packedTotal > src.Length) return null;
            var data = new byte[total];
            long at = dataStart, put = 0;
            foreach (var (bsize, bpacked, bflags) in blocks)
            {
                byte[] one = Unpack(src, (int)at, (int)bpacked, (int)bsize, bflags & 0x3F);
                Array.Copy(one, 0, data, put, one.Length);
                at += bpacked; put += bsize;
            }

            var chunks = new List<(uint Size, byte[] Bytes, ushort Flags)>();
            for (long o = 0; o < total; o += ChunkSize)
            {
                int n = (int)Math.Min(ChunkSize, total - o);
                var c = Lz4.Compress(data, (int)o, n);
                if (c.Length < n)
                {
                    // Never trust a cache copy that was not read back: every chunk must unpack to exactly what went in.
                    var back = Lz4.Decompress(c, 0, c.Length, n);
                    for (int k = 0; k < n; k++) if (back[k] != data[o + k]) return null;
                    chunks.Add(((uint)n, c, (ushort)CompLz4));
                }
                else { chunks.Add(((uint)n, Slice(data, (int)o, n), (ushort)CompNone)); }
            }

            var newInfo = new MemoryStream();
            newInfo.Write(hash, 0, 16);
            W32(newInfo, (uint)chunks.Count);
            foreach (var (csize, cbytes, cflags) in chunks) { W32(newInfo, csize); W32(newInfo, (uint)cbytes.Length); newInfo.WriteByte((byte)(cflags >> 8)); newInfo.WriteByte((byte)cflags); }
            newInfo.Write(tail, 0, tail.Length);
            byte[] infoBytes = newInfo.ToArray();

            var head = new MemoryStream();
            head.Write(Encoding.ASCII.GetBytes("UnityFS"), 0, 7); head.WriteByte(0);
            W32(head, version); WStr(head, unityVersion); WStr(head, revision);
            long dataLen = 0; foreach (var c in chunks) dataLen += c.Bytes.Length;
            int sizeAt = (int)head.Length;
            W64(head, 0);   // total size, filled in below
            W32(head, (uint)infoBytes.Length); W32(head, (uint)infoBytes.Length);
            W32(head, flags & ~0x3Fu & ~(uint)FlagInfoAtEnd | FlagCombined);   // block list uncompressed, at the start
            int newHeaderEnd = (int)head.Length; if (version >= 7) newHeaderEnd = (newHeaderEnd + 15) & ~15;
            while (head.Length < newHeaderEnd) head.WriteByte(0);
            long infoEnd = head.Length + infoBytes.Length, pad = (flags & FlagPadAfterInfo) != 0 ? ((infoEnd + 15) & ~15L) - infoEnd : 0;
            ulong newSize = (ulong)(infoEnd + pad + dataLen);

            var outp = new MemoryStream((int)newSize);
            var hb = head.ToArray();
            for (int i = 0; i < 8; i++) hb[sizeAt + i] = (byte)(newSize >> (56 - 8 * i));
            outp.Write(hb, 0, hb.Length);
            outp.Write(infoBytes, 0, infoBytes.Length);
            for (long z = 0; z < pad; z++) outp.WriteByte(0);
            foreach (var c in chunks) outp.Write(c.Bytes, 0, c.Bytes.Length);
            return outp.ToArray();
        }
    }
}

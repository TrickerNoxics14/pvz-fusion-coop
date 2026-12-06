using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Bundle;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        const string BundleText = "XQAAAQAAKBsIJxFG/FVNHbRqMl4uL98SwFNys4aTy1JrbcL+n1Lf8JddBCSQlDdNP1MFZoHHhsz0wQ7OtUKFVyYnwFZm1DTExz/+9XSBAr9vST35g4YwJaJIVahPw5JdVqkJkD34Ut7Wb3mYBxwRUTrbS584FN3kVG25hP5O5cuEcGKuHm9MvB5UkDsRrc1x3ZcMa+FavFbVHPAOPd4tWDc9N/Jn5e3l5xwFvX6Vys/SAza8xuXNQF9m2ct23TUCK+8jOBp9ZlUsZjsoNglSxrxAdVjgDWUA/wO7mI9pyw7Wlg7D2p4F3/iK+aY9uHX2v6rFC45MzjU+5fde8ydk4T/JIrgPRV36SmobHSphSUnvB7NyhF+BNi/pRn0dmX/JfiWuNvLsyssVdiL6RUzCq9fxaXA6EKvY24AyDH0ewi9Gww7FiAy6gQhBCVfTJJeuMtJBtUfZAaD6iAbGSDL5EP3pb2k3VJcAB9jOJy00zamAhtWPR/aekubdM9/CsDAQEubkH7xI2CIHxv/HqoAA";   // LZMA stream of 3820 bytes of text (see Lzma tests)

        static byte[] Be32(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

        /// <summary>A tiny UnityFS version 8 bundle in the shape the game's own are: one LZMA block, the block list at the start.</summary>
        static byte[] MakeBundle(byte[] lzma, int unpacked, uint flags = 0x240)
        {
            var info = new MemoryStream();
            info.Write(new byte[16], 0, 16); info.Write(Be32(1), 0, 4);
            info.Write(Be32((uint)unpacked), 0, 4); info.Write(Be32((uint)lzma.Length), 0, 4); info.Write(new byte[] { 0, 0x41 }, 0, 2);
            info.Write(Be32(1), 0, 4);
            info.Write(new byte[8], 0, 8); info.Write(Be32(0), 0, 4); info.Write(Be32((uint)unpacked), 0, 4); info.Write(Be32(0), 0, 4);
            info.Write(Encoding.ASCII.GetBytes("CAB-test\0"), 0, 9);
            byte[] infoBytes = info.ToArray();
            var head = new MemoryStream();
            head.Write(Encoding.ASCII.GetBytes("UnityFS\0"), 0, 8); head.Write(Be32(8), 0, 4);
            head.Write(Encoding.ASCII.GetBytes("5.x.x\0" + "2022.3.62f2\0"), 0, 18);
            int sizeAt = (int)head.Length; head.Write(new byte[8], 0, 8);
            head.Write(Be32((uint)infoBytes.Length), 0, 4); head.Write(Be32((uint)infoBytes.Length), 0, 4); head.Write(Be32(flags), 0, 4);
            while (head.Length % 16 != 0) head.WriteByte(0);
            var all = new MemoryStream();
            all.Write(head.ToArray(), 0, (int)head.Length); all.Write(infoBytes, 0, infoBytes.Length);
            if ((flags & 0x200) != 0) while (all.Length % 16 != 0) all.WriteByte(0);
            all.Write(lzma, 0, lzma.Length);
            var b = all.ToArray();
            for (int i = 0; i < 8; i++) b[sizeAt + i] = (byte)((ulong)b.Length >> (56 - 8 * i));
            return b;
        }

        /// <summary>Reads a bundle back the way the game does and returns all its block data joined (test-side reader).</summary>
        static byte[] ReadBundleData(byte[] b)
        {
            int p = 8 + 4; while (b[p] != 0) p++; p++; while (b[p] != 0) p++; p++;
            p += 8; uint infoPacked = (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]); p += 8;
            uint flags = (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]); p += 4;
            p = (p + 15) & ~15;
            Check.True((flags & 0x3F) == 0, "block list is stored plainly");
            int q = p + 16; int n = b[q] << 24 | b[q + 1] << 16 | b[q + 2] << 8 | b[q + 3]; q += 4;
            int pos = p + (int)infoPacked; if ((flags & 0x200) != 0) pos = (pos + 15) & ~15;
            var data = new MemoryStream();
            for (int i = 0; i < n; i++)
            {
                int u = b[q] << 24 | b[q + 1] << 16 | b[q + 2] << 8 | b[q + 3], c = b[q + 4] << 24 | b[q + 5] << 16 | b[q + 6] << 8 | b[q + 7], f = b[q + 8] << 8 | b[q + 9]; q += 10;
                var part = (f & 0x3F) == 0 ? b.Skip(pos).Take(c).ToArray() : Lz4.Decompress(b, pos, c, u);
                Check.True(part.Length == u, "chunk size");
                data.Write(part, 0, part.Length); pos += c;
            }
            Check.True(pos == b.Length, "no bytes left over and none missing");
            return data.ToArray();
        }

        [Test]
        public static void Lz4_RoundTripsWhatItCompresses()
        {
            var rnd = new Random(5);
            var cases = new[] { new byte[0], new byte[] { 7 }, new byte[12], new byte[13], new byte[1000], new byte[300000], Enumerable.Range(0, 70000).Select(i => (byte)(i % 251)).ToArray(),
                Enumerable.Range(0, 5000).Select(_ => (byte)rnd.Next(256)).ToArray(), Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("plants vs zombies fusion ", 4000))) };
            foreach (var c in cases)
            {
                var packed = Lz4.Compress(c, 0, c.Length);
                Check.True(packed.Length <= Lz4.MaxCompressed(c.Length), "never bigger than the worst case");
                Check.True(Lz4.Decompress(packed, 0, packed.Length, c.Length).SequenceEqual(c), "round trip of " + c.Length + " bytes");
            }
            Check.True(Lz4.Compress(new byte[300000], 0, 300000).Length < 2000, "zeros pack small");
        }

        [Test]
        public static void Lz4_RefusesBrokenBlocks()
        {
            bool Throws(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }
            var good = Lz4.Compress(new byte[1000], 0, 1000);
            Check.True(Throws(() => Lz4.Decompress(good, 0, good.Length, 999)) && Throws(() => Lz4.Decompress(good, 0, good.Length, 1001)), "wrong announced size");
            Check.True(Throws(() => Lz4.Decompress(new byte[] { 0x0F, 0x01, 0x00 }, 0, 3, 40)), "a match with nothing before it");
        }

        [Test]
        public static void Bundle_RecompressKeepsEveryByteOfTheContents()
        {
            byte[] lzma = Convert.FromBase64String(BundleText);
            byte[] original = LzmaDecoder.Decode(lzma, 0, 3820);
            foreach (uint flags in new uint[] { 0x240, 0x040 })
            {
                var bundle = MakeBundle(lzma, original.Length, flags);
                var again = UnityFs.Recompress(bundle);
                Check.True(again != null, "recompressed (flags " + flags.ToString("X") + ")");
                Check.True(ReadBundleData(again!).SequenceEqual(original), "same contents");
                Check.True(UnityFs.Recompress(again!) == null, "an already streamable bundle is left alone");
            }
        }

        [Test]
        public static void Bundle_RefusesWhatItDoesNotUnderstand()
        {
            byte[] lzma = Convert.FromBase64String(BundleText);
            var good = MakeBundle(lzma, 3820);
            Check.True(UnityFs.Recompress(new byte[0]) == null && UnityFs.Recompress(Encoding.ASCII.GetBytes("not a bundle at all, just text, long enough to pass the size check....")) == null, "not a bundle");
            Check.True(UnityFs.Recompress(good.Take(good.Length - 5).ToArray()) == null, "cut short");
            var badFlags = (byte[])good.Clone(); badFlags[8 + 4 + 6 + 12 + 8 + 8 + 3] |= 0x80;   // block list at the end of the file
            Check.True(UnityFs.Recompress(badFlags) == null, "block list at the end is not handled");
            var damaged = (byte[])good.Clone(); for (int i = good.Length - 40; i < good.Length; i++) damaged[i] ^= 0x5A;
            var result = UnityFs.Recompress(damaged);
            Check.True(result == null || !ReadBundleData(result).SequenceEqual(LzmaDecoder.Decode(lzma, 0, 3820)), "damaged data never passes as the original");
        }
    }
}

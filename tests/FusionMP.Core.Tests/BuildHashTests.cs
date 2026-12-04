using System;
using System.IO;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class BuildHashTests
    {
        static string Temp()
        {
            var d = Path.Combine(Path.GetTempPath(), "fmp_bh_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        static void Make(string dir, string[] order, byte tweak = 0)
        {
            Directory.CreateDirectory(Path.Combine(dir, "Mods"));
            foreach (var n in order)
            {
                var path = n == "GameAssembly.dll" ? Path.Combine(dir, n) : Path.Combine(dir, "Mods", n);
                File.WriteAllBytes(path, new byte[] { 1, 2, 3, (byte)(n == "x.dll" ? tweak : 0) });
            }
        }

        static void WithDirs(Action<string, string> body)
        {
            string a = Temp(), b = Temp();
            try { body(a, b); }
            finally
            {
                try { Directory.Delete(a, true); } catch { }
                try { Directory.Delete(b, true); } catch { }
            }
        }

        [Test]
        public static void BuildHash_SameFilesSameHash()
        {
            WithDirs((a, b) =>
            {
                Make(a, new[] { "GameAssembly.dll", "x.dll", "Y.dll" });
                Make(b, new[] { "GameAssembly.dll", "x.dll", "Y.dll" });
                var ra = BuildHash.Compute(a); var rb = BuildHash.Compute(b);
                Check.Equal(ra.Hash, rb.Hash);
                Check.Equal(64, ra.Hash.Length);
                Check.Equal(3, ra.Files.Length);
                Check.Equal("GameAssembly.dll", ra.Files[0].Name);
                Check.Equal("x.dll", ra.Files[1].Name);
                Check.Equal("Y.dll", ra.Files[2].Name);
                Check.Equal(0, BuildHash.Differences(ra.Files, rb.Files).Length);
            });
        }

        [Test]
        public static void BuildHash_ModChangedDiffers()
        {
            WithDirs((a, b) =>
            {
                Make(a, new[] { "GameAssembly.dll", "x.dll" }, 0);
                Make(b, new[] { "GameAssembly.dll", "x.dll" }, 9);
                var ra = BuildHash.Compute(a); var rb = BuildHash.Compute(b);
                Check.True(ra.Hash != rb.Hash, "hashes differ");
                var d = BuildHash.Differences(ra.Files, rb.Files);
                Check.Equal(1, d.Length);
                Check.Equal("x.dll", d[0]);
            });
        }

        [Test]
        public static void BuildHash_OrderIndependent()
        {
            WithDirs((a, b) =>
            {
                Make(a, new[] { "GameAssembly.dll", "a.dll", "b.dll", "C.dll" });
                Make(b, new[] { "C.dll", "b.dll", "GameAssembly.dll", "a.dll" });
                Check.Equal(BuildHash.Compute(a).Hash, BuildHash.Compute(b).Hash);
            });
        }

        [Test]
        public static void BuildHash_MissingFilesAndDifferences()
        {
            WithDirs((a, b) =>
            {
                Make(a, new[] { "GameAssembly.dll", "only.dll" });
                Make(b, new[] { "GameAssembly.dll" });
                var ra = BuildHash.Compute(a); var rb = BuildHash.Compute(b);
                var d = BuildHash.Differences(ra.Files, rb.Files);
                Check.Equal(1, d.Length); Check.Equal("only.dll", d[0]);
                Check.Equal(1, BuildHash.Differences(rb.Files, ra.Files).Length);
                File.Delete(Path.Combine(b, "GameAssembly.dll"));
                Check.Throws<FileNotFoundException>(() => BuildHash.Compute(b));
                Directory.Delete(Path.Combine(a, "Mods"), true);
                Check.Equal(1, BuildHash.Compute(a).Files.Length);
            });
        }

        [Test]
        public static void BuildHash_SortsUnsortedInput_IgnoreCase()
        {
            var a = new BuildFile("b.dll", new string('1', 64));
            var b = new BuildFile("A.dll", new string('2', 64));
            var c = new BuildFile("c.DLL", new string('3', 64));
            var r1 = BuildHash.ComputeFromFiles(new[] { a, b, c });
            var r2 = BuildHash.ComputeFromFiles(new[] { c, a, b });
            Check.Equal(r1.Hash, r2.Hash);
            Check.Equal("A.dll", r1.Files[0].Name);
            Check.Equal("b.dll", r1.Files[1].Name);
            Check.Equal("c.DLL", r1.Files[2].Name);
            Check.Equal("A.dll", r2.Files[0].Name);
            Check.Equal("b.dll", r2.Files[1].Name);
            Check.Equal("c.DLL", r2.Files[2].Name);
        }

        [Test]
        public static void BuildHash_ExactFormatPinned()
        {
            const string abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
            const string empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
            var dir = Temp();
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "Mods"));
                File.WriteAllBytes(Path.Combine(dir, "GameAssembly.dll"), System.Text.Encoding.ASCII.GetBytes("abc"));
                File.WriteAllBytes(Path.Combine(dir, "Mods", "x.dll"), new byte[0]);
                var r = BuildHash.Compute(dir);
                Check.Equal(abc, r.Files[0].Sha256);
                Check.Equal(empty, r.Files[1].Sha256);
                var text = "proto=1\nGameAssembly.dll:" + abc + "\nx.dll:" + empty + "\n";
                var expected = BitConverter.ToString(
                    System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))
                    .Replace("-", "").ToLowerInvariant();
                Check.Equal(expected, r.Hash);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using FusionMP.Core.IO;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Performance work 2026-12-08: the launcher hashed all 848 MB of the game on every start and the mod hashed ~270 MB.
    /// Cold (first read after a reboot or a Defender update) that measured 9-18 s on this PC against 0.8 s warm, because
    /// Windows Defender scans each file the first time it is opened. The cache keeps each file's hash with the file's
    /// stamp (size, last write, creation time), so an unchanged file is never opened again.
    /// </summary>
    public static class FileHashCacheTests
    {
        sealed class Dir : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "fmp-hc-" + Guid.NewGuid().ToString("N"));
            public Dir() { Directory.CreateDirectory(Root); }
            public string File(string name, string text)
            {
                var p = Path.Combine(Root, name);
                System.IO.File.WriteAllText(p, text);
                return p;
            }
            public string Store => Path.Combine(Root, "hashes.txt");
            public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
        }

        static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(path)));

        [Test]
        public static void HashCache_AnUnchangedFileIsNotReadAgain()
        {
            using var d = new Dir();
            var a = d.File("a.dll", "alpha");
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            Check.Equal(Sha(a), cache.Hash(a));
            Check.Equal(1, cache.Reads);
            Check.Equal(Sha(a), cache.Hash(a));
            Check.Equal(1, cache.Reads);
        }

        [Test]
        public static void HashCache_SurvivesARestart()
        {
            using var d = new Dir();
            var a = d.File("a.dll", "alpha");
            var first = new FileHashCache(d.Store, () => DateTime.UtcNow);
            first.Hash(a);
            first.Save();
            var second = new FileHashCache(d.Store, () => DateTime.UtcNow);
            Check.Equal(Sha(a), second.Hash(a));
            Check.Equal(0, second.Reads);
        }

        [Test]
        public static void HashCache_AChangedFileIsReadAgain()
        {
            using var d = new Dir();
            var a = d.File("a.dll", "alpha");
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            cache.Hash(a);
            System.IO.File.WriteAllText(a, "alpha but longer");
            Check.Equal(Sha(a), cache.Hash(a));
            Check.Equal(2, cache.Reads);
            // Same size, new content: the write time moves, so it is read again.
            System.IO.File.WriteAllText(a, "omega but longer");
            System.IO.File.SetLastWriteTimeUtc(a, System.IO.File.GetLastWriteTimeUtc(a).AddSeconds(5));
            Check.Equal(Sha(a), cache.Hash(a));
            Check.Equal(3, cache.Reads);
        }

        [Test]
        public static void HashCache_ReadsEverythingAgainAfterAWeek()
        {
            // A file swapped with its old stamps put back would otherwise be trusted for ever.
            using var d = new Dir();
            var a = d.File("a.dll", "alpha");
            var now = DateTime.UtcNow;
            var cache = new FileHashCache(d.Store, () => now);
            cache.Hash(a);
            now = now + FileHashCache.MaxAge - TimeSpan.FromMinutes(1);
            cache.Hash(a);
            Check.Equal(1, cache.Reads);
            now = now + TimeSpan.FromMinutes(2);
            cache.Hash(a);
            Check.Equal(2, cache.Reads);
        }

        [Test]
        public static void HashCache_ADamagedStoreIsIgnored()
        {
            using var d = new Dir();
            var a = d.File("a.dll", "alpha");
            System.IO.File.WriteAllText(d.Store, "garbage\n\t\t\nx\t1\t2\t3\t4\tnot-a-hash\n");
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            Check.Equal(Sha(a), cache.Hash(a));
            Check.Equal(1, cache.Reads);
            cache.Save();
            Check.Equal(Sha(a), new FileHashCache(d.Store, () => DateTime.UtcNow).Hash(a));
        }

        [Test]
        public static void HashCache_HashesMissesInParallel_SameAnswers()
        {
            using var d = new Dir();
            var files = Enumerable.Range(0, 12).Select(i => d.File("f" + i + ".dll", new string('x', i * 1000 + 1))).ToArray();
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            var got = cache.HashAll(files, 4);
            Check.True(files.All(f => got[f] == Sha(f)), "every hash right");
            Check.Equal(12, cache.Reads);
            cache.HashAll(files, 4);
            Check.Equal(12, cache.Reads);
        }

        [Test]
        public static void GameCheck_WithACache_OpensOnlyChangedFiles_AndStillFindsThem()
        {
            using var d = new Dir();
            var root = Path.Combine(d.Root, "game");
            Directory.CreateDirectory(root);
            System.IO.File.WriteAllText(Path.Combine(root, "a.dll"), "alpha");
            System.IO.File.WriteAllText(Path.Combine(root, "b.dll"), "beta");
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var pem = new string(System.Security.Cryptography.PemEncoding.Write("PUBLIC KEY", key.ExportSubjectPublicKeyInfo()));
            var list = FusionMP.Core.Update.GameManifest.Read(FusionMP.Core.Update.GameManifest.Make(root, key), pem)!;
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            Check.True(list.Check(root, null, cache).Safe, "originals");
            Check.Equal(2, cache.Reads);
            System.IO.File.WriteAllText(Path.Combine(root, "b.dll"), "beta, changed");
            var again = list.Check(root, null, cache);
            Check.Equal(3, cache.Reads);
            Check.True(!again.Safe && again.Changed.SequenceEqual(new[] { "b.dll" }), "the changed file is found");
        }

        [Test]
        public static void BuildHash_WithACache_SameAnswer_NoRereads()
        {
            using var d = new Dir();
            var game = Path.Combine(d.Root, "game");
            Directory.CreateDirectory(Path.Combine(game, "Mods"));
            System.IO.File.WriteAllText(Path.Combine(game, "GameAssembly.dll"), "ga");
            System.IO.File.WriteAllText(Path.Combine(game, "Mods", "m.dll"), "mod");
            var plain = FusionMP.Core.Session.BuildHash.Compute(game);
            var cache = new FileHashCache(d.Store, () => DateTime.UtcNow);
            Check.Equal(plain.Hash, FusionMP.Core.Session.BuildHash.Compute(game, cache).Hash);
            Check.Equal(plain.Hash, FusionMP.Core.Session.BuildHash.Compute(game, cache).Hash);
            Check.Equal(2, cache.Reads);
        }
    }
}

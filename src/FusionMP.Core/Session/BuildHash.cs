using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Net;

namespace FusionMP.Core.Session
{
    public static class BuildHash
    {
        /// <param name="cache">Remembered hashes (performance work 2026-12-08): GameAssembly.dll and the 208 MB Fusion+
        /// DLL are not read again on every start while they have not changed.</param>
        public static (string Hash, BuildFile[] Files) Compute(string gameDir, IO.FileHashCache? cache = null)
        {
            var ga = Path.Combine(gameDir, "GameAssembly.dll");
            if (!File.Exists(ga))
                throw new FileNotFoundException("GameAssembly.dll not found in game folder: " + gameDir, ga);

            var paths = new List<string> { ga };
            var mods = Path.Combine(gameDir, "Mods");
            if (Directory.Exists(mods))
                paths.AddRange(Directory.GetFiles(mods, "*.dll", SearchOption.TopDirectoryOnly));

            return ComputeFromFiles(paths.Select(p => new BuildFile(Path.GetFileName(p), cache != null ? cache.Hash(p).ToLowerInvariant() : HashFile(p))));
        }

        /// <summary>Pure core of Compute: sorts (OrdinalIgnoreCase) and combines per-file hashes.</summary>
        public static (string Hash, BuildFile[] Files) ComputeFromFiles(IEnumerable<BuildFile> input)
        {
            var files = input
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var sb = new StringBuilder("proto=1\n");
            foreach (var f in files) sb.Append(f.Name).Append(':').Append(f.Sha256).Append('\n');
            return (Hex(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))), files);
        }

        public static string[] Differences(BuildFile[] mine, BuildFile[] theirs)
        {
            var a = ToMap(mine); var b = ToMap(theirs);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in mine) names.TryAdd(f.Name, f.Name);
            foreach (var f in theirs) names.TryAdd(f.Name, f.Name);
            return names.Values
                .Where(n => !(a.TryGetValue(n, out var x) && b.TryGetValue(n, out var y)
                              && string.Equals(x, y, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        static Dictionary<string, string> ToMap(BuildFile[] files)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) d[f.Name] = f.Sha256;
            return d;
        }

        static string HashFile(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sha = SHA256.Create();
            return Hex(sha.ComputeHash(fs));
        }

        static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FusionMP.Core.Update
{
    /// <summary>What a check of the game folder found.</summary>
    public sealed record GameCheck(int Checked, IReadOnlyList<string> Changed, IReadOnlyList<string> Missing, IReadOnlyList<string> Unknown)
    {
        /// <summary>Every listed file is the original. (Programs of other people may still be there: Unknown.)</summary>
        public bool Safe => Changed.Count == 0 && Missing.Count == 0;
        public bool Clean => Safe && Unknown.Count == 0;
    }

    /// <summary>
    /// The signed list of the game's files and their SHA-256 (game-files.json of the update release). The game itself is
    /// not published here: the list only lets the launcher tell whether the folder a player has is the original, whatever
    /// site it came from. Saves, logs and the mod (which has its own signed updates) are not on it.
    /// </summary>
    public sealed class GameManifest
    {
        public const int MaxBytes = 4 * 1024 * 1024;
        public const string FileName = "game-files.json";
        static readonly string[] ProgramExtensions = { ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jar", ".msi", ".scr", ".com", ".lnk", ".so", ".sh" };

        public SortedDictionary<string, string> Files { get; }
        /// <summary>A second accepted version of some files (the game's author re-uploaded 4.2 on 2026-12-14 with a new
        /// data.unity3d and global-metadata.dat): signed on its own, so launchers that do not know it still read the list.</summary>
        public SortedDictionary<string, string> Also { get; }
        GameManifest(SortedDictionary<string, string> files, SortedDictionary<string, string> also) { Files = files; Also = also; }

        /// <summary>Not part of the game as shipped: a player's saves and settings, logs, and the mod with its own updates.</summary>
        public static bool Ignored(string rel)
        {
            rel = rel.Replace('\\', '/');
            if (rel.StartsWith("UserData/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("MelonLoader/Logs/", StringComparison.OrdinalIgnoreCase)) return true;
            if (rel.StartsWith("MelonLoader/", StringComparison.OrdinalIgnoreCase) && rel.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return true;
            // Built by the game's loader on its first start, or owned by the launcher (the marker, the updater plugin).
            if (rel.StartsWith("MelonLoader/Il2CppAssemblies/", StringComparison.OrdinalIgnoreCase)) return true;
            const string gen = "MelonLoader/Dependencies/Il2CppAssemblyGenerator/";
            if (rel.StartsWith(gen + "Cpp2IL/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(gen + "UnityDependencies/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(gen + "Il2CppInterop/", StringComparison.OrdinalIgnoreCase)
                || rel.Equals(gen + "Config.cfg", StringComparison.OrdinalIgnoreCase)) return true;
            if (rel.Equals("FusionMP-4.2.txt", StringComparison.OrdinalIgnoreCase) || rel.Equals("Plugins/FusionMP.Updater.dll", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var mod in new[] { "Mods/" + Updater.Dll, "Mods/" + AddOn.Dll })   // the mod and the launcher's add-on, with their updates
                if (rel.Equals(mod, StringComparison.OrdinalIgnoreCase) || rel.Equals(mod + ".old", StringComparison.OrdinalIgnoreCase) || rel.Equals(mod + ".new", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool IsProgram(string rel) => ProgramExtensions.Contains(Path.GetExtension(rel).ToLowerInvariant());

        /// <summary>The exact bytes the owner signs: every path with its hash, in a fixed order.</summary>
        public static byte[] Signed(SortedDictionary<string, string> files)
        {
            var sb = new StringBuilder("FusionMP-game-files\n");
            foreach (var (path, hash) in files) sb.Append(path).Append('\t').Append(hash.ToUpperInvariant()).Append('\n');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        static bool SafePath(string p) => p.Length > 0 && !Path.IsPathRooted(p) && !p.Contains('\\') && !p.Contains(':') && !p.Split('/').Any(s => s == ".." || s == "." || s.Length == 0);
        static bool IsHash(string h) => h.Length == 64 && h.All(Uri.IsHexDigit);

        /// <summary>The exact bytes the owner signs for the second versions (a different first line: neither list passes as the other).</summary>
        public static byte[] SignedAlso(SortedDictionary<string, string> also)
        {
            var sb = new StringBuilder("FusionMP-game-files-also\n");
            foreach (var (path, hash) in also) sb.Append(path).Append('\t').Append(hash.ToUpperInvariant()).Append('\n');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>Hashes the folder and signs the list (the owner's tool). <paramref name="also"/>: second accepted versions of listed files.</summary>
        public static byte[] Make(string root, RSA key, SortedDictionary<string, string>? also = null)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!Ignored(rel)) files[rel] = HashFile(path);
            }
            return Sign(files, key, also);
        }

        /// <summary>Signs a list of paths and hashes, with optional second versions (the owner's tool).</summary>
        public static byte[] Sign(SortedDictionary<string, string> files, RSA key, SortedDictionary<string, string>? also = null)
        {
            var sig = key.SignData(Signed(files), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var options = new JsonSerializerOptions { WriteIndented = true };
            if (also == null || also.Count == 0) return JsonSerializer.SerializeToUtf8Bytes(new { files, signature = Convert.ToBase64String(sig) }, options);
            var up = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, hash) in also)
            {
                if (!files.ContainsKey(path) || !SafePath(path) || !IsHash(hash)) throw new ArgumentException("a second version must be of a listed file: " + path);
                up[path] = hash.ToUpperInvariant();
            }
            var alsoSig = key.SignData(SignedAlso(up), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return JsonSerializer.SerializeToUtf8Bytes(new { files, signature = Convert.ToBase64String(sig), also = up, alsoSignature = Convert.ToBase64String(alsoSig) }, options);
        }

        /// <summary>Null unless it is well formed, its paths stay inside the game folder, and the owner's key signed it.</summary>
        public static GameManifest? Read(byte[] json, string publicKeyPem)
        {
            try
            {
                if (json.Length > MaxBytes) return null;
                using var doc = JsonDocument.Parse(json);
                var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in doc.RootElement.GetProperty("files").EnumerateObject())
                {
                    string h = p.Value.GetString()!.ToUpperInvariant();
                    if (!SafePath(p.Name) || !IsHash(h)) return null;
                    files[p.Name] = h;
                }
                if (files.Count == 0) return null;
                var sig = Convert.FromBase64String(doc.RootElement.GetProperty("signature").GetString()!);
                using var rsa = RSA.Create();
                rsa.ImportFromPem(publicKeyPem);
                if (!rsa.VerifyData(Signed(files), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return null;
                var also = new SortedDictionary<string, string>(StringComparer.Ordinal);
                if (doc.RootElement.TryGetProperty("also", out var a))
                {
                    foreach (var p in a.EnumerateObject())
                    {
                        string h = p.Value.GetString()!.ToUpperInvariant();
                        if (!SafePath(p.Name) || !IsHash(h) || !files.ContainsKey(p.Name)) return null;
                        also[p.Name] = h;
                    }
                    var alsoSig = Convert.FromBase64String(doc.RootElement.GetProperty("alsoSignature").GetString()!);
                    if (!rsa.VerifyData(SignedAlso(also), alsoSig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return null;
                }
                return new GameManifest(files, also);
            }
            catch (Exception) { return null; }
        }

        static string HashFile(string path)
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            using var sha = SHA256.Create(); return Convert.ToHexString(sha.ComputeHash(s));
        }

        /// <summary>The file's hash is the listed one or its signed second version.</summary>
        bool Matches(string rel, string hash) => hash == Files[rel] || (Also.TryGetValue(rel, out var other) && hash == other);

        /// <summary>Compares a game folder (the one that holds PlantsVsZombiesRH.exe) with the list.</summary>
        /// <param name="cache">Remembered hashes: unchanged files are not opened again, the rest are read on several
        /// threads (performance work 2026-12-08: the whole game cold took 9-18 s).</param>
        public GameCheck Check(string root, Action<int, int>? progress = null, IO.FileHashCache? cache = null)
        {
            var changed = new List<string>(); var missing = new List<string>(); var unknown = new List<string>();
            if (cache != null)
            {
                var present = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (rel, _) in Files)
                {
                    string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(path)) present[rel] = path; else missing.Add(rel);
                }
                var got = cache.HashAll(present.Values, 4, progress);
                foreach (var (rel, path) in present)
                    if (!got.TryGetValue(path, out var h) || !Matches(rel, h)) changed.Add(rel);   // unreadable: not shown to be the original
            }
            else
            {
                int n = 0;
                foreach (var (rel, hash) in Files)
                {
                    progress?.Invoke(++n, Files.Count);
                    string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(path)) { missing.Add(rel); continue; }
                    try { if (!Matches(rel, HashFile(path))) changed.Add(rel); }
                    catch (Exception) { changed.Add(rel); }   // unreadable: not shown to be the original
                }
            }
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (!Ignored(rel) && !Files.ContainsKey(rel) && IsProgram(rel)) unknown.Add(rel);
            }
            unknown.Sort(StringComparer.Ordinal);
            return new GameCheck(Files.Count, changed, missing, unknown);
        }
    }
}

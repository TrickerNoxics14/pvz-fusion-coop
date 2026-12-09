using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FusionMP.Core.Update
{
    public enum AddOnResult { Installed, UpToDate, NeedsLibrary, Unavailable, Refused }

    /// <summary>The Floating Pot, which the launcher puts in with the game (owner 2026-12-09): only the file the owner
    /// signed (floatpot.json), and never an older build over a newer one.</summary>
    public static class AddOn
    {
        public const string Dll = "FloatingPot.dll", Manifest = "floatpot.json";
        /// <summary>Fusion+'s plant library: without it the add-on does nothing.</summary>
        public const string Needs = "CustomizeLib.MelonLoader.dll";

        /// <summary>The exact bytes the release signs; differs from the mod's and the launcher's, so neither can pass as this.</summary>
        public static byte[] Signed(int build, string sha256Hex) => Encoding.UTF8.GetBytes("FusionMP-AddOn\n" + Dll + "\n" + build + "\n" + sha256Hex.ToUpperInvariant());

        static (int Build, string Sha)? Read(byte[] json, string publicKeyPem)
        {
            try
            {
                if (json.Length > UpdateManifest.MaxBytes) return null;
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                int build = r.GetProperty("build").GetInt32();
                string sha = r.GetProperty("sha256").GetString()!.ToUpperInvariant();
                var sig = Convert.FromBase64String(r.GetProperty("signature").GetString()!);
                using var rsa = RSA.Create();
                rsa.ImportFromPem(publicKeyPem);
                return rsa.VerifyData(Signed(build, sha), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ? (build, sha) : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Whether the add-on may go in after the mod's update check: only when the mod is confirmed current (never
        /// behind a "No", which keeps a player matching their friend) and the game is not running (review 2026-12-09).</summary>
        public static bool MayAdd(UpdateResult mod, bool gameRunning) => !gameRunning && (mod == UpdateResult.UpToDate || mod == UpdateResult.Updated);

        /// <summary>Installs or updates the add-on. On any failure the Mods folder stays as it was.</summary>
        public static AddOnResult Install(string modsDir, string publicKeyPem, Func<string, byte[]> fetch, Func<string, int>? buildOf = null)
        {
            if (!File.Exists(Path.Combine(modsDir, Needs))) return AddOnResult.NeedsLibrary;
            byte[] json;
            try { json = fetch(Manifest); }
            catch (Exception) { return AddOnResult.Unavailable; }
            var m = Read(json, publicKeyPem);
            if (m == null) return AddOnResult.Refused;
            string dll = Path.Combine(modsDir, Dll);
            try
            {
                if (File.Exists(dll))
                {
                    if (UpdateManifest.Sha256(File.ReadAllBytes(dll)) == m.Value.Sha) return AddOnResult.UpToDate;
                    if (m.Value.Build <= (buildOf ?? Updater.BuildOf)(dll)) return AddOnResult.UpToDate;
                }
                byte[] data;
                try { data = fetch(Dll); }
                catch (Exception) { return AddOnResult.Unavailable; }
                if (UpdateManifest.Sha256(data) != m.Value.Sha) return AddOnResult.Refused;
                File.WriteAllBytes(dll + ".new", data);
                if (File.Exists(dll)) File.Copy(dll, dll + ".old", true);
                File.Move(dll + ".new", dll, true);
                return AddOnResult.Installed;
            }
            catch (Exception) { return AddOnResult.Unavailable; }
        }
    }
}

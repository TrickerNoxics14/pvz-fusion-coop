using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FusionMP.Core.Update
{
    public enum UpdateResult { UpToDate, Updated, Declined, Unavailable, Refused }

    /// <summary>update.json of a release: its build number, the DLL's SHA-256 and the owner's signature over both.</summary>
    public sealed record UpdateManifest(int Build, string Sha256Hex, byte[] Signature)
    {
        public const int MaxBytes = 4096;

        public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

        /// <summary>The exact bytes the release signs.</summary>
        public static byte[] Signed(int build, string sha256Hex) => Encoding.UTF8.GetBytes("FusionMP\n" + build + "\n" + sha256Hex.ToUpperInvariant());

        /// <summary>Null unless it is well formed and signed with the owner's key.</summary>
        public static UpdateManifest? Read(byte[] json, string publicKeyPem)
        {
            try
            {
                if (json.Length > MaxBytes) return null;
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                var m = new UpdateManifest(r.GetProperty("build").GetInt32(), r.GetProperty("sha256").GetString()!.ToUpperInvariant(),
                    Convert.FromBase64String(r.GetProperty("signature").GetString()!));
                using var rsa = RSA.Create();
                rsa.ImportFromPem(publicKeyPem);
                return rsa.VerifyData(Signed(m.Build, m.Sha256Hex), m.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ? m : null;
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>Brings Mods/FusionMP.dll up to the owner's latest signed release, if the player agrees. Never goes back to
    /// an older build; on any failure the installed file stays.</summary>
    public static class Updater
    {
        public const string Dll = "FusionMP.dll", Manifest = "update.json";

        /// <summary>The build number a DLL carries in its file version 1.high.low.0 (0 when it has none).</summary>
        public static int BuildOf(string path)
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return v.FileMajorPart == 1 ? (v.FileMinorPart << 16) | v.FileBuildPart : 0;
        }

        public static UpdateResult Run(string modsDir, string publicKeyPem, Func<string, byte[]> fetch, Func<int, bool> ask, Action<string>? log = null, Func<string, int>? buildOf = null)
        {
            log ??= _ => { };
            byte[] json;
            try { json = fetch(Manifest); }
            catch (Exception ex) { log("no update check: " + ex.Message); return UpdateResult.Unavailable; }
            var m = UpdateManifest.Read(json, publicKeyPem);
            if (m == null) { log("update.json is not signed by the owner's key; ignored"); return UpdateResult.Refused; }

            string dll = Path.Combine(modsDir, Dll);
            if (File.Exists(dll))
            {
                if (UpdateManifest.Sha256(File.ReadAllBytes(dll)) == m.Sha256Hex) return UpdateResult.UpToDate;
                if (m.Build <= (buildOf ?? BuildOf)(dll)) return UpdateResult.UpToDate;
            }
            if (!ask(m.Build)) return UpdateResult.Declined;

            byte[] data;
            try { data = fetch(Dll); }
            catch (Exception ex) { log("download failed: " + ex.Message); return UpdateResult.Unavailable; }
            if (UpdateManifest.Sha256(data) != m.Sha256Hex) { log("the downloaded file is not the signed one; ignored"); return UpdateResult.Refused; }
            try
            {
                Directory.CreateDirectory(modsDir);
                string fresh = dll + ".new";
                File.WriteAllBytes(fresh, data);
                if (File.Exists(dll)) File.Copy(dll, dll + ".old", true);
                File.Move(fresh, dll, true);
            }
            catch (Exception ex) { log("could not write the new file: " + ex.Message); return UpdateResult.Unavailable; }
            return UpdateResult.Updated;
        }
    }
}

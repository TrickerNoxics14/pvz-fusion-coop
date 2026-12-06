using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FusionMP.Core.Update
{
    /// <summary>launcher.json of a release: the launcher's build number, its SHA-256 and the owner's signature over both. The
    /// signed text differs from the mod's, so a signed mod update can never pass as a launcher.</summary>
    public sealed record LauncherManifest(int Build, string Sha256Hex, byte[] Signature)
    {
        public static byte[] Signed(int build, string sha256Hex) => Encoding.UTF8.GetBytes("FusionMP-Launcher\n" + build + "\n" + sha256Hex.ToUpperInvariant());
    }

    /// <summary>The launcher updating itself: a newer, signed copy replaces the running file (the running one is renamed
    /// aside, which Windows allows) and the new one is started. Any failure leaves the old launcher as it was.</summary>
    public static class LauncherUpdate
    {
        /// <summary>This launcher's build. Raise it with every launcher update that is published (tools/release-launcher.ps1).</summary>
        public const int Build = 2;
        public const string Exe = "FusionMP-Launcher-4.2.exe", Manifest = "launcher.json";
        public const int MaxManifestBytes = 4096, MaxExeBytes = 32 * 1024 * 1024;

        /// <summary>The manifest when it is signed with the owner's key and its build is newer than <paramref name="current"/>; else null.</summary>
        public static LauncherManifest? Newer(byte[] json, string publicKeyPem, int current)
        {
            try
            {
                if (json.Length > MaxManifestBytes) return null;
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                var m = new LauncherManifest(r.GetProperty("build").GetInt32(), r.GetProperty("sha256").GetString()!.ToUpperInvariant(), Convert.FromBase64String(r.GetProperty("signature").GetString()!));
                if (m.Build <= current) return null;
                using var rsa = RSA.Create();
                rsa.ImportFromPem(publicKeyPem);
                return rsa.VerifyData(LauncherManifest.Signed(m.Build, m.Sha256Hex), m.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ? m : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Replaces the running launcher with a downloaded file that is exactly the signed one. Null when done, else why not.</summary>
        public static string? Swap(string currentExe, string downloaded, LauncherManifest m)
        {
            try
            {
                var info = new FileInfo(downloaded);
                if (!info.Exists || info.Length > MaxExeBytes || info.Length < 2) return "The update is not a program.";
                byte[] data = File.ReadAllBytes(downloaded);
                if (data[0] != (byte)'M' || data[1] != (byte)'Z') return "The update is not a program.";
                if (UpdateManifest.Sha256(data) != m.Sha256Hex) return "The update is not the file that was signed.";
                string old = currentExe + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(currentExe, old);
                try { File.Move(downloaded, currentExe); }
                catch (Exception)
                {
                    File.Move(old, currentExe);   // put the working launcher back
                    throw;
                }
                return null;
            }
            catch (Exception ex) { return "Could not update the launcher: " + ex.Message; }
        }

        /// <summary>The copy a previous update moved aside, once it is no longer running.</summary>
        public static void CleanUp(string currentExe)
        {
            try { if (File.Exists(currentExe + ".old")) File.Delete(currentExe + ".old"); } catch (Exception) { }
        }
    }
}

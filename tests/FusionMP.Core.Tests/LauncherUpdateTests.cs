using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Update;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        sealed class LauncherRelease : IDisposable
        {
            public readonly RSA Key = RSA.Create(2048);
            public readonly Temp T = new Temp();
            public string Pem => new string(PemEncoding.Write("PUBLIC KEY", Key.ExportSubjectPublicKeyInfo()));
            public string Exe => T.In("Launcher.exe");
            public LauncherRelease() { File.WriteAllBytes(Exe, Encoding.ASCII.GetBytes("MZ-old")); }
            public (byte[] Json, string File) Publish(int build, string content, RSA? signer = null)
            {
                string file = T.In("new.exe");
                File.WriteAllBytes(file, Encoding.ASCII.GetBytes(content));
                string sha = UpdateManifest.Sha256(File.ReadAllBytes(file));
                var sig = (signer ?? Key).SignData(LauncherManifest.Signed(build, sha), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return (Encoding.UTF8.GetBytes($"{{\"build\":{build},\"sha256\":\"{sha}\",\"signature\":\"{Convert.ToBase64String(sig)}\"}}"), file);
            }
            public void Dispose() { Key.Dispose(); T.Dispose(); }
        }

        [Test]
        public static void LauncherUpdate_OnlyANewerSignedBuildCounts()
        {
            using var r = new LauncherRelease();
            var (json, _) = r.Publish(5, "MZ-new");
            Check.True(LauncherUpdate.Newer(json, r.Pem, 4) is { Build: 5 }, "newer, signed");
            Check.True(LauncherUpdate.Newer(json, r.Pem, 5) == null && LauncherUpdate.Newer(json, r.Pem, 9) == null, "same or older: nothing to do");
            using var other = RSA.Create(2048);
            Check.True(LauncherUpdate.Newer(r.Publish(7, "x", other).Json, r.Pem, 1) == null, "someone else's key");
            Check.True(LauncherUpdate.Newer(Encoding.UTF8.GetBytes("{}"), r.Pem, 1) == null, "nonsense");
        }

        [Test]
        public static void LauncherUpdate_TheModsSignatureIsNotALauncherSignature()
        {
            using var r = new LauncherRelease();
            string sha = UpdateManifest.Sha256(Encoding.ASCII.GetBytes("MZ-new"));
            var modSig = r.Key.SignData(UpdateManifest.Signed(9, sha), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);   // a signed mod release
            string json = $"{{\"build\":9,\"sha256\":\"{sha}\",\"signature\":\"{Convert.ToBase64String(modSig)}\"}}";
            Check.True(LauncherUpdate.Newer(Encoding.UTF8.GetBytes(json), r.Pem, 1) == null, "a mod's signed update cannot pass as a launcher");
        }

        [Test]
        public static void LauncherUpdate_SwapKeepsTheOldOneAndPutsTheNewOne()
        {
            using var r = new LauncherRelease();
            var (json, file) = r.Publish(2, "MZ-new");
            var m = LauncherUpdate.Newer(json, r.Pem, 1)!;
            Check.True(LauncherUpdate.Swap(r.Exe, file, m) == null, "swapped");
            Check.Equal("MZ-new", File.ReadAllText(r.Exe));
            Check.Equal("MZ-old", File.ReadAllText(r.Exe + ".old"));
            LauncherUpdate.CleanUp(r.Exe);
            Check.True(!File.Exists(r.Exe + ".old") && File.Exists(r.Exe), "the old copy goes at the next start");
        }

        [Test]
        public static void LauncherUpdate_AWrongFileChangesNothing()
        {
            using var r = new LauncherRelease();
            var (json, file) = r.Publish(2, "MZ-new");
            var m = LauncherUpdate.Newer(json, r.Pem, 1)!;
            File.WriteAllText(file, "MZ-tampered");   // not what was signed
            Check.True(LauncherUpdate.Swap(r.Exe, file, m) != null, "refused");
            Check.Equal("MZ-old", File.ReadAllText(r.Exe));
            var (json2, file2) = r.Publish(3, "not a program");
            Check.True(LauncherUpdate.Swap(r.Exe, file2, LauncherUpdate.Newer(json2, r.Pem, 1)!) != null, "not an exe: refused");
            Check.Equal("MZ-old", File.ReadAllText(r.Exe));
        }
    }
}

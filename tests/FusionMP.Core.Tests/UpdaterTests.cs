using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Update;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        sealed class Release : IDisposable
        {
            public readonly RSA Key = RSA.Create(2048);
            public readonly string Mods = Path.Combine(Path.GetTempPath(), "fmp-upd-" + Guid.NewGuid().ToString("N"));
            public readonly Dictionary<string, byte[]> Web = new();
            public int Asked;
            public string Dll => Path.Combine(Mods, "FusionMP.dll");
            public string PublicPem => new string(PemEncoding.Write("PUBLIC KEY", Key.ExportSubjectPublicKeyInfo()));
            public Release() { Directory.CreateDirectory(Mods); File.WriteAllText(Dll, "old"); }
            public readonly Dictionary<string, int> Builds = new() { ["old"] = 1 };   // what each file says about itself
            int BuildOf(string path) => Builds.TryGetValue(File.ReadAllText(path), out int b) ? b : 0;
            public void Publish(int build, string content, RSA? signer = null, string? served = null)
            {
                if (!Builds.ContainsKey(content)) Builds[content] = build;
                string sha = UpdateManifest.Sha256(Encoding.UTF8.GetBytes(content));
                var sig = (signer ?? Key).SignData(UpdateManifest.Signed(build, sha), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                Web["update.json"] = Encoding.UTF8.GetBytes($"{{\"build\":{build},\"sha256\":\"{sha}\",\"signature\":\"{Convert.ToBase64String(sig)}\"}}");
                Web["FusionMP.dll"] = Encoding.UTF8.GetBytes(served ?? content);
            }
            public UpdateResult Run(bool yes = true) => Updater.Run(Mods, PublicPem,
                name => Web.TryGetValue(name, out var b) ? b : throw new IOException("offline"), _ => { Asked++; return yes; }, buildOf: BuildOf);
            public void Dispose() { Key.Dispose(); try { Directory.Delete(Mods, true); } catch { } }
        }

        [Test]
        public static void Updater_InstallsASignedNewerBuild()
        {
            using var r = new Release();
            r.Publish(5, "new");
            Check.True(r.Run() == UpdateResult.Updated && File.ReadAllText(r.Dll) == "new", "installed");
            Check.True(File.ReadAllText(r.Dll + ".old") == "old", "the old file is kept");
            Check.True(r.Run() == UpdateResult.UpToDate && r.Asked == 1, "not asked again");
        }

        [Test]
        public static void Updater_NeverGoesBack()
        {
            using var r = new Release();
            r.Publish(5, "new"); r.Run();
            r.Publish(4, "older");
            Check.True(r.Run() == UpdateResult.UpToDate && File.ReadAllText(r.Dll) == "new", "no downgrade");
        }

        [Test]
        public static void Updater_KeepsAFileInstalledByHandThatIsNewer()
        {
            using var r = new Release();
            r.Builds["by hand"] = 9;
            File.WriteAllText(r.Dll, "by hand");
            r.Publish(5, "released earlier");
            Check.True(r.Run() == UpdateResult.UpToDate && r.Asked == 0 && File.ReadAllText(r.Dll) == "by hand", "a newer zip is not undone");
        }

        [Test]
        public static void Updater_NoMeansNo()
        {
            using var r = new Release();
            r.Publish(5, "new");
            Check.True(r.Run(yes: false) == UpdateResult.Declined && File.ReadAllText(r.Dll) == "old", "unchanged");
        }

        [Test]
        public static void Updater_RefusesWhatItCannotTrust()
        {
            using var r = new Release();
            Check.True(r.Run() == UpdateResult.Unavailable && File.ReadAllText(r.Dll) == "old", "offline");
            using var other = RSA.Create(2048);
            r.Publish(5, "evil", signer: other);
            Check.True(r.Run() == UpdateResult.Refused && r.Asked == 0 && File.ReadAllText(r.Dll) == "old", "someone else's signature");
            r.Publish(5, "new", served: "swapped");
            Check.True(r.Run() == UpdateResult.Refused && File.ReadAllText(r.Dll) == "old", "the file is not the signed one");
            r.Web["update.json"] = Encoding.UTF8.GetBytes("<html>not found</html>");
            Check.True(r.Run() == UpdateResult.Refused, "nonsense");
        }
    }
}

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Update;

namespace FusionMP.Core.Tests
{
    /// <summary>The Floating Pot the launcher puts in with the game (owner 2026-12-09): only the file the owner signed goes in.</summary>
    public static class AddOnTests
    {
        sealed class Rel : IDisposable
        {
            public readonly RSA Key = RSA.Create(2048);
            public readonly string Mods = Path.Combine(Path.GetTempPath(), "fmp-addon-" + Guid.NewGuid().ToString("N"));
            public byte[] Dll = Encoding.ASCII.GetBytes("MZ-pot-1");
            public byte[] Json = Array.Empty<byte>();
            public int Downloads;
            public string Pem => new string(PemEncoding.Write("PUBLIC KEY", Key.ExportSubjectPublicKeyInfo()));
            public string Installed => Path.Combine(Mods, AddOn.Dll);
            public Rel(bool library = true)
            {
                Directory.CreateDirectory(Mods);
                if (library) File.WriteAllText(Path.Combine(Mods, AddOn.Needs), "lib");
                Publish(5, Dll);
            }
            public void Publish(int build, byte[] dll, Func<int, string, byte[]>? signed = null)
            {
                Dll = dll;
                string sha = UpdateManifest.Sha256(dll);
                var sig = Key.SignData((signed ?? AddOn.Signed)(build, sha), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                Json = Encoding.UTF8.GetBytes($"{{\"build\":{build},\"sha256\":\"{sha}\",\"signature\":\"{Convert.ToBase64String(sig)}\"}}");
            }
            public byte[] Fetch(string name)
            {
                if (name == AddOn.Manifest) return Json;
                if (name == AddOn.Dll) { Downloads++; return Dll; }
                throw new IOException("no such file " + name);
            }
            public AddOnResult Install(int installedBuild = 0) => AddOn.Install(Mods, Pem, Fetch, _ => installedBuild);
            public void Dispose() { Key.Dispose(); try { Directory.Delete(Mods, true); } catch (Exception) { } }
        }

        [Test]
        public static void AddOn_InstallsTheSignedFile_ThenIsUpToDate()
        {
            using var r = new Rel();
            Check.Equal(AddOnResult.Installed, r.Install());
            Check.Equal("MZ-pot-1", File.ReadAllText(r.Installed));
            Check.Equal(AddOnResult.UpToDate, r.Install(5));
            Check.Equal(1, r.Downloads);
        }

        [Test]
        public static void AddOn_NewerRelease_Replaces_OlderNeverDoes()
        {
            using var r = new Rel();
            r.Install();
            r.Publish(6, Encoding.ASCII.GetBytes("MZ-pot-2"));
            Check.Equal(AddOnResult.Installed, r.Install(5));
            Check.Equal("MZ-pot-2", File.ReadAllText(r.Installed));
            r.Publish(4, Encoding.ASCII.GetBytes("MZ-pot-0"));
            Check.Equal(AddOnResult.UpToDate, r.Install(6));
            Check.Equal("MZ-pot-2", File.ReadAllText(r.Installed));
        }

        [Test]
        public static void AddOn_NotTheOwnersSignature_OrWrongFile_NothingChanges()
        {
            using var r = new Rel();
            r.Publish(5, r.Dll, UpdateManifest.Signed);   // a signed mod update must not pass as the add-on
            Check.Equal(AddOnResult.Refused, r.Install());
            r.Publish(5, r.Dll);
            r.Dll = Encoding.ASCII.GetBytes("MZ-swapped");   // not the file that was signed
            Check.Equal(AddOnResult.Refused, r.Install());
            Check.True(!File.Exists(r.Installed), "nothing was written");
        }

        [Test]
        public static void AddOn_NeedsFusionPlusLibrary_AndConnection()
        {
            using var r = new Rel(library: false);
            Check.Equal(AddOnResult.NeedsLibrary, r.Install());
            Check.True(!File.Exists(r.Installed), "not installed without the library");
            File.WriteAllText(Path.Combine(r.Mods, AddOn.Needs), "lib");
            Check.Equal(AddOnResult.Unavailable, AddOn.Install(r.Mods, r.Pem, _ => throw new IOException("offline"), _ => 0));
        }

        [Test]
        public static void AddOn_NotAfterANo_AndNotIntoARunningGame()
        {
            // Review 2026-12-09: a player who says No to an update keeps matching their friend; nothing is added behind the No.
            Check.True(!AddOn.MayAdd(UpdateResult.Declined, gameRunning: false), "said No");
            Check.True(!AddOn.MayAdd(UpdateResult.UpToDate, gameRunning: true), "game running");
            foreach (var r in new[] { UpdateResult.UpToDate, UpdateResult.Updated })
                Check.True(AddOn.MayAdd(r, gameRunning: false), r.ToString());
            foreach (var r in new[] { UpdateResult.Unavailable, UpdateResult.Refused })
                Check.True(!AddOn.MayAdd(r, gameRunning: false), r + ": the mod was not confirmed current");
        }

        [Test]
        public static void AddOn_IsNotReportedAsAStrangeProgram()
        {
            foreach (var f in new[] { "Mods/FloatingPot.dll", "Mods/FloatingPot.dll.old", "Mods/FloatingPot.dll.new" })
                Check.True(GameManifest.Ignored(f), f);
            Check.True(!GameManifest.Ignored("Mods/FloatingPotX.dll"), "only the add-on's own names");
        }
    }
}

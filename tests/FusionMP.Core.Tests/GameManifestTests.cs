using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FusionMP.Core.Update;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        sealed class GameDir : IDisposable
        {
            public readonly RSA Key = RSA.Create(2048);
            public readonly string Root = Path.Combine(Path.GetTempPath(), "fmp-game-" + Guid.NewGuid().ToString("N"));
            public string PublicPem => new string(PemEncoding.Write("PUBLIC KEY", Key.ExportSubjectPublicKeyInfo()));
            public GameDir() { Directory.CreateDirectory(Root); }
            public void Put(string rel, string text) { var p = Path.Combine(Root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            public byte[] Manifest(RSA? signer = null) => GameManifest.Make(Root, signer ?? Key);
            public void Dispose() { Key.Dispose(); try { Directory.Delete(Root, true); } catch { } }
        }

        static GameDir Game()
        {
            var g = new GameDir();
            g.Put("PlantsVsZombiesRH.exe", "exe"); g.Put("GameAssembly.dll", "ga"); g.Put("PlantsVsZombiesRH_Data/level0", "data");
            g.Put("Mods/PvZFusionPlus.dll", "fusion+"); g.Put("Mods/FusionMP.dll", "mod");
            g.Put("UserData/save.json", "mine"); g.Put("MelonLoader/Latest.log", "log");
            return g;
        }

        [Test]
        public static void GameManifest_UntouchedGame_IsClean()
        {
            using var g = Game();
            var m = GameManifest.Read(g.Manifest(), g.PublicPem);
            Check.True(m != null, "signed list reads");
            var r = m!.Check(g.Root);
            Check.True(r.Clean && r.Checked == 4, "four game files, all fine: " + r.Checked);
            Check.True(!m.Files.ContainsKey("UserData/save.json") && !m.Files.ContainsKey("Mods/FusionMP.dll") && !m.Files.ContainsKey("MelonLoader/Latest.log"), "saves, logs and the updating mod are not listed");
        }

        [Test]
        public static void GameManifest_SignedSecondVersionOfAFileIsAccepted()
        {
            using var g = Game();
            string other = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("data v2")));
            var also = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["PlantsVsZombiesRH_Data/level0"] = other };
            var m = GameManifest.Read(GameManifest.Make(g.Root, g.Key, also), g.PublicPem);
            Check.True(m != null && m.Check(g.Root).Clean, "the first version passes");
            g.Put("PlantsVsZombiesRH_Data/level0", "data v2");
            Check.True(m!.Check(g.Root).Clean, "the second, signed version passes");
            g.Put("PlantsVsZombiesRH_Data/level0", "data v3");
            Check.Equal("PlantsVsZombiesRH_Data/level0", string.Join(",", m.Check(g.Root).Changed));
            // A second version the owner did not sign makes the whole list untrusted.
            var json = Encoding.UTF8.GetString(GameManifest.Make(g.Root, g.Key, also)).Replace(other, new string('A', 64));
            Check.True(GameManifest.Read(Encoding.UTF8.GetBytes(json), g.PublicPem) == null, "tampered second version refused");
            // The main list is unchanged by the second versions (older launchers read only that part).
            Check.True(GameManifest.Read(GameManifest.Make(g.Root, g.Key, also), g.PublicPem)!.Files.Count == 4, "files unchanged");
        }

        [Test]
        public static void GameManifest_ChangedMissingAndUnknownProgramsAreFound()
        {
            using var g = Game();
            var m = GameManifest.Read(g.Manifest(), g.PublicPem)!;
            g.Put("GameAssembly.dll", "TAMPERED");
            File.Delete(Path.Combine(g.Root, "PlantsVsZombiesRH.exe"));
            g.Put("Mods/unknown.dll", "who knows"); g.Put("UserData/notes.dll", "ignored area"); g.Put("PlantsVsZombiesRH_Data/new.txt", "just data");
            var r = m.Check(g.Root);
            Check.Equal("GameAssembly.dll", string.Join(",", r.Changed));
            Check.Equal("PlantsVsZombiesRH.exe", string.Join(",", r.Missing));
            Check.Equal("Mods/unknown.dll", string.Join(",", r.Unknown));
            Check.True(!r.Clean && !r.Safe, "not safe to play");
        }

        [Test]
        public static void GameManifest_ExtraProgramsAlone_OnlyWarn()
        {
            using var g = Game();
            var m = GameManifest.Read(g.Manifest(), g.PublicPem)!;
            g.Put("Mods/OtherMod.dll", "another mod");
            var r = m.Check(g.Root);
            Check.True(r.Safe && !r.Clean && r.Unknown.Count == 1, "the originals are intact; one program is not ours");
        }

        [Test]
        public static void GameManifest_WrongKeyOrEditedList_IsRefused()
        {
            using var g = Game();
            using var other = RSA.Create(2048);
            Check.True(GameManifest.Read(g.Manifest(other), g.PublicPem) == null, "signed with someone else's key");
            string json = Encoding.UTF8.GetString(g.Manifest());
            Check.True(GameManifest.Read(Encoding.UTF8.GetBytes(json.Replace("GameAssembly.dll", "Sneaky.dll")), g.PublicPem) == null, "an entry renamed");
            Check.True(GameManifest.Read(Encoding.UTF8.GetBytes("{}"), g.PublicPem) == null, "nonsense");
        }

        [Test]
        public static void GameManifest_PathsThatLeaveTheFolder_AreRefused()
        {
            using var g = Game();
            var files = new SortedDictionary<string, string> { ["../evil.dll"] = new string('A', 64) };
            var sig = g.Key.SignData(GameManifest.Signed(files), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            string json = $"{{\"files\":{{\"../evil.dll\":\"{new string('A', 64)}\"}},\"signature\":\"{Convert.ToBase64String(sig)}\"}}";
            Check.True(GameManifest.Read(Encoding.UTF8.GetBytes(json), g.PublicPem) == null, "no way out of the game folder");
        }
    }
}

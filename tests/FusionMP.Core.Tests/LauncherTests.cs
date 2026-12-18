using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using FusionMP.Core.Launch;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        sealed class Temp : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "fmp-lch-" + Guid.NewGuid().ToString("N"));
            public Temp() => Directory.CreateDirectory(Root);
            public string In(string p) => Path.Combine(Root, p);
            public string Zip(params string[] entries)
            {
                string z = In(Guid.NewGuid().ToString("N") + ".zip");
                using var a = ZipFile.Open(z, ZipArchiveMode.Create);
                foreach (var e in entries) using (var w = new StreamWriter(a.CreateEntry(e).Open())) w.Write("x");
                return z;
            }
            public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
        }

        [Test]
        public static void Launcher_InstallsAGameZip()
        {
            using var t = new Temp();
            string target = t.In("game");
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe", "Game Files/Mods/FusionMP.dll"), target) == null, "installed");
            Check.True(GameInstall.Find(target) == target && GameInstall.Find(Path.Combine(target, "Game Files")) == target, "found, from either folder");
            Check.True(GameInstall.Install(t.Zip("Pack/Game Files/PlantsVsZombiesRH.exe"), t.In("nested")) == null && GameInstall.Find(t.In("nested")) != null, "one folder deeper");
        }

        [Test]
        public static void Launcher_InstallNeedsThe42MarkerBeforeUnpacking()
        {
            using var t = new Temp();
            string target = t.In("game");
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe", "Game Files/Big.dat"), target, null, "FusionMP-4.2.txt") == "That zip is not the 4.2 co-op game.", "refused");
            Check.True(!Directory.Exists(target), "nothing written for a wrong zip");
            Check.True(GameInstall.Install(t.Zip("Pack/Game Files/PlantsVsZombiesRH.exe", "Pack/Game Files/FusionMP-4.2.txt"), target, null, "FusionMP-4.2.txt") == null, "the 4.2 zip installs");
            Check.True(GameInstall.Find(Path.Combine(target, "game files")) == target, "the folder name in any case");
        }

        [Test]
        public static void Launcher_RefusesBadInstalls()
        {
            using var t = new Temp();
            Directory.CreateDirectory(t.In("mine"));
            File.WriteAllText(t.In("mine/keep.txt"), "keep");
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe"), t.In("mine")) != null && File.ReadAllText(t.In("mine/keep.txt")) == "keep", "never into a folder with files");
            Check.True(GameInstall.Install(t.Zip("readme.txt"), t.In("a")) != null && !Directory.Exists(t.In("a")), "not a game zip");
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe", "../escaped.txt"), t.In("b")) != null && !Directory.Exists(t.In("b")) && !File.Exists(t.In("escaped.txt")), "a path outside the folder");
            Check.True(GameInstall.Find(t.In("nothing")) == null, "no game there");
            string drive = Path.GetPathRoot(t.Root)!;
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe"), drive)!.Contains("whole drive"), "not a drive root");
        }

        [Test]
        public static void Launcher_NeverDeletesOrMovesTheFolderThePlayerChose()
        {
            // A folder on the Desktop or in OneDrive is often protected: deleting or renaming it was refused (a friend's PC, 2026-12-06).
            using var t = new Temp();
            Directory.CreateDirectory(t.In("chosen"));
            var made = Directory.GetCreationTimeUtc(t.In("chosen"));
            System.Threading.Thread.Sleep(50);
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe"), t.In("chosen")) == null, "installed into the empty folder");
            Check.True(Directory.GetCreationTimeUtc(t.In("chosen")) == made, "the very same folder, not a replacement");
            Directory.CreateDirectory(t.In("kept"));
            Check.True(GameInstall.Install(t.Zip("readme.txt"), t.In("kept")) != null && Directory.Exists(t.In("kept")) && !Directory.EnumerateFileSystemEntries(t.In("kept")).Any(), "a failed install leaves the player's empty folder as it was");
            Directory.CreateDirectory(t.In("half"));
            Check.True(GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe", "Game Files/../../x.txt"), t.In("half")) != null && !Directory.EnumerateFileSystemEntries(t.In("half")).Any(), "nothing half-installed is left behind");
        }

        [Test]
        public static void Launcher_ChecksItCanWriteBeforeDownloadingAnything()
        {
            using var t = new Temp();
            Check.True(GameInstall.CheckWritable(t.In("new/folder")) == null && Directory.Exists(t.In("new/folder")) && !Directory.EnumerateFileSystemEntries(t.In("new/folder")).Any(), "writable, and the check leaves nothing");
            File.WriteAllText(t.In("afile"), "x");
            string? why = GameInstall.CheckWritable(t.In("afile/inside"));
            Check.True(why != null && why.Contains("C:" + Path.DirectorySeparatorChar + "Games"), "a folder that cannot be written says so, and suggests one that can: " + why);
        }

        [Test]
        public static void Launcher_AddsTheUpdaterOnce()
        {
            using var t = new Temp();
            GameInstall.Install(t.Zip("Game Files/PlantsVsZombiesRH.exe"), t.In("game"));
            GameInstall.AddUpdater(t.In("game"), new byte[] { 1, 2 });
            GameInstall.AddUpdater(t.In("game"), new byte[] { 3 });
            Check.True(File.ReadAllBytes(t.In("game/Game Files/Plugins/FusionMP.Updater.dll")).Length == 1, "the launcher's copy");
        }
    }
}

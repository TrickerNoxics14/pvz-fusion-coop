using System;
using System.IO;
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

using System.IO;
using FusionMP.Core.Launch;
using FusionMP.Core.Update;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void Extract_PutsFilesAndFoldersWhereTheyBelong()
        {
            using var t = new Temp();
            string dest = t.In("game");
            Check.True(GameInstall.ExtractSafe(t.Zip("a.exe", "Data/level0", "MelonLoader/net6/x.dll", "MelonLoader/"), dest) == null, "no error");
            Check.True(File.Exists(Path.Combine(dest, "a.exe")) && File.Exists(Path.Combine(dest, "Data", "level0")) && File.Exists(Path.Combine(dest, "MelonLoader", "net6", "x.dll")), "files in place");
        }

        [Test]
        public static void Extract_RefusesWayOutOfTheFolder_AndWritesNothing()
        {
            using var t = new Temp();
            string dest = t.In("game");
            foreach (var bad in new[] { "../evil.dll", "ok/../../evil.dll", "/abs.dll", "C:/abs.dll", @"a/..\..\evil.dll" })
            {
                string zip = t.Zip("fine.txt", bad);
                Check.True(GameInstall.ExtractSafe(zip, dest) != null, "refused: " + bad);
            }
            Check.True(!File.Exists(t.In("evil.dll")) && !File.Exists(Path.Combine(Path.GetPathRoot(t.Root)!, "abs.dll")), "nothing outside");
            Check.True(!Directory.Exists(dest) || Directory.GetFileSystemEntries(dest, "*", SearchOption.AllDirectories).Length == 0, "and nothing inside either: the zip is checked before anything is unpacked");
        }

        [Test]
        public static void InteropFromADownload_IsBuiltAgainOnThisPc()
        {
            using var t = new Temp();
            string root = t.In("game"), gen = Path.Combine(root, "Game Files", "MelonLoader"), dir = Path.Combine(gen, "Il2CppAssemblies");
            string cfg = Path.Combine(gen, "Dependencies", "Il2CppAssemblyGenerator", "Config.cfg");
            Check.True(GameInstall.NeedsInteropBuild(root), "none yet: built");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "Assembly-CSharp.dll"), "x");
            Check.True(!GameInstall.NeedsInteropBuild(root) && File.Exists(Path.Combine(dir, "Assembly-CSharp.dll")), "built here: kept");
            Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
            File.WriteAllText(cfg, "x");
            File.WriteAllText(Path.Combine(dir, "Il2Cppmscorlib.dll") + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Check.True(GameInstall.NeedsInteropBuild(root) && !Directory.Exists(dir) && !File.Exists(cfg), "one marked as downloaded: the set and its record go");
        }

        [Test]
        public static void GameManifest_IgnoresWhatTheGameBuildsItself()
        {
            Check.True(GameManifest.Ignored("MelonLoader/Il2CppAssemblies/Assembly-CSharp.dll") && GameManifest.Ignored("MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/x.dll")
                && GameManifest.Ignored("Plugins/FusionMP.Updater.dll") && GameManifest.Ignored("FusionMP-4.2.txt"), "generated or launcher-owned files are not listed");
            Check.True(!GameManifest.Ignored("MelonLoader/net6/MelonLoader.dll") && !GameManifest.Ignored("GameAssembly.dll") && !GameManifest.Ignored("MelonLoader/Dependencies/CompatibilityLayers/x.dll")
                && !GameManifest.Ignored("Plugins/FusionMP.Updater.dll2.dll") && !GameManifest.Ignored("Mods/evil.log.dll"), "the originals are (and look-alikes are not)");
        }
    }
}

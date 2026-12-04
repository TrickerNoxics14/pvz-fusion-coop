using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class SaveBackupTests
    {
        static string Temp()
        {
            var d = Path.Combine(Path.GetTempPath(), "fmp-backup-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        static string MakeSave()
        {
            var s = Temp();
            File.WriteAllText(Path.Combine(s, "playerData.json"), "{}");
            File.WriteAllText(Path.Combine(s, "Player.log"), "log");
            File.WriteAllText(Path.Combine(s, "Player-prev.log"), "old log");
            Directory.CreateDirectory(Path.Combine(s, "Saves", "Ann"));
            File.WriteAllText(Path.Combine(s, "Saves", "Ann", "playerData.json"), "{\"a\":1}");
            return s;
        }

        [Test]
        public static void SaveBackup_CopiesEverythingButPlayerLogs()
        {
            var src = MakeSave(); var root = Temp();
            var (err, dest) = SaveBackupFiles.Run(src, root, new DateTime(2026, 12, 2, 13, 5, 9));
            Check.True(err == null, "no error: " + err);
            Check.Equal(Path.Combine(root, "20261202-130509"), dest);
            Check.True(File.Exists(Path.Combine(dest!, "playerData.json")), "top file");
            Check.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(dest!, "Saves", "Ann", "playerData.json")));
            Check.True(!File.Exists(Path.Combine(dest!, "Player.log")) && !File.Exists(Path.Combine(dest!, "Player-prev.log")), "logs skipped");
            Check.True(File.Exists(Path.Combine(src, "playerData.json")), "source untouched");
        }

        [Test]
        public static void SaveBackup_KeepsNewestTen_OnlyItsOwnFolders()
        {
            var src = MakeSave(); var root = Temp();
            for (int i = 0; i < 12; i++) Directory.CreateDirectory(Path.Combine(root, $"20261101-0000{i:00}"));
            Directory.CreateDirectory(Path.Combine(root, "keep-me"));
            var (err, _) = SaveBackupFiles.Run(src, root, new DateTime(2026, 12, 2, 13, 5, 9));
            Check.True(err == null, "no error: " + err);
            var left = Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Check.Equal(11, left.Count);   // 10 dated + keep-me
            Check.True(left.Contains("keep-me"), "other folders untouched");
            Check.True(left.Contains("20261202-130509"), "new one kept");
            Check.True(!left.Contains("20261101-000000") && !left.Contains("20261101-000001") && !left.Contains("20261101-000002"), "three oldest removed");
        }

        [Test]
        public static void SaveBackup_SameSecondTwice_DoesNotOverwrite()
        {
            var src = MakeSave(); var root = Temp();
            var t = new DateTime(2026, 12, 2, 13, 5, 9);
            var (_, a) = SaveBackupFiles.Run(src, root, t);
            var (err, b) = SaveBackupFiles.Run(src, root, t);
            Check.True(err == null, "no error: " + err);
            Check.True(a != b, "second backup in its own folder");
        }

        [Test]
        public static void SaveBackup_NoSaveFolder_IsNotAnError()
        {
            var root = Temp();
            var (err, dest) = SaveBackupFiles.Run(Path.Combine(root, "missing"), root, DateTime.Now);
            Check.True(err == null && dest == null, "nothing to back up");
        }

        [Test]
        public static void SaveBackup_UnreadableFile_ReportsError()
        {
            var src = MakeSave(); var root = Temp();
            var locked = Path.Combine(src, "playerData.json");
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var (err, _) = SaveBackupFiles.Run(src, root, DateTime.Now);
                Check.True(err != null && err.Contains("playerData.json"), "error names the file: " + err);
            }
        }

        [Test]
        public static void UserText_Exact_SaveSafety()
        {
            Check.Equal("Couldn't back up your save, so multiplayer did not start.", UserText.BackupFailed);
            Check.Equal("Can't start: these parts of the game could not be hooked: A, B.", UserText.PatchesMissing("A, B"));
        }
    }
}

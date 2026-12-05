using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static string Save(int current, int doneUpTo, int coins = 7, int round = 1)
            => "{\"advLevel\":" + current + ",\"advZhouMu\":" + round + ",\"theMoneyCount\":" + coins + ",\"advLevelCompleted\":["
                + string.Join(",", Enumerable.Range(0, 128).Select(i => i >= 1 && i <= doneUpTo ? "true" : "false")) + "],\"config\":{\"a\":[1,2]}}";

        [Test]
        public static void SaveCheck_OnlyTheThreeValues_Ok()
            => Check.True(SaveCheck.Compare(Save(3, 2), Save(6, 5), P(1, 6, R(1, 5))) == null, "exactly what was wanted");

        [Test]
        public static void SaveCheck_NamesWhatIsWrong()
        {
            var want = P(1, 6, R(1, 5));
            Check.Equal("theMoneyCount", SaveCheck.Compare(Save(3, 2), Save(6, 5, coins: 8), want)!);
            Check.Equal("advLevelCompleted", SaveCheck.Compare(Save(3, 2), Save(6, 4), want)!);
            Check.Equal("advLevel", SaveCheck.Compare(Save(3, 2), Save(5, 5), want)!);
            Check.Equal("unreadable", SaveCheck.Compare(Save(3, 2), Save(6, 5).Substring(0, 20), want)!);
        }

        [Test]
        public static void Pending_BrokenFileIsRestored_GoodFileStays()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fusionmp-pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string save = Path.Combine(dir, "playerData.json"), backup = Path.Combine(dir, "backup.json");
                var want = P(1, 6, R(1, 5));
                File.WriteAllText(backup, Save(3, 2));

                File.WriteAllText(save, "{\"adv");   // killed in the middle of the game's write
                PendingMarker.Write(dir, save, backup, want);
                Check.True(PendingMarker.Recover(dir)!.StartsWith("restored"), "restored");
                Check.Equal(Save(3, 2), File.ReadAllText(save));
                Check.True(PendingMarker.Recover(dir) == null, "marker gone");

                File.WriteAllText(save, Save(6, 5));   // killed after a complete write
                PendingMarker.Write(dir, save, backup, want);
                Check.True(PendingMarker.Recover(dir)!.StartsWith("kept"), "kept");
                Check.Equal(Save(6, 5), File.ReadAllText(save));

                // Played on since (coins, a level more): a readable save is never replaced by the older backup.
                File.WriteAllText(save, Save(9, 8, coins: 500));
                PendingMarker.Write(dir, save, backup, want);
                Check.True(PendingMarker.Recover(dir)!.StartsWith("kept"), "played on: kept");
                Check.Equal(Save(9, 8, coins: 500), File.ReadAllText(save));

                // An unchanged file needs no copy back, even when it cannot be written.
                File.WriteAllText(save, Save(3, 2));
                File.SetAttributes(save, FileAttributes.ReadOnly);
                try { Check.True(SaveCheck.PutBack(backup, save), "already the old save"); }
                finally { File.SetAttributes(save, FileAttributes.Normal); }
                File.WriteAllText(save, "broken");
                Check.True(SaveCheck.PutBack(backup, save), "copied back");
                Check.Equal(Save(3, 2), File.ReadAllText(save));

                File.WriteAllText(save, Save(3, 2));   // killed before the write
                PendingMarker.Write(dir, save, backup, want);
                Check.True(PendingMarker.Recover(dir)!.StartsWith("kept"), "unchanged file kept");
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Tests
{
    public static class CrashWatchTests
    {
        static string Temp()
        {
            var d = Path.Combine(Path.GetTempPath(), "fmp-crash-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        [Test]
        public static void CrashWatch_ACleanExit_LeavesNothingBehind()
        {
            var dir = Temp();
            var w = new CrashWatch(dir, 1, _ => false);
            Check.True(w.Previous() == null, "first run");
            w.Beat("level 0-32 InGame");
            w.CleanExit();
            Check.True(new CrashWatch(dir, 1, _ => false).Previous() == null, "closed properly");
        }

        [Test]
        public static void CrashWatch_NoCleanExit_TellsWhatWasHappening()
        {
            var dir = Temp();
            var w = new CrashWatch(dir, 1, _ => false);
            w.Beat("old");
            w.Beat("level 0-32 InGame");
            var left = new CrashWatch(dir, 1, _ => false).Previous();
            Check.True(left != null && left.Status == "level 0-32 InGame", "the last beat");
        }

        [Test]
        public static void CrashWatch_AnotherRunningGame_IsNotACrash()
        {
            var dir = Temp();
            var first = new CrashWatch(dir, 10, _ => true);
            first.Beat("first");
            var second = new CrashWatch(dir, 20, pid => pid == 10);
            Check.True(second.Previous() == null, "the other game is still running");
            second.Beat("second");
            second.CleanExit();
            var later = new CrashWatch(dir, 30, _ => false);
            Check.Equal("first", later.Previous()!.Status);   // the first one's own file survived the second
            Check.True(later.Previous() == null, "told once");
        }

        [Test]
        public static void CrashWatch_Report_KeepsTheEndOfEachFileAndOnlyThreeReports()
        {
            var dir = Temp();
            var big = Path.Combine(dir, "big.log");
            File.WriteAllText(big, new string('a', 5000) + "THE END");
            var w = new CrashWatch(dir, 1, _ => false);
            var reports = Path.Combine(dir, "reports");
            string last = "";
            for (int i = 0; i < 5; i++)
                last = w.SaveReport(reports, "status line", new[] { (big, "mod.log"), (Path.Combine(dir, "missing.log"), "none.log") },
                    new DateTime(2026, 12, 5, 1, 0, i), keep: 3, tailBytes: 100);
            var copy = File.ReadAllText(Path.Combine(last, "mod.log"));
            Check.True(copy.EndsWith("THE END") && copy.Length == 100, "the tail only");
            Check.Equal("status line", File.ReadAllText(Path.Combine(last, "status.txt")));
            Check.True(!File.Exists(Path.Combine(last, "none.log")), "a missing file is skipped");
            Check.Equal(3, Directory.GetDirectories(reports).Length);
            Check.True(Directory.Exists(last), "the newest is kept");
        }

        [Test]
        public static void StallWatch_ReportsAFreezeOnce_AndItsEnd()
        {
            var s = new StallWatch(10_000);
            Check.True(s.Beat(0) == null, "start");
            Check.True(!s.Check(9_000), "not yet");
            Check.True(s.Check(11_000), "frozen");
            Check.True(!s.Check(20_000), "only once");
            Check.Equal(25_000L, s.Beat(25_000)!.Value);
            Check.True(s.Beat(25_100) == null && !s.Check(30_000), "running again");
        }
    }
}

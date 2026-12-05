using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Tests
{
    public static class LogCleanTests
    {
        [Test]
        public static void LogRetention_Clean_RemovesOnlyOldSessionLogs()
        {
            var dir = Path.Combine(Path.GetTempPath(), "fmp-clean-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var now = new DateTime(2026, 12, 5);
            void Make(string name, int daysOld)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllText(p, "x");
                File.SetLastWriteTime(p, now.AddDays(-daysOld));
            }
            for (int i = 0; i < 6; i++) Make($"new{i}.log", 0);
            Make("old.log", 30); Make("old.jsonl", 30); Make("incident_a_b.log", 30); Make("notes.txt", 30);
            Check.Equal(2, LogRetention.Clean(dir, now));
            Check.True(!File.Exists(Path.Combine(dir, "old.log")) && !File.Exists(Path.Combine(dir, "old.jsonl")), "old session logs gone");
            Check.True(File.Exists(Path.Combine(dir, "incident_a_b.log")) && File.Exists(Path.Combine(dir, "notes.txt")), "incidents and other files stay");
        }
    }
}

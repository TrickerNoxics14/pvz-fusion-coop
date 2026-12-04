using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Tests
{
    /// <summary>Incident files, the instance tag, renames and the error throttle.</summary>
    public static class LogIncidentTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 2, 14, 0, 0);

        sealed class Dir : IDisposable
        {
            public readonly string Path_ = Path.Combine(Path.GetTempPath(), "fmp_inc_" + Guid.NewGuid().ToString("N"));
            public readonly MpLog Log = new MpLog();
            public DateTime Now = T0;

            public Dir(string player = "Player", LogLevel level = LogLevel.Debug)
                => Log.Configure(Path_, player, level, () => Now, () => -1, () => 0, () => 0);

            public string[] Incidents() => Directory.GetFiles(Path_, "incident_*.log").OrderBy(f => f).ToArray();
            public int Count(string text) => Log.SnapshotRing().Count(e => e.Message.Contains(text));

            public void Dispose()
            {
                Log.Dispose();
                try { Directory.Delete(Path_, true); } catch { }
            }
        }

        [Test]
        public static void Log_ErrorEntry_DumpsOneIncident_FloodIsThrottled()
        {
            using var d = new Dir();
            d.Log.Debug(LogCat.NET, "detail-before-the-error");
            for (int i = 0; i < 500; i++) d.Log.Error(LogCat.ERROR, "boom " + i);
            Check.Equal(1, d.Incidents().Length, "one file for a burst");
            string text = File.ReadAllText(d.Incidents()[0]);
            Check.True(text.Contains("detail-before-the-error") && text.Contains("[error] boom 0"), "history and reason");
            Check.True(text.Contains("instance=" + d.Log.Instance), "says which instance");
            Check.Equal(1, d.Count("limit hit (incident files)"), "the limit is logged once");

            d.Now = T0.AddSeconds(11);
            d.Log.Error(LogCat.ERROR, "later");
            Check.Equal(2, d.Incidents().Length, "another after the interval");
            Check.True(File.ReadAllText(d.Incidents()[1]).Contains("499 earlier 'error' incidents were not dumped"), "counts the skipped ones");
        }

        [Test]
        public static void Log_IncidentCaps_PerKindAndPerRun()
        {
            using var d = new Dir();
            for (int i = 0; i < 30; i++) { d.Now = d.Now.AddSeconds(11); d.Log.Incident("a", "x"); }
            Check.Equal(15, d.Incidents().Length, "per kind");
            foreach (var kind in new[] { "b", "c" })
                for (int i = 0; i < 30; i++) { d.Now = d.Now.AddSeconds(11); d.Log.Incident(kind, "x"); }
            Check.Equal(40, d.Incidents().Length, "per run");
        }

        [Test]
        public static void Log_IncidentKinds_HaveSeparateBudgets_SameMillisecondKeepsBoth()
        {
            using var d = new Dir();
            string a = d.Log.Incident("stranger", "garbage");
            string b = d.Log.Incident("peer-lost", "player 1");
            Check.True(a.Length > 0 && b.Length > 0 && a != b, "both written to their own file: " + a + " / " + b);
            Check.Equal("", d.Log.Incident("peer-lost", "again"));
            Check.Equal(2, d.Incidents().Length);
        }

        [Test]
        public static void Log_Unconfigured_NoIncidentFiles()
        {
            var log = new MpLog();
            log.Error(LogCat.ERROR, "nowhere to write");
            Check.Equal("", log.Incident("peer-lost", "x"));
        }

        static string[] SharedLines(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(fs);
            return r.ReadToEnd().Split(new[] { (char)13, (char)10 }, StringSplitOptions.RemoveEmptyEntries);
        }

        static List<JsonElement> Jsonl(string dir)
            => Directory.GetFiles(dir, "*.jsonl").SelectMany(SharedLines)
                .Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

        [Test]
        public static void Log_Rename_IsLogged_AndTheTagStays()
        {
            using var a = new Dir("Player");
            using var b = new Dir("Player");
            a.Log.Info(LogCat.NET, "before");
            a.Log.SetPlayer("Alice");
            a.Log.SetPlayer("Alice"); // unchanged: no second line
            a.Log.Info(LogCat.NET, "after");
            a.Log.SetSession("S1");
            a.Log.Info(LogCat.NET, "in-session");
            a.Log.Flush();
            Check.Equal("Alice", a.Log.Player);
            Check.Equal(1, a.Count("player renamed: \"Player\" -> \"Alice\""));
            Check.Equal(1, Directory.GetFiles(a.Path_, "S1_Alice_*.jsonl").Length, "the session file carries the new name");
            var lines = Jsonl(a.Path_);
            Check.True(lines.All(l => l.GetProperty("i").GetString() == a.Log.Instance), "every line has the tag");
            Check.Equal("Player", lines.Single(l => l.GetProperty("msg").GetString() == "before").GetProperty("p").GetString());
            Check.Equal("Alice", lines.Single(l => l.GetProperty("msg").GetString() == "after").GetProperty("p").GetString());
            // one process, one tag: two logs in this test process share it; another game process gets its own
            Check.Equal(a.Log.Instance, b.Log.Instance);
            Check.Equal(6, a.Log.Instance.Length);
        }

        [Test]
        public static void Log_HostileNames_StillGiveAFile()
        {
            using var d = new Dir("a\u0000b|c" + new string('x', 30_000));
            d.Log.Info(LogCat.NET, "x");
            d.Log.SetSession("S\u0000/..\\" + new string('y', 5000));
            d.Log.Info(LogCat.NET, "y");
            d.Log.Flush();
            Check.True(d.Log.FileLoggingHealthy, "files still open: " + d.Log.LastIoError);
            Check.True(Directory.GetFiles(d.Path_, "*.jsonl").All(f => Path.GetFileName(f).Length < 140), "short names");
        }

        [Test]
        public static void Throttle_DifferentErrorsOfOneType_AreBothReported()
        {
            var t = new ErrorThrottle(() => 0);
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", new InvalidOperationException("NullReference in Board.Update"), out _));
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", new InvalidOperationException("NullReference in Zombie.Die"), out _));
            Check.Equal(ErrorThrottle.Kind.Suppress, t.Report("A", new InvalidOperationException("NullReference in Zombie.Die"), out _));
            // only the numbers differ: the same error
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", new InvalidOperationException("index 5 of 7"), out _));
            Check.Equal(ErrorThrottle.Kind.Suppress, t.Report("A", new InvalidOperationException("index 12 of 900"), out _));
        }

        [Test]
        public static void Throttle_ManyVariants_AreCountedTogether()
        {
            var t = new ErrorThrottle(() => 0);
            int first = 0, grouped = 0;
            for (int i = 0; i < 500; i++)
            {
                var msg = new string((char)('a' + i % 26), 1 + i / 26);
                var kind = t.Report("A", new InvalidOperationException(msg), out _, out bool g);
                if (kind == ErrorThrottle.Kind.First) first++;
                if (g && kind == ErrorThrottle.Kind.First) grouped++;
            }
            Check.Equal(ErrorThrottle.MaxVariants + 1, first, "full reports");
            Check.Equal(1, grouped, "one of them says the rest are grouped");
        }

        [Test]
        public static void Throttle_Line_SummaryNamesTheError()
        {
            long now = 0;
            var t = new ErrorThrottle(() => now);
            var ex = new InvalidOperationException("first line\nsecond line");
            Check.True(t.Line("Net.Tick", ex)!.StartsWith("Net.Tick failed: System.InvalidOperationException"), "full");
            Check.True(t.Line("Net.Tick", ex) == null, "suppressed");
            now = 10_000;
            Check.Equal("Net.Tick: InvalidOperationException repeated 2 times: first line", t.Line("Net.Tick", ex));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Tests
{
    public static class LogTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 2, 14, 3, 7, 123);

        static string TempDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "fmp_log_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        static MpLog Make(string dir, string player = "Kai", LogLevel level = LogLevel.Info,
            Func<DateTime>? now = null, Func<double>? ht = null)
        {
            var log = new MpLog();
            log.Configure(dir, player, level, now ?? (() => T0), ht ?? (() => 12345.6), () => 42, () => 7);
            return log;
        }

        // Runs body with a fresh temp dir; always disposes the log and deletes the dir.
        static void With(Action<string, Func<MpLog>> body, string player = "Kai", LogLevel level = LogLevel.Info)
        {
            var dir = TempDir();
            MpLog? log = null;
            try { body(dir, () => log = Make(dir, player, level)); }
            finally
            {
                try { log?.Dispose(); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static string[] Lines(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(fs);
            return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\r')).ToArray();
        }

        static string Only(string dir, string pattern) => Directory.GetFiles(dir, pattern).Single();

        [Test]
        public static void Log_TextLine_ExactFormat() => With((dir, mk) =>
        {
            var log = mk();
            log.Info(LogCat.NET, "hello");
            log.Flush();
            var lines = Lines(Only(dir, "nosession_Kai_*.log"));
            Check.Equal("2026-12-02 14:03:07.123 | ht=12345.6 | f=42 | t=7 | NET     | Info  | hello", lines[0]);
        });

        [Test]
        public static void Log_Jsonl_HasAllKeysInOrder() => With((dir, mk) =>
        {
            var log = mk();
            log.Info(LogCat.NET, "hello", new { x = 5 });
            log.Flush();
            var line = Lines(Only(dir, "nosession_Kai_*.jsonl"))[0];
            using var doc = JsonDocument.Parse(line);
            var keys = string.Join(",", doc.RootElement.EnumerateObject().Select(p => p.Name));
            Check.Equal("t,ht,f,tick,sid,p,i,cat,lvl,msg,data", keys);
            Check.Equal(log.Instance, doc.RootElement.GetProperty("i").GetString());
            Check.Equal(5, doc.RootElement.GetProperty("data").GetProperty("x").GetInt32());
            log.Info(LogCat.NET, "nodata");
            log.Flush();
            var l2 = Lines(Only(dir, "nosession_Kai_*.jsonl"))[1];
            using var d2 = JsonDocument.Parse(l2);
            Check.True(!d2.RootElement.TryGetProperty("data", out _), "data omitted when null");
        });

        [Test]
        public static void Log_FileLevel_FiltersFilesNotRing() => With((dir, mk) =>
        {
            var log = mk();
            log.Debug(LogCat.STATE, "secret-debug");
            log.Info(LogCat.STATE, "visible");
            log.Flush();
            var text = string.Join("\n", Lines(Only(dir, "nosession_Kai_*.log")));
            Check.True(!text.Contains("secret-debug"), "debug must not be in file");
            Check.True(text.Contains("visible"), "info in file");
            var inc = log.DumpIncident("why");
            var incText = File.ReadAllText(inc);
            Check.True(incText.Contains("secret-debug"), "debug in incident");
            Check.True(incText.Contains("why"), "reason in incident");
            Check.True(Path.GetFileName(inc).StartsWith("incident_nosession_Kai_"), "incident name");
        });

        [Test]
        public static void Log_SetSession_OpensNewFiles() => With((dir, mk) =>
        {
            var log = mk();
            log.Info(LogCat.NET, "before");
            log.SetSession("S1");
            log.Info(LogCat.NET, "after");
            log.Flush();
            var s1 = Only(dir, "S1_Kai_*.log");
            Check.True(Path.GetFileName(s1).StartsWith("S1_Kai_"), "name");
            var none = Only(dir, "nosession_Kai_*.log");
            Check.True(string.Join(" ", Lines(s1)).Contains("after"), "after in S1");
            Check.True(!string.Join(" ", Lines(s1)).Contains("before"), "before not in S1");
            Check.True(!string.Join(" ", Lines(none)).Contains("after"), "after not in nosession");
            Check.True(string.Join(" ", Lines(none)).Contains("before"), "before in nosession");
        });

        [Test]
        public static void Log_PlayerNameFileSafe() => With((dir, mk) =>
        {
            var log = mk();
            log.Info(LogCat.NET, "x");
            log.Flush();
            var f = Directory.GetFiles(dir, "*.log").Single();
            Check.True(Path.GetFileName(f).Contains("a_b_c"), "file safe: " + Path.GetFileName(f));
        }, player: "a/b c");

        [Test]
        public static void Ring_EvictsOlderThanWindow()
        {
            var ring = new RingBuffer(TimeSpan.FromSeconds(30));
            LogEntry E(int s) => new LogEntry(T0.AddSeconds(s), s, s, 0, LogCat.NET, LogLevel.Info, "m" + s, null);
            ring.Add(E(0)); ring.Add(E(10)); ring.Add(E(31));
            var snap = ring.Snapshot();
            Check.Equal(2, snap.Count);
            Check.Equal(10.0, snap[0].HostTimeMs);
            Check.Equal(31.0, snap[1].HostTimeMs);
        }

        [Test]
        public static void Log_ThreadSafe_NoLostLines() => With((dir, mk) =>
        {
            var log = mk();
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int n = 0; n < 1000; n++) log.Info(LogCat.NET, "t" + i + "-" + n);
            })).ToArray();
            Task.WaitAll(tasks);
            log.Flush();
            Check.Equal(8000, Lines(Only(dir, "nosession_Kai_*.log")).Length);
        });

        [Test]
        public static void Log_ThreadSafe_SetSessionDuringWrites() => With((dir, mk) =>
        {
            var log = mk();
            int done = 0;
            var writers = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int n = 0; n < 1000; n++) log.Info(LogCat.NET, "t" + i + "-" + n);
                Interlocked.Increment(ref done);
            })).ToArray();
            var switcher = Task.Run(() =>
            {
                int k = 0;
                while (Volatile.Read(ref done) < 8) log.SetSession("S" + (k++ % 3));
            });
            Task.WaitAll(writers);
            switcher.Wait();
            log.Flush();
            int total = Directory.GetFiles(dir, "*.log").Sum(f => Lines(f).Length);
            Check.Equal(8000, total, "lines across all session files");
        });

        [Test]
        public static void Log_WarnAndError_FlushImmediately() => With((dir, mk) =>
        {
            var log = mk();
            log.Warn(LogCat.NET, "warn-now");
            log.Error(LogCat.ERROR, "error-now");
            var text = string.Join("\n", Lines(Only(dir, "nosession_Kai_*.log")));
            Check.True(text.Contains("warn-now"), "warn flushed without Flush()");
            Check.True(text.Contains("error-now"), "error flushed without Flush()");
            var j = string.Join("\n", Lines(Only(dir, "nosession_Kai_*.jsonl")));
            Check.True(j.Contains("warn-now"), "warn in jsonl");
        });

        [Test]
        public static void Log_InvariantCulture_ArSa()
        {
            var old = CultureInfo.CurrentCulture;
            var dir = TempDir();
            MpLog? log = null;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
                log = Make(dir);
                log.Info(LogCat.NET, "hello");
                log.Flush();
                var f = Only(dir, "nosession_Kai_*.log");
                Check.Equal("2026-12-02 14:03:07.123 | ht=12345.6 | f=42 | t=7 | NET     | Info  | hello", Lines(f)[0]);
                Check.Equal("nosession_Kai_20261202-140307.log", Path.GetFileName(f));
                var inc = log.DumpIncident("r");
                Check.Equal("incident_nosession_Kai_20261202-140307-123.log", Path.GetFileName(inc));
            }
            finally
            {
                CultureInfo.CurrentCulture = old;
                try { log?.Dispose(); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Test]
        public static void Log_UnwritableDir_DoesNotThrow_RingWorks()
        {
            var dir = TempDir();
            try
            {
                var blocker = Path.Combine(dir, "blocker");
                File.WriteAllText(blocker, "x"); // a file where a directory is needed
                var log = Make(Path.Combine(blocker, "sub"));
                Check.True(!log.FileLoggingHealthy, "unhealthy after failed open");
                Check.True(log.LastIoError != null, "LastIoError set");
                log.Info(LogCat.NET, "still-works");
                log.Warn(LogCat.NET, "warn");
                log.SetSession("S1");
                log.Flush();
                var inc = log.DumpIncident("x"); // dumps into bad dir: must not throw
                Check.Equal("", inc, "incident path on failure");
                Check.True(!log.FileLoggingHealthy, "still unhealthy");
                var text = string.Join("\n", log.SnapshotRing().Select(e => e.Message));
                Check.True(text.Contains("still-works"), "ring has entries");
                Check.True(text.Contains("log IO failure"), "ring has ERROR entry");
                log.Dispose();
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Test]
        public static void Log_ThrowingProviderAndUnserializableData_DoNotThrow() => With((dir, mk) =>
        {
            var log = new MpLog();
            log.Configure(dir, "Kai", LogLevel.Info,
                () => throw new InvalidOperationException("now"),
                () => throw new InvalidOperationException("ht"),
                () => throw new InvalidOperationException("f"),
                () => throw new InvalidOperationException("t"));
            var cyc = new Cyc(); cyc.Self = cyc;
            log.Info(LogCat.NET, "boom", cyc);
            log.Flush();
            var line = Lines(Only(dir, "nosession_Kai_*.log")).Single();
            Check.True(line.Contains("ht=-1.0"), "ht placeholder: " + line);
            Check.True(line.Contains("_serializeError"), "serialize placeholder: " + line);
            var j = Lines(Only(dir, "nosession_Kai_*.jsonl")).Single();
            using var doc = JsonDocument.Parse(j);
            Check.True(doc.RootElement.GetProperty("data").TryGetProperty("_serializeError", out _), "jsonl data placeholder");
            log.Dispose();
        });

        [Test]
        public static void Log_Reopen_ThrottledByInjectedClock()
        {
            var dir = TempDir();
            MpLog? log = null;
            try
            {
                var clock = T0;
                var logDir = Path.Combine(dir, "logs");
                File.WriteAllText(logDir, "x"); // a file where the dir should be
                log = Make(logDir, now: () => clock);
                Check.True(!log.FileLoggingHealthy, "unhealthy after failed open");
                File.Delete(logDir);
                clock = T0.AddSeconds(4.9);
                log.Info(LogCat.NET, "early");
                Check.True(!log.FileLoggingHealthy, "no reopen before 5 s");
                clock = T0.AddSeconds(5.1);
                log.Info(LogCat.NET, "later");
                Check.True(log.FileLoggingHealthy, "reopened after 5 s");
                log.Flush();
                var text = string.Join(" ", Lines(Only(logDir, "nosession_Kai_*.log")));
                Check.True(text.Contains("later"), "new line in file");
                Check.True(!text.Contains("early"), "early line was not written to file");
            }
            finally
            {
                try { log?.Dispose(); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        public sealed class Cyc { public Cyc? Self { get; set; } }

    }
}

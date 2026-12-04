using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    // What the logs and incident files say when a session goes wrong.
    public static partial class SessionTests
    {
        sealed class LogDir : IDisposable
        {
            public readonly string Path_ = Path.Combine(Path.GetTempPath(), "fmp_sess_" + Guid.NewGuid().ToString("N"));
            readonly MpLog _log;

            public LogDir(MpLog log, LogLevel level = LogLevel.Debug)
            {
                _log = log;
                log.Configure(Path_, "start", level, () => DateTime.Now, () => -1, () => 0, () => 0);
            }

            public string[] Incidents() => Directory.GetFiles(Path_, "incident_*.log");
            public string Incident(string kind) => Incidents().Select(File.ReadAllText).Single(t => t.Contains("[" + kind + "]"));

            public string Files(string pattern)
            {
                _log.Flush();
                var sb = new System.Text.StringBuilder();
                foreach (var f in Directory.GetFiles(Path_, pattern))
                {
                    using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    sb.Append(new StreamReader(fs).ReadToEnd());
                }
                return sb.ToString();
            }

            public void Dispose()
            {
                _log.Dispose();
                try { Directory.Delete(Path_, true); } catch { }
            }
        }

        static LogEntry Line(MpLog log, string text) => log.SnapshotRing().First(e => e.Message.Contains(text));

        [Test]
        public static void Session_SendAndRecv_ReachTheDebugFile()
        {
            using var rig = new Rig();
            using var host = new LogDir(rig.HostLog, LogLevel.Debug);
            rig.Join("Ann");
            string text = host.Files("*.log");
            Check.True(text.Contains("recv conn=1 type=Hello seq=1 size="), "recv line in the file");
            Check.True(text.Contains("send conn=1 type=Welcome seq=1 size="), "send line in the file");
            // the two ends log the same size for the same frame, so a merged timeline can be matched up
            string Size(MpLog log, string start) => log.SnapshotRing().First(e => e.Message.StartsWith(start)).Message.Split("size=")[1];
            rig.Pump(() => Has(rig.JoinLog, "recv conn=0 type=Welcome"), "joiner logged it");
            Check.Equal(Size(rig.HostLog, "send conn=1 type=Welcome"), Size(rig.JoinLog, "recv conn=0 type=Welcome"), "frame size");
        }

        [Test]
        public static void Session_RingKeepsSendRecv_WhenTheFileLevelIsHigher()
        {
            using var rig = new Rig();
            using var host = new LogDir(rig.HostLog, LogLevel.Info);
            using var p = new RawPeer(rig);
            p.Join("Ann");
            p.Dispose();
            rig.Pump(() => host.Incidents().Length == 1, "incident for the lost player");
            Check.True(!host.Files("*.jsonl").Contains("recv conn="), "not in the Info-level file");
            string inc = host.Incident("peer-lost");
            Check.True(inc.Contains("recv conn=1 type=Hello") && inc.Contains("send conn=1 type=Welcome"), "frames in the incident");
        }

        [Test]
        public static void Session_NoByeDrop_LogsTheRealSilence_AndDumpsAnIncident()
        {
            using var rig = new Rig();
            using var host = new LogDir(rig.HostLog);
            using var p = new RawPeer(rig);
            p.Join("Quiet");
            rig.Advance(3000);            // 3 s of silence...
            p.Dispose();                  // ...then the connection dies without a Bye
            rig.Pump(() => rig.Host.Players.Count == 1, "removed");
            var line = Line(rig.HostLog, "lost connection (no Bye)");
            Check.True(line.Message.Contains(", 3.0s since last heard"), line.Message);
            Check.Equal(LogLevel.Warn, line.Level);
            Check.True(host.Incident("peer-lost").Contains("3.0s since last heard"), "incident reason");
        }

        [Test]
        public static void Session_SilentAndProtocolDrops_DumpIncidents()
        {
            using var rig = new Rig();
            using var host = new LogDir(rig.HostLog);
            using var p = new RawPeer(rig);
            p.Join("Silent");
            rig.Advance(5000);
            rig.Host.Tick();
            Check.True(Has(rig.HostLog, "silent for 5 s (5.0s since last heard)"), "silent drop");
            Check.True(host.Incident("peer-lost").Contains("silent for 5 s"), "incident");

            using var q = new RawPeer(rig);
            q.Join("Twice");
            q.Send(new Hello(Protocol.Version, Hash, Files, "Twice", ""));
            rig.Pump(() => Has(rig.HostLog, "protocol violation: unexpected Hello"), "second Hello");
            Check.True(host.Incident("protocol").Contains("unexpected Hello"), "protocol incident");
        }

        [Test]
        public static void Session_Strangers_HaveTheirOwnIncidentBudget()
        {
            using var rig = new Rig();
            using var host = new LogDir(rig.HostLog);
            for (int i = 0; i < 4; i++)
            {
                using var s = RawSocket(rig);
                s.Send(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
                Check.True(EndOfStream(s), "closed");
            }
            rig.Pump(() => Count(rig.HostLog, "drop conn=") == 4, "all dropped");
            Check.Equal(1, host.Incidents().Length, "one stranger file for the burst");
            using var p = new RawPeer(rig);
            p.Join("Ann");
            p.Dispose();
            rig.Pump(() => host.Incidents().Length == 2, "the player's incident is still written");
        }

        [Test]
        public static void Session_NormalEndings_NoIncidents_ByeLogsSilence()
        {
            using var rig = new Rig("pw");
            using var host = new LogDir(rig.HostLog);
            using var join = new LogDir(rig.JoinLog);
            var wrong = rig.NewJoiner("W", "nope");
            rig.Pump(() => wrong.State == JoinState.Refused, "refused");
            var a = rig.NewJoiner("Ann", "pw");
            var b = rig.NewJoiner("Bob", "pw");
            rig.Pump(() => rig.Host.Players.Count == 3 && a.State == JoinState.InLobby && b.State == JoinState.InLobby, "both in");
            a.Leave();
            rig.Pump(() => rig.Host.Players.Count == 2, "left");
            Check.True(Line(rig.HostLog, "left: player left").Message.Contains("s since last heard"), "Bye line has the silence");
            rig.Host.Stop("closing");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && b.State != JoinState.Lost) { b.Tick(); Thread.Sleep(2); }
            Check.True(Line(rig.JoinLog, "host said Bye: closing").Message.Contains("s since last heard"), "joiner Bye line has the silence");
            Check.Equal(0, host.Incidents().Length, "host incidents");
            Check.Equal(0, join.Incidents().Length, "joiner incidents");
        }

        [Test]
        public static void JoinSession_LostWithoutBye_LogsSilence_DumpsIncident()
        {
            long t = 1000; Func<long> clock = () => Interlocked.Read(ref t);
            var log = new MpLog();
            using var dir = new LogDir(log);
            using var host = new SilentHost(clock);
            using var a = new JoinSession("A", "", Hash, Files, clock, log);
            a.Begin("127.0.0.1", host.Server.Port);
            host.Welcome(a, () => true);
            Interlocked.Add(ref t, 2000);
            host.Server.Stop(); // abortive
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && a.State != JoinState.Lost) { a.Tick(); Thread.Sleep(2); }
            var line = Line(log, "lost connection (no Bye)");
            Check.True(line.Message.EndsWith(", 2.0s since last heard"), line.Message);
            Check.Equal(LogLevel.Warn, line.Level);
            Check.True(dir.Incident("peer-lost").Contains("lost connection (no Bye)"), "incident");
        }

        [Test]
        public static void JoinSession_NoRosterUnlessInLobby()
        {
            using var rig = new Rig("pw");
            void Empty(JoinSession j, string when)
            {
                Check.Equal(0, j.Players.Count, when + ": players");
                Check.Equal(JoinSession.NoId, j.MyId, when + ": my id");
            }
            var refused = rig.NewJoiner("R", "nope");
            Empty(refused, "connecting");
            rig.Pump(() => refused.State == JoinState.Refused, "refused");
            Empty(refused, "refused");
            var left = rig.NewJoiner("L", "pw");
            rig.Pump(() => left.State == JoinState.InLobby, "in");
            Check.True(left.Players.Count == 2 && left.MyId == 1, "roster in lobby");
            left.Leave();
            Empty(left, "after leave");
            var lost = rig.NewJoiner("S", "pw");
            rig.Pump(() => lost.State == JoinState.InLobby && rig.Host.Players.Count == 2, "in");
            rig.Host.Stop("bye");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && lost.State != JoinState.Lost) { lost.Tick(); Thread.Sleep(2); }
            Empty(lost, "after the host left");
        }

        [Test]
        public static void Session_LogsCarryTheSessionName()
        {
            using var rig = new Rig();
            using var join = new LogDir(rig.JoinLog);
            Check.Equal("Host", rig.HostLog.Player);
            var a = rig.Join("Ann Lee");
            Check.Equal("Ann_Lee", rig.JoinLog.Player);
            Check.True(Directory.GetFiles(join.Path_, a.SessionId + "_Ann_Lee_*.log").Length == 1, "session file named after the player");
            Check.True(Has(rig.JoinLog, "player renamed: \"start\" -> \"Ann_Lee\""), "rename logged");
            Check.True(Has(rig.JoinLog, "I am player 1 (instance " + rig.JoinLog.Instance + ")"), "id and tag after Welcome");
        }
    }
}

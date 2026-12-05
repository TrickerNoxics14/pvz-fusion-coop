using System;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static class LogSizeTests
    {
        static LogFile F(string name, long mb, int daysOld) => new LogFile(name, mb * 1_000_000, new DateTime(2026, 12, 5).AddDays(-daysOld));
        static readonly DateTime Now = new DateTime(2026, 12, 5);

        [Test]
        public static void LogRetention_DropsOldOnes_AndKeepsTheNewest()
        {
            var files = new[] { F("new", 1, 0), F("week", 1, 8), F("month", 1, 30) };
            Check.Equal("month,week", string.Join(",", LogRetention.ToDelete(files, Now, keepNewest: 1).OrderBy(x => x)));
            Check.Equal("", string.Join(",", LogRetention.ToDelete(files, Now, keepNewest: 3)));   // the newest few stay whatever their age
        }

        [Test]
        public static void LogRetention_KeepsTheTotalUnderTheLimit_OldestFirst()
        {
            var files = new[] { F("a", 300, 0), F("b", 150, 1), F("c", 100, 2), F("d", 10, 3) };
            Check.Equal("c,d", string.Join(",", LogRetention.ToDelete(files, Now, maxTotalBytes: 500_000_000, keepNewest: 1).OrderBy(x => x)));
        }

        [Test]
        public static void NetLog_RepeatingMessages_AreNotWrittenAtDebug()
        {
            foreach (var t in new[] { MsgType.StateBatch, MsgType.Cursors, MsgType.PacketState, MsgType.BoardState, MsgType.EntitySpawn, MsgType.Ping })
                Check.True(Connection.FrameLevel(t) == LogLevel.Trace, t.ToString());
            foreach (var t in new[] { MsgType.Hello, MsgType.Welcome, MsgType.LevelEnter, MsgType.ActionRequest, MsgType.LevelEnd })
                Check.True(Connection.FrameLevel(t) == LogLevel.Debug, t.ToString());
        }
    }
}

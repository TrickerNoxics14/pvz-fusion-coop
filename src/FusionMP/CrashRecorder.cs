using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using FusionMP.Core.Logging;
using Il2Cpp;
using UnityEngine;

namespace FusionMP
{
    /// <summary>Leaves clues for a crash: every 5 s what the game is doing and how much memory it uses goes to disk; a run
    /// that never closed gets its logs gathered into UserData\FusionMP\crash-reports at the next start; a freeze of the
    /// game's frames is noted by a second thread, which touches only plain .NET (never the game or its log).</summary>
    public static class CrashRecorder
    {
        const long EveryMs = 5000, StallMs = 15000;

        static CrashWatch? _watch;
        static readonly StallWatch _stall = new StallWatch(StallMs);
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        static long _next;
        static volatile string _status = "starting";
        static string _stallFile = "";
        static bool _quit;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        public static void Init(string gameDir)
        {
            var root = Path.Combine(gameDir, "UserData", "FusionMP");
            int id; DateTime started;
            using (var me = Process.GetCurrentProcess()) { id = me.Id; started = me.StartTime; _name = me.ProcessName; }
            _watch = new CrashWatch(root, id, Running);
            _stallFile = Path.Combine(root, "freeze-" + id + ".txt");
            var left = _watch.Previous();
            if (left != null) Report(gameDir, root, left, started);
            // Freeze notes of games that are gone: reported above, or ended normally.
            try
            {
                foreach (var f in Directory.GetFiles(root, "freeze-*.txt"))
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(f).Substring("freeze-".Length), out int other) || other == id || !Running(other)) File.Delete(f);
            }
            catch { }
            _watch.Beat("starting " + Stamp());
            var thread = new Thread(Watch) { IsBackground = true, Name = "FusionMP freeze watch" };
            thread.Start();
        }

        static string _name = "";

        static bool Running(int id)
        {
            try { using var p = Process.GetProcessById(id); return p.ProcessName == _name; }
            catch { return false; }
        }

        static void Report(string gameDir, string root, LeftBehind left, DateTime started)
        {
            string status = left.Status + Environment.NewLine + "last written " + left.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            try
            {
                foreach (var f in new DirectoryInfo(root).GetFiles("freeze-*.txt").Where(f => f.LastWriteTime >= left.At.AddSeconds(-30)))
                    status += Environment.NewLine + File.ReadAllText(f.FullName);
            }
            catch { }
            // The latest-written log from before this start that was not written after the ended run stopped.
            string Before(string dir, string pattern)
            {
                try
                {
                    return new DirectoryInfo(dir).GetFiles(pattern).Where(f => f.Name != "Latest.log" && f.CreationTime < started && f.LastWriteTime <= left.At.AddSeconds(20))
                        .OrderByDescending(f => f.LastWriteTime).Select(f => f.FullName).FirstOrDefault() ?? "";
                }
                catch { return ""; }
            }
            var mine = Before(Path.Combine(root, "logs"), "*.log");
            var melon = Before(Path.Combine(gameDir, "MelonLoader", "Logs"), "*.log");
            string player = "";
            try { player = Path.Combine(Application.persistentDataPath, "Player-prev.log"); } catch { }
            var dir = _watch!.SaveReport(Path.Combine(root, "crash-reports"), status,
                new[] { (mine, "mod.log"), (melon, "melonloader.log"), (player, "player.log") }, DateTime.Now);
            MpLog.I.Warn(LogCat.ERROR, "the last run did not close normally (" + left.Status + "); report: " + (dir.Length > 0 ? dir : "could not be written"));
        }

        static string Stamp() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>Main thread, every frame.</summary>
        public static void Frame()
        {
            if (_watch == null || _quit) return;
            long now = _clock.ElapsedMilliseconds;
            var stalled = _stall.Beat(now);
            if (stalled != null) MpLog.I.Warn(LogCat.PERF, $"the game stood still for {stalled.Value / 1000} s");
            if (now < _next) return;
            _next = now + EveryMs;
            try
            {
                using var p = Process.GetCurrentProcess();
                var pc = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };
                GlobalMemoryStatusEx(ref pc);   // Windows' own figures, current
                var level = GameAPP.board != null ? $"level {(int)GameAPP.theBoardType}-{GameAPP.theBoardLevel} {GameAPP.theGameStatus}" : "menu";
                var role = Net.Host != null ? $"host, {Net.Host.Players.Count} players" : Net.Join != null ? "friend" : "alone";
                _status = string.Format(CultureInfo.InvariantCulture, "{0} {1}, {2}, memory {3} MB (in RAM {4} MB), handles {5}, PC memory in use {6} MB of {7} MB",
                    Stamp(), level, role, p.PrivateMemorySize64 >> 20, p.WorkingSet64 >> 20, p.HandleCount, (pc.TotalPhys - pc.AvailPhys) >> 20, pc.TotalPhys >> 20);
                _watch.Beat(_status);
                if (Net.Active) { MpLog.I.Info(LogCat.PERF, "state: " + _status); MpLog.I.Flush(); }
            }
            catch (Exception ex) { _status = Stamp() + " status unavailable: " + ex.GetType().Name; _watch.Beat(_status); }
        }

        static void Watch()
        {
            while (!_quit)
            {
                Thread.Sleep(1000);
                try
                {
                    if (!_quit && _stall.Check(_clock.ElapsedMilliseconds))
                        File.AppendAllText(_stallFile, $"{Stamp()}: no frame for {StallMs / 1000} s (frozen or loading); last state: {_status}{Environment.NewLine}");
                }
                catch { }
            }
        }

        public static void CleanExit()
        {
            _quit = true;
            _watch?.CleanExit();
            try { if (_stallFile.Length > 0) File.Delete(_stallFile); } catch { }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;

namespace FusionMP.Core.Logging
{
    /// <summary>What a run that never closed left behind: what it was doing, and when it last said so.</summary>
    public sealed record LeftBehind(string Status, DateTime At);

    /// <summary>A small file that says what the game is doing, rewritten every few seconds and removed on a normal exit.
    /// If it is still there at the next start, the game crashed, froze and was closed, or was killed (owner's crash
    /// 2026-12-04 left nothing to work from). Nothing here may throw into the game.</summary>
    public sealed class CrashWatch
    {
        readonly string _dir, _marker;
        readonly Func<int, bool> _running;

        /// <param name="id">This game's process id: each running game has its own marker.</param>
        /// <param name="running">Whether a process id belongs to a game that is still running.</param>
        public CrashWatch(string dir, int id, Func<int, bool> running)
        {
            _dir = dir; _running = running;
            _marker = Path.Combine(dir, "running-" + id + ".txt");
            try { Directory.CreateDirectory(dir); } catch { }
        }

        /// <summary>The newest marker of a run that is gone without having closed. Each is reported once.</summary>
        public LeftBehind? Previous()
        {
            try
            {
                LeftBehind? newest = null;
                foreach (var file in Directory.GetFiles(_dir, "running-*.txt"))
                {
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(file).Substring("running-".Length), out int id)) continue;
                    if (!string.Equals(file, _marker, StringComparison.OrdinalIgnoreCase) && _running(id)) continue;
                    var left = new LeftBehind(File.ReadAllText(file), File.GetLastWriteTime(file));
                    if (newest == null || left.At >= newest.At) newest = left;
                    File.Delete(file);
                }
                return newest;
            }
            catch { return null; }
        }

        public void Beat(string status)
        {
            try { File.WriteAllText(_marker, status); } catch { }
        }

        public void CleanExit()
        {
            try { File.Delete(_marker); } catch { }
        }

        /// <summary>Gathers the end of each file that exists into a new dated folder, and keeps the newest few folders.</summary>
        public string SaveReport(string reportsDir, string status, (string Path, string Name)[] files, DateTime now, int keep = 3, int tailBytes = 2_000_000)
        {
            try
            {
                var dir = Path.Combine(reportsDir, "crash-" + now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "status.txt"), status, new UTF8Encoding(false));
                foreach (var (from, name) in files)
                {
                    try
                    {
                        if (!File.Exists(from)) continue;
                        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        long take = Math.Min(src.Length, tailBytes);
                        src.Seek(-take, SeekOrigin.End);
                        using var dst = File.Create(Path.Combine(dir, name));
                        src.CopyTo(dst);
                    }
                    catch { }
                }
                foreach (var old in Directory.GetDirectories(reportsDir, "crash-*").OrderByDescending(d => d, StringComparer.Ordinal).Skip(keep))
                    try { Directory.Delete(old, true); } catch { }
                return dir;
            }
            catch { return ""; }
        }
    }

    /// <summary>Notices that the game stopped running frames: a freeze, as opposed to a window that vanishes.</summary>
    public sealed class StallWatch
    {
        readonly long _thresholdMs;
        readonly object _lock = new object();
        long _last = -1;
        bool _told;

        public StallWatch(long thresholdMs) => _thresholdMs = thresholdMs;

        /// <summary>A frame ran. After a reported stall: how long it lasted, else null.</summary>
        public long? Beat(long nowMs)
        {
            lock (_lock)
            {
                long? stalled = _told ? nowMs - _last : null;
                _last = nowMs; _told = false;
                return stalled;
            }
        }

        /// <summary>From a watching thread: true once per stall.</summary>
        public bool Check(long nowMs)
        {
            lock (_lock)
            {
                if (_told || _last < 0 || nowMs - _last < _thresholdMs) return false;
                return _told = true;
            }
        }
    }
}

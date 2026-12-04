using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FusionMP.Core.Logging
{
    public sealed class MpLog : IDisposable
    {
        static MpLog? _i;
        /// <summary>Process-wide default instance. Sessions/tests may use their own instances.</summary>
        public static MpLog I { get => _i ??= new MpLog(); set => _i = value; }

        /// <summary>Longest message, and longest data object, kept for one entry.</summary>
        public const int MaxMessageChars = 8 * 1024;
        public const int MaxDataChars = 8 * 1024;

        static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
        static readonly TimeSpan RingCapReportInterval = TimeSpan.FromSeconds(10);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly string ProcessTag = Guid.NewGuid().ToString("N").Substring(0, 6);
        static readonly char[] UnsafeInFileNames = Path.GetInvalidFileNameChars()
            .Concat(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|', ' ' }).Distinct().ToArray();
        const int MaxNameChars = 48;

        readonly IncidentGate _incidents = new IncidentGate();

        readonly object _lock = new object();
        readonly RingBuffer _ring = new RingBuffer(TimeSpan.FromSeconds(30));

        string? _dir;
        string _player = "player";
        LogLevel _fileLevel = LogLevel.Info;
        Func<DateTime> _now = () => DateTime.Now;
        Func<double> _hostTimeMs = () => -1;
        Func<long> _frame = () => 0;
        Func<uint> _hostTick = () => 0;
        string _sid = "nosession";
        StreamWriter? _text;
        StreamWriter? _json;
        string? _lastIoError;
        DateTime _nextRetryAt = DateTime.MinValue;
        DateTime _nextRingReportAt = DateTime.MinValue;
        int _ringDropped;

        public event Action<LogEntry>? Written;

        /// <summary>Random tag of this game process, on every jsonl line: tells two machines apart even under one player name.</summary>
        public string Instance => ProcessTag;
        public string Player { get { lock (_lock) return _player; } }

        /// <summary>The player name changed. Later lines carry the new name; files opened from now on are named after it.</summary>
        public void SetPlayer(string name)
        {
            string safe = SafeName(string.IsNullOrWhiteSpace(name) ? "player" : name);
            string old;
            lock (_lock)
            {
                if (safe == _player) return;
                old = _player;
                _player = safe;
            }
            Write(LogCat.STATE, LogLevel.Info, $"player renamed: \"{old}\" -> \"{safe}\" (instance {Instance})");
        }

        /// <summary>
        /// A failure that matters (peer lost, protocol error, exception): writes the last 30 s to an incident file,
        /// at a limited rate. Does nothing before Configure. Returns the file path, or "" when none was written.
        /// </summary>
        public string Incident(string kind, string reason)
        {
            IncidentGate.Verdict verdict;
            int skipped;
            lock (_lock)
            {
                if (_dir == null) return "";
                verdict = _incidents.Try(kind, Now(), out skipped);
            }
            if (verdict == IncidentGate.Verdict.Refuse) return "";
            if (verdict == IncidentGate.Verdict.RefuseFirst)
            {
                Write(LogCat.ERROR, LogLevel.Warn, $"limit hit (incident files): this '{kind}' incident is not dumped (one per "
                    + $"{IncidentGate.Interval.TotalSeconds:0} s, {IncidentGate.MaxPerKind} per kind, {IncidentGate.MaxPerRun} per run)");
                return "";
            }
            string path = DumpIncident($"[{kind}] {TextLimit.OneLine(reason, 500)}"
                + (skipped > 0 ? $" ({skipped} earlier '{kind}' incidents were not dumped)" : ""));
            Write(LogCat.ERROR, LogLevel.Warn, path.Length > 0
                ? $"incident file written ({kind}): {Path.GetFileName(path)}"
                : $"incident file could not be written ({kind}): {LastIoError}");
            return path;
        }

        /// <summary>False after a file IO failure until files are reopened successfully.</summary>
        public bool FileLoggingHealthy { get { lock (_lock) return _lastIoError == null; } }
        public string? LastIoError { get { lock (_lock) return _lastIoError; } }

        public void Configure(string logDir, string playerName, LogLevel fileLevel, Func<DateTime> now,
            Func<double> hostTimeMs, Func<long> frame, Func<uint> hostTick)
        {
            lock (_lock)
            {
                CloseFiles();
                _dir = logDir;
                _player = SafeName(playerName ?? "player");
                _fileLevel = fileLevel;
                _now = now; _hostTimeMs = hostTimeMs; _frame = frame; _hostTick = hostTick;
                _sid = "nosession";
                _lastIoError = null;
                TryOpenFiles();
            }
        }

        public void SetSession(string sessionId)
        {
            lock (_lock)
            {
                CloseFiles();
                _sid = SafeName(string.IsNullOrEmpty(sessionId) ? "nosession" : sessionId);
                TryOpenFiles();
            }
        }

        public void Write(LogCat cat, LogLevel lvl, string msg, object? data = null)
        {
            LogEntry e;
            LogEntry? ringNote = null;
            msg = TextLimit.Cap(msg ?? "", MaxMessageChars);
            lock (_lock)
            {
                string? dj = null;
                if (data != null)
                {
                    try
                    {
                        dj = JsonSerializer.Serialize(data);
                        if (dj.Length > MaxDataChars)
                            dj = JsonSerializer.Serialize(new Dictionary<string, int> { ["_cutDataChars"] = dj.Length });
                    }
                    catch (Exception ex)
                    {
                        dj = JsonSerializer.Serialize(new Dictionary<string, string> { ["_serializeError"] = TextLimit.Cap(ex.Message, 300) });
                    }
                }
                e = Entry(cat, lvl, msg, dj);
                _ringDropped += _ring.Add(e);
                if (_text == null && _dir != null && _lastIoError != null && e.LocalTime >= _nextRetryAt)
                    TryOpenFiles();
                ToFiles(e);
                if (_ringDropped > 0 && e.LocalTime >= _nextRingReportAt)
                {
                    var note = Entry(LogCat.ERROR, LogLevel.Warn,
                        $"limit hit (log ring): {_ringDropped} entries younger than 30 s were dropped from memory", null);
                    _ringDropped = 0;
                    _nextRingReportAt = e.LocalTime + RingCapReportInterval;
                    _ring.Add(note);
                    ToFiles(note);
                    ringNote = note;
                }
            }
            try { Written?.Invoke(e); } catch { }
            if (ringNote != null) { try { Written?.Invoke(ringNote.Value); } catch { } }
            if (lvl >= LogLevel.Error) Incident("error", msg); // Incident logs below Error, so this cannot loop
        }

        LogEntry Entry(LogCat cat, LogLevel lvl, string msg, string? data)
            => new LogEntry(Now(), Safe(_hostTimeMs, -1.0), Safe(_frame, -1L), Safe(_hostTick, 0u), cat, lvl, msg, data);

        void ToFiles(LogEntry e)
        {
            if (e.Level < _fileLevel || _text == null || _json == null) return;
            try
            {
                _text.WriteLine(FormatText(e));
                _json.WriteLine(FormatJson(e, _sid, _player));
                if (e.Level >= LogLevel.Warn) { _text.Flush(); _json.Flush(); }
            }
            catch (Exception ex) { IoFailed("write", ex); }
        }

        public void Trace(LogCat c, string m, object? d = null) => Write(c, LogLevel.Trace, m, d);
        public void Debug(LogCat c, string m, object? d = null) => Write(c, LogLevel.Debug, m, d);
        public void Info(LogCat c, string m, object? d = null) => Write(c, LogLevel.Info, m, d);
        public void Warn(LogCat c, string m, object? d = null) => Write(c, LogLevel.Warn, m, d);
        public void Error(LogCat c, string m, object? d = null) => Write(c, LogLevel.Error, m, d);

        public void Flush()
        {
            lock (_lock)
            {
                if (_text == null || _json == null)
                {
                    if (_dir != null && _lastIoError != null && Now() >= _nextRetryAt)
                        TryOpenFiles();
                    return;
                }
                try { _text.Flush(); _json.Flush(); }
                catch (Exception ex) { IoFailed("flush", ex); }
            }
        }

        /// <summary>Writes the reason and the whole ring to an incident file, unthrottled (Incident is the throttled form).
        /// Returns the path, or "" if it could not be written.</summary>
        public string DumpIncident(string reason)
        {
            string dir, sid, player;
            DateTime now;
            lock (_lock) { dir = _dir ?? Path.GetTempPath(); sid = _sid; player = _player; now = Now(); }
            try
            {
                Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.Append("INCIDENT: ").AppendLine(reason);
                sb.Append("instance=").Append(Instance).Append(" player=").Append(player).Append(" session=").AppendLine(sid);
                foreach (var e in _ring.Snapshot()) sb.AppendLine(FormatText(e));
                string stem = Path.Combine(dir, $"incident_{sid}_{player}_{now.ToString("yyyyMMdd-HHmmss-fff", Inv)}");
                string path = stem + ".log";
                for (int n = 2; File.Exists(path); n++) path = stem + "-" + n + ".log"; // two in one millisecond
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex)
            {
                lock (_lock) RecordError("incident dump", ex);
                return "";
            }
        }

        /// <summary>Copy of the in-memory ring (last 30 s, all levels).</summary>
        public IReadOnlyList<LogEntry> SnapshotRing() => _ring.Snapshot();

        public void Dispose()
        {
            lock (_lock) CloseFiles();
        }

        // ---- internals (call under lock) ----

        DateTime Now()
        {
            try { return _now(); } catch { return DateTime.Now; }
        }

        static T Safe<T>(Func<T> f, T fallback)
        {
            try { return f(); } catch { return fallback; }
        }

        void TryOpenFiles()
        {
            _nextRetryAt = Now() + RetryInterval;
            if (_dir == null) return;
            try
            {
                Directory.CreateDirectory(_dir);
                var baseName = Path.Combine(_dir, $"{_sid}_{_player}_{Now().ToString("yyyyMMdd-HHmmss", Inv)}");
                var enc = new UTF8Encoding(false);
                var t = new StreamWriter(new FileStream(baseName + ".log", FileMode.Append, FileAccess.Write, FileShare.ReadWrite), enc) { AutoFlush = false };
                StreamWriter j;
                try { j = new StreamWriter(new FileStream(baseName + ".jsonl", FileMode.Append, FileAccess.Write, FileShare.ReadWrite), enc) { AutoFlush = false }; }
                catch { t.Dispose(); throw; }
                _text = t; _json = j;
                _lastIoError = null;
            }
            catch (Exception ex)
            {
                _text = null; _json = null;
                IoFailed("open", ex);
            }
        }

        void IoFailed(string what, Exception ex)
        {
            CloseFiles();
            _nextRetryAt = Now() + RetryInterval;
            RecordError(what, ex);
        }

        void RecordError(string what, Exception ex)
        {
            _lastIoError = $"{what}: {ex.GetType().Name}: {ex.Message}";
            _ring.Add(Entry(LogCat.ERROR, LogLevel.Error, TextLimit.Cap("log IO failure: " + _lastIoError, MaxMessageChars), null));
        }

        void CloseFiles()
        {
            try { _text?.Dispose(); } catch { }
            try { _json?.Dispose(); } catch { }
            _text = null; _json = null;
        }

        // Names end up in file names, and some of them come from another machine.
        static string SafeName(string s)
        {
            if (s.Length > MaxNameChars)
                s = s.Substring(0, char.IsHighSurrogate(s[MaxNameChars - 1]) ? MaxNameChars - 1 : MaxNameChars);
            var sb = new StringBuilder(s);
            for (int i = 0; i < sb.Length; i++)
                if (char.IsControl(sb[i]) || Array.IndexOf(UnsafeInFileNames, sb[i]) >= 0) sb[i] = '_';
            return sb.ToString();
        }

        static string FormatText(LogEntry e)
        {
            var sb = new StringBuilder(128);
            sb.Append(e.LocalTime.ToString("yyyy-MM-dd HH:mm:ss.fff", Inv))
              .Append(" | ht=").Append(e.HostTimeMs.ToString("F1", Inv))
              .Append(" | f=").Append(e.Frame.ToString(Inv))
              .Append(" | t=").Append(e.HostTick.ToString(Inv))
              .Append(" | ").Append(e.Cat.ToString().PadRight(7))
              .Append(" | ").Append(e.Level.ToString().PadRight(5))
              .Append(" | ").Append(e.Message);
            if (e.DataJson != null) sb.Append(" | ").Append(e.DataJson);
            return sb.ToString();
        }

        static string FormatJson(LogEntry e, string sid, string player)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("t", e.LocalTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", Inv));
                w.WriteNumber("ht", double.IsNaN(e.HostTimeMs) || double.IsInfinity(e.HostTimeMs) ? -1 : e.HostTimeMs);
                w.WriteNumber("f", e.Frame);
                w.WriteNumber("tick", e.HostTick);
                w.WriteString("sid", sid);
                w.WriteString("p", player);
                w.WriteString("i", ProcessTag);
                w.WriteString("cat", e.Cat.ToString());
                w.WriteString("lvl", e.Level.ToString());
                w.WriteString("msg", e.Message);
                if (e.DataJson != null) { w.WritePropertyName("data"); w.WriteRawValue(e.DataJson); }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}

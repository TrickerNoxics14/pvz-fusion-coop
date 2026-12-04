using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Net
{
    public sealed class HostServer : IDisposable
    {
        readonly Func<long> _nowMs;
        readonly MpLog? _log;
        readonly ConcurrentQueue<NetEvent> _events = new ConcurrentQueue<NetEvent>();
        readonly ConcurrentDictionary<int, Connection> _conns = new ConcurrentDictionary<int, Connection>();
        Socket? _listener;
        Thread? _accept;
        int _nextId;
        volatile bool _stopped;

        TokenBucket? _acceptRate;
        readonly ErrorThrottle _acceptErrors;

        public int Port { get; private set; }

        /// <summary>Limits against hostile or broken peers; null means none (raw transport). Set before Start.</summary>
        public HostLimits? Limits { get; set; }

        /// <summary>Throttled "limit hit" lines for this server.</summary>
        public LimitLog LimitLog { get; }

        public int ConnectionCount => _conns.Count;
        public bool HasPending => !_events.IsEmpty;

        /// <summary>Runs on the connection reader thread for every received frame, before it is queued. Must be thread-safe and touch no game objects. Set before Start.</summary>
        public Action<Connection, Frame>? FrameTap { get; set; }

        public HostServer(Func<long> nowMs, MpLog? log = null)
        {
            _nowMs = nowMs; _log = log;
            LimitLog = new LimitLog(log, nowMs);
            _acceptErrors = new ErrorThrottle(nowMs);
        }

        public void Start(int port)
        {
            if (_listener != null) throw new InvalidOperationException("already started");
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                s.NoDelay = true;
                if (IsWindows()) s.ExclusiveAddressUse = true;
                s.Bind(new IPEndPoint(IPAddress.Any, port));
                s.Listen(16);
            }
            catch { s.Close(); throw; }
            _listener = s;
            Port = ((IPEndPoint)s.LocalEndPoint!).Port;
            _log?.Write(LogCat.NET, LogLevel.Info, "host listening on port " + Port);
            if (Limits != null) _acceptRate = new TokenBucket(_nowMs, Limits.AcceptBurst, Limits.AcceptPerSecond);
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "FusionMP-accept" };
            _accept.Start();
        }

        static bool IsWindows() => Environment.OSVersion.Platform == PlatformID.Win32NT;

        // Accept thread: false when a new connection must be closed at once.
        bool Admit(string remote)
        {
            var lim = Limits;
            if (lim == null) return true;
            if (_conns.Count >= lim.MaxConnections)
            {
                LimitLog.Hit("connections", $"{_conns.Count} connections already open; closing a new one from {remote}");
                return false;
            }
            if (!_acceptRate!.TryTake())
            {
                LimitLog.Hit("accept rate", $"more than {lim.AcceptPerSecond} new connections a second; closing one from {remote}");
                return false;
            }
            return true;
        }

        // Accept thread; called from catch blocks, so it must not throw itself.
        void AcceptFailed(Exception ex)
        {
            try
            {
                if (_acceptErrors.Report("accept", ex, out int n) != ErrorThrottle.Kind.Suppress)
                    _log?.Write(LogCat.NET, LogLevel.Warn, $"accept failed ({n}x): {ex.GetType().Name}: {ex.Message}");
            }
            catch { }
        }

        void AcceptLoop()
        {
            var l = _listener!;
            while (!_stopped)
            {
                Socket c;
                try { c = l.Accept(); }
                catch (Exception ex) { if (_stopped) return; AcceptFailed(ex); Thread.Sleep(10); if (!l.IsBound) return; continue; }
                try
                {
                    c.NoDelay = true;
                    string remote = c.RemoteEndPoint?.ToString() ?? "?";
                    if (!Admit(remote)) { c.Close(); continue; }
                    int id = Interlocked.Increment(ref _nextId);
                    var conn = new Connection(id, c, remote, _events, _nowMs, _log, FrameTap, Limits, LimitLog);
                    _conns[id] = conn;
                    _log?.Write(LogCat.NET, LogLevel.Info, $"accepted conn={id} remote={remote}");
                    conn.PostEvent(new Connected(id, remote));
                    conn.Start();
                    if (_stopped) conn.Close("host stopped");
                }
                catch (Exception ex) { AcceptFailed(ex); try { c.Close(); } catch { } }
            }
        }

        public void Drain(List<NetEvent> into) => Drain(into, int.MaxValue);

        /// <summary>Moves at most <paramref name="max"/> queued events, oldest first; the rest stay queued.</summary>
        public void Drain(List<NetEvent> into, int max)
        {
            for (int n = 0; n < max && _events.TryDequeue(out var e); n++)
            {
                if (e is Closed) _conns.TryRemove(e.ConnId, out _);
                else if (e is Received r && _conns.TryGetValue(r.ConnId, out var c)) c.Consumed(r.Frame);
                into.Add(e);
            }
        }

        public Connection? Get(int connId) => _conns.TryGetValue(connId, out var c) ? c : null;
        public long BytesIn { get { long t = 0; foreach (var c in _conns.Values) t += c.BytesIn; return t; } }
        public long BytesOut { get { long t = 0; foreach (var c in _conns.Values) t += c.BytesOut; return t; } }

        public void Broadcast(IMessage m, uint hostTick, int? exceptConn = null)
        {
            byte[] payload = MessageCodec.ToPayload(m);
            foreach (var kv in _conns)
                if (exceptConn == null || kv.Key != exceptConn.Value)
                    kv.Value.SendPayload(m.Type, payload, hostTick);
        }

        public void Stop()
        {
            _stopped = true;
            var l = _listener;
            if (l != null) { try { l.Close(); } catch { } }
            foreach (var kv in _conns) kv.Value.Close("host stopped");
        }

        /// <summary>Graceful stop for quit (game thread, maxWait about 500 ms). All connections flush
        /// in parallel under one shared deadline; never blocks longer than maxWait plus slack.</summary>
        public void StopGraceful(TimeSpan maxWait)
        {
            long deadline = Environment.TickCount64 + (long)maxWait.TotalMilliseconds;
            _stopped = true;
            var l = _listener;
            if (l != null) { try { l.Close(); } catch { } }
            var all = new List<Connection>(_conns.Values);
            foreach (var c in all) c.BeginFlush("host stopped");
            foreach (var c in all) c.WaitDrained(deadline);
            foreach (var c in all) c.ShutdownSend();
            foreach (var c in all) c.WaitReaderDone(deadline);
            foreach (var c in all) c.Close("host stopped");
        }

        public void Dispose() => Stop();
    }
}

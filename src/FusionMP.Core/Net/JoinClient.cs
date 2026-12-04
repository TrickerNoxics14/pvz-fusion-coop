using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Net
{
    public sealed class JoinClient : IDisposable
    {
        readonly Func<long> _nowMs;
        readonly MpLog? _log;
        readonly ConcurrentQueue<NetEvent> _events = new ConcurrentQueue<NetEvent>();
        readonly object _lock = new object();
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        bool _begun, _closing;
        Connection? _conn;

        public Connection? Conn { get { lock (_lock) return _conn; } }

        /// <summary>Runs on the reader thread for every received frame (see HostServer.FrameTap). Set before BeginConnect.</summary>
        public Action<Connection, Frame>? FrameTap { get; set; }

        public JoinClient(Func<long> nowMs, MpLog? log = null) { _nowMs = nowMs; _log = log; }

        public void BeginConnect(string host, int port, TimeSpan timeout)
        {
            lock (_lock)
            {
                if (_begun) throw new InvalidOperationException("already connecting");
                _begun = true;
            }
            new Thread(() => ConnectLoop(host, port, timeout)) { IsBackground = true, Name = "FusionMP-connect" }.Start();
        }

        void ConnectLoop(string host, int port, TimeSpan timeout)
        {
            Socket? sock = null;
            try
            {
                sock = new Socket(SocketType.Stream, ProtocolType.Tcp);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                linked.CancelAfter(timeout);
                sock.ConnectAsync(host, port, linked.Token).AsTask().GetAwaiter().GetResult();
                sock.NoDelay = true;
                string remote = sock.RemoteEndPoint?.ToString() ?? (host + ":" + port);
                var conn = new Connection(0, sock, remote, _events, _nowMs, _log, FrameTap);
                lock (_lock)
                {
                    if (_closing) { sock.Close(); return; }
                    _conn = conn;
                    _events.Enqueue(new Connected(0, remote));
                }
                _log?.Write(LogCat.NET, LogLevel.Info, "connected to " + remote);
                conn.Start();
            }
            catch (Exception ex)
            {
                try { sock?.Close(); } catch { }
                string detail = ex is OperationCanceledException ? "timeout" : ex.Message;
                lock (_lock)
                {
                    if (_closing) return;
                    _closing = true;
                    _events.Enqueue(new Closed(0, "unreachable: " + detail));
                }
                _log?.Write(LogCat.NET, LogLevel.Info, "connect failed: " + detail);
            }
        }

        public void Drain(List<NetEvent> into)
        {
            while (_events.TryDequeue(out var e)) into.Add(e);
        }

        public void Close(string reason)
        {
            Connection? c;
            lock (_lock)
            {
                c = _conn;
                if (c == null && !_closing)
                {
                    _closing = true;
                    _events.Enqueue(new Closed(0, reason));
                }
                else _closing = true;
            }
            try { _cts.Cancel(); } catch { }
            c?.Close(reason);
        }

        /// <summary>Graceful leave (game thread, maxWait about 500 ms): flushes queued frames first.
        /// Falls back to Close when not connected.</summary>
        public void CloseGraceful(string reason, TimeSpan maxWait)
        {
            Connection? c;
            lock (_lock) c = _conn;
            if (c == null) { Close(reason); return; }
            lock (_lock) _closing = true;
            try { _cts.Cancel(); } catch { }
            c.CloseAfterFlush(reason, maxWait);
        }

        public void Dispose() => Close("disposed");
    }
}

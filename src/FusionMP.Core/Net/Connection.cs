using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Net
{
    /// <summary>One TCP peer: a reader thread, a writer thread and a bounded send queue.
    /// Send never blocks on the network. Exactly one Closed event is produced, and never
    /// before a Received event it overtakes.</summary>
    public sealed class Connection : IDisposable
    {
        public const long MaxPendingBytes = 64L * 1024 * 1024;

        readonly Socket _sock;
        readonly ConcurrentQueue<NetEvent> _events;
        readonly Func<long> _nowMs;
        readonly MpLog? _log;
        readonly object _evLock = new object();
        readonly object _sendLock = new object();
        readonly Queue<byte[]> _sendQ = new Queue<byte[]>();
        long _pending;
        uint _seq;
        bool _closed;       // guarded by _evLock
        volatile bool _closedFlag;
        long _lastHeard, _bytesIn, _bytesOut;
        int _started;
        bool _flushing;      // guarded by _sendLock: no new sends accepted
        volatile string? _gracefulReason;
        readonly ManualResetEventSlim _readerDone = new ManualResetEventSlim(false);
        readonly HostLimits? _limits;   // only the host limits what a peer sends
        readonly LimitLog? _limitLog;
        readonly TokenBucket? _rate;
        volatile bool _authenticated;
        int _preHelloFrames;            // reader thread only
        int _queuedFrames;
        long _queuedBytes;

        public int Id { get; }
        public string Remote { get; }
        public long LastHeardMs => Interlocked.Read(ref _lastHeard);
        public long BytesIn => Interlocked.Read(ref _bytesIn);
        public long BytesOut => Interlocked.Read(ref _bytesOut);
        public bool Authenticated => _authenticated;

        /// <summary>The host accepted this peer's Hello: the pre-Hello limits end. Call before sending Welcome.</summary>
        public void Authenticate() => _authenticated = true;

        readonly Action<Connection, Frame>? _tap;

        internal Connection(int id, Socket sock, string remote, ConcurrentQueue<NetEvent> events, Func<long> nowMs, MpLog? log, Action<Connection, Frame>? tap = null,
            HostLimits? limits = null, LimitLog? limitLog = null)
        {
            Id = id; _sock = sock; Remote = remote; _events = events; _nowMs = nowMs; _log = log; _tap = tap;
            _limits = limits; _limitLog = limitLog;
            if (limits != null) _rate = new TokenBucket(nowMs, limits.FrameBurst, limits.FramesPerSecond);
            _lastHeard = nowMs();
        }

        internal void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            new Thread(ReadLoop) { IsBackground = true, Name = "FusionMP-read-" + Id }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "FusionMP-write-" + Id }.Start();
        }

        internal void PostEvent(NetEvent e)
        {
            lock (_evLock)
            {
                if (_closed) return;
                if (_limits != null && e is Received r)
                {
                    Interlocked.Increment(ref _queuedFrames);
                    Interlocked.Add(ref _queuedBytes, r.Frame.Payload.Length + FrameCodec.HeaderBytes);
                }
                _events.Enqueue(e);
            }
        }

        /// <summary>The owner took a Received event of this connection off the queue.</summary>
        internal void Consumed(Frame f)
        {
            if (_limits == null) return;
            Interlocked.Decrement(ref _queuedFrames);
            Interlocked.Add(ref _queuedBytes, -(f.Payload.Length + FrameCodec.HeaderBytes));
        }

        // Reader thread. False (and the connection is closed) when this frame breaks a limit.
        bool WithinLimits(Frame f)
        {
            var l = _limits!;
            if (!_authenticated)
            {
                // The Hello, and at most a Bye from a player who left before the answer.
                _preHelloFrames++;
                if (_preHelloFrames > 2 || (_preHelloFrames == 2 && f.Type != MsgType.Bye))
                    return Breach("frames before Hello was accepted", $"{f.Type} is frame {_preHelloFrames}");
            }
            if (!_rate!.TryTake())
                return Breach("frame rate", $"more than {l.FramesPerSecond} frames a second (burst {l.FrameBurst})");
            int queued = Volatile.Read(ref _queuedFrames);
            long bytes = Interlocked.Read(ref _queuedBytes);
            if (queued >= l.MaxQueuedFrames || bytes + f.Payload.Length + FrameCodec.HeaderBytes > l.MaxQueuedBytes)
                return Breach("receive queue", $"{queued} frames, {bytes} bytes waiting for the game thread");
            return true;
        }

        bool Breach(string limit, string detail)
        {
            _limitLog?.Hit(limit, $"conn={Id} remote={Remote}: {detail}; closing");
            Close("limit: " + limit);
            return false;
        }

        public void Send(IMessage m, uint hostTick)
        {
            if (_closedFlag) return;
            byte[] payload;
            try { payload = MessageCodec.ToPayload(m); }
            catch (Exception ex) { Log(LogLevel.Error, "encode failed: " + ex.Message); return; }
            SendPayload(m.Type, payload, hostTick);
        }

        public void SendPayload(MsgType type, byte[] payload, uint hostTick)
        {
            if (_closedFlag) return;
            bool overflow = false;
            uint seq = 0; int size = 0;
            lock (_sendLock)
            {
                if (_closedFlag || _flushing) return;
                if (_pending + payload.Length + FrameCodec.HeaderBytes > MaxPendingBytes) overflow = true;
                else
                {
                    seq = ++_seq;
                    byte[] buf;
                    try { buf = FrameCodec.Encode(type, seq, hostTick, payload); }
                    catch (ArgumentException ex) { _seq--; Log(LogLevel.Error, "encode failed: " + ex.Message); return; }
                    size = buf.Length;
                    _sendQ.Enqueue(buf);
                    _pending += size;
                    Monitor.Pulse(_sendLock);
                }
            }
            if (overflow) { Close("send queue overflow"); return; }
            if (_log != null) Log(FrameLevel(type), $"send conn={Id} type={type} seq={seq} size={size}");
        }

        /// <summary>Messages that repeat many times a second are Trace: kept in the 30 s ring for incident files, not written
        /// to the session log (they were 87% of it).</summary>
        public static LogLevel FrameLevel(MsgType type) => type is MsgType.StateBatch or MsgType.EntitySpawn or MsgType.EntityDespawn
            or MsgType.BoardState or MsgType.VisualBatch or MsgType.Cursors or MsgType.PacketState or MsgType.BeltState or MsgType.BeltPose or MsgType.FlushMark or MsgType.AnimBatch or MsgType.AnimFull
            or MsgType.DropState or MsgType.UpgradeState or MsgType.SyncCheck or MsgType.Ping or MsgType.Pong ? LogLevel.Trace : LogLevel.Debug;

        void WriteLoop()
        {
            try
            {
                while (true)
                {
                    byte[] buf;
                    lock (_sendLock)
                    {
                        while (_sendQ.Count == 0 && !_closedFlag) Monitor.Wait(_sendLock);
                        if (_closedFlag) return;
                        buf = _sendQ.Dequeue();
                    }
                    int off = 0;
                    while (off < buf.Length)
                    {
                        int n = _sock.Send(buf, off, buf.Length - off, SocketFlags.None);
                        if (n <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                        off += n;
                    }
                    Interlocked.Add(ref _bytesOut, buf.Length);
                    lock (_sendLock) { _pending -= buf.Length; Monitor.PulseAll(_sendLock); }
                }
            }
            catch (Exception ex)
            {
                Close("write error: " + ex.Message);
            }
        }

        void ReadLoop()
        {
            var reader = new FrameReader();
            var buf = new byte[64 * 1024];
            try
            {
                while (!_closedFlag)
                {
                    int n = _sock.Receive(buf, 0, buf.Length, SocketFlags.None);
                    if (n <= 0) { Close(_gracefulReason ?? "remote closed"); return; }
                    Interlocked.Add(ref _bytesIn, n);
                    if (_limits != null) reader.MaxLength = _authenticated ? FrameCodec.MaxLength : _limits.PreHelloMaxFrameBytes;
                    reader.Feed(new ReadOnlySpan<byte>(buf, 0, n));
                    while (reader.TryRead(out var f))
                    {
                        Interlocked.Exchange(ref _lastHeard, _nowMs());
                        if (_log != null) Log(FrameLevel(f.Type), $"recv conn={Id} type={f.Type} seq={f.Seq} size={f.Payload.Length + FrameCodec.HeaderBytes}");
                        if (_limits != null && !WithinLimits(f)) return;
                        if (_tap != null) { try { _tap(this, f); } catch (Exception ex) { Log(LogLevel.Warn, "frame tap failed: " + ex.Message); } }
                        PostEvent(new Received(Id, f));
                    }
                }
            }
            catch (FrameException ex)
            {
                _limitLog?.Hit("bad frame", $"conn={Id} remote={Remote}: {ex.Message}; closing");
                Close("bad frame: " + ex.Message);
            }
            catch (Exception ex) { Close(_gracefulReason ?? ("read error: " + ex.Message)); }
            finally { _readerDone.Set(); }
        }

        public void Close(string reason)
        {
            lock (_evLock)
            {
                if (_closed) return;
                _closed = true;
                _closedFlag = true;
                _events.Enqueue(new Closed(Id, reason, LastHeardMs));
            }
            Log(LogLevel.Info, $"closed conn={Id} remote={Remote} reason={reason}");
            try { _sock.Shutdown(SocketShutdown.Both); } catch { }
            try { _sock.Close(); } catch { }
            lock (_sendLock) { _sendQ.Clear(); _pending = 0; Monitor.PulseAll(_sendLock); }
        }

        /// <summary>Graceful close for quit/leave (call from the game thread with maxWait of about 500 ms).
        /// Rejects new Sends, lets the writer drain the queue, half-closes the send side, waits for the
        /// peer to finish (FIN), then closes. Never blocks longer than maxWait (plus scheduling slack);
        /// a stalled peer just ends in an abortive close. Exactly one Closed is produced.</summary>
        public void CloseAfterFlush(string reason, TimeSpan maxWait)
        {
            var deadline = Environment.TickCount64 + (long)maxWait.TotalMilliseconds;
            BeginFlush(reason);
            WaitDrained(deadline);
            ShutdownSend();
            WaitReaderDone(deadline);
            Close(reason);
        }

        internal void BeginFlush(string reason)
        {
            _gracefulReason = reason;
            lock (_sendLock) _flushing = true;
        }

        internal void WaitDrained(long deadlineTick)
        {
            lock (_sendLock)
            {
                while (!_closedFlag && (_sendQ.Count > 0 || _pending > 0))
                {
                    long left = deadlineTick - Environment.TickCount64;
                    if (left <= 0) return;
                    Monitor.Wait(_sendLock, (int)Math.Min(left, 50));
                }
            }
        }

        internal void ShutdownSend()
        {
            if (_closedFlag) return;
            try { _sock.Shutdown(SocketShutdown.Send); } catch { }
        }

        internal void WaitReaderDone(long deadlineTick)
        {
            long left = deadlineTick - Environment.TickCount64;
            if (left > 0 && !_closedFlag) _readerDone.Wait((int)left);
        }

        public void Dispose() => Close("disposed");

        void Log(LogLevel lvl, string msg)
        {
            if (_log == null) return;
            try { _log.Write(LogCat.NET, lvl, msg); } catch { }
        }
    }
}

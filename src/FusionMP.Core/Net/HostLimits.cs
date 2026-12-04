using System;

namespace FusionMP.Core.Net
{
    /// <summary>
    /// What the host accepts from the network before it calls a peer broken or hostile. Generous for 4 real players:
    /// a joiner sends one Hello, then a Ping a second and the odd ready toggle.
    /// </summary>
    public sealed record HostLimits
    {
        /// <summary>Open (or closed but not yet processed) connections. More are closed at accept.</summary>
        public int MaxConnections { get; init; } = 16;
        public int AcceptBurst { get; init; } = 32;
        public int AcceptPerSecond { get; init; } = 8;
        /// <summary>Largest frame length accepted before the Hello is accepted (a real Hello is a few KB).</summary>
        public int PreHelloMaxFrameBytes { get; init; } = 64 * 1024;
        public int FrameBurst { get; init; } = 300;
        public int FramesPerSecond { get; init; } = 100;
        /// <summary>Frames and bytes received from one peer that the game thread has not taken yet.</summary>
        public int MaxQueuedFrames { get; init; } = 1000;
        public long MaxQueuedBytes { get; init; } = 32L * 1024 * 1024;
        /// <summary>Network events handled in one Tick; the rest wait for the next one.</summary>
        public int MaxEventsPerTick { get; init; } = 512;
        /// <summary>Background threads closing refused peers at once. Beyond this a refused peer is closed at once.</summary>
        public int MaxRefusalClosers { get; init; } = 8;

        public static HostLimits Default { get; } = new HostLimits();
    }

    /// <summary>Rate limit: <c>burst</c> at once, refilled at <c>perSecond</c>. Thread-safe.</summary>
    internal sealed class TokenBucket
    {
        readonly Func<long> _nowMs;
        readonly double _burst, _perMs;
        readonly object _lock = new object();
        double _tokens;
        long _last;

        public TokenBucket(Func<long> nowMs, int burst, int perSecond)
        {
            _nowMs = nowMs; _burst = burst; _perMs = perSecond / 1000.0;
            _tokens = burst; _last = nowMs();
        }

        public bool TryTake()
        {
            lock (_lock)
            {
                long now = _nowMs();
                if (now > _last) _tokens = Math.Min(_burst, _tokens + (now - _last) * _perMs);
                _last = now;
                if (_tokens < 1) return false;
                _tokens -= 1;
                return true;
            }
        }
    }
}

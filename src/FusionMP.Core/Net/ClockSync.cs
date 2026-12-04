namespace FusionMP.Core.Net
{
    /// <summary>
    /// Estimates the host clock offset from ping/pong samples. All times are milliseconds
    /// from monotonic clocks. Uses the lowest-RTT sample of the last 8 (newest wins ties).
    /// </summary>
    public sealed class ClockSync
    {
        const int Window = 8;
        readonly double[] _rtt = new double[Window];
        readonly double[] _off = new double[Window];
        int _count, _next;

        readonly object _lock = new object();
        bool _has; double _rttMs, _offMs;

        public bool HasSample { get { lock (_lock) return _has; } }
        public double RttMs { get { lock (_lock) return _rttMs; } }
        public double OffsetMs { get { lock (_lock) return _offMs; } }

        public void AddSample(long localSentMs, long hostMs, long localRecvMs)
        {
            lock (_lock) AddSampleLocked(localSentMs, hostMs, localRecvMs);
        }

        void AddSampleLocked(long localSentMs, long hostMs, long localRecvMs)
        {
            if (localRecvMs < localSentMs) return; // negative round trip: ignore
            double rtt = localRecvMs - localSentMs;
            _rtt[_next] = rtt;
            _off[_next] = hostMs - (localSentMs + rtt / 2.0);
            _next = (_next + 1) % Window;
            if (_count < Window) _count++;

            // Scan oldest to newest; <= makes the newest win ties.
            int best = -1;
            int start = _count < Window ? 0 : _next;
            for (int i = 0; i < _count; i++)
            {
                int idx = (start + i) % Window;
                if (best < 0 || _rtt[idx] <= _rtt[best]) best = idx;
            }
            _rttMs = _rtt[best];
            _offMs = _off[best];
            _has = true;
        }

        public double HostNowMs(long localNowMs) => localNowMs + OffsetMs;
    }
}

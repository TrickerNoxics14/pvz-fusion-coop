using System;

namespace FusionMP.Core.Mirror
{
    /// <summary>
    /// One entity's recent positions on a friend (design 6.3: shown about 100 ms behind the host, smoothed between updates).
    /// Zombies and plants never guess ahead: past the newest sample the position holds. Bullets may extrapolate with their
    /// velocity. Samples older than the newest are ignored. Keeps the last <see cref="Capacity"/> samples.
    /// </summary>
    public sealed class InterpBuffer
    {
        public const int Capacity = 8;
        readonly uint[] _t = new uint[Capacity];
        readonly float[] _x = new float[Capacity], _y = new float[Capacity];
        int _start, _count;

        public int Count => _count;

        int Idx(int i) => (_start + i) % Capacity;

        public void Add(uint hostMs, float x, float y)
        {
            if (_count > 0 && hostMs <= _t[Idx(_count - 1)]) return;   // late or duplicate
            if (_count == Capacity) { _start = (_start + 1) % Capacity; _count--; }
            int k = Idx(_count);
            _t[k] = hostMs; _x[k] = x; _y[k] = y;
            _count++;
        }

        public (float x, float y) At(double hostNowMs, double delayMs = 100)
        {
            if (_count == 0) throw new InvalidOperationException("no samples");
            double t = hostNowMs - delayMs;
            int first = Idx(0), last = Idx(_count - 1);
            if (t <= _t[first]) return (_x[first], _y[first]);
            if (t >= _t[last]) return (_x[last], _y[last]);
            for (int i = 1; i < _count; i++)
            {
                int b = Idx(i);
                if (t > _t[b]) continue;
                int a = Idx(i - 1);
                double f = (t - _t[a]) / (_t[b] - _t[a]);
                return ((float)(_x[a] + (_x[b] - _x[a]) * f), (float)(_y[a] + (_y[b] - _y[a]) * f));
            }
            return (_x[last], _y[last]);
        }

        /// <summary>Like At, but past the newest sample moves on with (vx, vy) units per second.</summary>
        public (float x, float y) AtWithVelocity(double hostNowMs, float vx, float vy, double delayMs = 100)
        {
            if (_count == 0) throw new InvalidOperationException("no samples");
            int last = Idx(_count - 1);
            double t = hostNowMs - delayMs;
            if (t <= _t[last]) return At(hostNowMs, delayMs);
            double s = (t - _t[last]) / 1000.0;
            return ((float)(_x[last] + vx * s), (float)(_y[last] + vy * s));
        }
    }
}

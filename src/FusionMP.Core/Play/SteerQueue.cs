using System.Collections.Generic;

namespace FusionMP.Core.Play
{
    /// <summary>
    /// A friend's W A S D taps waiting for the host (Zombies vs Zombies, 2048): one request is out at a time, and a tap
    /// made meanwhile is kept instead of lost. A refused step (the host's board still sliding) is tried again shortly.
    /// </summary>
    public sealed class SteerQueue
    {
        public const int Max = 4;
        public const long RetryMs = 150, KeepMs = 1500;

        readonly Queue<(int Rows, int Columns, long At)> _taps = new Queue<(int, int, long)>();
        long _notBefore;

        public void Press(int rows, int columns, long nowMs)
        {
            if (_taps.Count < Max) _taps.Enqueue((rows, columns, nowMs));
        }

        /// <summary>The step to ask for now, or null. Call only while no steer request is open.</summary>
        public (int Rows, int Columns)? Next(long nowMs)
        {
            while (_taps.Count > 0 && nowMs - _taps.Peek().At > KeepMs) _taps.Dequeue();
            if (_taps.Count == 0 || nowMs < _notBefore) return null;
            var t = _taps.Peek();
            return (t.Rows, t.Columns);
        }

        /// <summary>The host answered the step.</summary>
        public void Done(bool accepted, long nowMs)
        {
            if (!accepted) _notBefore = nowMs + RetryMs;
            else if (_taps.Count > 0) _taps.Dequeue();
        }

        public void Clear() { _taps.Clear(); _notBefore = 0; }
    }
}

using System.Collections.Generic;

namespace FusionMP.Core.Play
{
    /// <summary>
    /// Host side of the opening camera pan: collects "ready" from the friends who are loading the level, then says when every copy
    /// lets its held time go. Releases when all expected friends are ready or gone, or after <see cref="TimeoutMs"/> (the host goes
    /// on; a friend still loading then pans on its own once it is built). Pure rules: the session sends the messages.
    /// </summary>
    public sealed class PanGate
    {
        public const int TimeoutMs = 10000;
        /// <summary>From the release decision to the release itself: enough for PanAt to reach everyone.</summary>
        public const int LeadMs = 300;

        readonly HashSet<byte> _expected, _ready = new HashSet<byte>();
        readonly double _startMs;

        public PanGate(uint levelSeq, IEnumerable<byte> expected, double nowMs)
        {
            LevelSeq = levelSeq; _expected = new HashSet<byte>(expected); _startMs = nowMs;
        }

        public uint LevelSeq { get; }
        public bool Released { get; private set; }
        public bool TimedOut { get; private set; }
        /// <summary>The host-clock moment (32-bit ms) every copy lets go; 0 until released.</summary>
        public uint Tick { get; private set; }

        public void Ready(byte id) { if (_expected.Contains(id)) _ready.Add(id); }

        /// <summary>A friend who left or could not load is not waited for.</summary>
        public void Drop(byte id) => _expected.Remove(id);

        /// <summary>Friends who were still expected when the gate released.</summary>
        public bool Late(byte id) => TimedOut && _expected.Contains(id) && !_ready.Contains(id);

        /// <summary>True exactly once: on the call that releases.</summary>
        public bool Poll(double nowMs)
        {
            if (Released) return false;
            bool all = true;
            foreach (var id in _expected) if (!_ready.Contains(id)) { all = false; break; }
            if (!all && nowMs - _startMs >= TimeoutMs) TimedOut = true;
            else if (!all) return false;
            Released = true;
            Tick = unchecked((uint)((long)nowMs + LeadMs));
            return true;
        }
    }
}

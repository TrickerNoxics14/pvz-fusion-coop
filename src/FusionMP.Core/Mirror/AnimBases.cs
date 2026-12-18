using System.Collections.Generic;

namespace FusionMP.Core.Mirror
{
    /// <summary>The clip rates a friend has learned (cycles per second at rate 1), by state hash, shared by every entity of one
    /// kind and type. Cleared at each level start so a wrong guess of one level does not outlive it. Main thread only.</summary>
    public static class AnimBases
    {
        static readonly Dictionary<(EntityKind, int), Dictionary<int, double>> _bases = new Dictionary<(EntityKind, int), Dictionary<int, double>>();

        public static Dictionary<int, double> Shared(EntityKind kind, int type)
        {
            if (!_bases.TryGetValue((kind, type), out var d)) _bases[(kind, type)] = d = new Dictionary<int, double>();
            return d;
        }

        public static void Clear() => _bases.Clear();
    }

    /// <summary>A new entity's animator whole is sent once it has run a frame; when the animator cannot be read that frame (off,
    /// not yet active) the send is tried again on the next ticks, up to <see cref="MaxTries"/> times so an animator that stays
    /// off is not retried forever.</summary>
    public sealed class FullRetry
    {
        public const int MaxTries = 30;
        int _left;
        public void Arm() => _left = MaxTries;
        public bool Wants() => _left > 0;
        /// <summary>The outcome of a try: sent, or the whole could not be read.</summary>
        public void Result(bool sent) { if (sent) _left = 0; else if (_left > 0) _left--; }
    }
}

using System.Linq;
using System.Threading;
using FusionMP.Core.Net;

namespace FusionMP.Core.Level
{
    public enum JoinPhase { None, Loading, Picking, Started, Solo }

    /// <summary>
    /// A joiner's view of the host's current level. The newest LevelEnter or LevelSolo wins; any other level message
    /// for another levelSeq is refused (the caller logs it). The game adapter reads this on the main thread.
    /// </summary>
    public sealed class JoinLevel
    {
        readonly object _lock = new object();
        int _changes;

        public JoinPhase Phase { get; private set; }
        public uint Seq { get; private set; }
        public LevelEnter? Enter { get; private set; }
        public PickState? State { get; private set; }
        public LevelStart? Start { get; private set; }
        public string? SoloWhy { get; private set; }
        /// <summary>Set by LevelEnd until the adapter calls Clear().</summary>
        public LevelEndReason? Ended { get; private set; }
        /// <summary>Goes up on every accepted change, so the adapter can see that something happened.</summary>
        public int Changes => Volatile.Read(ref _changes);

        void Changed() => Interlocked.Increment(ref _changes);

        public void OnEnter(LevelEnter m)
        {
            lock (_lock)
            {
                Seq = m.LevelSeq; Enter = m; State = null; Start = null; SoloWhy = null; Ended = null;
                Phase = JoinPhase.Loading;
            }
            Changed();
        }

        public void OnSolo(LevelSolo m)
        {
            lock (_lock)
            {
                Seq = m.LevelSeq; Enter = null; State = null; Start = null; SoloWhy = m.Why; Ended = null;
                Phase = JoinPhase.Solo;
            }
            Changed();
        }

        public bool OnState(PickState m, byte myId)
        {
            lock (_lock)
            {
                if (Enter == null || m.LevelSeq != Seq) return false;
                State = m;
                if (Phase == JoinPhase.Loading && m.Players.Any(p => p.Id == myId && p.Loaded)) Phase = JoinPhase.Picking;
            }
            Changed();
            return true;
        }

        /// <summary>A LevelStart that does not list me is accepted but leaves my phase alone (a LevelEnd for me follows).</summary>
        public bool OnStart(LevelStart m, byte myId)
        {
            lock (_lock)
            {
                if (Enter == null || m.LevelSeq != Seq) return false;
                Start = m;
                if (m.Players.Any(p => p.Id == myId)) Phase = JoinPhase.Started;
            }
            Changed();
            return true;
        }

        public bool OnEnd(LevelEnd m)
        {
            lock (_lock)
            {
                if (Phase == JoinPhase.None || m.LevelSeq != Seq) return false;
                Ended = m.Reason;
                Phase = JoinPhase.None;
            }
            Changed();
            return true;
        }

        /// <summary>The adapter has handled the end (or the session closed): back to no level.</summary>
        public void Clear()
        {
            lock (_lock) { Phase = JoinPhase.None; Enter = null; State = null; Start = null; SoloWhy = null; Ended = null; }
            Changed();
        }
    }
}

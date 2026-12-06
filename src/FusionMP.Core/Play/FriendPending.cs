using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    /// <summary>A friend's open requests (plan 3b): at most one per packet (plant) or per lawn object (shovel, collect).
    /// An entry clears only on its reply or on Clear (level end, teardown). Main thread only.</summary>
    public sealed class FriendPending
    {
        public const long SlowMs = 1000;

        readonly Dictionary<ushort, (ActionRequest Q, long At)> _open = new Dictionary<ushort, (ActionRequest, long)>();
        ushort _next = 1;

        public int Count => _open.Count;

        public ActionRequest? Plant(uint seq, int type, bool extra, int row, int col, long nowMs, uint card = 0)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Plant && e.Q.PlantType == type && e.Q.Extra == extra)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Plant, type, extra, (short)row, (short)col, card), nowMs);
        }

        public ActionRequest? Shovel(uint seq, uint id, long nowMs) => OnObject(seq, ActionKind.Shovel, id, nowMs);
        public ActionRequest? Collect(uint seq, uint id, long nowMs) => OnObject(seq, ActionKind.Collect, id, nowMs);

        /// <summary>The glove: at most one move open, whatever the plant (a player has one glove).</summary>
        public ActionRequest? Move(uint seq, uint id, int row, int col, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Move)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Move, 0, false, (short)row, (short)col, id), nowMs);
        }

        /// <summary>A hammer swing at a world point; one open at a time.</summary>
        public ActionRequest? Hammer(uint seq, float x, float y, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Hammer)) return null;
            static short H(float v) => (short)System.Math.Clamp(System.Math.Round(v * 100f), short.MinValue, short.MaxValue);
            return Open(new ActionRequest(seq, 0, ActionKind.Hammer, 0, false, H(y), H(x), 0), nowMs);
        }

        /// <summary>A zombie from its card; one open per zombie type.</summary>
        public ActionRequest? Zombie(uint seq, int type, int row, long nowMs, int col = 0)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Zombie && e.Q.PlantType == type)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Zombie, type, false, (short)row, (short)col, 0), nowMs);
        }

        public ActionRequest? Break(uint seq, int row, int col, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Break && e.Q.Row == row && e.Q.Col == col)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Break, 0, false, (short)row, (short)col, 0), nowMs);
        }

        public ActionRequest? Take(uint seq, uint id, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Take && e.Q.EntityId == id)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Take, 0, false, 0, 0, id), nowMs);
        }

        /// <summary>One step of the steered zombie; the next waits for the reply.</summary>
        public ActionRequest? Steer(uint seq, int rows, int columns, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Steer)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Steer, 0, false, (short)rows, (short)columns, 0), nowMs);
        }

        public ActionRequest? Select(uint seq, uint id, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == ActionKind.Select)) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Select, 0, false, 0, 0, id), nowMs);
        }

        /// <summary>A level whose cards are the host's: plant from the card at this place in the bank.</summary>
        public ActionRequest? Card(uint seq, int card, int type, int row, int col, long nowMs)
        {
            foreach (var q in Open()) if (q.Kind == ActionKind.Card && q.EntityId == (uint)card) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Card, type, false, (short)row, (short)col, (uint)card), nowMs);
        }

        /// <summary>4.2's wheelbarrow: take this plant to a cell.</summary>
        public ActionRequest? Wheel(uint seq, uint id, int row, int col, long nowMs)
        {
            foreach (var q in Open()) if (q.Kind == ActionKind.Wheel && q.EntityId == id) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Wheel, 0, false, (short)row, (short)col, id), nowMs);
        }

        /// <summary>The Gods levels: press the upgrade card at this place in the bank.</summary>
        public ActionRequest? Upgrade(uint seq, int card, long nowMs)
        {
            foreach (var q in Open()) if (q.Kind == ActionKind.Upgrade && q.Col == card) return null;
            return Open(new ActionRequest(seq, 0, ActionKind.Upgrade, 0, false, 0, (short)card, 0), nowMs);
        }

        ActionRequest? OnObject(uint seq, ActionKind k, uint id, long nowMs)
        {
            if (_open.Values.Any(e => e.Q.Kind == k && e.Q.EntityId == id)) return null;
            return Open(new ActionRequest(seq, 0, k, 0, false, -1, -1, id), nowMs);
        }

        ActionRequest Open(ActionRequest q, long nowMs)
        {
            while (_next == 0 || _open.ContainsKey(_next)) _next++;   // 0 is never used; wraps after 65535
            q = q with { ReqId = _next++ };
            _open[q.ReqId] = (q, nowMs);
            return q;
        }

        /// <summary>The request this reply answers, now closed; null for an id that is not open (old or repeated).</summary>
        public ActionRequest? OnReply(ActionReply r)
        {
            if (!_open.Remove(r.ReqId, out var e)) return null;
            return e.Q;
        }

        /// <summary>Open for a second or more: the friend's ghost changes look (it still waits for the reply).</summary>
        public bool IsSlow(ushort reqId, long nowMs) => _open.TryGetValue(reqId, out var e) && nowMs - e.At >= SlowMs;

        public IEnumerable<ActionRequest> Open() => _open.Values.Select(e => e.Q);

        public void Clear() => _open.Clear();
    }
}

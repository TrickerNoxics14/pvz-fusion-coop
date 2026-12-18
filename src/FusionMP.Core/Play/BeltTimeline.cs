using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    /// <summary>A friend's view of the host's conveyor belt (real sync): every pose the host sent, shown on the delayed host
    /// clock the lawn's entities use, so a card is drawn where the host's card was ~100 ms ago, and cards come and go with
    /// the same delay. Pure logic; the game side (FriendBelt) moves the real cards from it. Main thread only.</summary>
    public sealed class BeltTimeline
    {
        public const double DelayMs = 100;
        sealed class CardTrack { public readonly InterpBuffer X = new InterpBuffer(); public uint First; public uint? Gone; public BeltPoseCard? Special; public readonly List<(uint Tick, byte? Holder)> Holds = new List<(uint, byte?)>(); }

        readonly Dictionary<uint, CardTrack> _cards = new Dictionary<uint, CardTrack>();
        readonly HashSet<uint> _forbidden = new HashSet<uint>();
        InterpBuffer _scroll = new InterpBuffer();
        BeltPose? _last;
        Dictionary<uint, BeltPoseCard> _latest = new Dictionary<uint, BeltPoseCard>();

        public bool Has => _last != null;

        /// <summary>The newest pose; a late or repeated one (tick not newer) is ignored and false.</summary>
        public bool Take(BeltPose p)
        {
            if (_last != null && p.HostTick <= _last.HostTick) return false;
            var now = new HashSet<uint>();
            foreach (var c in p.Cards)
            {
                now.Add(c.Id);
                if (!_cards.TryGetValue(c.Id, out var t)) _cards[c.Id] = t = new CardTrack { First = p.HostTick };
                else if (t.Gone != null) { t.Gone = null; }   // it is on the belt again (a snapshot that listed it late)
                t.X.Add(p.HostTick, c.X, 0f);
                t.Special = c.Kind != 0 ? c : null;
                t.Holds.Add((p.HostTick, c.Held ? c.Holder : (byte?)null));
                while (t.Holds.Count > 2 && t.Holds[1].Tick + 2000 < p.HostTick) t.Holds.RemoveAt(0);   // only the last couple of seconds are ever asked for
            }
            foreach (var kv in _cards)
                if (!now.Contains(kv.Key) && kv.Value.Gone == null) kv.Value.Gone = p.HostTick;
            // The host rebased its running total by whole periods (it keeps the total bounded): never sweep through the gap.
            if (_last != null && Math.Abs(p.Scroll - _last.Scroll) > BeltScrollTracker.RebaseAt / 4f) _scroll = new InterpBuffer();
            _scroll.Add(p.HostTick, p.Scroll, 0f);
            _last = p;
            _latest = p.Cards.ToDictionary(c => c.Id);
            return true;
        }

        /// <summary>True: this card is on the host's belt at that host time (shown with the delay); false: not yet or no longer;
        /// null: no pose ever listed it.</summary>
        public bool? Visible(uint id, double hostNowMs)
        {
            if (_forbidden.Contains(id)) return false;
            if (!_cards.TryGetValue(id, out var t)) return null;
            double at = hostNowMs - DelayMs;
            if (at < t.First) return false;
            if (t.Gone != null && at >= t.Gone.Value) return false;
            return true;
        }

        /// <summary>Where the host's card was (anchoredPosition.x), or null for a card no pose listed.</summary>
        public float? X(uint id, double hostNowMs) => _cards.TryGetValue(id, out var t) && t.X.Count > 0 ? t.X.At(hostNowMs, DelayMs).x : (float?)null;

        /// <summary>The belt surface's travel at that host time; past the newest pose it runs on at the host's speed.</summary>
        public float? Scroll(double hostNowMs) => _last == null ? (float?)null : _scroll.AtWithVelocity(hostNowMs, _last.ScrollSpeed, 0f, DelayMs).x;

        /// <summary>The special cards on the host's belt at that host time (shown with the delay), with their kind and look from
        /// the newest pose that listed them; a card this friend used (<see cref="Forbid"/>) is not among them.</summary>
        public IReadOnlyList<BeltPoseCard> Specials(double hostNowMs)
        {
            var list = new List<BeltPoseCard>();
            foreach (var kv in _cards)
                if (kv.Value.Special is { } s && Visible(kv.Key, hostNowMs) == true) list.Add(s);
            list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            return list;
        }

        /// <summary>Cards in the host's order (its slots), those no pose lists after them in their given order.</summary>
        public IEnumerable<uint> Sorted(IEnumerable<uint> ids)
        {
            var list = ids.ToList();
            return list.Select((id, i) => (id, i)).OrderBy(p => _latest.TryGetValue(p.id, out var c) ? c.Slot : int.MaxValue).ThenBy(p => p.i).Select(p => p.id);
        }

        /// <summary>The player holding this card in the newest pose, or null.</summary>
        public byte? HolderOf(uint id) => _latest.TryGetValue(id, out var c) && c.Held ? c.Holder : (byte?)null;

        /// <summary>The holder as the host's belt showed it ~100 ms ago, on the clock the cards move on (the held look); null when
        /// free or unknown. A pick-up block uses <see cref="HolderOf"/> (the newest pose) instead.</summary>
        public byte? HolderAt(uint id, double hostNowMs)
        {
            if (!_cards.TryGetValue(id, out var t)) return null;
            double at = hostNowMs - DelayMs;
            byte? who = null;
            foreach (var (tick, holder) in t.Holds) { if (tick > at) break; who = holder; }
            return who;
        }

        /// <summary>This friend used the card: gone for good, before the host's own pose says so.</summary>
        public void Forbid(uint id) => _forbidden.Add(id);

        public void Clear()
        {
            _cards.Clear(); _forbidden.Clear(); _latest.Clear(); _last = null;
            _scroll = new InterpBuffer();
        }
    }

    /// <summary>The host's belt surface travel as a running total: the game wraps its leftmost belt segment to the right end
    /// every <c>period</c> units, which would jump the raw x.</summary>
    public sealed class BeltScrollTracker
    {
        /// <summary>The running total is brought back by whole periods once it is this far from zero (the wire refuses 1e6).</summary>
        public const double RebaseAt = 500_000;
        bool _has; float _last; double _total;

        /// <summary>The leftmost segment's x now; returns the total travel (equal to x modulo the period).</summary>
        public float Update(float x, float period)
        {
            if (!_has || !float.IsFinite(x)) { if (float.IsFinite(x)) { _has = true; _last = x; _total = x; } return (float)_total; }
            _total += Delta(x - _last, period);
            _last = x;
            if (Math.Abs(_total) > RebaseAt && period > 0f && float.IsFinite(period)) _total -= Math.Truncate(_total / period) * period;
            return (float)_total;
        }

        static float Delta(float d, float period) => period > 0f && float.IsFinite(period) ? Wrap(d, period) : d;

        /// <summary>d brought into (-period/2, period/2].</summary>
        public static float Wrap(float d, float period)
        {
            d %= period;
            if (d > period / 2f) d -= period; else if (d <= -period / 2f) d += period;
            return d;
        }

        /// <summary>How far to move a friend's belt surface now at <paramref name="currentX"/> to be at the host's
        /// <paramref name="total"/> (the short way round the period); 0 when anything is unusable.</summary>
        public static float Shift(float total, float currentX, float period)
        {
            if (!float.IsFinite(total) || !float.IsFinite(currentX) || !float.IsFinite(period) || period <= 0f) return 0f;
            return Wrap(total - currentX, period);
        }
    }

    /// <summary>When the host sends a belt pose: about 20 times a second while a card moves, at once on any other change (a
    /// card comes, goes, is picked up or put down, the belt stops or starts), and once a second when nothing happens.</summary>
    public sealed class BeltPoseSender
    {
        public const long MovingEveryMs = 50, HeartbeatMs = 1000;
        const float Moved = 0.01f, SpeedChanged = 0.01f;

        long _at = long.MinValue;
        BeltPoseCard[]? _sent;
        float _speed;

        public bool Due(long nowMs, BeltPoseCard[] cards, float scrollSpeed)
        {
            bool due;
            if (_sent == null) due = true;
            else
            {
                long since = nowMs - _at;
                if (since >= HeartbeatMs || Math.Abs(scrollSpeed - _speed) > SpeedChanged || Structure(cards)) due = true;
                else due = since >= MovingEveryMs && MovedSince(cards);
            }
            if (due) { _sent = (BeltPoseCard[])cards.Clone(); _at = nowMs; _speed = scrollSpeed; }
            return due;
        }

        bool Structure(BeltPoseCard[] now)
        {
            var old = _sent!;
            if (old.Length != now.Length) return true;
            for (int i = 0; i < now.Length; i++)
                if (old[i].Id != now[i].Id || old[i].Slot != now[i].Slot || old[i].Held != now[i].Held || old[i].Holder != now[i].Holder) return true;
            return false;
        }

        bool MovedSince(BeltPoseCard[] now)
        {
            var old = _sent!;
            for (int i = 0; i < now.Length; i++) if (Math.Abs(old[i].X - now[i].X) > Moved) return true;
            return false;
        }
    }
}

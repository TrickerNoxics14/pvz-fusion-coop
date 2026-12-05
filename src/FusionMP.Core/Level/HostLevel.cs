using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Level
{
    /// <summary>What a dropped player had, kept for a rejoin.</summary>
    public sealed record SavedPlayer(int Share, Pick[] Picks, int[] Forced);

    public sealed record StartVerdict(bool Start, string? Refusal, byte[] Without);

    /// <summary>
    /// The host's rules for one level's card pick (design 5 and 11). No sockets, no game: the session sends what State() returns.
    /// A pick is accepted only if the plant is unlocked for that player (the host's own game shows only its own plants),
    /// nobody else holds the same card (the normal one and the expensive extra copy are two cards, owner 2026-12-03; a dealt
    /// card is a normal one), and forced + picks fit the share.
    /// </summary>
    public sealed class HostLevel
    {
        public const long LoadWaitMs = 30_000;   // owner choice 7
        public const long ArmMs = 10_000;        // second Let's Rock press must follow within this

        sealed class P
        {
            public byte Id; public int Share; public bool Loaded; public bool Ready;
            public Pick[] Picks = Array.Empty<Pick>();
            public List<int> Forced = new List<int>();
            public HashSet<int>? Unlocked;   // null for the host
            public ushort Rev;               // the last MyPicks revision handled
        }

        readonly List<byte> _order;
        readonly Dictionary<byte, P> _p = new Dictionary<byte, P>();
        readonly int[] _forcedAll;
        readonly long _startMs;
        readonly Func<byte, string> _name;
        long _armedAt = long.MinValue;

        public uint Seq { get; }
        public LevelEnter Enter { get; }
        public IReadOnlyList<byte> InLevel => _order.ToArray();

        /// <param name="enter">As sent: Shares and Forced filled; Forced listed in the order the cards were dealt.</param>
        /// <param name="order">order[0] is the host (id 0), then joiners in join order.</param>
        public HostLevel(uint seq, LevelEnter enter, IReadOnlyList<byte> order, long nowMs, Func<byte, string> nameOf)
        {
            Seq = seq; Enter = enter; _startMs = nowMs; _name = nameOf;
            _order = order.ToList();
            _forcedAll = enter.Forced.Select(f => f.Plant).ToArray();
            foreach (var id in _order) _p[id] = new P { Id = id, Loaded = id == 0, Ready = id == 0, Unlocked = id == 0 ? null : new HashSet<int>() };
            foreach (var (id, share) in enter.Shares) if (_p.TryGetValue(id, out var p)) p.Share = share;
            foreach (var (id, plant) in enter.Forced) if (_p.TryGetValue(id, out var p)) p.Forced.Add(plant);
        }

        /// <summary>A friend's accepted picks, dealt (forced) cards and unlocked plants, for their seed packets at Let's Rock
        /// (plan 3b). Null for the host (it plays its own cards) and for anyone not in this level.</summary>
        public (Pick[] Picks, int[] Forced, HashSet<int> Unlocked)? Cards(byte id)
        {
            if (id == 0 || !_p.TryGetValue(id, out var p)) return null;
            var allowed = new HashSet<int>(Allowed(p) ?? new HashSet<int>());
            if (Enter.LevelType == 1) allowed.UnionWith(p.Forced);   // a challenge's own cards come with the level
            return (p.Picks.ToArray(), p.Forced.ToArray(), allowed);
        }

        public void OnLoaded(byte id, LevelLoaded m)
        {
            if (!_p.TryGetValue(id, out var p) || id == 0) return;
            if (!m.Ok) { RemovePlayer(id); return; }
            p.Loaded = true;
            p.Unlocked = new HashSet<int>(m.Unlocked);
        }

        /// <summary>False when anything in the message was rejected; the accepted part still applies.</summary>
        public bool OnPicks(byte id, MyPicks m)
        {
            if (id == 0 || !_p.TryGetValue(id, out var p) || !p.Loaded) return false;
            p.Rev = m.Rev;   // handled (accepted or not): the next state answers this message
            if (p.Ready && m.Ready && !p.Picks.SequenceEqual(m.Picks)) return false;   // ready locks the cards
            var ok = Accept(p, m.Picks);
            p.Picks = ok;
            p.Ready = m.Ready;
            int asked = m.Picks.Count(x => x.IsExtra || !p.Forced.Contains(x.Plant));   // own dealt cards are not picks
            return ok.Length == asked;
        }

        public void SetHostPicks(Pick[] picks, bool ready)
        {
            var h = _p[0];
            h.Picks = Accept(h, picks);
            h.Ready = ready;
        }

        static HashSet<(int, bool)> Held(IEnumerable<P> players)
            => new HashSet<(int, bool)>(players.SelectMany(o => o.Picks.Select(x => (x.Plant, x.IsExtra)).Concat(o.Forced.Select(f => (f, false)))));

        /// <summary>The plants a player may pick: null for the host (its own game shows only its own); for a friend the
        /// host's pool when one was sent, else the friend's own unlocked plants.</summary>
        HashSet<int>? Allowed(P p)
            => p.Id == 0 || p.Unlocked == null ? null : Enter.Pool.Length > 0 ? new HashSet<int>(Enter.Pool) : p.Unlocked;

        Pick[] Accept(P p, Pick[] wanted)
        {
            var held = Held(_p.Values.Where(o => o != p));
            int room = Math.Max(0, p.Share - p.Forced.Count);
            var ok = new List<Pick>();
            foreach (var x in wanted)
            {
                if (!x.IsExtra && p.Forced.Contains(x.Plant)) continue;   // the player's own dealt card: counted in Forced, not a pick
                if (ok.Count >= room) break;
                if (ok.Contains(x)) continue;   // the same card named twice
                if (Allowed(p) is { } allowed && !allowed.Contains(x.Plant)) continue;
                if (held.Contains((x.Plant, x.IsExtra))) continue;
                ok.Add(x);
            }
            return ok.ToArray();
        }

        // ---------------------------------------------------------------- joining a started level (stage 3e)

        readonly HashSet<byte> _late = new HashSet<byte>();   // joined after the start, still picking

        /// <summary>A player in a started level who has not started yet.</summary>
        public bool IsLate(byte id) => _late.Contains(id);
        /// <summary>Players the mirror and play messages go to: everyone but those still picking.</summary>
        public IReadOnlyList<byte> Mirrored => _order.Where(id => !_late.Contains(id)).ToArray();
        public IReadOnlyList<byte> Late => _order.Where(_late.Contains).ToArray();

        /// <summary>Plant Gacha: every player has a gift card of their own, so it is never split, stacked or "taken".</summary>
        bool Gacha => Enter.LevelType == 1 && _forcedAll.Length > 0 && _forcedAll.All(x => x == LevelEligibility.GiftPlant);

        /// <summary>A new player: extra slots, as many as the smallest share anyone has; nobody else changes.</summary>
        public void AddLate(byte id)
        {
            if (id == 0 || _p.ContainsKey(id)) return;
            int share = _p.Count > 0 ? _p.Values.Min(x => x.Share) : 1;
            _order.Add(id);
            _p[id] = new P { Id = id, Share = Math.Max(1, share), Unlocked = new HashSet<int>() };
            if (Gacha) _p[id].Forced = new List<int> { LevelEligibility.GiftPlant };
            _late.Add(id);
        }

        /// <summary>A dropped player back: its share, with its cards dealt to it again (so its game puts them in its bank);
        /// extra copies cannot be dealt and stay as picks.</summary>
        public void Restore(byte id, SavedPlayer s)
        {
            if (id == 0 || _p.ContainsKey(id)) return;
            _order.Add(id);
            var held = Held(_p.Values);
            var forced = s.Forced.Concat(s.Picks.Where(x => !x.IsExtra).Select(x => x.Plant)).Distinct().Where(x => !held.Contains((x, false))).ToList();
            _p[id] = new P { Id = id, Share = s.Share, Forced = forced, Picks = s.Picks.Where(x => x.IsExtra && !held.Contains((x.Plant, true))).ToArray(), Unlocked = new HashSet<int>() };
            if (Gacha) _p[id].Forced = new List<int> { LevelEligibility.GiftPlant };
            _late.Add(id);
        }

        /// <summary>A started player gone: removed without re-splitting anyone; what it had is returned for a rejoin.</summary>
        public SavedPlayer? Drop(byte id)
        {
            if (id == 0 || !_p.TryGetValue(id, out var p)) return null;
            var s = new SavedPlayer(p.Share, p.Picks.ToArray(), p.Forced.ToArray());
            _order.Remove(id); _p.Remove(id); _late.Remove(id);
            return s;
        }

        /// <summary>A late player who has loaded and is ready starts now (it alone).</summary>
        public bool TryLateStart(byte id)
        {
            if (!_late.Contains(id) || !_p.TryGetValue(id, out var p) || !p.Loaded || !p.Ready) return false;
            _late.Remove(id);
            return true;
        }

        /// <summary>The LevelEnter for someone joining now: current players, shares and dealt cards.</summary>
        public LevelEnter EnterNow() => Enter with
        {
            Shares = _order.Select(id => (id, (byte)_p[id].Share)).ToArray(),
            Forced = _order.SelectMany(id => _p[id].Forced.Select(plant => (id, plant))).ToArray(),
        };

        /// <summary>Leave, drop or failed load: shares split again over who is left, forced cards dealt again, picks trimmed, every ready mark cleared.</summary>
        public void RemovePlayer(byte id)
        {
            if (id == 0 || !_order.Remove(id)) return;
            _p.Remove(id);
            if (_late.Remove(id)) return;   // a latecomer leaving changes nobody else
            var shares = SlotSplit.Shares(Enter.TotalSlots, _order);
            var (dealt, _) = SlotSplit.Deal(_forcedAll, _order, shares);
            foreach (var p in _p.Values)
            {
                p.Share = shares[p.Id];
                p.Forced = Gacha ? new List<int> { LevelEligibility.GiftPlant } : dealt[p.Id];
                p.Picks = SlotSplit.Trim(p.Picks, p.Share, p.Forced.Count);
                if (p.Id != 0) p.Ready = false;
            }
            _armedAt = long.MinValue;
        }

        string Names(IEnumerable<P> ps) => UserText.Names(ps.Select(p => _name(p.Id)).ToList());

        /// <summary>Every text that goes on the wire fits the read cap (names can be long in bytes).</summary>
        static string Fit(string s) => FusionMP.Core.Logging.TextLimit.Utf8(s, LevelCaps.MaxTextBytes);

        /// <summary>Who holds the start up. After the load wait, friends still loading are named too (owner choice 7).</summary>
        string WaitText(List<P> notReady, List<P> notLoaded, long nowMs)
        {
            string ready = notReady.Count > 0 ? UserText.WaitingReady(Names(notReady)) : "";
            string load = notLoaded.Count > 0 ? UserText.WaitingLoad(Names(notLoaded)) : "";
            if (ready.Length == 0) return Fit(load);
            if (load.Length == 0 || nowMs - _startMs < LoadWaitMs) return Fit(ready);
            return Fit(ready + " " + load);
        }
        long _lastNow;

        public StartVerdict TryStart(long nowMs)
        {
            var joiners = _order.Where(id => id != 0).Select(id => _p[id]).ToList();
            var notReady = joiners.Where(p => p.Loaded && !p.Ready).ToList();
            var notLoaded = joiners.Where(p => !p.Loaded).ToList();
            _lastNow = Math.Max(_lastNow, nowMs);
            if (notReady.Count > 0) return new StartVerdict(false, WaitText(notReady, notLoaded, nowMs), Array.Empty<byte>());
            if (notLoaded.Count == 0) return new StartVerdict(true, null, Array.Empty<byte>());
            if (nowMs - _startMs < LoadWaitMs) return new StartVerdict(false, Fit(UserText.WaitingLoad(Names(notLoaded))), Array.Empty<byte>());
            if (_armedAt == long.MinValue || nowMs - _armedAt > ArmMs)
            {
                _armedAt = nowMs;
                return new StartVerdict(false, Fit(UserText.StartWithout(Names(notLoaded))), Array.Empty<byte>());
            }
            var without = notLoaded.Select(p => p.Id).ToArray();
            var wasReady = _p.Values.Where(p => p.Ready).Select(p => p.Id).ToList();
            foreach (var id in without) RemovePlayer(id);
            foreach (var id in wasReady) if (_p.TryGetValue(id, out var p)) p.Ready = true;   // starting now: those who were ready stay ready
            return new StartVerdict(true, null, without);
        }

        /// <summary>State as of nowMs (the waiting line names late loaders once the load wait is over).</summary>
        public PickState State(long nowMs) { _lastNow = Math.Max(_lastNow, nowMs); return State(); }

        public PickState State()
        {
            var joiners = _order.Where(id => id != 0).Select(id => _p[id]).ToList();
            var notReady = joiners.Where(p => p.Loaded && !p.Ready).ToList();
            var notLoaded = joiners.Where(p => !p.Loaded).ToList();
            string waiting = WaitText(notReady, notLoaded, _lastNow);
            var players = _order.Select(id => _p[id])
                .Select(p => new PlayerPicks(p.Id, (byte)p.Share, p.Loaded, p.Ready, p.Picks.ToArray(), p.Forced.ToArray(), p.Rev)).ToArray();
            return new PickState(Seq, players, waiting);
        }
    }
}

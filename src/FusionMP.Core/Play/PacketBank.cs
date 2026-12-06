using System;
using System.Collections.Generic;
using FusionMP.Core.Level;

namespace FusionMP.Core.Play
{
    /// <summary>Why the host accepted or refused a friend's action (one reply per request, plan 3b).</summary>
    public enum Reason : byte { Ok, NoSun, Cooling, NotYours, Locked, UsedUp, Occupied, Refused, Unsupported, Stale, Busy, HostBusy }

    /// <summary>One seed packet of one player, as the host keeps it. Cd counts up to FullCd; ready when Cd >= FullCd.
    /// MaxUses = plantings before the cooldown starts (0 or 1: every planting); Uses = plantings since the last cooldown.
    /// Durability: a packet with a level limit (0 = none; the game's value, wired once the mod knows which cards use it).</summary>
    public sealed record Packet(int Type, bool Extra, int Cost, float FullCd, float Cd, int Uses, int MaxUses, int Durability)
    {
        public bool Ready => Cd >= FullCd;
    }

    /// <summary>The host's record of one friend's packets, keyed by (type, extra copy). Main thread only.</summary>
    public sealed class PacketBank
    {
        readonly List<Packet> _all;
        readonly HashSet<int> _locked;

        readonly HashSet<(int, bool)> _noData;

        public PacketBank(IEnumerable<Packet> packets, IEnumerable<int>? locked = null, IEnumerable<(int, bool)>? noData = null)
        {
            _all = new List<Packet>();
            foreach (var p in packets)
                if (Find(p.Type, p.Extra) < 0) _all.Add(p);   // one packet per (type, extra)
            _locked = new HashSet<int>(locked ?? Array.Empty<int>());
            _noData = new HashSet<(int, bool)>(noData ?? Array.Empty<(int, bool)>());
        }

        /// <summary>Picks the host had no game data for (left out of the bank; answered Unsupported).</summary>
        public IReadOnlyCollection<(int, bool)> NoData => _noData;

        public IReadOnlyList<Packet> All => _all;

        /// <summary>The packet type of a zombie card (I, Zombie): negative, so it never meets a plant's.</summary>
        public static int ZombieKey(int zombieType) => -1 - zombieType;

        /// <summary>The plant a card really plants. A level's own cards (hammer) report seed type 0 and carry their plant in
        /// the plant type (probe 2026-12-03: 1173 and 1179); every other card is its seed type.</summary>
        public static int CardKey(int seedType, int plantType) => seedType == 0 && plantType > 0 ? plantType : seedType;

        /// <summary>A plant card's price from the normal one: the expensive extra copy costs twice as much.</summary>
        public static int CardCost(int normalCost, bool extra) => extra && normalCost > 0 ? normalCost * 2 : normalCost;

        /// <summary>Picks plus the forced cards the friend's game placed. A forced card the friend has not unlocked gets no
        /// packet and is answered Locked. Packets start ready (cooldown full); <paramref name="data"/> gives cost, full
        /// cooldown and max uses (the game's values, extra-copy and per-plant rules included).</summary>
        public static PacketBank Build(IEnumerable<Pick> picks, IEnumerable<int> forcedPlaced, ISet<int> unlocked,
            Func<int, bool, (int cost, float cd, int maxUses)> data)
        {
            var list = new List<Packet>();
            var locked = new List<int>();
            var noData = new List<(int, bool)>();
            void Add(int type, bool extra)
            {
                var (cost, cd, max) = data(type, extra);
                if (cost < 0 && type >= 0) { noData.Add((type, extra)); return; }   // no game data: never a free packet (zombie cards may cost below 0)
                if (type < 0 && cd < 0f) { noData.Add((type, extra)); return; }
                list.Add(new Packet(type, extra, cost, cd, cd, 0, max, 0));
            }
            foreach (var p in picks) Add(p.Plant, p.IsExtra);
            foreach (var t in forcedPlaced)
            {
                if (unlocked.Contains(t)) Add(t, false);
                else locked.Add(t);
            }
            return new PacketBank(list, locked, noData);
        }

        int Find(int type, bool extra)
        {
            for (int i = 0; i < _all.Count; i++)
                if (_all[i].Type == type && _all[i].Extra == extra) return i;
            return -1;
        }

        /// <summary>Whether this packet may plant now with the shared sun. Order: ownership, cooldown, sun.</summary>
        public Reason Check(int type, bool extra, int sun)
        {
            int i = Find(type, extra);
            if (i < 0) return _noData.Contains((type, extra)) ? Reason.Unsupported : !extra && _locked.Contains(type) ? Reason.Locked : Reason.NotYours;
            var p = _all[i];
            if (!p.Ready) return Reason.Cooling;
            if (sun < p.Cost) return Reason.NoSun;
            return Reason.Ok;
        }

        /// <summary>The host planted with this packet: a use counts; once MaxUses plantings are made (1 when MaxUses is 0)
        /// the cooldown restarts and the count starts over (probe 3b f: maxUsedTimes is plantings per cooldown).</summary>
        public void Used(int type, bool extra)
        {
            int i = Find(type, extra);
            if (i < 0) throw new InvalidOperationException($"no packet {type}{(extra ? " (extra)" : "")}");
            var p = _all[i];
            int uses = p.Uses + 1;
            _all[i] = uses >= Math.Max(1, p.MaxUses) ? p with { Cd = 0f, Uses = 0 } : p with { Uses = uses };
        }

        /// <summary>Game time passed (scaled; nothing while paused). Cooldowns count up to full.</summary>
        public void Tick(float scaledDt)
        {
            if (!(scaledDt > 0f)) return;
            for (int i = 0; i < _all.Count; i++)
            {
                var p = _all[i];
                if (p.Cd < p.FullCd) _all[i] = p with { Cd = Math.Min(p.FullCd, p.Cd + scaledDt) };
            }
        }
    }
}

using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Play
{
    /// <summary>A card on a conveyor belt: the host's number for it and its plant.</summary>
    public sealed record BeltCard(uint Id, int Type);

    /// <summary>Who owns which belt card on a conveyor level (design 2026-12-03): new cards go to the players in turn, and
    /// everyone's cards together fill one belt. The host's own cards are here too (player 0). Main thread only.</summary>
    public sealed class BeltDeal
    {
        /// <summary>Dropped packets are numbered from here, belt cards below it.</summary>
        public const uint FirstDropId = 1_000_000;
        public static bool IsDropped(uint id) => id >= FirstDropId;
        /// <summary>A conveyor belt card's number (not a lawn drop, not a packet).</summary>
        public static bool IsBelt(uint id) => id != 0 && id < FirstDropId;

        /// <summary>The card on the mouse (its number, 0 for a packet) is the card this plant request was for. A request without a
        /// card number (a packet) matches only a packet.</summary>
        public static bool SameCard(uint requested, uint onMouse) => requested == onMouse;

        public const int Cap = 13;   // the game's belt (ConveyManager.CardUpdate)

        readonly List<byte> _order = new List<byte>();
        readonly Dictionary<byte, List<BeltCard>> _cards = new Dictionary<byte, List<BeltCard>>();
        readonly Dictionary<byte, string> _names = new Dictionary<byte, string>();
        int _turn;   // index in _order of the next to receive
        const byte Parked = 100;   // numbers for members whose number a newcomer took while they were away

        public string NameOf(byte player) => _names.TryGetValue(player, out var n) ? n : "";

        /// <summary>A named player under this number: back under it or a new one with its cards and place; a newcomer on a
        /// waiting player's number does not get that player's cards (review 2026-12-04).</summary>
        public void Seat(byte id, string name)
        {
            bool Same(byte k) => string.Equals(NameOf(k), name, System.StringComparison.OrdinalIgnoreCase);
            if (_cards.ContainsKey(id) && Same(id)) return;
            if (_cards.ContainsKey(id))
            {
                byte park = Parked;
                while (_cards.ContainsKey(park)) park++;
                Rekey(id, park);
            }
            foreach (var other in _order)
                if (Same(other)) { Rekey(other, id); return; }
            Join(id);
            _names[id] = name;
        }

        public IReadOnlyList<byte> Players => _order;
        /// <summary>One belt for everyone (conveyor levels, owner 2026-12-05): every player sees every card and the first
        /// to use one takes it. Vasebreaker keeps cards per player.</summary>
        public bool Shared { get; init; }
        readonly List<BeltCard> _pool = new List<BeltCard>();

        public int Total => Shared ? _pool.Count : _cards.Values.Sum(l => l.Count);

        /// <summary>Whether another card may come; <paramref name="others"/> = cards on the belt outside the deal.</summary>
        public bool CanAdd(int others) => Shared || _order.Count > 0 && Total + others < Cap;

        /// <summary>A new player goes to the end of the turn order.</summary>
        public void Join(byte player)
        {
            if (_cards.ContainsKey(player)) return;
            _order.Add(player);
            _cards[player] = new List<BeltCard>();
        }

        public byte Deal(uint id, int type)
        {
            if (Shared) { _pool.Add(new BeltCard(id, type)); return 0; }
            if (_turn >= _order.Count) _turn = 0;
            byte to = _order[_turn++];
            _cards[to].Add(new BeltCard(id, type));
            return to;
        }

        /// <summary>A card a player took off the lawn (Vasebreaker): it is that player's, outside any turn order.</summary>
        public void Give(byte player, uint id, int type)
        {
            if (!_cards.TryGetValue(player, out var l)) _cards[player] = l = new List<BeltCard>();
            l.Add(new BeltCard(id, type));
        }

        /// <summary>Vasebreaker: takes back the cards of players who are gone, so they can lie on the lawn again.</summary>
        public IReadOnlyList<BeltCard> Reclaim(System.Func<byte, bool> present)
        {
            var back = new List<BeltCard>();
            foreach (var id in _cards.Keys.Where(k => !present(k)).ToList())
            {
                back.AddRange(_cards[id]);
                _cards.Remove(id);
                _order.Remove(id);
            }
            return back;
        }

        public IReadOnlyList<BeltCard> Of(byte player) => Shared ? _pool : _cards.TryGetValue(player, out var l) ? l : (IReadOnlyList<BeltCard>)System.Array.Empty<BeltCard>();

        public bool TryGet(byte player, uint id, out int type)
        {
            foreach (var c in Of(player))
                if (c.Id == id) { type = c.Type; return true; }
            type = 0;
            return false;
        }

        public bool Use(byte player, uint id) => Shared ? _pool.RemoveAll(c => c.Id == id) > 0 : _cards.TryGetValue(player, out var l) && l.RemoveAll(c => c.Id == id) > 0;

        /// <summary>A special card changed this card's plant on the host's belt (Chaos, Upgrade): the deal follows, so a friend's
        /// request for it names the plant the card really has. False when there is no such card or it already is this plant.</summary>
        public bool Retype(uint id, int type)
        {
            bool changed = false;
            bool Fix(List<BeltCard> l)
            {
                for (int i = 0; i < l.Count; i++)
                    if (l[i].Id == id) { if (l[i].Type == type) return false; l[i] = l[i] with { Type = type }; return true; }
                return false;
            }
            changed |= Fix(_pool);
            foreach (var l in _cards.Values) changed |= Fix(l);
            return changed;
        }

        /// <summary>What a belt message would say about these cards: their numbers and plants (a retyped card is news).</summary>
        public static string Signature(IEnumerable<BeltCard> cards) => string.Join(",", cards.Select(c => c.Id + ":" + c.Type));

        /// <summary>The card is gone from the game (the host used its own).</summary>
        public void Remove(uint id)
        {
            _pool.RemoveAll(c => c.Id == id);
            foreach (var l in _cards.Values) l.RemoveAll(c => c.Id == id);
        }

        /// <summary>The level goes on without this player: its cards are dealt to the others in turn.</summary>
        public void Drop(byte player)
        {
            int i = _order.IndexOf(player);
            if (i < 0) return;
            var left = _cards[player];
            _order.RemoveAt(i);
            _cards.Remove(player);
            _names.Remove(player);
            if (i < _turn) _turn--;
            if (_order.Count == 0) { _turn = 0; return; }
            foreach (var c in left) Deal(c.Id, c.Type);
        }

        /// <summary>A player who came back under a new id keeps its cards and place.</summary>
        public void Rekey(byte from, byte to)
        {
            int i = _order.IndexOf(from);
            if (i < 0 || from == to || _cards.ContainsKey(to)) return;
            _order[i] = to;
            _cards[to] = _cards[from];
            _cards.Remove(from);
            if (_names.TryGetValue(from, out var name)) { _names[to] = name; _names.Remove(from); }
        }

        /// <summary>Cards of this plant held by everyone but <paramref name="except"/>.</summary>
        public int CountOf(int type, byte except) => Shared ? 0 : _cards.Where(kv => kv.Key != except).Sum(kv => kv.Value.Count(c => c.Type == type));
    }
}

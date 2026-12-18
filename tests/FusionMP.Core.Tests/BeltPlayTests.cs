using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Conveyor levels: the belt message, and planting a belt card.</summary>
    public static class BeltPlayTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        [Test]
        public static void BeltState_RoundTrip_AndCap()
        {
            var s = new BeltState(3, new[] { new BeltCard(7, 13), new BeltCard(8, 13) });
            var back = (BeltState)RoundTrip(s);
            Check.Equal(3u, back.LevelSeq);
            Check.True(s.Cards.SequenceEqual(back.Cards), "cards");
            Check.Equal((ushort)27, (ushort)MsgType.BeltState);
            var tooMany = new BeltState(3, Enumerable.Range(1, 14).Select(i => new BeltCard((uint)i, 1)).ToArray());
            try { MessageCodec.ToPayload(tooMany); Check.True(false, "14 cards written"); } catch (ArgumentException) { }   // writers refuse what readers refuse
        }

        [Test]
        public static void BeltState_CarriesWhereEachCardSitsOnTheHostsBelt()
        {
            // A friend who joins mid-level puts its cards where the host's are instead of sliding them in from the start
            // (position audit 2026-12-08: up to 7 units off for ~15 s). NaN = the host has no spot for that card.
            var s = new BeltState(3, new[] { new BeltCard(7, 13), new BeltCard(8, 13) }) { Xs = new[] { -6.25f, float.NaN } };
            var back = (BeltState)RoundTrip(s);
            Check.Equal(2, back.Xs.Length);
            Check.True(back.Xs[0] == -6.25f && float.IsNaN(back.Xs[1]), "spots " + string.Join(",", back.Xs));
            var none = (BeltState)RoundTrip(new BeltState(3, new[] { new BeltCard(7, 13) }));
            Check.True(none.Xs.Length == 1 && float.IsNaN(none.Xs[0]), "no spots sent: NaN for each card");
        }

        sealed class Lawn : IPlayBoard
        {
            public readonly List<string> Placed = new List<string>();
            public bool Fails, Full;
            public int Sun => 0;
            public bool Occupied(int row, int col, int type) => Full;
            public bool Place(int row, int col, int type, int owner, int cost) { if (Fails) return false; Placed.Add($"{type}@{row},{col}:{owner}:{cost}"); return true; }
            public bool Remove(uint id) => false;
            public bool Collect(uint id) => false;
            public Reason Move(uint id, int row, int col, int owner) => Reason.Refused;
            public Reason Hammer(float x, float y, int owner) => Reason.Refused;
            public bool PlaceZombie(int row, int col, int type, int owner, int cost) => false;
            public bool Break(int row, int col) => false;
            public int TakeDrop(uint id) => -1;
            public bool Steer(int rows, int columns) => false;
            public bool Select(uint id) => false;
            public Reason WheelLoad(uint id, int owner) => Reason.Unsupported;
            public Reason WheelUnload(int row, int col, int owner) => Reason.Unsupported;
            public Reason UseCard(int card, int type, int row, int col, int owner) => Reason.Unsupported;
            public Reason Upgrade(int card, int owner) => Reason.Unsupported;
            public Reason UseSpecial(uint id, int kind, int owner) => Reason.Unsupported;
        }

        static readonly PacketBank NoPackets = PacketBank.Build(Array.Empty<Core.Level.Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
        static ActionRequest Plant(int type, uint card) => new ActionRequest(1, 1, ActionKind.Plant, type, false, 2, 3, card);
        static BeltDeal Deal() { var d = new BeltDeal(); d.Join(0); d.Join(1); d.Deal(10, 13); d.Deal(11, 12); return d; }

        [Test]
        public static void BeltPlant_OwnCard_PlantsFree_UsesThatCard()
        {
            var lawn = new Lawn(); var deal = Deal();
            var r = PlayRules.Handle(NoPackets, lawn, Plant(12, 11), 1, deal);
            Check.Equal(Reason.Ok, r.Reason);
            Check.Equal("12@2,3:1:0", string.Join(";", lawn.Placed));
            Check.Equal(0, deal.Of(1).Count);
        }

        [Test]
        public static void BeltPlant_NotThatPlayersCard_NotYours()
        {
            var lawn = new Lawn(); var deal = Deal();
            Check.Equal(Reason.NotYours, PlayRules.Handle(NoPackets, lawn, Plant(13, 10), 1, deal).Reason);   // the host's card
            Check.Equal(Reason.NotYours, PlayRules.Handle(NoPackets, lawn, Plant(13, 11), 1, deal).Reason);   // another plant than the card's
            Check.Equal(Reason.NotYours, PlayRules.Handle(NoPackets, lawn, Plant(12, 99), 1, deal).Reason);   // redealt or used
            Check.Equal(0, lawn.Placed.Count);
        }

        [Test]
        public static void BeltPlant_Refusal_KeepsTheCard()
        {
            var deal = Deal();
            Check.Equal(Reason.Occupied, PlayRules.Handle(NoPackets, new Lawn { Full = true }, Plant(12, 11), 1, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(NoPackets, new Lawn { Fails = true }, Plant(12, 11), 1, deal).Reason);
            Check.Equal(1, deal.Of(1).Count);
        }

        [Test]
        public static void FriendPending_PlantNamesItsCard()
        {
            var p = new FriendPending();
            Check.Equal(42u, p.Plant(1, 12, false, 2, 3, 0, 42)!.EntityId);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Plan 3b Task 3: what the host does with one friend request, against a fake lawn.</summary>
    public static class PlayRulesTests
    {
        internal sealed class FakeBoard : IPlayBoard
        {
            public readonly Dictionary<(int, int), (int Type, int Owner)> Cells = new Dictionary<(int, int), (int, int)>();
            public readonly HashSet<uint> Plants = new HashSet<uint>(), Coins = new HashSet<uint>();
            public int Sun { get; set; } = 1000;
            public byte Facing;
            public void SetFacing(byte facing) => Facing = facing;
            public Reason TowerUpgrade(uint id, int choice, int owner) { Commands.Add($"tower {id}:{choice}@{owner}"); return Reason.Ok; }
            public bool PlaceFails;
            public bool Occupied(int row, int col, int type) => Cells.ContainsKey((row, col));
            public bool Place(int row, int col, int type, int owner, int cost)
            {
                if (PlaceFails) return false;
                Cells[(row, col)] = (type, owner); Sun -= cost; return true;
            }
            public bool Remove(uint id) => Plants.Remove(id);
            public Reason MoveAnswer = Reason.Ok;
            public readonly List<string> Moves = new List<string>();
            public Reason Move(uint id, int row, int col, int owner)
            {
                if (!Plants.Contains(id)) return Reason.Refused;
                if (MoveAnswer == Reason.Ok) Moves.Add($"{id}->{row},{col}:{owner}");
                return MoveAnswer;
            }
            public bool Collect(uint id) => Coins.Remove(id);
            public readonly List<string> Zombies = new List<string>();
            public readonly System.Collections.Generic.HashSet<(int, int)> Broken = new();
            public readonly System.Collections.Generic.Dictionary<uint, int> Drops = new();
            public bool Break(int row, int col) => Broken.Add((row, col));
            public readonly System.Collections.Generic.List<string> Commands = new();
            public bool Steer(int rows, int columns) { Commands.Add($"steer {rows},{columns}"); return true; }
            public bool Select(uint id) { Commands.Add("select " + id); return true; }
            public Reason WheelAnswer = Reason.Ok;
            public Reason WheelLoad(uint id, int owner) { Commands.Add($"load {id}:{owner}"); return WheelAnswer; }
            public Reason WheelUnload(int row, int col, int owner) { Commands.Add($"unload {row},{col}:{owner}"); return WheelAnswer; }
            public Reason UseCard(int card, int type, int row, int col, int owner) { Commands.Add($"card {card}:{type}@{row},{col}:{owner}"); return Reason.Ok; }
            public Reason Upgrade(int card, int owner) { Commands.Add($"upgrade {card}:{owner}"); return card == 0 ? Reason.Ok : Reason.NoSun; }
            public Reason SpecialAnswer = Reason.Ok;
            public Reason UseSpecial(uint id, int kind, int owner) { Commands.Add($"special {id}:{kind}:{owner}"); return SpecialAnswer; }
            public int TakeDrop(uint id) => Drops.Remove(id, out var t) ? t : -1;
            public bool PlaceZombie(int row, int col, int type, int owner, int cost) { if (row > 4) return false; Zombies.Add($"{type}@{row}:{owner}"); Sun -= cost; return true; }
            public readonly List<string> Hits = new List<string>();
            public Reason Hammer(float x, float y, int owner) { Hits.Add(x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "," + y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ":" + owner); return Reason.Ok; }
        }

        static (int, float, int) Data(int t, bool x) => (100, 7.5f, 0);
        static PacketBank Bank(params int[] types) => PacketBank.Build(types.Select(t => new Pick(t, false)), Array.Empty<int>(), new HashSet<int>(), Data);
        static ActionRequest Plant(ushort req, int type, short row, short col) => new ActionRequest(1, req, ActionKind.Plant, type, false, row, col, 0);

        [Test]
        public static void Play_Plant_PaysSunStartsCooldownOwnerSet()
        {
            var board = new FakeBoard(); var bank = Bank(0);
            var r = PlayRules.Handle(bank, board, Plant(1, 0, 2, 3), 2);
            Check.Equal(Reason.Ok, r.Reason); Check.Equal((ushort)1, r.ReqId); Check.Equal(1u, r.LevelSeq);
            Check.Equal((0, 2), board.Cells[(2, 3)]);
            Check.Equal(900, board.Sun);
            Check.Equal(Reason.Cooling, bank.Check(0, false, 1000));
        }

        [Test]
        public static void Play_SecondRequestSameCell_Occupied()
        {
            var board = new FakeBoard(); var a = Bank(0); var b = Bank(1);
            Check.Equal(Reason.Ok, PlayRules.Handle(a, board, Plant(1, 0, 2, 3), 1).Reason);
            var second = PlayRules.Handle(b, board, Plant(1, 1, 2, 3), 2);
            Check.Equal(Reason.Occupied, second.Reason);
            Check.Equal(900, board.Sun);                              // one payment
            Check.Equal(Reason.Ok, b.Check(1, false, 1000));         // the loser's cooldown did not start
        }

        [Test]
        public static void Play_Refusals_LeaveSunAndCooldown()
        {
            var board = new FakeBoard { Sun = 50 }; var bank = Bank(0);
            Check.Equal(Reason.NoSun, PlayRules.Handle(bank, board, Plant(1, 0, 0, 0), 1).Reason);
            Check.Equal(Reason.NotYours, PlayRules.Handle(bank, board, Plant(2, 5, 0, 0), 1).Reason);
            board.Sun = 1000; board.PlaceFails = true;
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, Plant(3, 0, 0, 0), 1).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, Plant(4, 0, -1, 0), 1).Reason);   // off the lawn
            Check.Equal(Reason.Ok, bank.Check(0, false, 1000));
            Check.Equal(1000, board.Sun);
            Check.Equal(0, board.Cells.Count);
        }

        [Test]
        public static void Play_ReasonTexts_ShortAndPresent()
        {
            // The friend sees why the host refused (plan 3b: short texts in UserText).
            foreach (Reason r in Enum.GetValues(typeof(Reason)))
            {
                string t = Session.UserText.PlayRefused(r);
                if (r == Reason.Ok) { Check.Equal("", t); continue; }
                Check.True(t.Length > 0 && t.Length <= 40, $"{r}: \"{t}\"");
            }
            Check.Equal("Not enough sun.", Session.UserText.PlayRefused(Reason.NoSun));
            Check.True(Session.UserText.PlayingOn("Alice").Contains("Alice"), "names the host");
            Check.True(Session.UserText.PlayNotYet.Length <= 40, "not-yet text short");
        }

        [Test]
        public static void Play_Move_GloveRequest()
        {
            // Stage 3e: a friend's glove names its plant and the target cell; it costs no sun and no packet.
            var board = new FakeBoard(); board.Plants.Add(7); var bank = Bank(0);
            var q = new ActionRequest(1, 5, ActionKind.Move, 0, false, 2, 4, 7);
            var r = PlayRules.Handle(bank, board, q, 3);
            Check.Equal(Reason.Ok, r.Reason); Check.Equal(7u, r.EntityId);
            Check.Equal("7->2,4:3", board.Moves.Single());
            Check.Equal(1000, board.Sun);
            Check.Equal(Reason.Ok, bank.Check(0, false, 1000));
            board.MoveAnswer = Reason.Cooling;
            Check.Equal(Reason.Cooling, PlayRules.Handle(bank, board, q, 3).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, q with { EntityId = 99 }, 3).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, q with { Row = -1 }, 3).Reason);
        }

        [Test]
        public static void Play_Hammer_SwingsAtTheSpot()
        {
            // The request carries the world point in hundredths: Col = x, Row = y.
            var board = new FakeBoard(); var bank = Bank(0);
            var r = PlayRules.Handle(bank, board, new ActionRequest(1, 3, ActionKind.Hammer, 0, false, -279, 56, 0), 2);
            Check.Equal(Reason.Ok, r.Reason);
            Check.Equal("0.56,-2.79:2", board.Hits.Single());
            Check.Equal(1000, board.Sun);
        }

        [Test]
        public static void Play_Zombie_PlacedFromItsCard()
        {
            // I, Zombie (3g): a zombie card is a packet keyed apart from plants; the game's negative cost gives sun.
            var board = new FakeBoard { Sun = 100 };
            var bank = new PacketBank(new[] { new Packet(PacketBank.ZombieKey(0), false, -25, 3f, 3f, 0, 0, 0) });
            var q = new ActionRequest(1, 1, ActionKind.Zombie, 0, false, 2, 0, 0);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, q, 1).Reason);
            Check.Equal("0@2:1", board.Zombies.Single());
            Check.Equal(125, board.Sun);
            Check.Equal(Reason.Cooling, PlayRules.Handle(bank, board, q, 1).Reason);
            bank.Tick(3f);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, q with { Row = 7 }, 1).Reason);
            Check.Equal(Reason.NotYours, PlayRules.Handle(bank, board, q with { PlantType = 2 }, 1).Reason);
            Check.True(PacketBank.ZombieKey(0) < 0 && PacketBank.ZombieKey(0) != PacketBank.ZombieKey(1), "never a plant's type");
        }

        [Test]
        public static void Play_EveryRequestOneReply()
        {
            var board = new FakeBoard(); board.Plants.Add(7); board.Coins.Add(9);
            var bank = Bank(0);
            var reqs = new[]
            {
                Plant(1, 0, 1, 1), Plant(2, 0, 1, 2),
                new ActionRequest(1, 3, ActionKind.Shovel, 0, false, 0, 0, 7), new ActionRequest(1, 4, ActionKind.Shovel, 0, false, 0, 0, 7),
                new ActionRequest(1, 5, ActionKind.Collect, 0, false, 0, 0, 9), new ActionRequest(1, 6, ActionKind.Collect, 0, false, 0, 0, 9),
            };
            var replies = reqs.Select(q => PlayRules.Handle(bank, board, q, 1)).ToArray();
            Check.True(replies.Select(x => x.ReqId).SequenceEqual(reqs.Select(x => x.ReqId)), "one reply per request, same ids");
            Check.True(replies.Select(x => x.Reason).SequenceEqual(new[] { Reason.Ok, Reason.Cooling, Reason.Ok, Reason.Refused, Reason.Ok, Reason.Refused }),
                "reasons: " + string.Join(",", replies.Select(x => x.Reason)));
            Check.Equal(7u, replies[2].EntityId);
        }
    }
}

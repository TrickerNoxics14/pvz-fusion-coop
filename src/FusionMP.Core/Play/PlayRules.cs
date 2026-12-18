using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    /// <summary>The host's lawn as the play rules see it (the mod implements it with game calls; tests with a fake).</summary>
    public interface IPlayBoard
    {
        /// <summary>The shared sun pool (the host's Board.theSun).</summary>
        int Sun { get; }
        /// <summary>The game's own cell check says no plant of this type may go here (fusion and stacking allowed by the game are not occupied).</summary>
        bool Occupied(int row, int col, int type);
        /// <summary>Places the plant as a local click would, for this owner, and spends <paramref name="cost"/> sun. False when the game refused.</summary>
        bool Place(int row, int col, int type, int owner, int cost);
        /// <summary>Shovels this plant as the game's shovel does. False when it is gone or not a plant.</summary>
        bool Remove(uint id);
        /// <summary>Collects this sun or coin as a local click would. False when it is gone or already collected.</summary>
        bool Collect(uint id);
        /// <summary>The glove: moves this plant to a cell (fusing when the game would), for this player. Ok, Cooling (that
        /// player's glove), Occupied, Unsupported or Refused; nothing changed unless Ok.</summary>
        Reason Move(uint id, int row, int col, int owner);
        /// <summary>The hammer swung at this world point for this player.</summary>
        Reason Hammer(float x, float y, int owner);
        /// <summary>I, Zombie: a zombie into this row for this player, charging the card's cost (negative = gives sun).</summary>
        bool PlaceZombie(int row, int col, int type, int owner, int cost);
        /// <summary>Vasebreaker: breaks the vase on this cell. False when there is none (or it is already breaking).</summary>
        bool Break(int row, int col);
        /// <summary>Takes this card off the lawn for a player. Its plant, or -1 when it is gone or the host holds it.</summary>
        int TakeDrop(uint id);
        /// <summary>Zombies vs Zombies: moves the steered zombie one cell (rows, columns). False when there is none.</summary>
        bool Steer(int rows, int columns);
        /// <summary>Zombies vs Zombies: takes the form of this zombie. False when it is gone or not one that can be taken.</summary>
        bool Select(uint id);
        /// <summary>The Gods levels: presses the upgrade card at this place in the bank (shared sun).</summary>
        Reason Upgrade(int card, int owner);
        /// <summary>Tower defense: an upgrade button (1, 2 or 3) on the tower with this id.</summary>
        Reason TowerUpgrade(uint id, int choice, int owner) => Reason.Unsupported;
        /// <summary>The facing that came with the request being handled (0 = none), for the plant it places or moves.</summary>
        void SetFacing(byte facing) { }
        /// <summary>Plants from the host's card at this place in its bank, which must still show this plant.</summary>
        Reason UseCard(int card, int type, int row, int col, int owner);
        /// <summary>The wheelbarrow's first use for this player: the game lifts this plant into the player's own barrow (it
        /// leaves the lawn). Ok, Refused (no plant the barrow takes, or the barrow already carries one), Unsupported or
        /// HostBusy; nothing changed unless Ok.</summary>
        Reason WheelLoad(uint id, int owner);
        /// <summary>The wheelbarrow's second use for this player: the game sets the carried plant down on this cell. Ok,
        /// Occupied (it stays in the barrow, as in the game), Refused (nothing carried), Unsupported or HostBusy.</summary>
        Reason WheelUnload(int row, int col, int owner);
        /// <summary>A conveyor level's special card (belt number, FunctionCardType): the game's own click on it, once. Ok, or Refused
        /// when it is gone, used already or not of that kind.</summary>
        Reason UseSpecial(uint id, int kind, int owner);
    }

    /// <summary>What the host does with one friend request (plan 3b): exactly one reply, nothing changed unless Ok.</summary>
    public static class PlayRules
    {
        /// <summary>The other rows one planting also fills: the whole column (column levels) or the opposite row (mirror
        /// levels), as a click does there (measured 2026-12-04).</summary>
        public static System.Collections.Generic.IReadOnlyList<int> RuleRows(int row, int rows, bool column, bool mirror)
        {
            var l = new System.Collections.Generic.List<int>();
            if (column) { for (int r = 0; r < rows; r++) if (r != row) l.Add(r); }
            else if (mirror && rows - 1 - row != row && rows - 1 - row >= 0) l.Add(rows - 1 - row);
            return l;
        }

        /// <summary>The tool a request uses whose recharge is the player's own (owner 2026-12-09), or null: the glove's move,
        /// the hammer's swing, the wheelbarrow's lift (a recharging barrow cannot be picked up; setting the load down needs
        /// no new pick-up check). The shovel has no recharge in 4.2 (Shovel.Use never starts one).</summary>
        public static ToolKind? ToolOf(ActionKind k) => k switch
        {
            ActionKind.Move => ToolKind.Glove,
            ActionKind.Hammer => ToolKind.Hammer,
            ActionKind.WheelLoad => ToolKind.Wheel,
            _ => null,
        };

        /// <summary>One request. <paramref name="tools"/>: each player's own tool recharges; a tool still recharging for this
        /// player is refused (Cooling) before the lawn is touched.</summary>
        public static ActionReply Handle(PacketBank bank, IPlayBoard board, ActionRequest q, int playerId, BeltDeal? belt = null, ToolTimers? tools = null)
        {
            board.SetFacing(q.Facing);
            ActionReply R(Reason r) => new ActionReply(q.LevelSeq, q.ReqId, r, q.EntityId);
            if (tools != null && ToolOf(q.Kind) is ToolKind tool && !tools.Ready((byte)playerId, tool)) return R(Reason.Cooling);
            switch (q.Kind)
            {
                case ActionKind.Plant when belt != null:   // a conveyor level: the request names a card on this player's belt
                {
                    byte who = (byte)playerId;
                    if (!belt.TryGet(who, q.EntityId, out int type) || type != q.PlantType) return R(Reason.NotYours);
                    if (q.Row < 0 || q.Col < 0) return R(Reason.Refused);
                    if (board.Occupied(q.Row, q.Col, type)) return R(Reason.Occupied);
                    if (!board.Place(q.Row, q.Col, type, playerId, 0)) return R(Reason.Refused);
                    belt.Use(who, q.EntityId);
                    return R(Reason.Ok);
                }
                case ActionKind.Plant:
                {
                    var why = bank.Check(q.PlantType, q.Extra, board.Sun);
                    if (why != Reason.Ok) return R(why);
                    if (q.Row < 0 || q.Col < 0) return R(Reason.Refused);
                    if (board.Occupied(q.Row, q.Col, q.PlantType)) return R(Reason.Occupied);
                    int cost = 0;
                    foreach (var p in bank.All) if (p.Type == q.PlantType && p.Extra == q.Extra) cost = p.Cost;
                    if (!board.Place(q.Row, q.Col, q.PlantType, playerId, cost)) return R(Reason.Refused);
                    bank.Used(q.PlantType, q.Extra);
                    return R(Reason.Ok);
                }
                case ActionKind.Shovel: return R(board.Remove(q.EntityId) ? Reason.Ok : Reason.Refused);
                case ActionKind.Collect: return R(board.Collect(q.EntityId) ? Reason.Ok : Reason.Refused);
                case ActionKind.Break: return R(board.Break(q.Row, q.Col) ? Reason.Ok : Reason.Refused);
                case ActionKind.Take:   // first to ask gets it: the card is then this player's, like a card on its belt
                {
                    if (belt == null) return R(Reason.Unsupported);
                    int type = board.TakeDrop(q.EntityId);
                    if (type < 0) return R(Reason.Refused);
                    belt.Give((byte)playerId, q.EntityId, type);
                    return R(Reason.Ok);
                }
                case ActionKind.Steer:
                    if (System.Math.Abs((int)q.Row) + System.Math.Abs((int)q.Col) != 1) return R(Reason.Refused);
                    return R(board.Steer(q.Row, q.Col) ? Reason.Ok : Reason.Refused);
                case ActionKind.Select: return R(board.Select(q.EntityId) ? Reason.Ok : Reason.Refused);
                case ActionKind.Zombie:
                {
                    int key = PacketBank.ZombieKey(q.PlantType);
                    var why = bank.Check(key, false, board.Sun);
                    if (why != Reason.Ok) return R(why);
                    if (q.Row < 0) return R(Reason.Refused);
                    int cost = 0;
                    foreach (var p in bank.All) if (p.Type == key) cost = p.Cost;
                    if (!board.PlaceZombie(q.Row, q.Col, q.PlantType, playerId, cost)) return R(Reason.Refused);
                    bank.Used(key, false);
                    return R(Reason.Ok);
                }
                case ActionKind.Hammer: return R(board.Hammer(q.Col / 100f, q.Row / 100f, playerId));
                case ActionKind.Move:
                    if (q.Row < 0 || q.Col < 0) return R(Reason.Refused);
                    return R(board.Move(q.EntityId, q.Row, q.Col, playerId));
                case ActionKind.TowerUpgrade: return R(q.Col < 1 || q.Col > 3 ? Reason.Refused : board.TowerUpgrade(q.EntityId, q.Col, playerId));
                case ActionKind.Upgrade: return R(q.Col < 0 ? Reason.Refused : board.Upgrade(q.Col, playerId));
                case ActionKind.WheelLoad: return R(board.WheelLoad(q.EntityId, playerId));
                case ActionKind.WheelUnload: return R(q.Row < 0 || q.Col < 0 ? Reason.Refused : board.WheelUnload(q.Row, q.Col, playerId));
                case ActionKind.Card: return R(q.Row < 0 || q.Col < 0 || q.EntityId > 255 ? Reason.Refused : board.UseCard((int)q.EntityId, q.PlantType, q.Row, q.Col, playerId));
                case ActionKind.Special:   // a special card on the belt: the host's game clicks it once
                    if (belt == null) return R(Reason.Unsupported);
                    if (!BeltDeal.IsBelt(q.EntityId) || q.PlantType < 1 || q.PlantType > BeltPose.MaxKind) return R(Reason.Refused);
                    return R(board.UseSpecial(q.EntityId, q.PlantType, playerId));
                default: return R(Reason.Unsupported);
            }
        }
    }
}

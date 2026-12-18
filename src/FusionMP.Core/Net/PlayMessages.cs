using System;
using System.IO;
using FusionMP.Core.Play;

namespace FusionMP.Core.Net
{
    /// <summary>Limits for play messages (plan 3b Task 3). Writers refuse what readers refuse.</summary>
    public static class PlayCaps
    {
        public const int MaxPackets = 64;
    }

    /// <summary>WheelLoad: the wheelbarrow lifts plant EntityId into this friend's barrow; WheelUnload: it sets the carried
    /// plant down on (Row, Col). The game's barrow is two uses, so are these (owner 2026-12-09).</summary>
    public enum ActionKind : byte { Plant = 1, Shovel = 2, Collect = 3, Move = 4, Hammer = 5, Zombie = 6, Break = 7, Take = 8, Steer = 9, Select = 10, Upgrade = 11, WheelLoad = 12, Card = 13, WheelUnload = 14, Special = 15, TowerUpgrade = 16 }

    /// <summary>Friend to host: plant from a packet on a cell, shovel a plant (EntityId), collect a coin (EntityId) move a plant (EntityId) to a cell with the glove, swing the hammer at a world point (Col = x, Row = y, hundredths), or send a zombie of PlantType (a zombie type) into Row (I, Zombie).</summary>
    public sealed record ActionRequest(uint LevelSeq, ushort ReqId, ActionKind Kind, int PlantType, bool Extra, short Row, short Col, uint EntityId) : IMessage
    {
        public MsgType Type => MsgType.ActionRequest;

        /// <summary>Tower defense: the way the friend's plant is to face (the game's Towards + 1); 0 = not said.</summary>
        public byte Facing { get; init; }

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(ReqId); w.Write((byte)Kind); w.Write(PlantType); w.Write(Extra); w.Write(Row); w.Write(Col); w.Write(EntityId); w.Write(Facing);
        }

        public static ActionRequest Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); ushort id = r.ReadUInt16();
            byte k = r.ReadByte();
            if (k < 1 || k > (byte)ActionKind.TowerUpgrade) throw new FrameException("bad action kind " + k);
            var q = new ActionRequest(seq, id, (ActionKind)k, r.ReadInt32(), Wire.ReadBool(r), r.ReadInt16(), r.ReadInt16(), r.ReadUInt32());
            byte facing = r.ReadByte();
            if (facing > 4) throw new FrameException("bad facing " + facing);
            return q with { Facing = facing };
        }
    }

    /// <summary>One of the lawn's upgrade cards (The Gods levels): the plant it shows now and its price.</summary>
    public sealed record UpgradeCard(int Plant, int Cost);

    /// <summary>Host to friends: the upgrade cards, in bank order.</summary>
    public sealed record UpgradeState(uint LevelSeq, UpgradeCard[] Cards) : IMessage
    {
        public MsgType Type => MsgType.UpgradeState;

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq);
            MWire.WCount(w, Cards.Length, PlayCaps.MaxPackets, "upgrade cards");
            foreach (var c in Cards) { w.Write(c.Plant); w.Write(c.Cost); }
        }

        public static UpgradeState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            var cards = new UpgradeCard[MWire.Count(r, PlayCaps.MaxPackets, "upgrade cards")];
            for (int i = 0; i < cards.Length; i++) cards[i] = new UpgradeCard(r.ReadInt32(), r.ReadInt32());
            return new UpgradeState(seq, cards);
        }
    }

    /// <summary>A card lying on the lawn (Vasebreaker): the host's number for it, its plant, where it is.</summary>
    public sealed record DropCard(uint Id, int Type, float X, float Y);

    /// <summary>Host to friends: every card lying on the lawn now. A card no longer listed is gone (taken or faded).</summary>
    public sealed record DropState(uint LevelSeq, DropCard[] Cards) : IMessage
    {
        public const int MaxCards = 64;
        public MsgType Type => MsgType.DropState;

        public void Write(BinaryWriter w)
        {
            if (Cards == null || Cards.Length > MaxCards) throw new ArgumentException("too many dropped cards");
            w.Write(LevelSeq); w.Write((byte)Cards.Length);
            foreach (var c in Cards) { w.Write(c.Id); w.Write(c.Type); w.Write(c.X); w.Write(c.Y); }
        }

        public static DropState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            int n = r.ReadByte();
            if (n > MaxCards) throw new FrameException("too many dropped cards " + n);
            var cards = new DropCard[n];
            for (int i = 0; i < n; i++)
            {
                var c = new DropCard(r.ReadUInt32(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle());
                if (!float.IsFinite(c.X) || !float.IsFinite(c.Y)) throw new FrameException("bad card position");
                cards[i] = c;
            }
            return new DropState(seq, cards);
        }
    }

    /// <summary>Host to friend: exactly one per request.</summary>
    public sealed record ActionReply(uint LevelSeq, ushort ReqId, Reason Reason, uint EntityId) : IMessage
    {
        public MsgType Type => MsgType.ActionReply;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(ReqId); w.Write((byte)Reason); w.Write(EntityId); }

        public static ActionReply Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); ushort id = r.ReadUInt16();
            byte b = r.ReadByte();
            if (b > (byte)Reason.HostBusy) throw new FrameException("bad reason " + b);
            return new ActionReply(seq, id, (Reason)b, r.ReadUInt32());
        }
    }

    /// <summary>Host to one friend: that friend's own recharge of one tool (owner 2026-12-09: a timer per player), as the
    /// game started it on the host (Cd of FullCd; Cd >= FullCd = ready), and what its wheelbarrow carries (a plant type,
    /// -1 = empty; only for the wheelbarrow). The friend's slot shows it and its game refuses a pick-up while it runs.</summary>
    public sealed record ToolState(uint LevelSeq, ToolKind Tool, float FullCd, float Cd, int Carried) : IMessage
    {
        public MsgType Type => MsgType.ToolState;

        public void Write(BinaryWriter w)
        {
            if (!Enum.IsDefined(typeof(ToolKind), Tool)) throw new ArgumentException("bad tool " + (int)Tool);
            if (!Good(FullCd) || !Good(Cd)) throw new ArgumentException($"bad tool recharge {Cd} of {FullCd}");
            if (Carried < -1) throw new ArgumentException("bad carried plant " + Carried);
            w.Write(LevelSeq); w.Write((byte)Tool); w.Write(FullCd); w.Write(Cd); w.Write(Carried);
        }

        public static ToolState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            byte t = r.ReadByte();
            if (!Enum.IsDefined(typeof(ToolKind), t)) throw new FrameException("bad tool " + t);
            float full = r.ReadSingle(), cd = r.ReadSingle();
            if (!Good(full) || !Good(cd)) throw new FrameException($"bad tool recharge {cd} of {full}");
            int carried = r.ReadInt32();
            if (carried < -1) throw new FrameException("bad carried plant " + carried);
            return new ToolState(seq, (ToolKind)t, full, cd, carried);
        }

        static bool Good(float v) => float.IsFinite(v) && v >= 0f;
    }

    /// <summary>Host to friend: that friend's packets (cooldowns, uses), the only source of the friend's cooldown display.</summary>
    public sealed record PacketState(uint LevelSeq, Packet[] Packets) : IMessage
    {
        public MsgType Type => MsgType.PacketState;

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq);
            MWire.WCount(w, Packets.Length, PlayCaps.MaxPackets, "packets");
            foreach (var p in Packets)
            {
                w.Write(p.Type); w.Write(p.Extra); w.Write(p.Cost); w.Write(p.FullCd); w.Write(p.Cd); w.Write(p.Uses); w.Write(p.MaxUses); w.Write(p.Durability);
            }
        }

        public static PacketState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            var ps = new Packet[MWire.Count(r, PlayCaps.MaxPackets, "packets")];
            for (int i = 0; i < ps.Length; i++)
                ps[i] = new Packet(r.ReadInt32(), Wire.ReadBool(r), r.ReadInt32(), Time(r), Time(r), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            return new PacketState(seq, ps);
        }

        static float Time(BinaryReader r)
        {
            float v = r.ReadSingle();
            if (!float.IsFinite(v) || v < 0f) throw new FrameException("bad cooldown " + v);
            return v;
        }
    }

    /// <summary>Host to friend on a conveyor level: every card on that friend's belt, oldest first. A full snapshot, so a
    /// friend who rejoins gets exactly its cards.</summary>
    public sealed record BeltState(uint LevelSeq, BeltCard[] Cards) : IMessage
    {
        public MsgType Type => MsgType.BeltState;

        /// <summary>Where each card sits on the host's belt (x inside the belt, its local position, same order as Cards; NaN = no spot): a friend who joins
        /// mid-level places its cards there instead of sliding them in from the start (position audit 2026-12-08).</summary>
        public float[] Xs { get; init; } = Array.Empty<float>();

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq);
            MWire.WCount(w, Cards.Length, BeltDeal.Cap, "belt cards");
            for (int i = 0; i < Cards.Length; i++) { var c = Cards[i]; w.Write(c.Id); w.Write(c.Type); w.Write(i < Xs.Length ? Xs[i] : float.NaN); }
        }

        public static BeltState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            var cards = new BeltCard[MWire.Count(r, BeltDeal.Cap, "belt cards")];
            var xs = new float[cards.Length];
            for (int i = 0; i < cards.Length; i++) { cards[i] = new BeltCard(r.ReadUInt32(), r.ReadInt32()); xs[i] = r.ReadSingle(); }
            return new BeltState(seq, cards) { Xs = xs };
        }
    }
}

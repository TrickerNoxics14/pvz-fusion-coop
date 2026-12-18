using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>Host to the friends in the level: the host picked up the trophy; Coins = what the team collected.</summary>
    public sealed record LevelWon(uint LevelSeq, long Coins) : IMessage
    {
        public MsgType Type => MsgType.LevelWon;

        /// <summary>The host's clock (ms) when the trophy was picked up; the friend's win animation plays when its delayed clock reaches it. 0 = at once.</summary>
        public uint HostTick { get; init; }
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Coins); w.Write(HostTick); }

        public static LevelWon Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            long coins = r.ReadInt64();
            if (coins < 0 || coins > 1_000_000_000L) throw new FrameException("bad coin count " + coins);
            return new LevelWon(seq, coins) { HostTick = r.ReadUInt32() };
        }
    }

    /// <summary>Host to the friends in the level: the host opened a gift box; Plant = what went into the host's Zen Garden.</summary>
    public sealed record GardenGift(uint LevelSeq, int Plant) : IMessage
    {
        public MsgType Type => MsgType.GardenGift;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Plant); }

        public static GardenGift Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            int plant = r.ReadInt32();
            if (plant < 0 || plant > 100_000) throw new FrameException("bad gift plant " + plant);
            return new GardenGift(seq, plant);
        }
    }
}

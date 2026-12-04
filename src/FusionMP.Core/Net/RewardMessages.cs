using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>Host to the friends in the level: the host picked up the trophy; Coins = what the team collected.</summary>
    public sealed record LevelWon(uint LevelSeq, long Coins) : IMessage
    {
        public MsgType Type => MsgType.LevelWon;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Coins); }

        public static LevelWon Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            long coins = r.ReadInt64();
            if (coins < 0 || coins > 1_000_000_000L) throw new FrameException("bad coin count " + coins);
            return new LevelWon(seq, coins);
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

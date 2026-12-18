using System;
using System.IO;

namespace FusionMP.Core.Net
{
    public enum EndCueKind : byte { Lose = 1, Result = 2 }

    /// <summary>The numbers of the "Level Complete" screen, in wire order (the host's BoardStatistics, the same on every copy).</summary>
    public static class ResultStats
    {
        public const int Count = 17;
        public const int Duration = 0, RealTicks = 1, Wave = 2, MaxWave = 3, Mowers = 4, Kills = 5, Charmed = 6, Damage = 7, Planted = 8, Lost = 9,
            Shoveled = 10, FinalSun = 11, SunProduced = 12, SunConsumed = 13, FinalMoney = 14, MoneyEarned = 15, MoneyConsumed = 16;
        public const long Limit = 1_000_000_000_000_000L;

        public static bool Valid(long[]? n)
        {
            if (n == null || n.Length != Count) return false;
            foreach (var v in n) if (v < 0 || v > Limit) return false;
            return true;
        }
    }

    /// <summary>Host to the friends in the level, on the mirror's delayed clock: the host's end screen opened. Lose: the game's
    /// lose screen (Text = its reason line). Result: the "Level Complete" screen after the trophy (Numbers = <see cref="ResultStats"/>).</summary>
    public sealed record EndCue(uint LevelSeq, uint HostTick, EndCueKind Kind, string Text, long[] Numbers) : IMessage
    {
        public MsgType Type => MsgType.EndCue;
        public const int MaxNumbers = 32;

        public void Write(BinaryWriter w)
        {
            if (Numbers == null) throw new ArgumentException("numbers is null");
            if (Kind != EndCueKind.Lose && Kind != EndCueKind.Result) throw new ArgumentException("bad end cue kind " + (byte)Kind);
            w.Write(LevelSeq); w.Write(HostTick); w.Write((byte)Kind);
            LWire.WText(w, Text);
            LWire.WCount(w, Numbers.Length, MaxNumbers, "numbers");
            foreach (var n in Numbers)
            {
                if (n < 0 || n > ResultStats.Limit) throw new ArgumentException("number out of range: " + n);
                w.Write(n);
            }
        }

        public static EndCue Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            byte kind = r.ReadByte();
            if (kind < 1 || kind > 2) throw new FrameException("bad end cue kind " + kind);
            string text = LWire.Text(r);
            var n = new long[LWire.Count(r, MaxNumbers, "numbers")];
            for (int i = 0; i < n.Length; i++)
            {
                n[i] = r.ReadInt64();
                if (n[i] < 0 || n[i] > ResultStats.Limit) throw new FrameException("number out of range: " + n[i]);
            }
            return new EndCue(seq, tick, (EndCueKind)kind, text, n);
        }
    }
}

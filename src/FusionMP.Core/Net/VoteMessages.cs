using System;
using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>The modifier cards being voted on (the last option is Skip). No options: the vote is over.</summary>
    public sealed record ModifierBallot(uint LevelSeq, ushort VoteId, string[] Options, byte[] Counts, byte Waiting, byte Seconds) : IMessage
    {
        public const int MaxOptions = 12;
        public MsgType Type => MsgType.ModifierBallot;

        /// <summary>The cards as the game names them (type and number), so a friend's game can draw the same ones.</summary>
        /// <summary>The cards as the game names them (type and number), so a friend's game can draw the same ones.</summary>
        public (string Kind, int Value)[] Cards { get; init; } = Array.Empty<(string, int)>();
        public (byte Player, byte Option)[] Votes { get; init; } = Array.Empty<(byte, byte)>();

        public void Write(BinaryWriter w)
        {
            if (Options.Length > MaxOptions || Counts.Length != Options.Length) throw new ArgumentException("bad ballot");
            w.Write(LevelSeq); w.Write(VoteId); w.Write((byte)Options.Length);
            for (int i = 0; i < Options.Length; i++) { LWire.WText(w, Options[i]); w.Write(Counts[i]); }
            w.Write(Waiting); w.Write(Seconds);
            if (Cards.Length > MaxOptions || Votes.Length > 16) throw new ArgumentException("bad ballot");
            w.Write((byte)Cards.Length);
            foreach (var (kind, value) in Cards) { LWire.WText(w, kind); w.Write(value); }
            w.Write((byte)Votes.Length);
            foreach (var (player, option) in Votes) { w.Write(player); w.Write(option); }
        }

        public static ModifierBallot Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); ushort id = r.ReadUInt16(); int n = r.ReadByte();
            if (n > MaxOptions) throw new FrameException("bad option count " + n);
            var options = new string[n]; var counts = new byte[n];
            for (int i = 0; i < n; i++) { options[i] = LWire.Text(r); counts[i] = r.ReadByte(); }
            byte waiting = r.ReadByte(), seconds = r.ReadByte();
            int nc = r.ReadByte();
            if (nc > MaxOptions) throw new FrameException("bad card count " + nc);
            var cards = new (string, int)[nc];
            for (int i = 0; i < nc; i++) cards[i] = (LWire.Text(r), r.ReadInt32());
            int nv = r.ReadByte();
            if (nv > 16) throw new FrameException("bad vote count " + nv);
            var votes = new (byte, byte)[nv];
            for (int i = 0; i < nv; i++) votes[i] = (r.ReadByte(), r.ReadByte());
            return new ModifierBallot(seq, id, options, counts, waiting, seconds) { Cards = cards, Votes = votes };
        }
    }

    /// <summary>A friend's vote.</summary>
    public sealed record ModifierCast(uint LevelSeq, ushort VoteId, byte Option) : IMessage
    {
        public MsgType Type => MsgType.ModifierCast;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(VoteId); w.Write(Option); }
        public static ModifierCast Read(BinaryReader r) => new ModifierCast(r.ReadUInt32(), r.ReadUInt16(), r.ReadByte());
    }
}

using System;
using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>The host's open scratch card (the Scratch Off level). Card 0: no card open.</summary>
    public sealed record ScratchState(uint LevelSeq, ushort MenuId, byte Card, int Cost, int FirstCost, (byte Flags, int Type)[] Cells) : IMessage
    {
        public const int MaxCells = 20;
        public const byte Unlocked = 1, Zombie = 2, Revealed = 4, Empty = 8;
        public MsgType Type => MsgType.ScratchState;

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(MenuId); w.Write(Card); w.Write(Cost); w.Write(FirstCost);
            LWire.WCount(w, Cells.Length, MaxCells, "scratch cells");
            foreach (var (flags, type) in Cells) { w.Write(flags); w.Write(type); }
        }

        public static ScratchState Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); ushort id = r.ReadUInt16(); byte card = r.ReadByte(); int cost = r.ReadInt32(), first = r.ReadInt32();
            int n = r.ReadUInt16();
            if (n > MaxCells) throw new FrameException("bad cell count " + n);
            var cells = new (byte, int)[n];
            for (int i = 0; i < n; i++) cells[i] = (r.ReadByte(), r.ReadInt32());
            return new ScratchState(seq, id, card, cost, first, cells);
        }
    }

    public enum ScratchKind : byte { Buy = 1, Stroke = 2, Reroll = 3, Finish = 4 }

    /// <summary>A friend's wish on the scratch card, and scratch strokes in both directions. Index: card to buy, cell
    /// scratched or row rerolled. Points: u,v pairs on the cell, 0..65535.</summary>
    public sealed record ScratchInput(uint LevelSeq, ushort MenuId, byte Player, ScratchKind Kind, byte Index, ushort[] Points) : IMessage
    {
        public const int MaxValues = 256;
        public MsgType Type => MsgType.ScratchInput;

        public void Write(BinaryWriter w)
        {
            if (Points.Length % 2 != 0) throw new ArgumentException("half a point");
            w.Write(LevelSeq); w.Write(MenuId); w.Write(Player); w.Write((byte)Kind); w.Write(Index);
            LWire.WCount(w, Points.Length, MaxValues, "scratch points");
            foreach (var v in Points) w.Write(v);
        }

        public static ScratchInput Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); ushort id = r.ReadUInt16(); byte player = r.ReadByte(), kind = r.ReadByte(), index = r.ReadByte();
            if (kind < 1 || kind > 4) throw new FrameException("bad scratch kind " + kind);
            int n = r.ReadUInt16();
            if (n > MaxValues || n % 2 != 0) throw new FrameException("bad point count " + n);
            var points = new ushort[n];
            for (int i = 0; i < n; i++) points[i] = r.ReadUInt16();
            return new ScratchInput(seq, id, player, (ScratchKind)kind, index, points);
        }
    }
}

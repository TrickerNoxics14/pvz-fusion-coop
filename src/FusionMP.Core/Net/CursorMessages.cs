using System;
using System.IO;

namespace FusionMP.Core.Net
{
    public enum CursorItem : byte { None = 0, Plant = 1, Shovel = 2, Glove = 3, Hammer = 4, Zombie = 5 }

    /// <summary>One player's pointer in world units, and what it holds (Type: the plant or zombie type; Card: the belt card's
    /// number when it came off a conveyor belt, else 0: the others then see that card as held).</summary>
    public sealed record CursorPos(byte Player, float X, float Y, CursorItem Item, int Type, byte Colour = 0, uint Card = 0);

    /// <summary>Friend to host: its own pointer. Host to friend: everyone else's.</summary>
    public sealed record Cursors(uint LevelSeq, CursorPos[] All) : IMessage
    {
        public const int Max = Session.JoinRules.MaxPlayers;
        const float Far = 100f;   // the lawn is within a few dozen units

        public MsgType Type => MsgType.Cursors;

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq);
            MWire.WCount(w, All.Length, Max, "cursors");
            foreach (var c in All) { w.Write(c.Player); w.Write(c.X); w.Write(c.Y); w.Write((byte)c.Item); w.Write(c.Type); w.Write(c.Colour); w.Write(c.Card); }
        }

        public static Cursors Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            var all = new CursorPos[MWire.Count(r, Max, "cursors")];
            for (int i = 0; i < all.Length; i++)
            {
                byte who = r.ReadByte();
                float x = Coordinate(r), y = Coordinate(r);
                byte item = r.ReadByte();
                if (item > (byte)CursorItem.Zombie) throw new FrameException("bad cursor item " + item);
                int type = r.ReadInt32();
                byte colour = r.ReadByte();
                if (colour >= Session.CursorColors.Count) throw new FrameException("bad cursor colour " + colour);
                all[i] = new CursorPos(who, x, y, (CursorItem)item, type, colour, r.ReadUInt32());
            }
            return new Cursors(seq, all);
        }

        static float Coordinate(BinaryReader r)
        {
            float v = r.ReadSingle();
            if (!float.IsFinite(v) || Math.Abs(v) > Far) throw new FrameException("bad cursor position " + v);
            return v;
        }
    }
}

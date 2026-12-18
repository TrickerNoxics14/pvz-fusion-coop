using System;
using System.Collections.Generic;
using System.IO;
using FusionMP.Core.Play;

namespace FusionMP.Core.Net
{
    /// <summary>One card on the host's belt in a pose: its number, where it is (anchoredPosition.x), its place in the host's
    /// card list, and who holds it (a player has picked it up and not put it down or planted it). A special card (Element
    /// levels, 2026-12-10) has a <see cref="Kind"/> (the game's FunctionCardType, 0 = a plant card) and the look the host's has:
    /// y (anchoredPosition) and local scale. A special is never held; it has no plant, so the friend draws it with the game's
    /// own SpecialCard.GetCard(kind).</summary>
    public sealed record BeltPoseCard(uint Id, float X, byte Slot, bool Held = false, byte Holder = 0, byte Kind = 0, float Y = 0f, float Sx = 1f, float Sy = 1f, float Sz = 1f);

    /// <summary>Host to friend on a conveyor level (real sync, 2026-12-09): the belt as the host's game has it right now.
    /// Sent about 20 times a second while a card moves, at once when a card comes, goes or is picked up, and once a second
    /// otherwise. The friend shows it on the same delayed clock as the lawn (BeltTimeline), so a card is where the host's
    /// is, not where the friend's own belt would have put it. <see cref="Scroll"/> is the belt surface's travel (cumulative,
    /// units); <see cref="ScrollSpeed"/> its speed in units per second.</summary>
    public sealed record BeltPose(uint LevelSeq, uint HostTick, float Scroll, float ScrollSpeed, BeltPoseCard[] Cards) : IMessage
    {
        public const float MaxX = 5000f, MaxScroll = 1_000_000f, MaxSpeed = 10_000f;
        public const byte MaxSlot = 31, MaxHolder = 127;
        public const int MaxKind = 19;
        public const float MaxScale = 100f;
        const byte HeldBit = 0x80, SpecialBit = 0x20, SlotMask = 0x1F;

        public MsgType Type => MsgType.BeltPose;

        public void Write(BinaryWriter w)
        {
            if (!Ok(Scroll, MaxScroll)) throw new ArgumentException("bad belt scroll " + Scroll);
            if (!Ok(ScrollSpeed, MaxSpeed)) throw new ArgumentException("bad belt speed " + ScrollSpeed);
            w.Write(LevelSeq); w.Write(HostTick); w.Write(Scroll); w.Write(ScrollSpeed);
            MWire.WCount(w, Cards.Length, BeltDeal.Cap, "belt pose cards");
            foreach (var c in Cards)
            {
                if (c.Slot > MaxSlot) throw new ArgumentException("bad belt slot " + c.Slot);
                if (c.Holder > MaxHolder) throw new ArgumentException("bad belt holder " + c.Holder);
                if (!Ok(c.X, MaxX)) throw new ArgumentException("bad belt card x " + c.X);
                bool special = c.Kind != 0;
                if (special)
                {
                    if (c.Kind > MaxKind) throw new ArgumentException("bad belt special kind " + c.Kind);
                    if (c.Held) throw new ArgumentException("a special belt card is never held");
                    if (!Ok(c.Y, MaxX)) throw new ArgumentException("bad belt special y " + c.Y);
                    if (!Ok(c.Sx, MaxScale) || !Ok(c.Sy, MaxScale) || !Ok(c.Sz, MaxScale)) throw new ArgumentException($"bad belt special scale {c.Sx},{c.Sy},{c.Sz}");
                }
                w.Write(c.Id); w.Write(c.X); w.Write((byte)(c.Slot | (special ? SpecialBit : 0)));
                w.Write((byte)(c.Held ? HeldBit | c.Holder : 0));
                if (special) { w.Write(c.Kind); w.Write(c.Y); w.Write(c.Sx); w.Write(c.Sy); w.Write(c.Sz); }
            }
        }

        public static BeltPose Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            float scroll = Finite(r.ReadSingle(), MaxScroll, "belt scroll"), speed = Finite(r.ReadSingle(), MaxSpeed, "belt speed");
            var cards = new BeltPoseCard[MWire.Count(r, BeltDeal.Cap, "belt pose cards")];
            var seen = new HashSet<uint>();
            for (int i = 0; i < cards.Length; i++)
            {
                uint id = r.ReadUInt32();
                float x = Finite(r.ReadSingle(), MaxX, "belt card x");
                byte slotByte = r.ReadByte(), flags = r.ReadByte();
                if ((slotByte & ~(SlotMask | SpecialBit)) != 0) throw new FrameException("bad belt slot " + slotByte);
                byte slot = (byte)(slotByte & SlotMask);
                bool special = (slotByte & SpecialBit) != 0;
                bool held = (flags & HeldBit) != 0;
                if (!held && flags != 0) throw new FrameException("belt holder without the held bit");
                if (!seen.Add(id)) throw new FrameException("belt card " + id + " twice");
                if (!special) { cards[i] = new BeltPoseCard(id, x, slot, held, (byte)(flags & ~HeldBit)); continue; }
                if (held) throw new FrameException("a special belt card is held");
                byte kind = r.ReadByte();
                if (kind == 0 || kind > MaxKind) throw new FrameException("bad belt special kind " + kind);
                float y = Finite(r.ReadSingle(), MaxX, "belt special y");
                float sx = Finite(r.ReadSingle(), MaxScale, "belt special scale"), sy = Finite(r.ReadSingle(), MaxScale, "belt special scale"), sz = Finite(r.ReadSingle(), MaxScale, "belt special scale");
                cards[i] = new BeltPoseCard(id, x, slot, false, 0, kind, y, sx, sy, sz);
            }
            return new BeltPose(seq, tick, scroll, speed, cards);
        }

        /// <summary>True when the value is one the reader accepts (finite, within the limit).</summary>
        public static bool Ok(float v, float max) => float.IsFinite(v) && Math.Abs(v) <= max;

        static float Finite(float v, float max, string what)
        {
            if (!Ok(v, max)) throw new FrameException("bad " + what + " " + v);
            return v;
        }
    }
}

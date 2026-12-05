using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FusionMP.Core.Net
{
    /// <summary>What the host's game showed. Friends replay the same game call on their copy of the entity.</summary>
    public enum VisualKind : byte
    {
        /// <summary>Animator.SetTrigger(Hash) on entity Id.</summary>
        Trigger = 1,
        /// <summary>Animator.SetBool(Hash, A != 0).</summary>
        Bool = 2,
        /// <summary>Animator.SetFloat(Hash, F).</summary>
        Float = 3,
        /// <summary>Animator.SetInteger(Hash, A).</summary>
        Int = 4,
        /// <summary>Animator.speed = F.</summary>
        AnimSpeed = 5,
        /// <summary>The zombie's 0.2 s hit flash.</summary>
        ZombieFlash = 6,
        /// <summary>Plant.FlashOnce (bitten or hit).</summary>
        PlantFlash = 7,
        /// <summary>ParticleManager.SetParticle(type A, (X, Y), row B, lim, scale F).</summary>
        Particle = 8,
        /// <summary>NumberPopManager.SetPopUp at (X, Y) with Text, colour A (RGBA), move type B.</summary>
        Pop = 9,
        /// <summary>CreateParticle.SetParticle(type A, (X, Y, F), row B, set layer): the game's other effect maker.</summary>
        Effect = 10,
        /// <summary>A status effect on entity Id (slow, freeze, burn...): effect type A, on or off (Flag), duration F, value X.</summary>
        Buff = 11,
        /// <summary>GameAPP.PlaySound(A): a sound of the host's wave code.</summary>
        Sound = 12,
    }

    /// <summary>One visual event. Fields unused by a kind are 0 (and Text null) and do not travel.</summary>
    public readonly record struct VisualEvent(VisualKind Kind, uint Id, int Hash, int A, int B, float X, float Y, float F, bool Flag, string? Text)
    {
        public const int MaxText = 32;

        public static VisualEvent Trigger(uint id, int hash) => new VisualEvent(VisualKind.Trigger, id, hash, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Bool(uint id, int hash, bool v) => new VisualEvent(VisualKind.Bool, id, hash, v ? 1 : 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Float(uint id, int hash, float v) => new VisualEvent(VisualKind.Float, id, hash, 0, 0, 0, 0, v, false, null);
        public static VisualEvent Int(uint id, int hash, int v) => new VisualEvent(VisualKind.Int, id, hash, v, 0, 0, 0, 0, false, null);
        public static VisualEvent AnimSpeed(uint id, float speed) => new VisualEvent(VisualKind.AnimSpeed, id, 0, 0, 0, 0, 0, speed, false, null);
        public static VisualEvent ZombieFlash(uint id) => new VisualEvent(VisualKind.ZombieFlash, id, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent PlantFlash(uint id) => new VisualEvent(VisualKind.PlantFlash, id, 0, 0, 0, 0, 0, 0, false, null);
        public static VisualEvent Particle(int type, float x, float y, int row, bool lim, float scale) => new VisualEvent(VisualKind.Particle, 0, 0, type, row, x, y, scale, lim, null);
        public static VisualEvent Effect(int type, float x, float y, float z, int row, bool setLayer) => new VisualEvent(VisualKind.Effect, 0, 0, type, row, x, y, z, setLayer, null);
        public static VisualEvent Buff(uint id, int type, bool on, float duration, float value) => new VisualEvent(VisualKind.Buff, id, 0, type, 0, value, 0, duration, on, null);
        public static VisualEvent Sound(int sound) => new VisualEvent(VisualKind.Sound, 0, 0, sound, 0, 0, 0, 0, false, null);
        public static VisualEvent Pop(float x, float y, string text, uint rgba, int moveType) => new VisualEvent(VisualKind.Pop, 0, 0, unchecked((int)rgba), moveType, x, y, 0, false, text);

        internal void WriteTo(BinaryWriter w)
        {
            w.Write((byte)Kind);
            switch (Kind)
            {
                case VisualKind.Trigger: w.Write(Id); w.Write(Hash); break;
                case VisualKind.Bool: case VisualKind.Int: w.Write(Id); w.Write(Hash); w.Write(A); break;
                case VisualKind.Float: w.Write(Id); w.Write(Hash); w.Write(F); break;
                case VisualKind.AnimSpeed: w.Write(Id); w.Write(F); break;
                case VisualKind.ZombieFlash: case VisualKind.PlantFlash: w.Write(Id); break;
                case VisualKind.Particle: case VisualKind.Effect: w.Write(A); w.Write(X); w.Write(Y); w.Write(B); w.Write(Flag); w.Write(F); break;
                case VisualKind.Buff: w.Write(Id); w.Write(A); w.Write(Flag); w.Write(F); w.Write(X); break;
                case VisualKind.Sound: w.Write(A); break;
                case VisualKind.Pop:
                    var t = Text ?? "";
                    if (t.Length > MaxText) throw new ArgumentException($"pop text too long: {t.Length} (limit {MaxText})");
                    w.Write(X); w.Write(Y); w.Write(A); w.Write(B);
                    var bytes = Encoding.UTF8.GetBytes(t); w.Write((byte)bytes.Length); w.Write(bytes);
                    break;
                default: throw new ArgumentException("bad visual kind " + Kind);
            }
        }

        internal static VisualEvent ReadFrom(BinaryReader r)
        {
            var k = (VisualKind)r.ReadByte();
            switch (k)
            {
                case VisualKind.Trigger: return Trigger(r.ReadUInt32(), r.ReadInt32());
                case VisualKind.Bool: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Bool(id, h, r.ReadInt32() != 0); }
                case VisualKind.Int: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Int(id, h, r.ReadInt32()); }
                case VisualKind.Float: { uint id = r.ReadUInt32(); int h = r.ReadInt32(); return Float(id, h, r.ReadSingle()); }
                case VisualKind.AnimSpeed: { uint id = r.ReadUInt32(); return AnimSpeed(id, r.ReadSingle()); }
                case VisualKind.ZombieFlash: return ZombieFlash(r.ReadUInt32());
                case VisualKind.PlantFlash: return PlantFlash(r.ReadUInt32());
                case VisualKind.Particle:
                {
                    int type = r.ReadInt32(); float x = r.ReadSingle(), y = r.ReadSingle(); int row = r.ReadInt32(); bool lim = r.ReadBoolean();
                    return Particle(type, x, y, row, lim, r.ReadSingle());
                }
                case VisualKind.Effect:
                {
                    int type = r.ReadInt32(); float x = r.ReadSingle(), y = r.ReadSingle(); int row = r.ReadInt32(); bool layer = r.ReadBoolean();
                    return Effect(type, x, y, r.ReadSingle(), row, layer);
                }
                case VisualKind.Pop:
                {
                    float x = r.ReadSingle(), y = r.ReadSingle(); int rgba = r.ReadInt32(), move = r.ReadInt32();
                    int n = r.ReadByte();
                    if (n > MaxText * 4) throw new FrameException("pop text too long: " + n);
                    var s = Encoding.UTF8.GetString(r.ReadBytes(n));
                    if (s.Length > MaxText) throw new FrameException("pop text too long: " + s.Length);
                    return Pop(x, y, s, unchecked((uint)rgba), move);
                }
                case VisualKind.Buff: { uint id = r.ReadUInt32(); int type = r.ReadInt32(); bool on = r.ReadBoolean(); float d = r.ReadSingle(); return Buff(id, type, on, d, r.ReadSingle()); }
                case VisualKind.Sound: return Sound(r.ReadInt32());
                default: throw new FrameException("bad visual kind " + (byte)k);
            }
        }
    }

    /// <summary>One frame's visual events, in the order the host's game made them.</summary>
    public sealed record VisualBatch(uint LevelSeq, uint HostTick, VisualEvent[] Events) : IMessage
    {
        public MsgType Type => MsgType.VisualBatch;

        public void Write(BinaryWriter w)
        {
            if (Events == null) throw new ArgumentException("events is null");
            w.Write(LevelSeq); w.Write(HostTick);
            MWire.WCount(w, Events.Length, MirrorCaps.MaxBatch, "visual events");
            foreach (var e in Events) e.WriteTo(w);
        }

        public static VisualBatch Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new VisualEvent[MWire.Count(r, MirrorCaps.MaxBatch, "visual events")];
            for (int i = 0; i < a.Length; i++) a[i] = VisualEvent.ReadFrom(r);
            return new VisualBatch(seq, tick, a);
        }

        public static List<VisualBatch> Split(uint seq, uint tick, IReadOnlyList<VisualEvent> all)
        {
            var parts = new List<VisualBatch>();
            for (int i = 0; i < all.Count; i += MirrorCaps.MaxBatch)
            {
                int n = Math.Min(MirrorCaps.MaxBatch, all.Count - i);
                var chunk = new VisualEvent[n];
                for (int k = 0; k < n; k++) chunk[k] = all[i + k];
                parts.Add(new VisualBatch(seq, tick, chunk));
            }
            return parts;
        }
    }
}

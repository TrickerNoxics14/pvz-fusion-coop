using System;
using System.Collections.Generic;
using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>The host's animation clock on the wire (real sync M2): a normalized time as whole loops (i32) and a fraction
    /// (u16, 1/65535), so a clip that has looped for minutes still has a precise phase.</summary>
    public static class AnimTime
    {
        public const int MaxLoops = 1000000;

        public static (int Loops, ushort Frac) Encode(double unwrapped)
        {
            if (double.IsNaN(unwrapped) || unwrapped <= 0) return (0, 0);
            if (unwrapped >= MaxLoops) return (MaxLoops, 0);
            double fl = Math.Floor(unwrapped);
            return ((int)fl, (ushort)Math.Round((unwrapped - fl) * 65535.0));
        }

        public static double Decode(int loops, ushort frac) => loops + frac / 65535.0;

        internal static void Write(BinaryWriter w, double unwrapped) { var (l, f) = Encode(unwrapped); w.Write(l); w.Write(f); }

        internal static double Read(BinaryReader r)
        {
            int loops = r.ReadInt32();
            if (loops < 0 || loops > MaxLoops) throw new FrameException("bad animation loop count " + loops);
            return Decode(loops, r.ReadUInt16());
        }
    }

    /// <summary>The range of an animator speed (and of a state's speed) on the wire and on a friend: a corrupt or hostile frame
    /// must not run an animation backwards or at 30 times its speed. 0 is real (a frozen clip).</summary>
    public static class AnimSpeed
    {
        public const float Max = 8f;
        /// <summary>A speed the friend may use: NaN and infinity read as 1, the rest is held to 0..Max.</summary>
        public static float Clean(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, Max) : 1f;
    }

    /// <summary>One animated entity's layer 0 as the host's animator has it (any kind with an Animator: plants, zombies, suns,
    /// coins, mowers, graves, bullets). <paramref name="Time"/> is the unwrapped normalized time (whole loops and fraction).
    /// The clip moves at Speed x StateSpeed cycles of its own rate per second (and the time scale).</summary>
    public readonly record struct AnimSample(uint Id, int Hash, double Time, bool Loop, float Speed, float StateSpeed)
    {
        public const byte LoopFlag = 1, SpeedFlag = 2, StateSpeedFlag = 4, KnownFlags = 7;
        public double Rate => Speed * (double)StateSpeed;

        static float Milli(float v) => MWire.FromThousandths(MWire.Thousandths(AnimSpeed.Clean(v)));

        static float ReadSpeed(BinaryReader r, string what)
        {
            short t = r.ReadInt16();
            if (t < 0 || t > (short)(AnimSpeed.Max * 1000f)) throw new FrameException($"{what} out of range: {t / 1000f} (limit 0 to {AnimSpeed.Max})");
            return MWire.FromThousandths(t);
        }

        /// <summary>This sample as a friend decodes it (time in 1/65535, speeds in 1/1000).</summary>
        public AnimSample OnWire()
        {
            var (l, f) = AnimTime.Encode(Time);
            return this with { Time = AnimTime.Decode(l, f), Speed = Milli(Speed), StateSpeed = Milli(StateSpeed) };
        }

        internal void WriteTo(BinaryWriter w)
        {
            if (!float.IsFinite(Speed) || !float.IsFinite(StateSpeed)) throw new ArgumentException("animation speed is not a number");
            short sp = MWire.Thousandths(AnimSpeed.Clean(Speed)), st = MWire.Thousandths(AnimSpeed.Clean(StateSpeed));
            w.Write(Id); w.Write(Hash); AnimTime.Write(w, Time);
            w.Write((byte)((Loop ? LoopFlag : 0) | (sp != 1000 ? SpeedFlag : 0) | (st != 1000 ? StateSpeedFlag : 0)));
            if (sp != 1000) w.Write(sp);
            if (st != 1000) w.Write(st);
        }

        internal static AnimSample ReadFrom(BinaryReader r)
        {
            uint id = r.ReadUInt32(); int hash = r.ReadInt32(); double time = AnimTime.Read(r);
            byte f = r.ReadByte();
            if ((f & ~KnownFlags) != 0) throw new FrameException("bad animation sample flags " + f);
            float sp = (f & SpeedFlag) != 0 ? ReadSpeed(r, "animation speed") : 1f;
            float st = (f & StateSpeedFlag) != 0 ? ReadSpeed(r, "animation state speed") : 1f;
            return new AnimSample(id, hash, time, (f & LoopFlag) != 0, sp, st);
        }
    }

    /// <summary>Host to friends, first in a flush that has anything: the host time every message that follows (until the next
    /// mark) belongs to. A friend shows spawns, removals, visuals and animation changes when its delayed clock reaches it.</summary>
    public sealed record FlushMark(uint LevelSeq, uint HostTick) : IMessage
    {
        public MsgType Type => MsgType.FlushMark;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(HostTick); }
        public static FlushMark Read(BinaryReader r) => new FlushMark(r.ReadUInt32(), r.ReadUInt32());
    }

    /// <summary>Host to friends: animation states on every state change and every 250 ms (layer 0 of each animated entity).</summary>
    public sealed record AnimBatch(uint LevelSeq, uint HostTick, AnimSample[] Samples) : IMessage
    {
        public MsgType Type => MsgType.AnimBatch;

        public void Write(BinaryWriter w)
        {
            if (Samples == null) throw new ArgumentException("samples is null");
            w.Write(LevelSeq); w.Write(HostTick);
            MWire.WCount(w, Samples.Length, MirrorCaps.MaxBatch, "animation samples");
            foreach (var s in Samples) s.WriteTo(w);
        }

        public static AnimBatch Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new AnimSample[MWire.Count(r, MirrorCaps.MaxBatch, "animation samples")];
            for (int i = 0; i < a.Length; i++) a[i] = AnimSample.ReadFrom(r);
            return new AnimBatch(seq, tick, a);
        }

        public static List<AnimBatch> Split(uint seq, uint tick, IReadOnlyList<AnimSample> all)
        {
            var parts = new List<AnimBatch>();
            for (int i = 0; i < all.Count; i += MirrorCaps.MaxBatch)
            {
                int n = Math.Min(MirrorCaps.MaxBatch, all.Count - i);
                var chunk = new AnimSample[n];
                for (int k = 0; k < n; k++) chunk[k] = all[i + k];
                parts.Add(new AnimBatch(seq, tick, chunk));
            }
            return parts;
        }
    }

    public enum AnimParamType : byte { Float = 1, Int = 2, Bool = 3 }

    /// <summary>One animator layer: its state, unwrapped normalized time and weight (0..1, sent in 1/255).</summary>
    public readonly record struct AnimLayer(int Hash, double Time, float Weight);

    /// <summary>One non-trigger animator parameter by its name hash; a float travels as its bits.</summary>
    public readonly record struct AnimParam(int NameHash, AnimParamType Type, int Value)
    {
        public static AnimParam OfFloat(int nameHash, float v)
        {
            if (!float.IsFinite(v)) throw new ArgumentException("float parameter is not a number");
            return new AnimParam(nameHash, AnimParamType.Float, BitConverter.SingleToInt32Bits(v));
        }
        public static AnimParam OfInt(int nameHash, int v) => new AnimParam(nameHash, AnimParamType.Int, v);
        public static AnimParam OfBool(int nameHash, bool v) => new AnimParam(nameHash, AnimParamType.Bool, v ? 1 : 0);
        public float AsFloat => BitConverter.Int32BitsToSingle(Value);
        public bool AsBool => Value != 0;
    }

    /// <summary>An animator whole: speed, every layer, every non-trigger parameter (an eating zombie stays eating, the random
    /// start speed and phase the game rolled are the host's).</summary>
    public sealed record AnimFullEntry(uint Id, float Speed, AnimLayer[] Layers, AnimParam[] Params);

    /// <summary>Host to friends: at an entity's spawn, and for the whole lawn when a player joins late or is sent a snapshot.</summary>
    public sealed record AnimFull(uint LevelSeq, uint HostTick, AnimFullEntry[] Entries) : IMessage
    {
        /// <summary>The worst entity is 4+4+1+8*11+1+64*9 = 674 bytes, so a message stays under 44 KB.</summary>
        public const int MaxEntries = 64, MaxLayers = 8, MaxParams = 64;
        public MsgType Type => MsgType.AnimFull;

        public void Write(BinaryWriter w)
        {
            if (Entries == null) throw new ArgumentException("entries is null");
            w.Write(LevelSeq); w.Write(HostTick);
            MWire.WCount(w, Entries.Length, MaxEntries, "animator entries");
            foreach (var e in Entries)
            {
                if (e.Layers == null || e.Params == null) throw new ArgumentException("animator entry part is null");
                if (!float.IsFinite(e.Speed)) throw new ArgumentException("animator speed is not a number");
                if (e.Layers.Length > MaxLayers) throw new ArgumentException($"too many layers: {e.Layers.Length} (limit {MaxLayers})");
                if (e.Params.Length > MaxParams) throw new ArgumentException($"too many parameters: {e.Params.Length} (limit {MaxParams})");
                w.Write(e.Id); w.Write(AnimSpeed.Clean(e.Speed));
                w.Write((byte)e.Layers.Length);
                foreach (var l in e.Layers)
                {
                    w.Write(l.Hash); AnimTime.Write(w, l.Time);
                    w.Write((byte)Math.Clamp((int)Math.Round((float.IsNaN(l.Weight) ? 0f : l.Weight) * 255f), 0, 255));
                }
                w.Write((byte)e.Params.Length);
                foreach (var p in e.Params)
                {
                    if (p.Type == AnimParamType.Float && !float.IsFinite(p.AsFloat)) throw new ArgumentException("float parameter is not a number");
                    if (p.Type == AnimParamType.Bool && p.Value is not (0 or 1)) throw new ArgumentException("bool parameter is not 0 or 1");
                    if (p.Type < AnimParamType.Float || p.Type > AnimParamType.Bool) throw new ArgumentException("bad parameter type " + (byte)p.Type);
                    w.Write(p.NameHash); w.Write((byte)p.Type); w.Write(p.Value);
                }
            }
        }

        public static AnimFull Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new AnimFullEntry[MWire.Count(r, MaxEntries, "animator entries")];
            for (int i = 0; i < a.Length; i++)
            {
                uint id = r.ReadUInt32(); float speed = r.ReadSingle();
                if (!float.IsFinite(speed)) throw new FrameException("animator speed is not a number");
                if (speed < 0f || speed > AnimSpeed.Max) throw new FrameException($"animator speed out of range: {speed} (limit 0 to {AnimSpeed.Max})");
                int nl = r.ReadByte();
                if (nl > MaxLayers) throw new FrameException($"too many layers: {nl} (limit {MaxLayers})");
                var layers = new AnimLayer[nl];
                for (int k = 0; k < nl; k++) layers[k] = new AnimLayer(r.ReadInt32(), AnimTime.Read(r), r.ReadByte() / 255f);
                int np = r.ReadByte();
                if (np > MaxParams) throw new FrameException($"too many parameters: {np} (limit {MaxParams})");
                var pars = new AnimParam[np];
                for (int k = 0; k < np; k++)
                {
                    int name = r.ReadInt32(); byte t = r.ReadByte(); int v = r.ReadInt32();
                    if (t < 1 || t > 3) throw new FrameException("bad parameter type " + t);
                    if (t == 3 && v is not (0 or 1)) throw new FrameException("bool parameter is not 0 or 1: " + v);
                    if (t == 1 && !float.IsFinite(BitConverter.Int32BitsToSingle(v))) throw new FrameException("float parameter is not a number");
                    pars[k] = new AnimParam(name, (AnimParamType)t, v);
                }
                a[i] = new AnimFullEntry(id, speed, layers, pars);
            }
            return new AnimFull(seq, tick, a);
        }

        public static List<AnimFull> Split(uint seq, uint tick, IReadOnlyList<AnimFullEntry> all)
        {
            var parts = new List<AnimFull>();
            for (int i = 0; i < all.Count; i += MaxEntries)
            {
                int n = Math.Min(MaxEntries, all.Count - i);
                var chunk = new AnimFullEntry[n];
                for (int k = 0; k < n; k++) chunk[k] = all[i + k];
                parts.Add(new AnimFull(seq, tick, chunk));
            }
            return parts;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using FusionMP.Core.Mirror;

namespace FusionMP.Core.Net
{
    /// <summary>Limits for mirror messages (plan 3a Task 3). Writers refuse what readers refuse.</summary>
    public static class MirrorCaps
    {
        public const int MaxBatch = 1024, MaxEntities = 4096, MaxBatchBytes = 64 * 1024;
    }

    public enum DespawnReason : byte { Died = 1, Eaten = 2, Mowed = 3, Collected = 4, Faded = 5, Merged = 6, Removed = 7, LevelEnd = 8 }

    internal static class MWire
    {
        public static int Count(BinaryReader r, int max, string what)
        {
            int n = r.ReadUInt16();
            if (n > max) throw new FrameException($"too many {what}: {n} (limit {max})");
            return n;
        }

        public static void WCount(BinaryWriter w, int n, int max, string what)
        {
            if (n > max) throw new ArgumentException($"too many {what}: {n} (limit {max})");
            Wire.WriteCount(w, n);
        }

        public static EntityKind Kind(byte b)
        {
            if (b < 1 || b > 8) throw new FrameException("bad entity kind " + b);
            return (EntityKind)b;
        }

        // Positions and speeds travel as 1/100 units in an i16 (+-327.67), clamped rather than wrapped.
        public static short Hundredths(float v) => (short)Math.Clamp(Math.Round(v * 100f), short.MinValue, short.MaxValue);
        public static float FromHundredths(short v) => v / 100f;
        // Animation speeds travel as 1/1000 in an i16 (+-32.767), clamped rather than wrapped.
        public static short Thousandths(float v) => (short)Math.Clamp(Math.Round(v * 1000f), short.MinValue, short.MaxValue);
        public static float FromThousandths(short v) => v / 1000f;
        public static ushort Unit(float v) => (ushort)Math.Clamp(Math.Round(v * 65535f), 0, 65535);
    }

    /// <summary>Owner: the player id who placed it (design 6.5); 0 for the host, zombies and level objects (plan 3b).</summary>
    public sealed record EntitySpawn(uint LevelSeq, uint Id, EntityKind Kind, int EntityType, short Row, short Col, float X, float Y, uint Parent, ushort Flags, byte Owner = 0) : IMessage
    {
        public MsgType Type => MsgType.EntitySpawn;
        /// <summary>A bullet's flags bit apart from its move way: a still copy (the magnet nut's), with no launch speed.</summary>
        public const ushort HeldBullet = 0x8000;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); WriteBody(w); }

        internal void WriteBody(BinaryWriter w)
        {
            w.Write(Id); w.Write((byte)Kind); w.Write(EntityType); w.Write(Row); w.Write(Col); w.Write(X); w.Write(Y); w.Write(Parent); w.Write(Flags); w.Write(Owner);
        }

        internal static EntitySpawn ReadBody(BinaryReader r, uint seq)
            => new EntitySpawn(seq, r.ReadUInt32(), MWire.Kind(r.ReadByte()), r.ReadInt32(), r.ReadInt16(), r.ReadInt16(), r.ReadSingle(), r.ReadSingle(), r.ReadUInt32(), r.ReadUInt16(), r.ReadByte());

        public static EntitySpawn Read(BinaryReader r) => ReadBody(r, r.ReadUInt32());
    }

    public sealed record EntityDespawn(uint LevelSeq, uint Id, DespawnReason Reason) : IMessage
    {
        public MsgType Type => MsgType.EntityDespawn;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Id); w.Write((byte)Reason); }
        public static EntityDespawn Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), id = r.ReadUInt32();
            byte b = r.ReadByte();
            if (b < 1 || b > 8) throw new FrameException("bad despawn reason " + b);
            return new EntityDespawn(seq, id, (DespawnReason)b);
        }
    }

    /// <summary>One entity's changed field groups. Only the groups in Mask are on the wire.</summary>
    public readonly record struct EntityState(uint Id, ushort Mask, float X, float Y, int Health, int Armor1, int Armor2, ushort Status, int AnimHash, float AnimTime, sbyte Row, float Speed)
    {
        /// <summary>Zombies only: set in Status while the host's zombie is mind-controlled (ZombieStatus stays small).</summary>
        public const ushort MindStatus = 0x8000;
        /// <summary>Grid items only: set in Status while the host's grave or crater is not shown. On Whack-a-Zombie (1-123,
        /// 1-124) the graves start hidden and the game shows them later; the friend's never showed (sweep 2026-12-08).</summary>
        public const ushort HiddenStatus = 0x4000;
        public static ushort GridItemStatus(bool shown) => shown ? (ushort)0 : HiddenStatus;
        public static bool GridItemShown(ushort status) => (status & HiddenStatus) == 0;
        public const ushort Pos = 1, HealthBit = 2, Armor1Bit = 4, Armor2Bit = 8, StatusBit = 16, Anim = 32, RowBit = 64, SpeedBit = 128;
        public const ushort AllMask = 255;

        /// <summary>This state exactly as a friend will decode it (positions and speed in 1/100, animation time in 1/65535).
        /// The host hashes these values, so both sides hash the same numbers.</summary>
        public EntityState OnWire()
            => this with
            {
                X = MWire.FromHundredths(MWire.Hundredths(X)), Y = MWire.FromHundredths(MWire.Hundredths(Y)),
                Speed = MWire.FromHundredths(MWire.Hundredths(Speed)), AnimTime = MWire.Unit(AnimTime) / 65535f,
            };

        internal void WriteTo(BinaryWriter w)
        {
            w.Write(Id); w.Write(Mask);
            if ((Mask & Pos) != 0) { w.Write(MWire.Hundredths(X)); w.Write(MWire.Hundredths(Y)); }
            if ((Mask & HealthBit) != 0) w.Write(Health);
            if ((Mask & Armor1Bit) != 0) w.Write(Armor1);
            if ((Mask & Armor2Bit) != 0) w.Write(Armor2);
            if ((Mask & StatusBit) != 0) w.Write(Status);
            if ((Mask & Anim) != 0) { w.Write(AnimHash); w.Write(MWire.Unit(AnimTime)); }
            if ((Mask & RowBit) != 0) w.Write(Row);
            if ((Mask & SpeedBit) != 0) w.Write(MWire.Hundredths(Speed));
        }

        internal static EntityState ReadFrom(BinaryReader r)
        {
            uint id = r.ReadUInt32(); ushort m = r.ReadUInt16();
            if ((m & ~AllMask) != 0) throw new FrameException("bad state mask " + m);
            float x = 0, y = 0, anim = 0, speed = 0; int hp = 0, a1 = 0, a2 = 0, hash = 0; ushort st = 0; sbyte row = 0;
            if ((m & Pos) != 0) { x = MWire.FromHundredths(r.ReadInt16()); y = MWire.FromHundredths(r.ReadInt16()); }
            if ((m & HealthBit) != 0) hp = r.ReadInt32();
            if ((m & Armor1Bit) != 0) a1 = r.ReadInt32();
            if ((m & Armor2Bit) != 0) a2 = r.ReadInt32();
            if ((m & StatusBit) != 0) st = r.ReadUInt16();
            if ((m & Anim) != 0) { hash = r.ReadInt32(); anim = r.ReadUInt16() / 65535f; }
            if ((m & RowBit) != 0) row = r.ReadSByte();
            if ((m & SpeedBit) != 0) speed = MWire.FromHundredths(r.ReadInt16());
            return new EntityState(id, m, x, y, hp, a1, a2, st, hash, anim, row, speed);
        }
    }

    public sealed record StateBatch(uint LevelSeq, uint HostTick, EntityState[] Entries) : IMessage
    {
        public MsgType Type => MsgType.StateBatch;
        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(HostTick);
            if (Entries == null) throw new ArgumentException("entries is null");
            MWire.WCount(w, Entries.Length, MirrorCaps.MaxBatch, "entries");
            foreach (var e in Entries) e.WriteTo(w);
        }

        public static StateBatch Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new EntityState[MWire.Count(r, MirrorCaps.MaxBatch, "entries")];
            for (int i = 0; i < a.Length; i++) a[i] = EntityState.ReadFrom(r);
            return new StateBatch(seq, tick, a);
        }

        /// <summary>One frame's changes as batches that each fit the caps, in order.</summary>
        public static List<StateBatch> Split(uint seq, uint tick, IReadOnlyList<EntityState> all)
        {
            var parts = new List<StateBatch>();
            for (int i = 0; i < all.Count; i += MirrorCaps.MaxBatch)
            {
                int n = Math.Min(MirrorCaps.MaxBatch, all.Count - i);
                var chunk = new EntityState[n];
                for (int k = 0; k < n; k++) chunk[k] = all[i + k];
                parts.Add(new StateBatch(seq, tick, chunk));
            }
            return parts;
        }
    }

    /// <summary>Bits of <see cref="BoardState.Flags"/>: host screen state the friend copies.</summary>
    public static class BoardFlags
    {
        /// <summary>The host's level progress bar (InGameUI.LevProgress) is showing.</summary>
        public const ushort ProgressShown = 1;
        /// <summary>InGameUI.LevelName2 / LevelName3 / progress2: Board.NewZombieUpdate switches them at the first wave.</summary>
        public const ushort LevelName2Shown = 2, LevelName3Shown = 4, Progress2Shown = 8;
        /// <summary>The host's game is paused: its status is Pause, OpenOptions or Almanac. Also set by screens the game opens
        /// by itself (Blessings and Curses, votes, scratch cards); the friend shows the "X paused the game." strip for it.</summary>
        public const ushort HostPaused = 16;
        /// <summary>The host's own pause menu, or a screen opened from it, is up: the friend opens the game's pause menu too.</summary>
        public const ushort HostPauseMenu = 32;
    }

    /// <param name="Enemies">The host's Board.enermyCount: the zombie counter the HUD shows in the final wave.</param>
    /// <param name="HugeWaves">How many "a huge wave of zombies" texts the host has shown this level.</param>
    /// <param name="FinalWaves">How many "final wave" texts the host has shown this level.</param>
    public sealed record BoardState(uint LevelSeq, uint HostTick, int Sun, short Wave, short MaxWave, ushort Progress, ushort Flags, ushort TimeScale, int Enemies = 0,
        ushort HugeWaves = 0, ushort FinalWaves = 0) : IMessage
    {
        /// <summary>I, Zombie: bit r set while row r still has its brain.</summary>
        public byte Brains { get; init; }

        /// <summary>Chinese Chess: moves left in this turn.</summary>
        public byte Moves { get; init; }

        /// <summary>Chinese Chess: the fog's local x in hundredths; <see cref="NoFog"/> when it is not shown.</summary>
        public short FogX { get; init; } = NoFog;
        public const short NoFog = short.MinValue;

        /// <summary>Travel Survival: the host's points.</summary>
        public int Points { get; init; }

        /// <summary>Who paused the game (protocol 23): a player id; <see cref="Play.SharedPause.None"/> when nobody (or the game paused itself).</summary>
        public byte PausedBy { get; init; } = Play.SharedPause.None;

        public MsgType Type => MsgType.BoardState;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); WriteBody(w); }
        internal void WriteBody(BinaryWriter w) { w.Write(HostTick); w.Write(Sun); w.Write(Wave); w.Write(MaxWave); w.Write(Progress); w.Write(Flags); w.Write(TimeScale); w.Write(Enemies); w.Write(HugeWaves); w.Write(FinalWaves); w.Write(Brains); w.Write(Moves); w.Write(FogX); w.Write(Points); w.Write(PausedBy); }
        internal static BoardState ReadBody(BinaryReader r, uint seq)
            => new BoardState(seq, r.ReadUInt32(), r.ReadInt32(), r.ReadInt16(), r.ReadInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadInt32(), r.ReadUInt16(), r.ReadUInt16()) { Brains = r.ReadByte(), Moves = r.ReadByte(), FogX = r.ReadInt16(), Points = r.ReadInt32(), PausedBy = r.ReadByte() };
        public static BoardState Read(BinaryReader r) => ReadBody(r, r.ReadUInt32());
    }

    /// <summary>Host to friends once a second: the hash of the host's lawn at HostTick (design 6.4).</summary>
    public sealed record SyncCheck(uint LevelSeq, uint HostTick, ushort Count, ulong Hash) : IMessage
    {
        public MsgType Type => MsgType.SyncCheck;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(HostTick); w.Write(Count); w.Write(Hash); }
        public static SyncCheck Read(BinaryReader r) => new SyncCheck(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt16(), r.ReadUInt64());
    }

    /// <summary>Friend to host after a mismatch: one hash per entity, so the host can name what differs.</summary>
    public sealed record SyncDetail(uint LevelSeq, uint HostTick, (uint Id, EntityKind Kind, uint Hash)[] Entries) : IMessage
    {
        public MsgType Type => MsgType.SyncDetail;
        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(HostTick);
            if (Entries == null) throw new ArgumentException("entries is null");
            MWire.WCount(w, Entries.Length, MirrorCaps.MaxEntities, "entries");
            foreach (var (id, kind, hash) in Entries) { w.Write(id); w.Write((byte)kind); w.Write(hash); }
        }

        public static SyncDetail Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var a = new (uint, EntityKind, uint)[MWire.Count(r, MirrorCaps.MaxEntities, "entries")];
            for (int i = 0; i < a.Length; i++) a[i] = (r.ReadUInt32(), MWire.Kind(r.ReadByte()), r.ReadUInt32());
            return new SyncDetail(seq, tick, a);
        }
    }

    /// <summary>The whole lawn at once: at level start and after a mismatch (design 6.3).</summary>
    public sealed record Snapshot(uint LevelSeq, uint HostTick, EntitySpawn[] Spawns, EntityState[] States, BoardState Board) : IMessage
    {
        public MsgType Type => MsgType.Snapshot;
        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(HostTick);
            if (Spawns == null || States == null || Board == null) throw new ArgumentException("snapshot part is null");
            MWire.WCount(w, Spawns.Length, MirrorCaps.MaxEntities, "spawns");
            foreach (var s in Spawns) s.WriteBody(w);
            MWire.WCount(w, States.Length, MirrorCaps.MaxEntities, "states");
            foreach (var s in States) s.WriteTo(w);
            Board.WriteBody(w);
        }

        public static Snapshot Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(), tick = r.ReadUInt32();
            var sp = new EntitySpawn[MWire.Count(r, MirrorCaps.MaxEntities, "spawns")];
            for (int i = 0; i < sp.Length; i++) sp[i] = EntitySpawn.ReadBody(r, seq);
            var st = new EntityState[MWire.Count(r, MirrorCaps.MaxEntities, "states")];
            for (int i = 0; i < st.Length; i++) st[i] = EntityState.ReadFrom(r);
            return new Snapshot(seq, tick, sp, st, BoardState.ReadBody(r, seq));
        }
    }
}

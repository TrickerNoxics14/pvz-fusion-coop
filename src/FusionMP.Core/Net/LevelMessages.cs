using System;
using System.IO;
using FusionMP.Core.Level;

namespace FusionMP.Core.Net
{
    /// <summary>Read limits for level messages: far above real levels, low enough that a forged count cannot size a big array.</summary>
    public static class LevelCaps
    {
        public const int MaxWaves = 200, MaxPerWave = 512, MaxZombieTypes = 512, MaxPlayers = Session.JoinRules.MaxPlayers,
            MaxPicks = 32, MaxForced = 16, MaxUnlocked = 4096, MaxTextBytes = 512, MaxSlots = 32;
    }

    internal static class LWire
    {
        /// <summary>Writers refuse what readers would refuse: a bad message fails at the sender, loudly, instead of dropping every receiver.</summary>
        public static void WCount(BinaryWriter w, int n, int max, string what)
        {
            if (n > max) throw new ArgumentException($"too many {what}: {n} (limit {max})");
            Wire.WriteCount(w, n);
        }

        public static void WSlots(BinaryWriter w, byte v, string what)
        {
            if (v > LevelCaps.MaxSlots) throw new ArgumentException($"{what} too large: {v} (limit {LevelCaps.MaxSlots})");
            w.Write(v);
        }

        public static void WText(BinaryWriter w, string s)
        {
            if (s == null) throw new ArgumentException("string is null");
            int n = System.Text.Encoding.UTF8.GetByteCount(s);
            if (n > LevelCaps.MaxTextBytes) throw new ArgumentException($"string too long: {n} bytes (limit {LevelCaps.MaxTextBytes})");
            Wire.WriteString(w, s);
        }

        public static int Count(BinaryReader r, int max, string what)
        {
            int n = r.ReadUInt16();
            if (n > max) throw new FrameException($"too many {what}: {n} (limit {max})");
            return n;
        }

        public static byte Slots(byte v, string what)
        {
            if (v > LevelCaps.MaxSlots) throw new FrameException($"{what} too large: {v} (limit {LevelCaps.MaxSlots})");
            return v;
        }

        public static string Text(BinaryReader r)
        {
            try { return Wire.ReadString(r, LevelCaps.MaxTextBytes); }
            catch (FrameException ex) { throw new FrameException("string: " + ex.Message); }
        }

        public static void Ints(BinaryWriter w, int[] a, int max, string what)
        {
            if (a == null) throw new ArgumentException("array is null");
            WCount(w, a.Length, max, what); foreach (var x in a) w.Write(x);
        }

        public static int[] Ints(BinaryReader r, int max, string what)
        {
            var a = new int[Count(r, max, what)];
            for (int i = 0; i < a.Length; i++) a[i] = r.ReadInt32();
            return a;
        }

        public static void Picks(BinaryWriter w, Pick[] p)
        {
            if (p == null) throw new ArgumentException("picks is null");
            WCount(w, p.Length, LevelCaps.MaxPicks, "picks"); foreach (var x in p) { w.Write(x.Plant); Wire.WriteBool(w, x.IsExtra); }
        }

        public static Pick[] Picks(BinaryReader r)
        {
            var a = new Pick[Count(r, LevelCaps.MaxPicks, "picks")];
            for (int i = 0; i < a.Length; i++) a[i] = new Pick(r.ReadInt32(), Wire.ReadBool(r));
            return a;
        }

        public static void Players(BinaryWriter w, PlayerPicks[] ps)
        {
            if (ps == null) throw new ArgumentException("players is null");
            WCount(w, ps.Length, LevelCaps.MaxPlayers, "players");
            foreach (var p in ps)
            {
                w.Write(p.Id); WSlots(w, p.Share, "share"); Wire.WriteBool(w, p.Loaded); Wire.WriteBool(w, p.Ready);
                Picks(w, p.Picks); Ints(w, p.Forced, LevelCaps.MaxForced, "forced"); w.Write(p.Rev);
            }
        }

        public static PlayerPicks[] Players(BinaryReader r)
        {
            var a = new PlayerPicks[Count(r, LevelCaps.MaxPlayers, "players")];
            for (int i = 0; i < a.Length; i++)
                a[i] = new PlayerPicks(r.ReadByte(), Slots(r.ReadByte(), "share"), Wire.ReadBool(r), Wire.ReadBool(r), Picks(r), Ints(r, LevelCaps.MaxForced, "forced"), r.ReadUInt16());
            return a;
        }
    }

    public sealed record LevelEnter(uint LevelSeq, int LevelType, int LevelNumber, int Seed, int MaxWave,
        (int Zombie, int Row)[][] Waves, int[] ZombieTypes, byte TotalSlots, (byte Id, byte Share)[] Shares,
        (byte Id, int Plant)[] Forced, int Difficulty, int Round) : IMessage
    {
        public MsgType Type => MsgType.LevelEnter;

        /// <summary>The plants friends may pick: everything the host has unlocked, when the host does not let friends use
        /// their own (owner 2026-12-04). Empty: each friend's own unlocked plants.</summary>
        public int[] Pool { get; init; } = Array.Empty<int>();

        /// <summary>While friends bring their own plants: the host's unlocked plants, for a friend who is behind.</summary>
        public int[] HostPlants { get; init; } = Array.Empty<int>();

        /// <summary>The host holds the game's time at the start of the opening camera pan: every copy does the same, says PanReady
        /// when it is built, and the host answers with PanAt (one moment on the host's clock for all).</summary>
        public bool PanHold { get; init; }

        public void Write(BinaryWriter w)
        {
            w.Write(LevelSeq); w.Write(LevelType); w.Write(LevelNumber); w.Write(Seed); w.Write(MaxWave);
            if (Waves == null || Shares == null || Forced == null) throw new ArgumentException("null array");
            LWire.WCount(w, Waves.Length, LevelCaps.MaxWaves, "waves");
            foreach (var wave in Waves)
            {
                if (wave == null) throw new ArgumentException("null wave");
                LWire.WCount(w, wave.Length, LevelCaps.MaxPerWave, "wave entries");
                foreach (var (z, row) in wave) { w.Write(z); w.Write(row); }
            }
            LWire.Ints(w, ZombieTypes, LevelCaps.MaxZombieTypes, "zombie types");
            LWire.WSlots(w, TotalSlots, "total slots");
            LWire.WCount(w, Shares.Length, LevelCaps.MaxPlayers, "shares"); foreach (var (id, s) in Shares) { w.Write(id); LWire.WSlots(w, s, "share"); }
            LWire.WCount(w, Forced.Length, LevelCaps.MaxForced, "forced"); foreach (var (id, p) in Forced) { w.Write(id); w.Write(p); }
            w.Write(Difficulty); w.Write(Round);
            LWire.Ints(w, Pool, LevelCaps.MaxUnlocked, "plant pool");
            LWire.Ints(w, HostPlants, LevelCaps.MaxUnlocked, "host plants");
            Wire.WriteBool(w, PanHold);
        }

        public static LevelEnter Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); int type = r.ReadInt32(), num = r.ReadInt32(), seed = r.ReadInt32(), max = r.ReadInt32();
            var waves = new (int, int)[LWire.Count(r, LevelCaps.MaxWaves, "waves")][];
            for (int i = 0; i < waves.Length; i++)
            {
                var wave = new (int, int)[LWire.Count(r, LevelCaps.MaxPerWave, "wave entries")];
                for (int k = 0; k < wave.Length; k++) wave[k] = (r.ReadInt32(), r.ReadInt32());
                waves[i] = wave;
            }
            var types = LWire.Ints(r, LevelCaps.MaxZombieTypes, "zombie types");
            byte total = LWire.Slots(r.ReadByte(), "total slots");
            var shares = new (byte, byte)[LWire.Count(r, LevelCaps.MaxPlayers, "shares")];
            for (int i = 0; i < shares.Length; i++) shares[i] = (r.ReadByte(), LWire.Slots(r.ReadByte(), "share"));
            var forced = new (byte, int)[LWire.Count(r, LevelCaps.MaxForced, "forced")];
            for (int i = 0; i < forced.Length; i++) forced[i] = (r.ReadByte(), r.ReadInt32());
            int difficulty = r.ReadInt32(), round = r.ReadInt32();
            return new LevelEnter(seq, type, num, seed, max, waves, types, total, shares, forced, difficulty, round)
                { Pool = LWire.Ints(r, LevelCaps.MaxUnlocked, "plant pool"), HostPlants = LWire.Ints(r, LevelCaps.MaxUnlocked, "host plants"), PanHold = Wire.ReadBool(r) };
        }
    }

    public sealed record LevelLoaded(uint LevelSeq, bool Ok, string Reason, int[] Unlocked) : IMessage
    {
        public MsgType Type => MsgType.LevelLoaded;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); Wire.WriteBool(w, Ok); LWire.WText(w, Reason); LWire.Ints(w, Unlocked, LevelCaps.MaxUnlocked, "unlocked"); }
        public static LevelLoaded Read(BinaryReader r)
            => new LevelLoaded(r.ReadUInt32(), Wire.ReadBool(r), LWire.Text(r), LWire.Ints(r, LevelCaps.MaxUnlocked, "unlocked"));
    }

    /// <summary>Rev: the sender's revision, counted up per message; the host echoes it in PlayerPicks.Rev.</summary>
    public sealed record MyPicks(uint LevelSeq, Pick[] Picks, bool Ready, ushort Rev = 0) : IMessage
    {
        public MsgType Type => MsgType.MyPicks;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); LWire.Picks(w, Picks); Wire.WriteBool(w, Ready); w.Write(Rev); }
        public static MyPicks Read(BinaryReader r) => new MyPicks(r.ReadUInt32(), LWire.Picks(r), Wire.ReadBool(r), r.ReadUInt16());
    }

    public sealed record PickState(uint LevelSeq, PlayerPicks[] Players, string Waiting) : IMessage
    {
        public MsgType Type => MsgType.PickState;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); LWire.Players(w, Players); LWire.WText(w, Waiting); }
        public static PickState Read(BinaryReader r) => new PickState(r.ReadUInt32(), LWire.Players(r), LWire.Text(r));
    }

    public sealed record LevelStart(uint LevelSeq, PlayerPicks[] Players) : IMessage
    {
        public MsgType Type => MsgType.LevelStart;

        /// <summary>The host's clock (ms) at its Let's Rock; 0 = start at once (a latecomer). A friend runs its own start
        /// (camera back, Ready Set Plant) once its delayed host clock reaches it, so the intro lines up with the mirrored lawn.</summary>
        public uint StartTick { get; init; }
        public void Write(BinaryWriter w) { w.Write(LevelSeq); LWire.Players(w, Players); w.Write(StartTick); }
        public static LevelStart Read(BinaryReader r) => new LevelStart(r.ReadUInt32(), LWire.Players(r)) { StartTick = r.ReadUInt32() };
    }

    public sealed record LevelEnd(uint LevelSeq, LevelEndReason Reason) : IMessage
    {
        public MsgType Type => MsgType.LevelEnd;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write((byte)Reason); }
        public static LevelEnd Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32(); byte b = r.ReadByte();
            if (b < 1 || b > 4) throw new FrameException("bad level end reason " + b);
            return new LevelEnd(seq, (LevelEndReason)b);
        }
    }

    public sealed record LevelSolo(uint LevelSeq, string Why) : IMessage
    {
        public MsgType Type => MsgType.LevelSolo;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); LWire.WText(w, Why); }
        public static LevelSolo Read(BinaryReader r) => new LevelSolo(r.ReadUInt32(), LWire.Text(r));
    }
}

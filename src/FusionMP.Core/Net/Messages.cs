using System;
using System.IO;
using System.Text;
using FusionMP.Core.Session;

namespace FusionMP.Core.Net
{
    public sealed record BuildFile(string Name, string Sha256);

    public enum RefuseReason : byte
    {
        VersionMismatch = 1, NameTaken = 2, WrongPassword = 3, SessionFull = 4, LevelRunning = 5, BadHello = 6,
    }

    public interface IMessage
    {
        MsgType Type { get; }
        void Write(BinaryWriter w);
    }

    /// <summary>Wire primitives: strings are u16 byte length + UTF-8; arrays are u16 count + items; bool is 1 byte (0/1).</summary>
    internal static class Wire
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void WriteString(BinaryWriter w, string s)
        {
            if (s == null) throw new ArgumentException("string is null");
            var b = Utf8.GetBytes(s); // throws ArgumentException on lone surrogates
            if (b.Length > ushort.MaxValue) throw new ArgumentException("string too long: " + b.Length + " bytes");
            w.Write((ushort)b.Length);
            w.Write(b);
        }

        public static string ReadString(BinaryReader r, int maxBytes = ushort.MaxValue)
        {
            int n = r.ReadUInt16();
            if (n > maxBytes) throw new FrameException($"string too long: {n} bytes (limit {maxBytes})");
            var b = r.ReadBytes(n);
            if (b.Length != n) throw new FrameException("truncated string");
            try { return Utf8.GetString(b); }
            catch (ArgumentException) { throw new FrameException("invalid UTF-8"); }
        }

        public static void WriteBool(BinaryWriter w, bool v) => w.Write((byte)(v ? 1 : 0));

        public static bool ReadBool(BinaryReader r)
        {
            byte b = r.ReadByte();
            if (b > 1) throw new FrameException("bad bool byte " + b);
            return b == 1;
        }

        public static void WriteCount(BinaryWriter w, int count)
        {
            if (count > ushort.MaxValue) throw new ArgumentException("array too long: " + count);
            w.Write((ushort)count);
        }

        public static void WritePlayer(BinaryWriter w, PlayerEntry p)
        {
            w.Write(p.Id); WriteString(w, p.Name); WriteBool(w, p.Ready);
        }

        public static PlayerEntry ReadPlayer(BinaryReader r)
            => new PlayerEntry(r.ReadByte(), ReadString(r), ReadBool(r));

        public static void WritePlayers(BinaryWriter w, PlayerEntry[] ps)
        {
            if (ps == null) throw new ArgumentException("players is null");
            WriteCount(w, ps.Length);
            foreach (var p in ps) WritePlayer(w, p);
        }

        /// <summary>Far above the 4 players a session holds; stops a forged count from sizing an array.</summary>
        public const int MaxPlayerEntries = 64;

        public static PlayerEntry[] ReadPlayers(BinaryReader r)
        {
            int n = r.ReadUInt16();
            if (n > MaxPlayerEntries) throw new FrameException($"too many players: {n} (limit {MaxPlayerEntries})");
            var a = new PlayerEntry[n];
            for (int i = 0; i < n; i++) a[i] = ReadPlayer(r);
            return a;
        }
    }

    public sealed record Hello(ushort ProtocolVersion, string BuildHash, BuildFile[] BuildFiles, string Name, string Password) : IMessage
    {
        public MsgType Type => MsgType.Hello;
        public void Write(BinaryWriter w)
        {
            w.Write(ProtocolVersion);
            Wire.WriteString(w, BuildHash);
            if (BuildFiles == null) throw new ArgumentException("build files is null");
            Wire.WriteCount(w, BuildFiles.Length);
            foreach (var f in BuildFiles) { Wire.WriteString(w, f.Name); Wire.WriteString(w, f.Sha256); }
            Wire.WriteString(w, Name);
            Wire.WriteString(w, Password);
        }
        // A Hello comes from a stranger, so every count and length has a cap (all far above a real install).
        public const int MaxBuildFiles = 256;
        public const int MaxHashBytes = 128;
        public const int MaxTextBytes = 1024; // file name, player name, password

        public static Hello Read(BinaryReader r)
        {
            ushort v = r.ReadUInt16();
            string hash = Wire.ReadString(r, MaxHashBytes);
            int n = r.ReadUInt16();
            if (n > MaxBuildFiles) throw new FrameException($"too many build files: {n} (limit {MaxBuildFiles})");
            var files = new BuildFile[n];
            for (int i = 0; i < n; i++) files[i] = new BuildFile(Wire.ReadString(r, MaxTextBytes), Wire.ReadString(r, MaxHashBytes));
            return new Hello(v, hash, files, Wire.ReadString(r, MaxTextBytes), Wire.ReadString(r, MaxTextBytes));
        }
    }

    public sealed record Welcome(string SessionId, byte YourId, PlayerEntry[] Players) : IMessage
    {
        public MsgType Type => MsgType.Welcome;
        public void Write(BinaryWriter w)
        {
            Wire.WriteString(w, SessionId); w.Write(YourId); Wire.WritePlayers(w, Players);
        }
        public static Welcome Read(BinaryReader r)
            => new Welcome(Wire.ReadString(r), r.ReadByte(), Wire.ReadPlayers(r));
    }

    public sealed record Refuse(RefuseReason Reason, string Detail) : IMessage
    {
        public MsgType Type => MsgType.Refuse;
        public void Write(BinaryWriter w) { w.Write((byte)Reason); Wire.WriteString(w, Detail); }
        public static Refuse Read(BinaryReader r)
        {
            byte b = r.ReadByte();
            if (b < 1 || b > 6) throw new FrameException("bad refuse reason " + b);
            return new Refuse((RefuseReason)b, Wire.ReadString(r));
        }
    }

    public sealed record PlayerList(PlayerEntry[] Players) : IMessage
    {
        public MsgType Type => MsgType.PlayerList;
        public void Write(BinaryWriter w) => Wire.WritePlayers(w, Players);
        public static PlayerList Read(BinaryReader r) => new PlayerList(Wire.ReadPlayers(r));
    }

    public sealed record SetReady(bool Ready) : IMessage
    {
        public MsgType Type => MsgType.SetReady;
        public void Write(BinaryWriter w) => Wire.WriteBool(w, Ready);
        public static SetReady Read(BinaryReader r) => new SetReady(Wire.ReadBool(r));
    }

    public sealed record Ping(long SentMs) : IMessage
    {
        public MsgType Type => MsgType.Ping;
        public void Write(BinaryWriter w) => w.Write(SentMs);
        public static Ping Read(BinaryReader r) => new Ping(r.ReadInt64());
    }

    public sealed record Pong(long PingSentMs, long HostMs) : IMessage
    {
        public MsgType Type => MsgType.Pong;
        public void Write(BinaryWriter w) { w.Write(PingSentMs); w.Write(HostMs); }
        public static Pong Read(BinaryReader r) => new Pong(r.ReadInt64(), r.ReadInt64());
    }

    public sealed record Bye(string Reason) : IMessage
    {
        public MsgType Type => MsgType.Bye;
        public void Write(BinaryWriter w) => Wire.WriteString(w, Reason);
        public static Bye Read(BinaryReader r) => new Bye(Wire.ReadString(r));
    }
}

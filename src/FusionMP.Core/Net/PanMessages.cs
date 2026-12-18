using System.IO;

namespace FusionMP.Core.Net
{
    /// <summary>Friend to host: this copy's level is built and its time is held at the start of the opening camera pan.</summary>
    public sealed record PanReady(uint LevelSeq) : IMessage
    {
        public MsgType Type => MsgType.PanReady;
        public void Write(BinaryWriter w) => w.Write(LevelSeq);
        public static PanReady Read(BinaryReader r) => new PanReady(r.ReadUInt32());
    }

    /// <summary>Host to friends: let the held time go at this moment of the host's clock (32-bit ms, wraps). Tick 0: now.</summary>
    public sealed record PanAt(uint LevelSeq, uint Tick) : IMessage
    {
        public MsgType Type => MsgType.PanAt;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Tick); }
        public static PanAt Read(BinaryReader r) => new PanAt(r.ReadUInt32(), r.ReadUInt32());
    }

    /// <summary>Host to friends (protocol 22): the camera's own first move of the opening pan starts at this moment of the host's
    /// clock (32-bit ms, wraps). The second sync point: the game's wait before the move differs per copy.</summary>
    public sealed record PanMove(uint LevelSeq, uint Tick) : IMessage
    {
        public MsgType Type => MsgType.PanMove;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write(Tick); }
        public static PanMove Read(BinaryReader r) => new PanMove(r.ReadUInt32(), r.ReadUInt32());
    }
}

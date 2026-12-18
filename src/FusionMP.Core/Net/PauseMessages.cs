using System.IO;

namespace FusionMP.Core.Net
{
    public enum PauseOp : byte { Pause = 1, Resume = 2 }

    /// <summary>Friend to host (protocol 23): pause the game for everyone, or resume it. The host decides.</summary>
    public sealed record PauseRequest(uint LevelSeq, PauseOp Op) : IMessage
    {
        public MsgType Type => MsgType.PauseRequest;
        public void Write(BinaryWriter w) { w.Write(LevelSeq); w.Write((byte)Op); }
        public static PauseRequest Read(BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            byte n = r.ReadByte();
            if (n != 1 && n != 2) throw new FrameException("bad pause op " + n);
            return new PauseRequest(seq, (PauseOp)n);
        }
    }
}

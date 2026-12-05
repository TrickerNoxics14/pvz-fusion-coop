using System.IO;
using FusionMP.Core.Progress;

namespace FusionMP.Core.Net
{
    /// <summary>The host's Adventure progress, while friends bring their own plants; null: the option is off.</summary>
    public sealed record HostProgress(AdvProgress? Progress) : IMessage
    {
        public MsgType Type => MsgType.HostProgress;

        public void Write(BinaryWriter w)
        {
            Wire.WriteBool(w, Progress != null);
            if (Progress == null) return;
            w.Write(Progress.Round); w.Write(Progress.Current);
            w.Write((byte)Progress.Done.Length);
            foreach (bool b in Progress.Done) Wire.WriteBool(w, b);
        }

        public static HostProgress Read(BinaryReader r)
        {
            if (!Wire.ReadBool(r)) return new HostProgress((AdvProgress?)null);
            int round = r.ReadInt32(), current = r.ReadInt32(), n = r.ReadByte();
            if (n != CatchUp.Length) throw new FrameException("bad progress length " + n);
            var done = new bool[n];
            for (int i = 0; i < n; i++) done[i] = Wire.ReadBool(r);
            return new HostProgress(new AdvProgress(round, current, done));
        }
    }
}

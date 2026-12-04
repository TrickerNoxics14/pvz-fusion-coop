namespace FusionMP.Core.Net
{
    public sealed record Frame(MsgType Type, uint Seq, uint HostTick, byte[] Payload);
}

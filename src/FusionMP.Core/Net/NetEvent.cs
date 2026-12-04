namespace FusionMP.Core.Net
{
    public abstract record NetEvent(int ConnId);
    public sealed record Connected(int ConnId, string Remote) : NetEvent(ConnId);
    public sealed record Received(int ConnId, Frame Frame) : NetEvent(ConnId);
    /// <param name="LastHeardMs">When the last frame arrived (the connection's clock); -1 if it never connected.</param>
    public sealed record Closed(int ConnId, string Reason, long LastHeardMs = -1) : NetEvent(ConnId);
}

using System;

namespace FusionMP.Core.Net
{
    public enum MsgType : ushort
    {
        Hello = 1, Welcome = 2, Refuse = 3, PlayerList = 4,
        SetReady = 5, Ping = 6, Pong = 7, Bye = 8,
        LevelEnter = 9, LevelLoaded = 10, MyPicks = 11, PickState = 12, LevelStart = 13, LevelEnd = 14, LevelSolo = 15,
        EntitySpawn = 16, EntityDespawn = 17, StateBatch = 18, BoardState = 19, SyncCheck = 20, SyncDetail = 21, Snapshot = 22,
        VisualBatch = 23, ActionRequest = 24, ActionReply = 25, PacketState = 26, BeltState = 27, Cursors = 28, LevelWon = 29, GardenGift = 30, DropState = 31, HostProgress = 32, ModifierBallot = 33, ModifierCast = 34, UpgradeState = 35, ScratchState = 36, ScratchInput = 37,
    }

    public static class Protocol
    {
        public const ushort Version = 15;   // 15: belt cards carry the host's spot
    }

    /// <summary>Malformed or hostile wire data (bad frame length, truncated or invalid message).</summary>
    public sealed class FrameException : Exception
    {
        public FrameException(string message) : base(message) { }
    }
}

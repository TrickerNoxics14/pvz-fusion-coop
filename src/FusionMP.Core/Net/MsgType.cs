using System;

namespace FusionMP.Core.Net
{
    public enum MsgType : ushort
    {
        Hello = 1, Welcome = 2, Refuse = 3, PlayerList = 4,
        SetReady = 5, Ping = 6, Pong = 7, Bye = 8,
        LevelEnter = 9, LevelLoaded = 10, MyPicks = 11, PickState = 12, LevelStart = 13, LevelEnd = 14, LevelSolo = 15,
        EntitySpawn = 16, EntityDespawn = 17, StateBatch = 18, BoardState = 19, SyncCheck = 20, SyncDetail = 21, Snapshot = 22,
        VisualBatch = 23, ActionRequest = 24, ActionReply = 25, PacketState = 26, BeltState = 27, Cursors = 28, LevelWon = 29, GardenGift = 30, DropState = 31, HostProgress = 32, ModifierBallot = 33, ModifierCast = 34, UpgradeState = 35, ScratchState = 36, ScratchInput = 37, ToolState = 38, BeltPose = 39, FlushMark = 40, AnimBatch = 41, AnimFull = 42, EndCue = 43, PanReady = 44, PanAt = 45, PanMove = 46, PauseRequest = 47,
    }

    public static class Protocol
    {
        public const ushort Version = 27;   // 27: ActionKind.TowerUpgrade, ActionRequest.Facing, Tower visual (tower defense). 26: ChildActive visual. 25: Laser, Beam, Stage visuals. 24: board effects (FireRow, IceBurst, ElectricArc, FrozenPlant, ChildPose). 23: PauseRequest, BoardState.PausedBy. 22: PanMove (the second sync point of the opening pan: the camera's own first move). 21: the opening camera pan on the host clock (PanReady, PanAt, LevelEnter.PanHold). 20: end screens (EndCue: the lose screen and the award screen on friends), LevelStart.StartTick and LevelWon.HostTick (intro and win animation on the delayed host clock). 19: special belt cards (BeltPoseCard kind and look, ActionKind.Special). 18: FlushMark, AnimBatch, AnimFull (the host's animation clock, real sync M2). 17: BeltPose (exact belt cards, held cards), the card a cursor holds. 16: each player's own tools (ToolState, the two-step wheelbarrow, the hammer swing visual)
    }

    /// <summary>Malformed or hostile wire data (bad frame length, truncated or invalid message).</summary>
    public sealed class FrameException : Exception
    {
        public FrameException(string message) : base(message) { }
    }
}

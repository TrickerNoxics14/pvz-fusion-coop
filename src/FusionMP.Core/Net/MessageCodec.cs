using System;
using System.IO;

namespace FusionMP.Core.Net
{
    public static class MessageCodec
    {
        public static byte[] ToPayload(IMessage m)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) // BinaryWriter is always little-endian
            {
                m.Write(w);
                w.Flush();
            }
            return ms.ToArray();
        }

        public static IMessage Decode(Frame f)
        {
            using var ms = new MemoryStream(f.Payload, false);
            using var r = new BinaryReader(ms);
            IMessage m;
            try
            {
                switch (f.Type)
                {
                    case MsgType.Hello: m = Hello.Read(r); break;
                    case MsgType.Welcome: m = Welcome.Read(r); break;
                    case MsgType.Refuse: m = Refuse.Read(r); break;
                    case MsgType.PlayerList: m = PlayerList.Read(r); break;
                    case MsgType.SetReady: m = SetReady.Read(r); break;
                    case MsgType.Ping: m = Ping.Read(r); break;
                    case MsgType.Pong: m = Pong.Read(r); break;
                    case MsgType.Bye: m = Bye.Read(r); break;
                    case MsgType.LevelEnter: m = LevelEnter.Read(r); break;
                    case MsgType.HostProgress: m = HostProgress.Read(r); break;
                    case MsgType.ModifierBallot: m = ModifierBallot.Read(r); break;
                    case MsgType.ScratchState: m = ScratchState.Read(r); break;
                    case MsgType.ScratchInput: m = ScratchInput.Read(r); break;
                    case MsgType.ModifierCast: m = ModifierCast.Read(r); break;
                    case MsgType.LevelLoaded: m = LevelLoaded.Read(r); break;
                    case MsgType.MyPicks: m = MyPicks.Read(r); break;
                    case MsgType.PickState: m = PickState.Read(r); break;
                    case MsgType.LevelStart: m = LevelStart.Read(r); break;
                    case MsgType.LevelEnd: m = LevelEnd.Read(r); break;
                    case MsgType.LevelSolo: m = LevelSolo.Read(r); break;
                    case MsgType.EntitySpawn: m = EntitySpawn.Read(r); break;
                    case MsgType.EntityDespawn: m = EntityDespawn.Read(r); break;
                    case MsgType.StateBatch: m = StateBatch.Read(r); break;
                    case MsgType.BoardState: m = BoardState.Read(r); break;
                    case MsgType.SyncCheck: m = SyncCheck.Read(r); break;
                    case MsgType.SyncDetail: m = SyncDetail.Read(r); break;
                    case MsgType.Snapshot: m = Snapshot.Read(r); break;
                    case MsgType.VisualBatch: m = VisualBatch.Read(r); break;
                case MsgType.ActionRequest: m = ActionRequest.Read(r); break;
                case MsgType.ActionReply: m = ActionReply.Read(r); break;
                case MsgType.PacketState: m = PacketState.Read(r); break;
                    case MsgType.BeltState: m = BeltState.Read(r); break;
                    case MsgType.BeltPose: m = BeltPose.Read(r); break;
                    case MsgType.FlushMark: m = FlushMark.Read(r); break;
                    case MsgType.AnimBatch: m = AnimBatch.Read(r); break;
                    case MsgType.AnimFull: m = AnimFull.Read(r); break;
                    case MsgType.EndCue: m = EndCue.Read(r); break;
                    case MsgType.PanReady: m = PanReady.Read(r); break;
                    case MsgType.PanAt: m = PanAt.Read(r); break;
                    case MsgType.PanMove: m = PanMove.Read(r); break;
                    case MsgType.PauseRequest: m = PauseRequest.Read(r); break;
                    case MsgType.Cursors: m = Cursors.Read(r); break;
                    case MsgType.LevelWon: m = LevelWon.Read(r); break;
                    case MsgType.GardenGift: m = GardenGift.Read(r); break;
                    case MsgType.DropState: m = DropState.Read(r); break;
                        case MsgType.UpgradeState: m = UpgradeState.Read(r); break;
                    case MsgType.ToolState: m = ToolState.Read(r); break;
                    default: throw new FrameException("unknown message type " + (ushort)f.Type);
                }
            }
            catch (EndOfStreamException) { throw new FrameException("truncated " + f.Type + " payload"); }
            catch (ArgumentException) { throw new FrameException("malformed " + f.Type + " payload"); }
            if (ms.Position != ms.Length)
                throw new FrameException("trailing bytes in " + f.Type + " payload");
            return m;
        }
    }
}

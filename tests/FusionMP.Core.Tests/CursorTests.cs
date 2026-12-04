using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static CursorPos Cur(byte id, float x, CursorItem item = CursorItem.None, int type = 0) => new CursorPos(id, x, 1.5f, item, type);

        [Test]
        public static void Cursor_RoundTrip_AndHostileValuesRefused()
        {
            var m = new Cursors(3, new[] { Cur(1, -2.5f, CursorItem.Plant, 1179), Cur(2, 4f, CursorItem.Shovel) });
            var back = (Cursors)MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
            Check.True(m.All.SequenceEqual(back.All) && back.LevelSeq == 3, "round trip");
            Check.Equal((ushort)28, (ushort)MsgType.Cursors);
            foreach (var bad in new[] { float.NaN, float.PositiveInfinity, 1000f })
            {
                var bytes = MessageCodec.ToPayload(new Cursors(3, new[] { Cur(1, 0f) }));
                BitConverter.GetBytes(bad).CopyTo(bytes, bytes.Length - 14);   // x is 14 bytes from the end
                try { MessageCodec.Decode(new Frame(MsgType.Cursors, 1, 2, bytes)); Check.True(false, "accepted " + bad); }
                catch (FrameException) { }
            }
        }

        [Test]
        public static void Cursor_HostRelaysOthers_UnderTheSendersOwnNumber()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            // The friend claims to be the host: the host stamps the sender's number.
            Check.True(a.SendCursor(Cur(0, 2f, CursorItem.Glove)), "sent");
            rig.Pump(() => rig.Host.FriendCursors().Count == 1, "host has it");
            Check.Equal((byte)1, rig.Host.FriendCursors()[0].Player);
            rig.Host.SendCursors(Cur(0, -3f));
            rig.Pump(() => a.Cursors != null, "friend gets the others");
            Check.Equal("0", string.Join(",", a.Cursors!.All.Select(c => c.Player)));   // never its own
        }

        [Test]
        public static void Cursor_Expires()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            a.SendCursor(Cur(1, 2f));
            rig.Pump(() => rig.Host.FriendCursors().Count == 1, "host has it");
            Check.Equal(0, rig.Host.FriendCursors(rig.Host.HostMs + 2500).Count);
        }
    }
}

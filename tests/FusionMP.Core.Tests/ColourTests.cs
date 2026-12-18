using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Owner 2026-12-04: each player may choose their cursor's colour.</summary>
    public static partial class SessionTests
    {
        [Test]
        public static void Colour_TravelsWithTheCursor_ThroughTheHost()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            a.SendCursor(new CursorPos(1, 2f, 1f, CursorItem.None, 0, 7));
            rig.Pump(() => rig.Host.FriendCursors().Count == 1, "host has it");
            Check.Equal(7, (int)rig.Host.FriendCursors()[0].Colour);
            rig.Host.SendCursors(new CursorPos(0, -3f, 1f, CursorItem.None, 0, 2));
            rig.Pump(() => a.Cursors != null, "friend");
            Check.Equal(2, (int)a.Cursors!.All.Single().Colour);
        }

        [Test]
        public static void Colour_ListAndUnknownNumberRefused()
        {
            Check.Equal("Player color", CursorColors.Name(0));
            Check.Equal("Red", CursorColors.Name(7));
            Check.Equal(PlayerColors.Get(3), CursorColors.Get(0, 3));                    // default: by player number
            Check.True(!CursorColors.Get(7, 0).Equals(PlayerColors.Get(0)), "chosen colour");
            Check.Equal(0, CursorColors.Next(CursorColors.Count - 1));                   // the list wraps
            var bytes = MessageCodec.ToPayload(new Cursors(1, new[] { new CursorPos(0, 0f, 0f, CursorItem.None, 0, 0) }));
            bytes[bytes.Length - 5] = (byte)CursorColors.Count;   // the colour byte, before the 4-byte held card number
            try { MessageCodec.Decode(new Frame(MsgType.Cursors, 1, 2, bytes)); Check.True(false, "accepted"); } catch (FrameException) { }
        }
    }
}

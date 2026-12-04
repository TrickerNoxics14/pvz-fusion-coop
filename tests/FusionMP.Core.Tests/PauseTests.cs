using System;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void Pause_FlagTravelsOnTheBoard_AndNamesWhoPaused()
        {
            var b = new BoardState(4, 900, 125, 3, 10, 0, (ushort)(BoardFlags.ProgressShown | BoardFlags.HostPaused), 0);
            var back = (BoardState)MessageCodec.Decode(new Frame(b.Type, 1, 2, MessageCodec.ToPayload(b)));
            Check.True((back.Flags & BoardFlags.HostPaused) != 0, "paused");
            Check.Equal(16, (int)BoardFlags.HostPaused);   // its own bit
            Check.Equal("Alice paused the game.", UserText.HostPaused("Alice"));
        }
    }
}

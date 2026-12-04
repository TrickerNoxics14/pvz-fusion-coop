using System.Linq;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void Gift_RoundTrip_BadPlantRefused()
        {
            var m = new GardenGift(3, 12);
            Check.Equal(m, (GardenGift)MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m))));
            Check.Equal((ushort)30, (ushort)MsgType.GardenGift);
            var bad = MessageCodec.ToPayload(m); System.BitConverter.GetBytes(-1).CopyTo(bad, 4);
            try { MessageCodec.Decode(new Frame(MsgType.GardenGift, 1, 2, bad)); Check.True(false, "accepted"); } catch (FrameException) { }
        }

        [Test]
        public static void Gift_ReachesFriendsInTheLevel_EveryOne()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            var late = rig.Join("Bob");
            rig.Pump(() => late.Level.Enter != null, "Bob loading");
            rig.Host.Gift(12);
            rig.Host.Gift(12);   // two boxes, two plants
            rig.Pump(() => a.Gifts.Count == 2, "Ann gets both");
            Check.Equal("12,12", string.Join(",", a.Gifts.Select(g => g.Plant)));
            Check.Equal(0, late.Gifts.Count);
        }
    }
}

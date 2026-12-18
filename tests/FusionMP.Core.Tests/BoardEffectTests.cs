using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Missing effects (owner 2026-12-10): the board effects the host's game makes outside the particle manager (fire rows,
    /// the ice-shroom burst, the electric onion's arcs, a plant frozen in an ice block, a sniper's aim marker) travel as visuals.</summary>
    public static class BoardEffectTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static VisualEvent One(VisualEvent e) => ((VisualBatch)RoundTrip(new VisualBatch(3, 500, new[] { e }))).Events.Single();

        [Test]
        public static void FireRow_RoundTrip()
        {
            var e = One(VisualEvent.FireRow(4));
            Check.True(e.Kind == VisualKind.FireRow && e.B == 4, $"fire row {e.B}");
            Check.Throws<FrameException>(() => One(VisualEvent.FireRow(-1)));
            Check.Throws<FrameException>(() => One(VisualEvent.FireRow(VisualEvent.MaxRow + 1)));
        }

        [Test]
        public static void IceBurst_RoundTrip()
        {
            var e = One(VisualEvent.IceBurst(1.25f, -2.5f, false));
            Check.True(e.Kind == VisualKind.IceBurst && e.X == 1.25f && e.Y == -2.5f && !e.Flag, $"ice burst at ({e.X},{e.Y}) sprite {e.Flag}");
            Check.True(One(VisualEvent.IceBurst(0, 0, true)).Flag, "with its sprite");
            Check.Throws<FrameException>(() => One(VisualEvent.IceBurst(float.NaN, 0, true)));
        }

        [Test]
        public static void ElectricArc_RoundTrip()
        {
            var e = One(VisualEvent.ElectricArc(17, 1f, 2f, 3.5f, -4f, 0.3f));
            Check.True(e.Kind == VisualKind.ElectricArc && e.Id == 17 && e.X == 1f && e.Y == 2f && e.Rot.X == 3.5f && e.Rot.Y == -4f && e.F == 0.3f,
                $"arc of plant {e.Id} from ({e.X},{e.Y}) to ({e.Rot.X},{e.Rot.Y}) width {e.F}");
            Check.Throws<FrameException>(() => One(VisualEvent.ElectricArc(17, 1f, 2f, float.PositiveInfinity, 0, 0)));
        }

        [Test]
        public static void FrozenPlant_RoundTrip()
        {
            var e = One(VisualEvent.FrozenPlant(9, 1028));
            Check.True(e.Kind == VisualKind.FrozenPlant && e.Id == 9 && e.A == 1028, $"ice block {e.Id} holds plant {e.A}");
        }

        [Test]
        public static void ChildPose_RoundTrip()
        {
            var shown = One(VisualEvent.ChildPose(12, 5, true, 3f, -1f, 90f));
            Check.True(shown.Kind == VisualKind.ChildPose && shown.Id == 12 && shown.Path == 5 && shown.Flag && shown.X == 3f && shown.Y == -1f && shown.F == 90f,
                $"child {shown.Path} of {shown.Id} on={shown.Flag} at ({shown.X},{shown.Y}) angle {shown.F}");
            var hidden = One(VisualEvent.ChildPose(12, 5, false, 0, 0, 0));
            Check.True(!hidden.Flag && hidden.Id == 12, "hidden");
            Check.Throws<FrameException>(() => One(VisualEvent.ChildPose(12, 5, true, float.NaN, 0, 0)));
        }

        [Test]
        public static void BoardEffects_AreRateLimited()
        {   // a lawn full of jalapenos or electric onions must not flood the friends
            Check.True(VisualRate.Rated(VisualKind.FireRow) && VisualRate.Rated(VisualKind.IceBurst) && VisualRate.Rated(VisualKind.ElectricArc), "fire, ice and arcs are limited");
        }

        [Test]
        public static void Protocol_BumpedForTheBoardEffects()
        {
            Check.Equal((ushort)27, Protocol.Version, "24 added FireRow, IceBurst, ElectricArc, FrozenPlant, ChildPose");
        }
    }
}

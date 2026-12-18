using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Missing effects, round 2 (owner 2026-12-10): lantern lasers, the laser umbrella's beam and the furnace's stage.</summary>
    public static class BeamTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static VisualEvent One(VisualEvent e) => ((VisualBatch)RoundTrip(new VisualBatch(3, 500, new[] { e }))).Events.Single();

        [Test]
        public static void Laser_RoundTrip()
        {
            var e = One(VisualEvent.Laser(2, 1f, 2f, 7.5f, 2f, 6.25f, 2f, 6.5f, 3, 0.3f));
            Check.True(e.Kind == VisualKind.Laser && e.B == 2 && e.X == 1f && e.Y == 2f && e.Rot.X == 7.5f && e.Rot.Y == 2f
                && e.Rot.Z == 6.25f && e.Rot.W == 2f && e.F == 6.5f && e.A == 3 && e.Hash == 300,
                $"laser row {e.B} from ({e.X},{e.Y}) to ({e.Rot.X},{e.Rot.Y}) hit ({e.Rot.Z},{e.Rot.W}) dist {e.F} type {e.A} life {e.Hash} ms");
            Check.Throws<FrameException>(() => One(VisualEvent.Laser(2, float.NaN, 0, 0, 0, 0, 0, 0, 0, 0.3f)));
            Check.Throws<FrameException>(() => One(VisualEvent.Laser(VisualEvent.MaxRow + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0.3f)));
        }

        [Test]
        public static void Beam_RoundTrip()
        {
            var on = One(VisualEvent.Beam(8, true, 1f, 2f, 5f, 2.5f, 5f, 2.4f));
            Check.True(on.Kind == VisualKind.Beam && on.Id == 8 && on.Flag && on.X == 1f && on.Y == 2f && on.Rot.X == 5f && on.Rot.Y == 2.5f && on.Rot.Z == 5f && on.Rot.W == 2.4f, "beam on with its ends and spark");
            var off = One(VisualEvent.Beam(8, false, 0, 0, 0, 0, 0, 0));
            Check.True(off.Kind == VisualKind.Beam && !off.Flag && off.Id == 8, "beam off");
            Check.Throws<FrameException>(() => One(VisualEvent.Beam(8, true, 0, 0, float.NaN, 0, 0, 0)));
        }

        [Test]
        public static void PlantBeam_RoundTrip()
        {   // IceLaserUmbrella: one line per target zombie (key), on the plant, with its width and colours
            var on = One(VisualEvent.PlantBeam(5, 77, true, 1f, 2f, 6f, 2.5f, 0.12f, unchecked((int)0xFF80C0FFu), 0x2040FFAA));
            Check.True(on.Kind == VisualKind.PlantBeam && on.Id == 5 && on.Hash == 77 && on.Flag && on.X == 1f && on.Y == 2f && on.Rot.X == 6f && on.Rot.Y == 2.5f
                && on.F == 0.12f && on.A == unchecked((int)0xFF80C0FFu) && on.B == 0x2040FFAA, "plant beam on");
            var off = One(VisualEvent.PlantBeam(5, 77, false, 0, 0, 0, 0, 0, 0, 0));
            Check.True(off.Kind == VisualKind.PlantBeam && !off.Flag && off.Hash == 77, "plant beam off");
            Check.Throws<FrameException>(() => One(VisualEvent.PlantBeam(5, 77, true, 0, float.PositiveInfinity, 0, 0, 0, 0, 0)));
        }

        [Test]
        public static void Stage_RoundTrip()
        {
            var e = One(VisualEvent.Stage(14, 2));
            Check.True(e.Kind == VisualKind.Stage && e.Id == 14 && e.A == 2, "furnace 14 at stage 2");
            Check.Throws<FrameException>(() => One(VisualEvent.Stage(14, 9)));
        }

        [Test]
        public static void FurnaceStage_ShowsOneMoreObjectPerEssence()
        {   // UltimateFurnace.set_EssenceCount (ISIL ops 034-092): 0 none, 1 es1, 2 es1+es2, 3 all three
            Check.True(!FurnaceStage.Shows(0, 1) && !FurnaceStage.Shows(0, 3), "stage 0: none");
            Check.True(FurnaceStage.Shows(1, 1) && !FurnaceStage.Shows(1, 2), "stage 1: the first");
            Check.True(FurnaceStage.Shows(2, 2) && !FurnaceStage.Shows(2, 3), "stage 2: two");
            Check.True(FurnaceStage.Shows(3, 3), "stage 3: all");
        }

        [Test]
        public static void HeldBullet_IsAFlagApartFromEveryMoveWay()
        {   // the magnet nut's still copies: friends must not learn a launch speed from them (review 2026-12-10)
            Check.True(EntitySpawn.HeldBullet == 0x8000, "the top bit of a bullet's flags");
            var s = new EntitySpawn(1, 9, EntityKind.Bullet, 3, 2, -1, 1f, 2f, 0, EntitySpawn.HeldBullet);
            var back = (EntitySpawn)RoundTrip(s);
            Check.True((back.Flags & EntitySpawn.HeldBullet) != 0 && (back.Flags & ~EntitySpawn.HeldBullet) == 0, "held, move way 0, survives the wire");
        }

        [Test]
        public static void ChildActive_RoundTrip()
        {   // a held bullet copy's parts (the cactus bullet's tail): shown or hidden, never moved
            uint path = 0; Check.True(EffectPath.Pack(new[] { 2, 0 }, out path), "path packs");
            var on = One(VisualEvent.ChildActive(12, path, true));
            Check.True(on.Kind == VisualKind.ChildActive && on.Id == 12 && on.Path == path && on.Flag, "on");
            var off = One(VisualEvent.ChildActive(12, path, false));
            Check.True(off.Kind == VisualKind.ChildActive && !off.Flag, "off");
        }

        [Test]
        public static void Laser_IsRateLimited()
        {
            Check.True(VisualRate.Rated(VisualKind.Laser), "a row of lanterns must not flood the friends");
        }

        [Test]
        public static void Protocol_BumpedForRound2()
        {
            Check.Equal((ushort)27, Protocol.Version, "26: ChildActive (25: Laser, Beam, Stage)");
        }
    }
}

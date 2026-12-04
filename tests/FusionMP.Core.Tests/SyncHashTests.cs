using System.Linq;
using FusionMP.Core.Mirror;

namespace FusionMP.Core.Tests
{
    public static class SyncHashTests
    {
        static EntitySample Z(uint id, float x, int hp = 270) => new EntitySample(id, EntityKind.Zombie, 0, 2, x, 1.5f, hp, 0, 0, 0);
        static EntitySample P(uint id) => new EntitySample(id, EntityKind.Plant, 1, 2, 1.0f, 1.5f, 300, 0, 0, 0);

        [Test]
        public static void SyncHash_OrderDoesNotMatter()
            => Check.Equal(SyncHash.Of(new[] { Z(1, 3.1f), P(2) }, 50, 1), SyncHash.Of(new[] { P(2), Z(1, 3.1f) }, 50, 1));

        [Test]
        public static void SyncHash_TinyMoveIgnored_RealMoveCounted()
        {
            ulong a = SyncHash.Of(new[] { Z(1, 3.10f) }, 50, 1);
            Check.Equal(a, SyncHash.Of(new[] { Z(1, 3.11f) }, 50, 1));
            Check.True(a != SyncHash.Of(new[] { Z(1, 3.16f) }, 50, 1), "a 0.06 move changes the hash");
        }

        [Test]
        public static void SyncHash_HealthSunWaveCount()
        {
            ulong a = SyncHash.Of(new[] { Z(1, 3.1f) }, 50, 1);
            Check.True(a != SyncHash.Of(new[] { Z(1, 3.1f, 269) }, 50, 1), "health");
            Check.True(a != SyncHash.Of(new[] { Z(1, 3.1f) }, 75, 1), "sun");
            Check.True(a != SyncHash.Of(new[] { Z(1, 3.1f) }, 50, 2), "wave");
            Check.True(a != SyncHash.Of(new[] { Z(1, 3.1f), P(2) }, 50, 1), "one more entity");
        }

        [Test]
        public static void SyncHash_DiffNamesEntityAndField()
        {
            var host = new[] { Z(17, 3.10f), P(2), P(5) };
            var friend = new[] { Z(17, 3.40f), P(2), P(9) };
            var d = SyncHash.Diff(host, friend);
            Check.True(d.Contains("id 17 Zombie x 3.10 vs 3.40"), "moved zombie: " + string.Join(" | ", d));
            Check.True(d.Contains("id 5 Plant missing on friend"), "missing");
            Check.True(d.Contains("id 9 Plant extra on friend"), "extra");
            Check.Equal(3, d.Count);
        }

        [Test]
        public static void SyncHash_OfOne_ChangesWithAnyField()
        {
            var e = Z(3, 2f);
            Check.True(SyncHash.OfOne(e) != SyncHash.OfOne(e with { Status = 4 }), "status");
            Check.True(SyncHash.OfOne(e) != SyncHash.OfOne(e with { Armor1 = 10 }), "armor");
            Check.Equal(SyncHash.OfOne(e), SyncHash.OfOne(e with { X = 2.01f }));
        }
    }
}

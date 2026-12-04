using FusionMP.Core.Mirror;

namespace FusionMP.Core.Tests
{
    public static class EntityRegistryTests
    {
        [Test]
        public static void EntityRegistry_IdsIncreaseFromOne()
        {
            var r = new EntityRegistry();
            Check.Equal(1u, r.Assign(1000, EntityKind.Plant));
            Check.Equal(2u, r.Assign(2000, EntityKind.Zombie));
            Check.Equal(2, r.Count);
            Check.True(r.TryKind(2, out var k) && k == EntityKind.Zombie, "kind kept");
        }

        [Test]
        public static void EntityRegistry_SameObjectTwice_OneId()
        {
            var r = new EntityRegistry();
            uint a = r.Assign(1000, EntityKind.Plant);
            uint b = r.Assign(1000, EntityKind.Plant);   // fusion recursion or SetZombie -> SetZombieWithMindControl
            Check.Equal(a, b);
            Check.Equal(1, r.Count);
        }

        [Test]
        public static void EntityRegistry_ReusedPointer_AfterRemove_GetsNewId()
        {
            var r = new EntityRegistry();
            uint a = r.Assign(1000, EntityKind.Bullet);
            Check.True(r.Remove(a), "removed");
            Check.True(!r.TryGet(1000, out _), "key gone");
            uint b = r.Assign(1000, EntityKind.Bullet);   // the pool hands out the same object again
            Check.True(b != a, "a new id for the new life");
            Check.True(r.TryKey(b, out long key) && key == 1000, "reverse map");
        }

        [Test]
        public static void EntityRegistry_IdsNeverReusedInALevel()
        {
            var r = new EntityRegistry();
            for (int i = 0; i < 1000; i++) r.Assign(i + 1, EntityKind.Coin);
            for (uint i = 1; i <= 1000; i++) r.Remove(i);
            Check.Equal(1001u, r.Assign(5, EntityKind.Coin));
        }

        [Test]
        public static void EntityRegistry_ClearStartsOver()
        {
            var r = new EntityRegistry();
            r.Assign(1, EntityKind.Mower); r.Assign(2, EntityKind.GridItem);
            r.Clear();
            Check.Equal(0, r.Count);
            Check.Equal(1u, r.Assign(3, EntityKind.Plant));
        }

        [Test]
        public static void EntityRegistry_FriendSide_BindsHostId()
        {
            var r = new EntityRegistry();
            r.Bind(77, 5000, EntityKind.Zombie);            // the friend's own object for host id 77
            Check.True(r.TryKey(77, out long k) && k == 5000, "host id -> friend object");
            Check.True(r.TryGet(5000, out uint id) && id == 77, "friend object -> host id");
            Check.True(!r.Bind(77, 6000, EntityKind.Zombie), "a host id is bound once");
        }
    }
}

using System;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Plan 3b Task 5: the friend's open requests (one per packet or per lawn object), cleared by their reply.</summary>
    public static class FriendPendingTests
    {
        [Test]
        public static void Pending_OnePerPacket()
        {
            var p = new FriendPending();
            var a = p.Plant(1, 0, false, 2, 3, 1000);
            Check.True(a != null, "first request");
            Check.True(p.Plant(1, 0, false, 2, 4, 1001) == null, "same packet while pending: no second request");
            Check.True(p.Plant(1, 0, true, 2, 4, 1001) != null, "the extra copy is its own packet");
            Check.Equal(ActionKind.Plant, a!.Kind); Check.Equal((short)2, a.Row); Check.Equal((short)3, a.Col); Check.Equal(1u, a.LevelSeq);
        }

        [Test]
        public static void Pending_ReplyClears_UnknownIgnored()
        {
            var p = new FriendPending();
            var a = p.Plant(1, 0, false, 2, 3, 1000)!;
            Check.True(p.OnReply(new ActionReply(1, (ushort)(a.ReqId + 100), Reason.Ok, 0)) == null, "unknown id");
            var done = p.OnReply(new ActionReply(1, a.ReqId, Reason.NoSun, 0));
            Check.True(done != null && done.ReqId == a.ReqId, "the open request");
            Check.True(p.OnReply(new ActionReply(1, a.ReqId, Reason.NoSun, 0)) == null, "a reply counts once");
            Check.True(p.Plant(1, 0, false, 2, 3, 1100) != null, "the packet is free again");
        }

        [Test]
        public static void Pending_OnePerObject_ShovelAndCollect()
        {
            var p = new FriendPending();
            Check.True(p.Shovel(1, 77, 1000) != null, "shovel");
            Check.True(p.Shovel(1, 77, 1000) == null, "same plant again");
            Check.True(p.Collect(1, 77, 1000) != null, "collect is its own kind");
            Check.True(p.Shovel(1, 78, 1000) != null, "another plant");
        }

        [Test]
        public static void Pending_SlowAfterOneSecond_ClearAtLevelEnd()
        {
            var p = new FriendPending();
            var a = p.Plant(1, 0, false, 2, 3, 1000)!;
            Check.True(!p.IsSlow(a.ReqId, 1999), "under a second");
            Check.True(p.IsSlow(a.ReqId, 2000), "a second");
            Check.Equal(1, p.Count);
            p.Clear();
            Check.Equal(0, p.Count);
            Check.True(p.Plant(1, 0, false, 2, 3, 3000) != null, "free after the level ended");
        }

        [Test]
        public static void Pending_Move_OneAtATime()
        {
            var p = new FriendPending();
            var m = p.Move(1, 7, 2, 4, 1000)!;
            Check.Equal(ActionKind.Move, m.Kind); Check.Equal(7u, m.EntityId); Check.Equal((short)2, m.Row); Check.Equal((short)4, m.Col);
            Check.True(p.Move(1, 8, 0, 0, 1000) == null, "one glove: one move at a time, whatever the plant");
            p.OnReply(new ActionReply(1, m.ReqId, Reason.Ok, 7));
            Check.True(p.Move(1, 8, 0, 0, 1001) != null, "free after the reply");
        }

        [Test]
        public static void Pending_Hammer_OneAtATime()
        {
            var p = new FriendPending();
            var h = p.Hammer(1, 0.56f, -2.79f, 1000)!;
            Check.Equal(ActionKind.Hammer, h.Kind); Check.Equal((short)56, h.Col); Check.Equal((short)-279, h.Row);
            Check.True(p.Hammer(1, 1f, 1f, 1000) == null, "one hammer swing open at a time");
        }

        [Test]
        public static void Pending_ReqIdsDistinct()
        {
            var p = new FriendPending();
            var seen = new System.Collections.Generic.HashSet<ushort>();
            for (int i = 0; i < 300; i++) { var q = p.Shovel(1, (uint)i, 0)!; Check.True(seen.Add(q.ReqId), "new id " + q.ReqId); }
        }
    }
}

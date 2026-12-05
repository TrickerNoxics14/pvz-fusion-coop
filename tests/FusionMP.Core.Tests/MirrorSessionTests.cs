using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        // A started level with one friend (Ann), as after Let's Rock.
        static JoinSession StartedLevel(Rig rig)
        {
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(Array.Empty<Pick>(), true);
            rig.Pump(() => rig.Host.Level!.State().Players.Single(p => p.Id == 1).Ready, "Ann ready");
            Check.True(rig.Host.TryStart().Start, "started");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann started");
            return a;
        }

        static List<IMessage> Drain(JoinSession j)
        {
            var l = new List<IMessage>();
            while (j.Mirror.Count > 0) l.Add(j.Mirror.Dequeue());
            return l;
        }

        static EntitySample S(uint id, float x) => new EntitySample(id, EntityKind.Zombie, 0, 2, x, 1f, 270, 0, 0, 0);

        [Test]
        public static void Mirror_SpawnStateDespawn_ArriveInOrder()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            var m = new HostMirror(rig.Host, rig.HostLog);
            m.Spawn(new EntitySpawn(seq, 1, EntityKind.Zombie, 0, 2, -1, 9.9f, 1f, 0, 0));
            m.Changes(new[] { new EntityState(1, EntityState.Pos, 9.5f, 1f, 0, 0, 0, 0, 0, 0, 0, 0) });
            m.Despawn(new EntityDespawn(seq, 1, DespawnReason.Mowed));
            m.Flush(100);
            var got = new List<IMessage>();
            rig.Pump(() => { got.AddRange(Drain(a)); return got.Count >= 3; }, "three mirror messages");
            Check.True(got[0] is EntitySpawn && got[1] is StateBatch && got[2] is EntityDespawn, "spawn, state, despawn: " + string.Join(",", got.Select(x => x.Type)));
        }

        [Test]
        public static void Mirror_Visuals_AfterStatesBeforeDespawns()
        {
            // A death trigger must reach the entity before its removal, and a visual on a new entity after its spawn.
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            var m = new HostMirror(rig.Host, rig.HostLog);
            m.Spawn(new EntitySpawn(seq, 1, EntityKind.Zombie, 0, 2, -1, 9.9f, 1f, 0, 0));
            m.Visual(VisualEvent.Trigger(1, 42));
            m.Changes(new[] { new EntityState(1, EntityState.Pos, 9.5f, 1f, 0, 0, 0, 0, 0, 0, 0, 0) });
            m.Despawn(new EntityDespawn(seq, 1, DespawnReason.Died));
            m.Flush(100);
            var got = new List<IMessage>();
            rig.Pump(() => { got.AddRange(Drain(a)); return got.Count >= 4; }, "four mirror messages");
            Check.True(got[0] is EntitySpawn && got[1] is StateBatch && got[2] is VisualBatch && got[3] is EntityDespawn,
                "spawn, state, visual, despawn: " + string.Join(",", got.Select(x => x.Type)));
        }

        [Test]
        public static void Mirror_RemovalsFirst_FreesCellsBeforeNewPlants()
        {
            // 2048: a slide puts a plant on a cell another plant is leaving. Something spawned and removed at once keeps the usual order.
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            var m = new HostMirror(rig.Host, rig.HostLog) { RemovalsFirst = true };
            m.Spawn(new EntitySpawn(seq, 2, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0));
            m.Despawn(new EntityDespawn(seq, 1, DespawnReason.Removed));
            m.Despawn(new EntityDespawn(seq, 2, DespawnReason.Removed));
            m.Flush(100);
            var got = new List<IMessage>();
            rig.Pump(() => { got.AddRange(Drain(a)); return got.Count >= 3; }, "three mirror messages");
            Check.True(got[0] is EntityDespawn { Id: 1 } && got[1] is EntitySpawn && got[2] is EntityDespawn { Id: 2 },
                "old removal, spawn, same-flush removal: " + string.Join(",", got.Select(x => x.Type)));
        }

        [Test]
        public static void Mirror_NothingBeforeStart_NothingAfterEnd()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            var m = new HostMirror(rig.Host, rig.HostLog);
            m.Spawn(new EntitySpawn(rig.Host.LevelSeq, 1, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0));
            m.Flush(1);
            rig.Host.EndLevel(LevelEndReason.Left);
            m.Spawn(new EntitySpawn(rig.Host.LevelSeq, 2, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0));
            m.Flush(2);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 300) rig.Tick();
            Check.Equal(0, a.Mirror.Count);
        }

        [Test]
        public static void Mirror_StaleSeq_IgnoredByFriend()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            var m = new HostMirror(rig.Host, rig.HostLog);
            rig.Host.SendMirror(new EntitySpawn(rig.Host.LevelSeq + 5, 1, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0));
            m.Spawn(new EntitySpawn(rig.Host.LevelSeq, 2, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0));
            m.Flush(1);
            var got = new List<IMessage>();
            rig.Pump(() => { got.AddRange(Drain(a)); return got.Count >= 1; }, "the current one");
            Check.Equal(1, got.Count);
            Check.Equal(2u, ((EntitySpawn)got[0]).Id);
            Check.True(Has(rig.JoinLog, "stale EntitySpawn"), "logged");
        }

        [Test]
        public static void Mirror_Mismatch_LogsDiffAndSendsSnapshot()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            var m = new HostMirror(rig.Host, rig.HostLog);
            var host = new[] { S(1, 3.0f), S(2, 5.0f) };
            m.Hash(1000, host, 50, 1);
            var check = (SyncCheck)WaitFor(rig, a, x => x is SyncCheck);
            var friend = new[] { S(1, 3.0f), S(2, 6.0f) };                     // entity 2 is somewhere else
            Check.True(SyncHash.Of(friend, 50, 1) != check.Hash, "friend sees a mismatch");
            a.SendSyncDetail(new SyncDetail(seq, check.HostTick, friend.Select(f => (f.Id, f.Kind, SyncHash.OfOne(f))).ToArray()));
            rig.Pump(() => { m.Pump(() => new Snapshot(seq, 1000, Array.Empty<EntitySpawn>(), Array.Empty<EntityState>(), new BoardState(seq, 1000, 50, 1, 10, 0, 0, 100))); return Has(rig.HostLog, "SYNC MISMATCH"); }, "host logs the mismatch");
            Check.True(Has(rig.HostLog, "id 2 Zombie differs"), "names the entity");
            Check.True(Has(rig.HostLog, "x 5.00"), "with the host's fields");
            WaitFor(rig, a, x => x is Snapshot);
        }

        // Review 3a: a lasting difference must not rebuild the friend's whole lawn every second.
        [Test]
        public static void Mirror_RepeatedMismatch_SnapshotsRateLimited()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            var m = new HostMirror(rig.Host, rig.HostLog);
            int snaps = 0;
            Snapshot Snap() { snaps++; return new Snapshot(seq, 1, Array.Empty<EntitySpawn>(), Array.Empty<EntityState>(), new BoardState(seq, 1, 0, 0, 0, 0, 0, 100)); }
            for (int i = 0; i < 3; i++)
            {
                m.Hash((uint)(1000 + i), new[] { S(1, 3f) }, 0, 0);
                a.SendSyncDetail(new SyncDetail(seq, (uint)(1000 + i), Array.Empty<(uint, EntityKind, uint)>()));
                rig.Pump(() => { m.Pump(Snap); return m.Mismatches == i + 1; }, "mismatch " + (i + 1));
                rig.Advance(1000);
            }
            Check.Equal(1, snaps);
            Check.Equal(3, m.Mismatches);
            AdvanceAlive(rig, HostMirror.SnapshotGapMs);
            m.Hash(9000, new[] { S(1, 3f) }, 0, 0);
            a.SendSyncDetail(new SyncDetail(seq, 9000, Array.Empty<(uint, EntityKind, uint)>()));
            rig.Pump(() => { m.Pump(Snap); return m.Mismatches == 4; }, "mismatch 4");
            Check.Equal(2, snaps);
        }

        static IMessage WaitFor(Rig rig, JoinSession j, Func<IMessage, bool> what)
        {
            IMessage? hit = null;
            rig.Pump(() => { foreach (var x in Drain(j)) if (hit == null && what(x)) hit = x; return hit != null; }, "mirror message");
            return hit!;
        }
    }
}

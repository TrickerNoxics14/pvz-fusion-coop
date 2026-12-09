using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static class MirrorMessageTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static void Near(float want, float got, float tol, string what) => Check.True(Math.Abs(want - got) <= tol, $"{what}: want {want}, got {got}");

        static EntityState Full(uint id) => new EntityState(id, EntityState.AllMask, 3.25f, -1.5f, 270, 100, 50, 7, -123456, 0.5f, 3, 1.25f);

        [Test]
        public static void Mirror_RoundTrip_SpawnDespawnBoard()
        {
            var s = (EntitySpawn)RoundTrip(new EntitySpawn(4, 17, EntityKind.Zombie, 23, 2, -1, 9.9f, 1.5f, 3, 5));
            Check.True(s.LevelSeq == 4 && s.Id == 17 && s.Kind == EntityKind.Zombie && s.EntityType == 23 && s.Row == 2 && s.Col == -1 && s.Parent == 3 && s.Flags == 5, "spawn fields");
            Near(9.9f, s.X, 0f, "x"); Near(1.5f, s.Y, 0f, "y");
            var d = (EntityDespawn)RoundTrip(new EntityDespawn(4, 17, DespawnReason.Mowed));
            Check.True(d.Id == 17 && d.Reason == DespawnReason.Mowed, "despawn");
            var b = (BoardState)RoundTrip(new BoardState(4, 900, 125, 3, 10, 30000, 1, 200));
            Check.True(b.Sun == 125 && b.Wave == 3 && b.MaxWave == 10 && b.Progress == 30000 && b.Flags == 1 && b.TimeScale == 200 && b.HostTick == 900, "board");
        }

        [Test]
        public static void Mirror_RoundTrip_PrizeKind()
        {
            // The win trophy (PrizeMgr) is a lawn entity of its own (m3a run B: the friend showed none).
            var s = (EntitySpawn)RoundTrip(new EntitySpawn(4, 30, EntityKind.Prize, 1, 2, 5, 3.5f, -0.5f, 0, 0));
            Check.True(s.Kind == EntityKind.Prize && s.EntityType == 1, "prize spawn");
            var d = (SyncDetail)RoundTrip(new SyncDetail(4, 2000, new (uint, EntityKind, uint)[] { (30, EntityKind.Prize, 7u) }));
            Check.True(d.Entries.Single().Kind == EntityKind.Prize, "prize in a detail");
        }

        [Test]
        public static void Mirror_BoardState_CarriesEnemyCount()
        {
            // Board.enermyCount is the final wave's zombie counter on the HUD (run 4: P2 showed 3, P1 1).
            var b = (BoardState)RoundTrip(new BoardState(4, 900, 125, 3, 3, 0, 0, 100, 17));
            Check.Equal(17, b.Enemies);
            Check.Equal(0, new BoardState(4, 900, 0, 0, 0, 0, 0, 100).Enemies);
        }

        [Test]
        public static void Mirror_BoardState_CarriesAnnouncements()
        {
            // How many "huge wave" and "final wave" texts the host has shown this level; a friend shows one per step up.
            var b = (BoardState)RoundTrip(new BoardState(4, 900, 0, 1, 2, 0, 0, 100, 3, 2, 1));
            Check.True(b.HugeWaves == 2 && b.FinalWaves == 1, $"announcement counts ({b.HugeWaves}, {b.FinalWaves})");
            Check.True(new BoardState(4, 900, 0, 0, 0, 0, 0, 100).HugeWaves == 0, "defaults to none");
        }

        [Test]
        public static void Mirror_BoardFlags_ProgressShown()
        {
            Check.Equal((ushort)1, BoardFlags.ProgressShown);
            // The first wave swaps InGameUI.LevelName2 for LevelName3 (and may show progress2): the friend copies them.
            Check.True(BoardFlags.LevelName2Shown == 2 && BoardFlags.LevelName3Shown == 4 && BoardFlags.Progress2Shown == 8, "ui flag bits");
            var b = (BoardState)RoundTrip(new BoardState(4, 900, 125, 3, 10, 0, BoardFlags.ProgressShown, 100));
            Check.True((b.Flags & BoardFlags.ProgressShown) != 0, "progress bar flag survives the wire");
        }

        [Test]
        public static void Mirror_RoundTrip_StateBatch_OnlyMaskedFields()
        {
            var full = Full(9);
            var part = new EntityState(10, EntityState.Pos | EntityState.HealthBit, 1f, 2f, 40, 0, 0, 0, 0, 0f, 0, 0f);
            var r = (StateBatch)RoundTrip(new StateBatch(4, 1000, new[] { full, part }));
            Check.Equal(2, r.Entries.Length);
            var a = r.Entries[0];
            Near(3.25f, a.X, 0.01f, "x"); Near(-1.5f, a.Y, 0.01f, "y");
            Check.True(a.Health == 270 && a.Armor1 == 100 && a.Armor2 == 50 && a.Status == 7 && a.AnimHash == -123456 && a.Row == 3, "full fields");
            Near(0.5f, a.AnimTime, 0.0001f, "anim time"); Near(1.25f, a.Speed, 0.01f, "speed");
            var p = r.Entries[1];
            Check.True(p.Mask == (EntityState.Pos | EntityState.HealthBit) && p.Health == 40 && p.Armor1 == 0, "partial");
            int partBytes = MessageCodec.ToPayload(new StateBatch(4, 1000, new[] { part })).Length;
            int fullBytes = MessageCodec.ToPayload(new StateBatch(4, 1000, new[] { full })).Length;
            Check.True(partBytes < fullBytes, $"unchanged groups are not sent ({partBytes} vs {fullBytes} bytes)");
        }

        /// <summary>Sweep 2026-12-08, 1-123/1-124 (Whack-a-Zombie): the graves start hidden and the game shows them later; the
        /// friend's own copies never showed, so its lawn had no graves. A grid item's shown/hidden now goes in its Status.</summary>
        [Test]
        public static void Mirror_GridItemShown_RidesInStatus()
        {
            Check.Equal((ushort)0, EntityState.GridItemStatus(true));
            Check.True(EntityState.GridItemShown(EntityState.GridItemStatus(true)), "shown");
            Check.True(!EntityState.GridItemShown(EntityState.GridItemStatus(false)), "hidden");
            Check.True((EntityState.HiddenStatus & EntityState.MindStatus) == 0, "not the zombies' mind control bit");
            var hidden = new EntityState(3, EntityState.StatusBit, 0, 0, 0, 0, 0, EntityState.GridItemStatus(false), 0, 0f, 0, 0f);
            var r = (StateBatch)RoundTrip(new StateBatch(4, 1000, new[] { hidden }));
            Check.True(!EntityState.GridItemShown(r.Entries[0].Status), "hidden survives the wire");
        }

        [Test]
        public static void Mirror_RoundTrip_SyncAndSnapshot()
        {
            var c = (SyncCheck)RoundTrip(new SyncCheck(4, 2000, 12, 0xFEDCBA9876543210UL));
            Check.True(c.Count == 12 && c.Hash == 0xFEDCBA9876543210UL && c.HostTick == 2000, "check");
            var dt = (SyncDetail)RoundTrip(new SyncDetail(4, 2000, new (uint, EntityKind, uint)[] { (1, EntityKind.Plant, 99u) }));
            Check.True(dt.Entries.Single() == (1u, EntityKind.Plant, 99u), "detail");
            var snap = new Snapshot(4, 2000, new[] { new EntitySpawn(4, 1, EntityKind.Plant, 0, 1, 1, 1f, 1f, 0, 0) }, new[] { Full(1) }, new BoardState(4, 2000, 50, 1, 10, 0, 0, 100));
            var r = (Snapshot)RoundTrip(snap);
            Check.True(r.Spawns.Length == 1 && r.States.Length == 1 && r.Board.Sun == 50 && r.Spawns[0].Kind == EntityKind.Plant, "snapshot");
        }

        // ---- caps

        static void WriteRefuses(IMessage m) => Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(m));

        static void ReadRefuses(MsgType t, Action<BinaryWriter> w, string field)
        {
            var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms)) w(bw);
            try { MessageCodec.Decode(new Frame(t, 1, 2, ms.ToArray())); }
            catch (FrameException ex) { Check.True(ex.Message.Contains(field), field + ": " + ex.Message); return; }
            throw new CheckFailedException("accepted: " + field);
        }

        [Test]
        public static void Mirror_Caps_WriteAndRead()
        {
            WriteRefuses(new StateBatch(1, 1, Enumerable.Range(1, MirrorCaps.MaxBatch + 1).Select(i => Full((uint)i)).ToArray()));
            WriteRefuses(new SyncDetail(1, 1, new (uint, EntityKind, uint)[MirrorCaps.MaxEntities + 1]));
            ReadRefuses(MsgType.StateBatch, w => { w.Write(1u); w.Write(1u); w.Write((ushort)(MirrorCaps.MaxBatch + 1)); }, "entries");
            ReadRefuses(MsgType.SyncDetail, w => { w.Write(1u); w.Write(1u); w.Write((ushort)(MirrorCaps.MaxEntities + 1)); }, "entries");
            ReadRefuses(MsgType.Snapshot, w => { w.Write(1u); w.Write(1u); w.Write((ushort)(MirrorCaps.MaxEntities + 1)); }, "spawns");
            ReadRefuses(MsgType.StateBatch, w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write((ushort)0x8000); }, "mask");
            ReadRefuses(MsgType.EntitySpawn, w => { w.Write(1u); w.Write(5u); w.Write((byte)9); }, "kind");
            ReadRefuses(MsgType.EntityDespawn, w => { w.Write(1u); w.Write(5u); w.Write((byte)0); }, "reason");
        }

        [Test]
        public static void StateBatch_ManyEntities_SplitsUnderCap()
        {
            var all = Enumerable.Range(1, 3000).Select(i => Full((uint)i)).ToArray();
            var parts = StateBatch.Split(7, 500, all);
            Check.True(parts.Count >= 3, "split into " + parts.Count);
            Check.Equal(3000, parts.Sum(p => p.Entries.Length));
            foreach (var p in parts)
            {
                int bytes = MessageCodec.ToPayload(p).Length;
                Check.True(bytes <= MirrorCaps.MaxBatchBytes && p.Entries.Length <= MirrorCaps.MaxBatch, $"part of {p.Entries.Length} entries is {bytes} bytes");
                Check.True(p.LevelSeq == 7 && p.HostTick == 500, "same seq and tick");
            }
            Check.True(parts.SelectMany(p => p.Entries).Select(e => e.Id).SequenceEqual(all.Select(e => e.Id)), "order kept");
        }

        // The host hashes what it sent, so it must hash the values exactly as a friend decodes them.
        [Test]
        public static void Mirror_OnWire_EqualsWhatTheFriendDecodes()
        {
            var r = new System.Random(7);
            for (int i = 0; i < 2000; i++)
            {
                var s = new EntityState((uint)i + 1, EntityState.AllMask, (float)(r.NextDouble() * 20 - 5), (float)(r.NextDouble() * 10 - 2),
                    r.Next(), 1, 2, 3, r.Next(), (float)r.NextDouble(), 2, (float)(r.NextDouble() * 4));
                var got = ((StateBatch)RoundTrip(new StateBatch(1, 1, new[] { s }))).Entries[0];
                var w = s.OnWire();
                Check.True(w.X == got.X && w.Y == got.Y && w.Speed == got.Speed && w.AnimTime == got.AnimTime, $"sample {i}: {w} vs {got}");
                Check.True(w with { Mask = got.Mask } == got, $"sample {i} whole state");
            }
        }

        [Test]
        public static void Mirror_PositionOutOfRange_Clamped()
        {
            var far = new EntityState(1, EntityState.Pos, 1e6f, -1e6f, 0, 0, 0, 0, 0, 0f, 0, 0f);
            var r = ((StateBatch)RoundTrip(new StateBatch(1, 1, new[] { far }))).Entries[0];
            Check.True(r.X > 300 && r.Y < -300, $"clamped to the wire range, not wrapped ({r.X}, {r.Y})");
        }
    }
}

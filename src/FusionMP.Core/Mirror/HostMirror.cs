using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Mirror
{
    /// <summary>
    /// The host's side of the mirror (plan 3a Task 6). Collects one frame's spawns, field changes and removals and sends them
    /// in that order on Flush (20 Hz); sends a SyncCheck once a second; on a friend's SyncDetail names every entity that
    /// differs (with the host's fields) in a SYNC warning and incident, then sends that friend a Snapshot. Main thread only.
    /// </summary>
    public sealed class HostMirror
    {
        const int KeepTicks = 10;
        /// <summary>At most one snapshot per friend in this time: a lasting difference must not rebuild their lawn every second.</summary>
        public const long SnapshotGapMs = 5000;
        readonly Dictionary<byte, long> _lastSnap = new Dictionary<byte, long>();

        readonly HostSession _host;
        readonly MpLog _log;
        readonly List<EntitySpawn> _spawns = new List<EntitySpawn>();
        readonly Dictionary<uint, EntityState> _changes = new Dictionary<uint, EntityState>();
        readonly List<uint> _changeOrder = new List<uint>();
        readonly List<EntityDespawn> _despawns = new List<EntityDespawn>();
        BoardState? _board;
        readonly LinkedList<(uint Tick, EntitySample[] Samples)> _history = new LinkedList<(uint, EntitySample[])>();

        public int Mismatches { get; private set; }

        public HostMirror(HostSession host, MpLog log) { _host = host; _log = log; }

        readonly List<VisualEvent> _visuals = new List<VisualEvent>();
        readonly List<AnimSample> _anims = new List<AnimSample>();
        readonly List<AnimFullEntry> _fulls = new List<AnimFullEntry>();

        /// <summary>An animated entity's layer 0 (state change, or the 250 ms refresh).</summary>
        public void Anim(AnimSample s) => _anims.Add(s);

        /// <summary>An animator whole, for a new entity.</summary>
        public void Full(AnimFullEntry e) => _fulls.Add(e);

        /// <summary>Something the host's game showed (animator trigger or parameter, flash, particle, damage number).</summary>
        public void Visual(VisualEvent e) => _visuals.Add(e);

        /// <summary>2048: removals of things already sent go before the spawns, so their cells are free.</summary>
        public bool RemovalsFirst { get; set; }

        public void Spawn(EntitySpawn s) => _spawns.Add(s);
        public void Despawn(EntityDespawn d) => _despawns.Add(d);
        public void Board(BoardState b) => _board = b;

        /// <summary>Changed field groups; several calls before one Flush merge per entity (newest value per group wins).</summary>
        public void Changes(IReadOnlyList<EntityState> states)
        {
            foreach (var s in states)
            {
                if (!_changes.TryGetValue(s.Id, out var old)) { _changes[s.Id] = s; _changeOrder.Add(s.Id); continue; }
                _changes[s.Id] = Merge(old, s);
            }
        }

        static EntityState Merge(EntityState a, EntityState b)
        {
            ushort m = b.Mask;
            return new EntityState(a.Id, (ushort)(a.Mask | b.Mask),
                (m & EntityState.Pos) != 0 ? b.X : a.X, (m & EntityState.Pos) != 0 ? b.Y : a.Y,
                (m & EntityState.HealthBit) != 0 ? b.Health : a.Health,
                (m & EntityState.Armor1Bit) != 0 ? b.Armor1 : a.Armor1, (m & EntityState.Armor2Bit) != 0 ? b.Armor2 : a.Armor2,
                (m & EntityState.StatusBit) != 0 ? b.Status : a.Status,
                (m & EntityState.Anim) != 0 ? b.AnimHash : a.AnimHash, (m & EntityState.Anim) != 0 ? b.AnimTime : a.AnimTime,
                (m & EntityState.RowBit) != 0 ? b.Row : a.Row, (m & EntityState.SpeedBit) != 0 ? b.Speed : a.Speed);
        }

        /// <summary>Sends this frame's spawns, then state batches, then removals, then the board. Outside a running level everything is dropped.</summary>
        public void Flush(uint hostTick)
        {
            if (_host.Level == null || !_host.LevelStarted) { Clear(); return; }
            uint seq = _host.LevelSeq;
            // The mark first: the host time everything after it belongs to (a friend shows it when its delayed clock gets there).
            if (_spawns.Count > 0 || _changeOrder.Count > 0 || _anims.Count > 0 || _fulls.Count > 0 || _visuals.Count > 0 || _despawns.Count > 0)
                _host.SendMirror(new FlushMark(seq, hostTick));
            if (RemovalsFirst)
            {
                bool Old(EntityDespawn d) => _spawns.All(s => s.Id != d.Id);
                foreach (var d in _despawns.Where(Old)) _host.SendMirror(d with { LevelSeq = seq });
                _despawns.RemoveAll(Old);
            }
            foreach (var s in _spawns) _host.SendMirror(s with { LevelSeq = seq });
            if (_changeOrder.Count > 0)
                foreach (var b in StateBatch.Split(seq, hostTick, _changeOrder.Select(id => _changes[id]).ToList())) _host.SendMirror(b);
            // The animation clock and each new animator whole after the states, before the visuals: a trigger then lands on a
            // friend's animator that already has the host's state.
            if (_anims.Count > 0) foreach (var b in AnimBatch.Split(seq, hostTick, _anims)) _host.SendMirror(b);
            if (_fulls.Count > 0) foreach (var f in AnimFull.Split(seq, hostTick, _fulls)) _host.SendMirror(f);
            // Visuals after states (their entities exist and are placed) and before removals (a death trigger first).
            if (_visuals.Count > 0) foreach (var v in VisualBatch.Split(seq, hostTick, _visuals)) _host.SendMirror(v);
            foreach (var d in _despawns) _host.SendMirror(d with { LevelSeq = seq });
            if (_board != null) _host.SendMirror(_board with { LevelSeq = seq, HostTick = hostTick });
            Clear();
        }

        void Clear() { _spawns.Clear(); _changes.Clear(); _changeOrder.Clear(); _despawns.Clear(); _visuals.Clear(); _anims.Clear(); _fulls.Clear(); _board = null; }

        /// <summary>Once a second: remember the host's samples for this tick and send their hash.</summary>
        public void Hash(uint hostTick, IReadOnlyList<EntitySample> samples, int sun, int wave)
        {
            if (_host.Level == null || !_host.LevelStarted) return;
            _history.AddLast((hostTick, samples.ToArray()));
            while (_history.Count > KeepTicks) _history.RemoveFirst();
            _host.SendMirror(new SyncCheck(_host.LevelSeq, hostTick, (ushort)Math.Min(samples.Count, ushort.MaxValue), SyncHash.Of(samples, sun, wave)));
        }

        static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>Handles friends' SyncDetails: every mismatch is logged as a bug with the entities that differ, then a snapshot goes to that friend.</summary>
        /// <param name="fulls">Every animator whole (null: none): sent after the snapshot to the same friend, who needs the host's
        /// parameters and layers for what is already on the lawn.</param>
        public void Pump(Func<Snapshot> snapshot, Func<IReadOnlyList<AnimFullEntry>>? fulls = null)
        {
            foreach (var (peer, d) in _host.TakeSyncDetails())
            {
                Mismatches++;
                var at = _history.FirstOrDefault(h => h.Tick == d.HostTick);
                var lines = new List<string>();
                if (at.Samples == null) lines.Add($"no host samples kept for tick {d.HostTick}");
                else
                {
                    var mine = at.Samples.ToDictionary(s => s.Id);
                    var theirs = new Dictionary<uint, (EntityKind Kind, uint Hash)>();
                    foreach (var (id, kind, hash) in d.Entries) theirs[id] = (kind, hash);
                    foreach (var s in at.Samples.OrderBy(s => s.Id))
                    {
                        if (!theirs.TryGetValue(s.Id, out var t)) { lines.Add($"id {s.Id} {s.Kind} missing on friend"); continue; }
                        if (t.Hash != SyncHash.OfOne(s))
                            lines.Add($"id {s.Id} {s.Kind} differs: host type {s.Type} row {s.Row} x {F(s.X)} y {F(s.Y)} health {s.Health} armor {s.Armor1}/{s.Armor2} status {s.Status}");
                    }
                    foreach (var kv in theirs.OrderBy(k => k.Key))
                        if (!mine.ContainsKey(kv.Key)) lines.Add($"id {kv.Key} {kv.Value.Kind} extra on friend");
                }
                string text = $"SYNC MISMATCH with player {peer} at host tick {d.HostTick}: {lines.Count} difference(s)\n  " + string.Join("\n  ", lines);
                _log.Write(LogCat.SYNC, LogLevel.Warn, text);
                _log.Incident("desync", text);
                long now = _host.HostMs;
                if (_lastSnap.TryGetValue(peer, out long last) && now - last < SnapshotGapMs)
                {
                    _log.Write(LogCat.SYNC, LogLevel.Info, $"snapshot to player {peer} held: one was sent {(now - last) / 1000.0:0.0} s ago");
                    continue;
                }
                _lastSnap[peer] = now;
                var snap = snapshot();
                _host.SendMirrorTo(peer, snap);
                if (fulls != null) foreach (var part in AnimFull.Split(snap.LevelSeq, snap.HostTick, fulls())) _host.SendMirrorTo(peer, part);
                _log.Write(LogCat.SYNC, LogLevel.Info, $"snapshot sent to player {peer}: {snap.Spawns.Length} entities");
            }
        }
    }
}

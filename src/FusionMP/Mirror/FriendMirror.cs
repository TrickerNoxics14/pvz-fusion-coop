using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using FusionMP.Core.Session;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Plan 3a Task 9: a friend's lawn shows the host's. Every lawn entity is made by the game's own create function on
    /// the free path, then never runs its own logic (LogicBlocks); positions follow the host 100 ms behind, fields are
    /// written as they arrive, removals are visuals only (never the game's Die). Once a second the friend hashes what it
    /// last received and reports a mismatch with one hash per entity. Main thread only.
    /// </summary>
    public static class FriendMirror
    {
        sealed class Mirrored
        {
            public uint Id; public EntityKind Kind; public int Type; public Il2CppObjectBase Obj = null!;
            public readonly InterpBuffer Path = new InterpBuffer();
            public EntityState Got; public float Z; public float Vx, Vy; public uint LastTick;
            /// <summary>Bullets: the move way from the spawn (with the type, the key of the learned velocity).</summary>
            public ushort MoveWay;
        }

        static readonly EntityRegistry _ids = new EntityRegistry();
        static readonly Dictionary<uint, Mirrored> _m = new Dictionary<uint, Mirrored>();
        /// <summary>Test copies: every mirrored object by the host's id (the position probe).</summary>
        internal static IEnumerable<(uint Id, EntityKind Kind, Il2CppObjectBase Obj)> Objects() => _m.Values.Where(e => e.Obj != null).Select(e => (e.Id, e.Kind, e.Obj));
        static BoardState? _board;
        static bool _on;
        static int _created, _failedCreates;

        public static bool On => _on;
        public static int Count => _m.Count;
        public static int FailedCreates => _failedCreates;
        /// <summary>Create calls the mirror made since the process started (made or failed): a test compares this with the
        /// create functions' own call counts, so anything the friend's game creates by itself shows.</summary>
        public static int CreateCalls { get; private set; }
        public static int MismatchesSent { get; private set; }

        /// <summary>The level runs (after Let's Rock): this lawn becomes a mirror. The friend's own entities are cleared; the host's snapshot rebuilds them.</summary>
        public static void Begin()
        {
            if (_on) return;
            _on = true; _created = 0; _failedCreates = 0; MismatchesSent = 0;
            LogicBlocks.Blocking = true;
            // The queue is kept: it holds only this level's messages (JoinSession drops other levels' on arrival, End
            // empties it), and the host's first snapshot and the mower spawns arrive before this friend reaches InGame
            // (probe run 2: clearing them here made the first check fail with 5 mowers missing).
            _ids.Clear(); _m.Clear(); _board = null; _seenHuge = -1; _seenFinal = -1; _flashUntil.Clear();
            int cleared = ClearOwnLawn();
            MpLog.I.Info(LogCat.SPAWN, $"mirror: friend lawn cleared ({cleared} own entities); waiting for the host's snapshot");
        }

        /// <summary>The level is over for this friend. The logic blocks stay on until the board is gone (<see cref="Release"/>),
        /// so nothing on the lawn wakes up during the teardown (review 3a).</summary>
        public static void End()
        {
            if (!_on) return;
            _on = false;
            if (_hostPaused) { _hostPaused = false; Level.LevelUi.HideWaiting(); }
            Net.Join?.Mirror.Clear();
            MpLog.I.Info(LogCat.SPAWN, $"mirror: friend mirror off; {_m.Count} entities left to the teardown, {_created} made, {_failedCreates} failed, {MismatchesSent} mismatch(es)");
            _ids.Clear(); _m.Clear(); _board = null; _seenHuge = -1; _seenFinal = -1; _flashUntil.Clear();
        }

        /// <summary>The friend's board is gone: the lawn classes may run their own logic again (solo play, the next level's card screen).</summary>
        public static void Release()
        {
            if (_on) return;
            LogicBlocks.Blocking = false;
        }

        static int ClearOwnLawn()
        {
            int n = 0;
            void Kill(Component c) { if (c == null) return; c.gameObject.SetActive(false); UnityEngine.Object.Destroy(c.gameObject); n++; }
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Plant>()) Kill(x);
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Zombie>()) Kill(x);
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Bullet>()) Kill(x);
            foreach (var x in UnityEngine.Object.FindObjectsOfType<CoinSun>()) Kill(x);
            foreach (var x in UnityEngine.Object.FindObjectsOfType<CoinMoney>()) Kill(x);
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Mower>()) Kill(x);
            // Graves and craters stay: both copies roll them from the same seed, and the snapshot adopts them (see Create).
            // Destroying or Die-ing them left their cells taken in this frame, and the host's could not be made (level 11).
            return n;
        }

        // ---------------------------------------------------------------- per frame

        public static void Frame()
        {
            var j = Net.Join;
            if (!_on || j == null) return;
            MainThread.Assert("FriendMirror.Frame");
            int budget = 2000;   // messages per frame; the rest next frame
            while (budget-- > 0 && j.Mirror.Count > 0)
            {
                var msg = j.Mirror.Dequeue();
                if (SeqOf(msg) != j.Level.Seq) continue;   // left from another level (an end that skipped End)
                try { Apply(j, msg); }
                catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "mirror apply " + msg.Type + ": " + ex); }
            }
            // The host's board numbers every frame, not only when they change: anything on this board that still moves
            // them between two host updates is overruled at once.
            var bo = Board.Instance;
            if (_board != null && bo != null)
            {
                bo.theSun = _board.Sun; bo.theWave = _board.Wave; bo.theMaxWave = _board.MaxWave; bo.enermyCount = _board.Enemies;
            }
            double hostNow = j.Clock.HasSample ? j.Clock.HostNowMs(Net.NowMs()) : Net.NowMs();
            foreach (var e in _m.Values)
            {
                var c = (Component)(object)e.Obj;
                if (c == null || e.Path.Count == 0 || e.Obj is PrizeMgr && TrophyShow.Playing) continue;
                // Bullets are shown at the host's now, extrapolated with their velocity (plan call 9): 100 ms behind, a pea
                // was up to 1.57 units behind the host's in probe run 2.
                var (x, y) = e.Kind == EntityKind.Bullet ? e.Path.AtWithVelocity(hostNow, e.Vx, e.Vy, BulletDelayMs + LatencyMs) : e.Path.At(hostNow);
                c.transform.position = new Vector3(x, y, e.Z);
            }
            FlashFrame();
        }

        public const double BulletDelayMs = 0;

        /// <summary>How late this friend applies the host's frames (running average of host now minus the batch's tick).
        /// Bullets are shown that much behind the host, like the shooter's animation, which starts when its trigger
        /// arrives: the pea leaves the mouth as the head pushes it (shot polish).</summary>
        static double _latencyMs = -1;
        public static double LatencyMs => Math.Max(0, _latencyMs);

        static void NoteLatency(Core.Session.JoinSession j, uint hostTick)
        {
            if (!j.Clock.HasSample || hostTick == 0) return;
            double l = Math.Clamp(j.Clock.HostNowMs(Net.NowMs()) - hostTick, 0, 500);
            _latencyMs = _latencyMs < 0 ? l : _latencyMs + (l - _latencyMs) * 0.1;
        }
        /// <summary>Launch velocity per bullet type and move way, learned from the bullets seen this session.</summary>
        static readonly Dictionary<(int Type, ushort MoveWay), (float Vx, float Vy)> _bulletVel = new Dictionary<(int, ushort), (float, float)>();

        /// <summary>The host id of a mirrored object (test tools).</summary>
        public static bool TryId(IntPtr obj, out uint id) => _ids.TryGet(obj.ToInt64(), out id);

        static uint SeqOf(IMessage m) => m switch
        {
            Snapshot s => s.LevelSeq, EntitySpawn s => s.LevelSeq, StateBatch s => s.LevelSeq, EntityDespawn s => s.LevelSeq,
            BoardState s => s.LevelSeq, SyncCheck s => s.LevelSeq, VisualBatch s => s.LevelSeq, _ => 0,
        };

        // ---------------------------------------------------------------- visuals (HostVisuals on the host)

        /// <summary>Zombies and plants whose flash is running: the game's own FlashUpdate runs it each frame (their
        /// Update/FixedUpdate, which normally do, are blocked here).</summary>
        static readonly Dictionary<uint, float> _flashUntil = new Dictionary<uint, float>();
        public const float FlashSeconds = 0.25f;
        public static int VisualsShown { get; private set; }

        static Animator? AnimOf(Mirrored e)
        {
            if (e.Obj is Entity en && en.anim != null) return en.anim;
            return (e.Obj as Component)?.GetComponentInChildren<Animator>();
        }

        /// <summary>One host visual on this lawn, with the same game call the host's game made.</summary>
        static void Visual(VisualEvent v)
        {
            try
            {
                LogicBlocks.MirrorCall = true;   // a host particle or number replayed here passes the create guard
                Mirrored? e = null;
                if (v.Id != 0 && (!_m.TryGetValue(v.Id, out e) || (Component)(object)e.Obj == null)) return;   // not (or no longer) here
                switch (v.Kind)
                {
                    case VisualKind.Trigger: AnimOf(e!)?.SetTrigger(v.Hash); AnimTrace.Event(v.Id, $"trigger {v.Hash}"); break;
                    case VisualKind.Bool: AnimOf(e!)?.SetBool(v.Hash, v.A != 0); break;
                    case VisualKind.Float: AnimOf(e!)?.SetFloat(v.Hash, v.F); break;
                    case VisualKind.Int: AnimOf(e!)?.SetInteger(v.Hash, v.A); break;
                    case VisualKind.AnimSpeed: { var a = AnimOf(e!); if (a != null) a.speed = v.F; break; }
                    case VisualKind.ZombieFlash:
                        if (e!.Obj is Zombie z) { z.flashTime = 0.2f; _flashUntil[v.Id] = Time.unscaledTime + FlashSeconds; }
                        break;
                    case VisualKind.PlantFlash:
                        if (e!.Obj is Plant p) { p.FlashOnce(); _flashUntil[v.Id] = Time.unscaledTime + FlashSeconds; }
                        break;
                    case VisualKind.Particle:
                        ParticleManager.Instance?.SetParticle((ParticleType)v.A, new Vector2(v.X, v.Y), v.B, v.Flag, v.F);
                        break;
                    case VisualKind.Buff:
                        // Not a mirror create: an effect's own start or end must not damage, kill or make anything here.
                        LogicBlocks.MirrorCall = false;
                        if (e!.Obj is Zombie bz) { if (v.Flag) bz.SetEffect((EffectType)v.A, v.F, v.X); else bz.RemoveBuff((EffectType)v.A); }
                        else if (e.Obj is Plant bp) { if (v.Flag) bp.SetEffect((EffectType)v.A, v.F, v.X); else bp.RemoveBuff((EffectType)v.A); }
                        break;
                    case VisualKind.Sound: GameAPP.PlaySound(v.A, 0.5f, 1f); break;
                    case VisualKind.Effect:
                        break;   // 4.2 has one effect maker (ParticleManager); this kind is not sent
                    case VisualKind.Pop:
                    {
                        var bo = Board.Instance;
                        if (bo == null) break;
                        uint c = unchecked((uint)v.A);
                        var col = new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
                        NumberPopManager.Instance?.SetPopUp(bo, new Vector2(v.X, v.Y), v.Text ?? "", col, (NumberPopManager.MoveType)v.B);
                        break;
                    }
                }
                VisualsShown++;
            }
            catch (Exception ex) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.STATE, $"mirror: visual {v.Kind} on {v.Id}: {ex.Message}"); }
            finally { LogicBlocks.MirrorCall = false; }
        }
        static int _visualErrors;

        /// <summary>Runs the running flashes (FlashUpdate: the game's own countdown and brightness).</summary>
        static void FlashFrame()
        {
            if (_flashUntil.Count == 0) return;
            float now = Time.unscaledTime;
            List<uint>? done = null;
            foreach (var kv in _flashUntil)
            {
                if (!_m.TryGetValue(kv.Key, out var e) || (Component)(object)e.Obj == null) { (done ??= new List<uint>()).Add(kv.Key); continue; }
                try
                {
                    if (e.Obj is Zombie z) z.FlashUpdate(Time.deltaTime); else if (e.Obj is Plant p) p.FlashUpdate();
                }
                catch (Exception ex) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.STATE, "mirror: flash: " + ex.Message); }
                if (now > kv.Value) (done ??= new List<uint>()).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _flashUntil.Remove(id);
        }

        /// <summary>A grave or crater of this copy that the host does not have: gone. Hidden ones too (see OwnGridItem):
        /// one left here would show up later where the host has nothing.</summary>
        static void RemoveUnboundGridItems()
        {
            foreach (var g in UnityEngine.Object.FindObjectsOfType<GridItem>(true))
            {
                if (g == null || _ids.TryGet(g.Pointer.ToInt64(), out _)) continue;
                MpLog.I.Info(LogCat.SPAWN, $"mirror: removing this copy's own grid item {(int)g.theItemType} at {g.theItemRow},{g.theItemColumn} (the host has none)");
                LogicBlocks.MirrorCall = true;
                try { g.Die(); } catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "mirror: grid item Die: " + ex.Message); }
                finally { LogicBlocks.MirrorCall = false; }
            }
        }

        static void Apply(Core.Session.JoinSession j, IMessage msg)
        {
            switch (msg)
            {
                case Snapshot s:
                    foreach (var e in _m.Values.ToList()) Remove(e.Id, quiet: true);
                    foreach (var sp in s.Spawns) Spawn(sp);
                    RemoveUnboundGridItems();
                    foreach (var st in s.States) State(st, s.HostTick);
                    BoardIn(s.Board);
                    MpLog.I.Info(LogCat.SPAWN, $"mirror: snapshot applied ({s.Spawns.Length} entities, {_failedCreates} failed so far)");
                    break;
                case EntitySpawn sp: Spawn(sp); break;
                case StateBatch b: NoteLatency(j, b.HostTick); foreach (var st in b.Entries) State(st, b.HostTick); break;
                case EntityDespawn d: Remove(d.Id, quiet: false); break;
                case BoardState bs: BoardIn(bs); break;
                case SyncCheck chk: Check(j, chk); break;
                case VisualBatch vb: foreach (var v in vb.Events) Visual(v); break;
            }
        }

        static void Spawn(EntitySpawn sp)
        {
            if (_m.ContainsKey(sp.Id)) return;
            Il2CppObjectBase? obj = null;
            CreateCalls++;
            LogicBlocks.MirrorCall = true;   // the create guard lets the mirror's own creates through
            try { obj = Create(sp); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, $"mirror: create {sp.Kind} {sp.EntityType} threw: {ex.Message}"); }
            finally { LogicBlocks.MirrorCall = false; }
            if (obj == null)
            {
                _failedCreates++;
                MpLog.I.Error(LogCat.SPAWN, $"mirror: could not make {sp.Kind} type {sp.EntityType} (id {sp.Id}) at row {sp.Row} col {sp.Col}"
                    + (sp.Kind == EntityKind.GridItem ? "; " + CellItems(sp.Col, sp.Row) : ""));
                // Kept as a placeholder with the host's values, so one entity this game cannot show does not make every
                // check fail and rebuild the lawn each time; the error and FailedCreates still fail the test run.
                _m[sp.Id] = new Mirrored { Id = sp.Id, Kind = sp.Kind, Type = sp.EntityType, Obj = null!, Got = new EntityState(sp.Id, 0, sp.X, sp.Y, 0, 0, 0, 0, 0, 0, (sbyte)sp.Row, 0) };
                return;
            }
            var c = (Component)(object)obj;
            var e = new Mirrored { Id = sp.Id, Kind = sp.Kind, Type = sp.EntityType, Obj = obj, Z = c.transform.position.z, MoveWay = sp.Flags };
            // A new pea flies from its first frame with the velocity learned from earlier ones of its kind (shot polish:
            // it sat at the mouth ~50 ms until two samples gave a speed, then jumped ~1 unit).
            if (sp.Kind == EntityKind.Bullet && _bulletVel.TryGetValue((sp.EntityType, sp.Flags), out var bv)) { e.Vx = bv.Vx; e.Vy = bv.Vy; }
            e.Got = new EntityState(sp.Id, 0, sp.X, sp.Y, 0, 0, 0, 0, 0, 0, (sbyte)sp.Row, 0);
            c.transform.position = new Vector3(sp.X, sp.Y, e.Z);
            _ids.Bind(sp.Id, obj.Pointer.ToInt64(), sp.Kind);
            _m[sp.Id] = e;
            _created++;
            if (obj is Zombie z && z.rb != null) z.rb.velocity = Vector2.zero;
        }

        /// <summary>A grave or crater already on this copy's lawn at that cell (its own, from the shared seed) that no host
        /// entity is bound to yet: taken over instead of made again. Hidden ones count too: on Whack-a-Zombie 2 (1-124) the
        /// graves start hidden on both copies and the game shows them later; skipping them left the cell counted as taken,
        /// so the game refused the host's grave there (sweep 2026-12-08).</summary>
        static GridItem? OwnGridItem(EntitySpawn s)
        {
            foreach (var g in UnityEngine.Object.FindObjectsOfType<GridItem>(true))
                if (g != null && g.theItemColumn == s.Col && g.theItemRow == s.Row && (int)g.theItemType == s.EntityType && !_ids.TryGet(g.Pointer.ToInt64(), out _))
                    return g;
            return null;
        }

        /// <summary>For a failed grid item: what this lawn has at that cell (the game refuses a grave where its cell already counts one).</summary>
        static string CellItems(int col, int row)
        {
            try
            {
                var parts = new List<string>();
                foreach (var g in UnityEngine.Object.FindObjectsOfType<GridItem>(true))
                    if (g != null && (g.theItemColumn == col || g.theItemRow == row))
                        parts.Add($"{g.theItemType}@{g.theItemRow},{g.theItemColumn}{(g.gameObject.activeInHierarchy ? "" : " hidden")}{(_ids.TryGet(g.Pointer.ToInt64(), out var id) ? " id " + id : "")}");
                var cell = Board.Instance?.gridSystem?.GetGrid(col, row);
                return $"cell graves {(cell == null ? "?" : cell.graveNum.ToString())}; items in that row or column: {(parts.Count == 0 ? "none" : string.Join(", ", parts))}";
            }
            catch (Exception ex) { return "cell check failed: " + ex.Message; }
        }

        /// <summary>The game's own create function on its free path, so the visuals are the game's (design 6.3).</summary>
        static Il2CppObjectBase? Create(EntitySpawn s)
        {
            switch (s.Kind)
            {
                case EntityKind.Plant: return CreatePlant.Instance.SetPlant(s.Col, s.Row, (PlantType)s.EntityType, null, default, true, false, null);
                case EntityKind.Zombie: return (s.Flags & 1) != 0 ? CreateZombie.Instance.SetZombieWithMindControl(s.Row, (ZombieType)s.EntityType, s.X, false)
                    : CreateZombie.Instance.SetZombie(s.Row, (ZombieType)s.EntityType, s.X, false);
                case EntityKind.Bullet: return CreateBullet.Instance.SetBullet(s.X, s.Y, s.Row, (BulletType)s.EntityType, (BulletMoveWay)s.Flags, false);
                case EntityKind.Coin:
                    var go = CreateItem.Instance.SetCoin(Math.Max((int)s.Col, 0), Math.Max((int)s.Row, 0), s.EntityType, 0, new Vector3(s.X, s.Y, 0), true);
                    if (go == null) return null;
                    return (Il2CppObjectBase?)go.GetComponent<CoinSun>() ?? go.GetComponent<CoinMoney>();
                case EntityKind.Mower: return CreateMower.Instance.SetMower((MowerType)s.EntityType, s.X, s.Row);
                case EntityKind.GridItem: return OwnGridItem(s) ?? GridItem.SetGridItem(s.Col, s.Row, (GridItemType)s.EntityType, (GraveType)s.Flags);
                // The win trophy: the game's own award call without killZombie, so the level does not end here. Its
                // Update/Click/Clicked are blocked on friends (LogicBlocks): a friend's click must never take them out.
                case EntityKind.Prize: return Lawnf.SetAward(Board.Instance, new Vector2(s.X, s.Y), false, s.EntityType == 1);
            }
            return null;
        }

        static void State(EntityState st, uint hostTick)
        {
            if (!_m.TryGetValue(st.Id, out var e)) return;
            ushort m = st.Mask;
            var g = e.Got;
            if ((m & EntityState.Pos) != 0)
            {
                if (e.Kind == EntityKind.Bullet && e.Path.Count > 0 && hostTick > 0)
                {
                    var dt = (hostTick - LastTick(e)) / 1000f;
                    if (dt > 0)
                    {
                        e.Vx = (st.X - g.X) / dt; e.Vy = (st.Y - g.Y) / dt;   // lobbed bullets move in Y too (review)
                        if (e.Path.Count == 1) _bulletVel[(e.Type, e.MoveWay)] = (e.Vx, e.Vy);   // a bullet's first measured speed: its launch velocity
                    }
                }
                e.Path.Add(hostTick, st.X, st.Y);
                g = g with { X = st.X, Y = st.Y };
                e.LastTick = hostTick;
            }
            if ((m & EntityState.HealthBit) != 0) g = g with { Health = st.Health };
            if ((m & EntityState.Armor1Bit) != 0) g = g with { Armor1 = st.Armor1 };
            if ((m & EntityState.Armor2Bit) != 0) g = g with { Armor2 = st.Armor2 };
            if ((m & EntityState.StatusBit) != 0) g = g with { Status = st.Status };
            if ((m & EntityState.RowBit) != 0) g = g with { Row = st.Row };
            if ((m & EntityState.Anim) != 0) g = g with { AnimHash = st.AnimHash, AnimTime = st.AnimTime };
            e.Got = g;
            try { Write(e, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, $"mirror: write id {e.Id}: {ex.Message}"); }
        }

        static uint LastTick(Mirrored e) => e.LastTick;

        /// <summary>The look of a mind-controlled zombie only (turned round, its tint): the game's SetMindControl also
        /// runs game logic, which a friend must not.</summary>
        static void ShowMindControl(Zombie z)
        {
            try
            {
                z.isMindControlled = true;   // UpdateColor reads it
                z.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                if (z.healthText != null) z.healthText.transform.rotation = Quaternion.identity;
                z.UpdateColor(Zombie.ZombieColor.Default);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "mirror: mind control look: " + ex.Message); }
        }

        static void Write(Mirrored e, ushort m)
        {
            var g = e.Got;
            switch (e.Obj)
            {
                case Plant p:
                    // A plant's two armor numbers are its star level and its shield.
                    if ((m & EntityState.Armor1Bit) != 0 && g.Armor1 != p.theLevel)
                    {
                        if (g.Armor1 > p.theLevel) { LogicBlocks.MirrorCall = true; try { p.Upgrade(g.Armor1, true, false); } finally { LogicBlocks.MirrorCall = false; } }
                        p.theLevel = g.Armor1;
                    }
                    if ((m & EntityState.Armor2Bit) != 0) p.theShieldHealth = g.Armor2;
                    if ((m & EntityState.HealthBit) != 0)
                    {
                        p.thePlantHealth = g.Health;
                        // 2048: the tile's number is its health text; tile values are powers of two.
                        if (g.Health > 0 && Board.Instance != null && Board.Instance.boardTag.is2048)
                        {
                            p.thePlantMaxHealth = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)g.Health);
                            p.UpdateText();
                        }
                    }
                    break;
                case Zombie z:
                    // Armor first: the arm only falls off a zombie without a second armor (BodyTakeDamage checks it).
                    if ((m & EntityState.Armor1Bit) != 0) { ArmorDown(z, false, z.theFirstArmorHealth, g.Armor1); z.theFirstArmorHealth = g.Armor1; }
                    if ((m & EntityState.Armor2Bit) != 0) { ArmorDown(z, true, z.theSecondArmorHealth, g.Armor2); z.theSecondArmorHealth = g.Armor2; }
                    if ((m & EntityState.HealthBit) != 0) { BodyDown(z, z.theHealth, g.Health); z.theHealth = g.Health; }
                    if ((m & EntityState.RowBit) != 0 && g.Row >= 0) z.theZombieRow = g.Row;   // a steered zombie changes rows
                    if ((m & EntityState.StatusBit) != 0 && (g.Status & EntityState.MindStatus) != 0 && !z.isMindControlled) ShowMindControl(z);
                    break;
                case GridItem gi:
                    // Shown or hidden as the host's (Whack-a-Zombie: the graves start hidden; this copy's own showing never ran).
                    bool shown = EntityState.GridItemShown(g.Status);
                    if ((m & EntityState.StatusBit) != 0 && gi.gameObject.activeSelf != shown) gi.gameObject.SetActive(shown);
                    break;
            }
            if ((m & EntityState.Anim) != 0 && g.AnimHash != 0 && e.Obj is Entity en && en.anim != null && NeedsPlay(en.anim, g))
            {
                en.anim.Play(g.AnimHash, 0, g.AnimTime);
                AnimTrace.Event(e.Id, $"play {g.AnimHash} {g.AnimTime:0.000}");
            }
        }

        /// <summary>
        /// The host's armor went down: the game's own armor damage call shows it (cracks through the subclass's
        /// ArmorBroken, and at 0 the armor object destroyed and ArmorFall). ISIL Zombie.FirstArmorTakeDamage: only
        /// visuals and the armor fields, no Die and no sound. A cone that stayed on after the host's fell (run 2a).
        /// </summary>
        static void ArmorDown(Zombie z, bool second, int had, int now)
        {
            if (now >= had || had <= 0) return;
            if (!DamageVisuals.SafeFor(z, second ? DamageVisuals.Kind.Armor2 : DamageVisuals.Kind.Armor1)) return;
            LogicBlocks.Allow = true;
            try
            {
                if (second) z.SecondArmorTakeDamage(had - now); else z.FirstArmorTakeDamage(had - now);
                ArmorCalls++;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, $"mirror: armor visual ({(second ? 2 : 1)}) on {z.theZombieType}: {ex.Message}"); }
            finally { LogicBlocks.Allow = false; }
        }

        /// <summary>
        /// The host's zombie lost health: the game's own BodyTakeDamage shows it (ISIL Zombie.BodyTakeDamage: below 2/3
        /// the arm drops, below 1/3 the head, each with sound 7; no Die). Overrides that would create something are
        /// refused by the create guard (LogicBlocks.NoCreate). Owner 2026-12-02: "Arm and head loss".
        /// </summary>
        static void BodyDown(Zombie z, long had, long now)
        {
            if (now >= had || had <= 0) return;
            if (!DamageVisuals.SafeFor(z, DamageVisuals.Kind.Body)) return;
            long d = Math.Min(had - now, int.MaxValue);
            LogicBlocks.Allow = true;
            try { z.BodyTakeDamage((int)d); BodyCalls++; }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, $"mirror: body damage visual on {z.theZombieType}: {ex.Message}"); }
            finally { LogicBlocks.Allow = false; }
        }

        /// <summary>Body damage calls made (for the bot status).</summary>
        public static int BodyCalls { get; private set; }

        /// <summary>Armor damage calls made (for the bot status).</summary>
        public static int ArmorCalls { get; private set; }

        /// <summary>The once-a-second resend restarts nothing that already runs in step: Play only on a new state or a
        /// drift of more than <see cref="AnimDriftMax"/> of a loop (review: every friend animator jumped once a second).</summary>
        static bool NeedsPlay(Animator a, EntityState g)
        {
            try
            {
                var s = a.GetCurrentAnimatorStateInfo(0);
                if (s.fullPathHash != g.AnimHash) return true;
                float d = Math.Abs((s.normalizedTime % 1f) - g.AnimTime);
                return Math.Min(d, 1f - d) > AnimDriftMax;
            }
            catch { return true; }
        }

        public const float AnimDriftMax = 0.15f;

        static void Remove(uint id, bool quiet)
        {
            if (!_m.TryGetValue(id, out var e)) return;
            _m.Remove(id); _ids.Remove(id);
            // The win animation keeps the object; it only stops being part of the mirrored lawn.
            if (e.Obj is PrizeMgr && TrophyShow.Playing) return;
            var c = (Component)(object)e.Obj;
            if (c == null) return;
            // Visuals only: never the game's Die, which drops coins, spawns zombies and can end the level (research 7).
            // The board's zombie lists are what the HUD counts (InGameUI.UpdateZombieCount over Board.zombieArray);
            // the game takes a zombie out of them in RemoveFromLink, which Die reaches and this path does not.
            if (e.Obj is Zombie z) Unlist(z);
            c.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(c.gameObject);
            if (!quiet) MpLog.I.Debug(LogCat.DESPAWN, $"mirror: removed id {id} {e.Kind}");
        }

        static void Unlist(Zombie z)
        {
            var b = Board.Instance;
            if (b == null) return;
            try
            {
                b.zombieArray?.Remove(z);
                if (b.zombieHeads != null && b.zombieHeads.TryGetValue(z.theZombieType, out var l) && l != null) l.Remove(z);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.DESPAWN, "mirror: unlisting a zombie failed: " + ex.Message); }
        }

        static int _seenHuge = -1, _seenFinal = -1;
        public static int AnnouncementsShown { get; private set; }

        /// <summary>The host showed a wave text: the same prefab, parented to this board as the game does in
        /// Board.NewZombieUpdate (Resources.Load, Instantiate, name, SetParent), with its sound (32 huge, 33 final).</summary>
        static void Announce(string prefab, int sound)
        {
            try
            {
                var bo = Board.Instance;
                var src = Resources.Load<GameObject>("Board/RSP/" + prefab);
                if (bo == null || src == null) { MpLog.I.Warn(LogCat.STATE, "mirror: wave text " + prefab + " not shown (no board or prefab)"); return; }
                var go = UnityEngine.Object.Instantiate(src);
                if (prefab == HostCapture.HugeWavePrefab) go.name = src.name;   // as the game: only the huge wave copy is renamed (ISIL)
                go.transform.SetParent(bo.transform);
                GameAPP.PlaySound(sound);
                AnnouncementsShown++;
                MpLog.I.Info(LogCat.STATE, "mirror: shows the host's wave text " + prefab);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: wave text " + prefab + ": " + ex.Message); }
        }

        static bool _hostPaused;

        /// <summary>The host paused from its menu: the friend's lawn is frozen too, so say who paused (design 5).</summary>
        static void Paused(bool paused)
        {
            if (paused == _hostPaused) return;
            _hostPaused = paused;
            var host = Net.Join?.Players.FirstOrDefault(p => p.Id == 0)?.Name ?? "The host";
            MpLog.I.Info(LogCat.LEVEL, paused ? "mirror: the host paused" : "mirror: the host resumed");
            if (paused && Net.Join?.Ballot == null && Net.Join?.Scratch == null) Level.LevelUi.ShowWaiting(UserText.HostPaused(host), null);   // a vote is up: not over it
            else Level.LevelUi.HideWaiting();
        }

        static void BoardIn(BoardState b)
        {
            // Wave texts: one per step up of the host's counts. The first board state of a level only sets the start
            // (a snapshot after a mismatch must not show old texts again).
            if (_board == null || _seenHuge < 0) { _seenHuge = b.HugeWaves; _seenFinal = b.FinalWaves; }
            else
            {
                for (; _seenHuge < b.HugeWaves; _seenHuge++) Announce(HostCapture.HugeWavePrefab, 32);
                for (; _seenFinal < b.FinalWaves; _seenFinal++) Announce(HostCapture.FinalWavePrefab, 33);
            }
            _board = b;
            var board = Board.Instance;
            if (board != null)
            {
                board.theSun = b.Sun;
                // The progress bar (LevelProgress.Update) reads these two each frame; plain fields, nothing starts a wave.
                board.theWave = b.Wave;
                board.theMaxWave = b.MaxWave;
                // The final wave's zombie counter (InGameUI shows ZombieNum when theWave == theMaxWave). The friend's own
                // game moves this number by itself (run 4: 3 against the host's 1), so the host's wins.
                board.enermyCount = b.Enemies;
            }
            try { InGameUI.Instance?.UpdateSunDisplay(); } catch { }
            if (board != null && board.boardTag.isTravel) board.thePoints = b.Points;
            // Chinese Chess: the wave and moves-left board is the host's (this copy's manager does not run by itself).
            try
            {
                if (board != null && board.boardTag.isChess && ChessManager.Instance is { } chess && chess != null)
                {
                    chess.restMoveTimes = b.Moves;
                    var fog = chess.fog != null ? chess.fog : chess.transform.Find("Fog")?.gameObject;
                    if (fog != null)
                    {
                        fog.SetActive(b.FogX != BoardState.NoFog);
                        if (b.FogX != BoardState.NoFog)
                        {
                            var p = fog.transform.localPosition;
                            p.x = b.FogX / 100f;
                            fog.transform.localPosition = p;
                        }
                    }
                    LogicBlocks.Allow = true;
                    try { chess.UpdateText(); }
                    finally { LogicBlocks.Allow = false; }
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: chess board: " + ex.Message); }
            // Puzzle: its own screen shows the sun; a brain the host's zombies ate goes here too.
            try
            {
                var iz = InGameUI_IZ.Instance;
                if (iz != null && iz.sun != null) iz.sun.text = b.Sun.ToString();
                if (Level.JoinDriver.ZombieCards)
                    foreach (var brain in UnityEngine.Object.FindObjectsOfType<Brain>())
                        if (brain != null && brain.theRow >= 0 && brain.theRow < 8 && (b.Brains & (1 << brain.theRow)) == 0)
                            UnityEngine.Object.Destroy(brain.gameObject);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: puzzle screen: " + ex.Message); }
            // The progress bar and the level name labels as on the host: Board.NewZombieUpdate (the host's) shows the bar
            // and swaps LevelName2 for LevelName3 at the first wave; with only the bar the name ran under it (level run).
            try
            {
                var ui = InGameUI.Instance;
                if (ui != null)
                {
                    void Show(GameObject? go, ushort bit) { bool want = (b.Flags & bit) != 0; if (go != null && go.activeSelf != want) go.SetActive(want); }
                    Show(ui.LevProgress, BoardFlags.ProgressShown);
                    Show(ui.LevelName2 != null ? ui.LevelName2.gameObject : null, BoardFlags.LevelName2Shown);
                    Show(ui.LevelName3 != null ? ui.LevelName3.gameObject : null, BoardFlags.LevelName3Shown);
                    Show(ui.progress2, BoardFlags.Progress2Shown);
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: level ui: " + ex.Message); }
            Time.timeScale = b.TimeScale / 100f;
            Paused((b.Flags & BoardFlags.HostPaused) != 0);
        }

        static void Check(Core.Session.JoinSession j, SyncCheck chk)
        {
            var samples = _m.Values.Select(e => new EntitySample(e.Id, e.Kind, e.Type, e.Got.Row, e.Got.X, e.Got.Y, e.Got.Health, e.Got.Armor1, e.Got.Armor2, e.Got.Status)).ToList();
            ulong mine = SyncHash.Of(samples, _board?.Sun ?? 0, _board?.Wave ?? 0);
            if (mine == chk.Hash) return;
            MismatchesSent++;
            MpLog.I.Warn(LogCat.SYNC, $"SYNC MISMATCH at host tick {chk.HostTick}: host {chk.Count} entities, mine {samples.Count}; my entities:\n  "
                + string.Join("\n  ", samples.OrderBy(s => s.Id).Take(200).Select(s => $"id {s.Id} {s.Kind} type {s.Type} row {s.Row} x {s.X:0.00} y {s.Y:0.00} health {s.Health} armor {s.Armor1}/{s.Armor2} status {s.Status}")));
            j.SendSyncDetail(new SyncDetail(chk.LevelSeq, chk.HostTick, samples.Select(s => (s.Id, s.Kind, SyncHash.OfOne(s))).ToArray()));
        }
    }
}

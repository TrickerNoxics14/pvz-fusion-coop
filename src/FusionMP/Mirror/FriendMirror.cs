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
        static bool _towerClockWarned;

        /// <summary>The host's tower upgrade and facing on the mirrored tower, by the game's own Upgrade and SetTowards (the
        /// tower itself does not act here). e.Obj is the mirrored plant.</summary>
        static void ShowTower(Mirrored e, int upgrade, int towards)
        {
            var tower = e.Obj?.TryCast<TowerPlant>();
            if (tower == null) return;
            var want = (TowerUpgradeType)upgrade;
            if (tower.upgradeType == TowerUpgradeType.Default && want != TowerUpgradeType.Default) tower.Upgrade(TowerUpgradeType.Upgraded);
            if (tower.upgradeType == TowerUpgradeType.Upgraded && want != TowerUpgradeType.Upgraded && want != TowerUpgradeType.Default) tower.Upgrade(want);
            if ((int)tower.towards != towards) tower.SetTowards((Towards)towards);
        }
        sealed class Mirrored
        {
            public uint Id; public EntityKind Kind; public int Type; public Il2CppObjectBase Obj = null!;
            public readonly InterpBuffer Path = new InterpBuffer();
            public EntityState Got; public float Z; public float Vx, Vy; public uint LastTick;
            /// <summary>Bullets: the move way from the spawn (with the type, the key of the learned velocity).</summary>
            public ushort MoveWay;
            /// <summary>A part that stays where the host put it while its bullet moves (a cannon shot's ground shadow).</summary>
            public Transform? Pinned; public Vector3 PinnedAt;
            /// <summary>A boss's parts as the host's own code shows them; its animation would undo a one-off SetActive here.</summary>
            public Dictionary<IntPtr, (Transform Part, bool On)>? Parts;
            /// <summary>Real sync M2: the spawn arrived but the delayed host clock has not reached it (no object yet; the host's
            /// states still land in Got and Path, and are written onto the object when it is made).</summary>
            public bool Pending;
            public EntitySpawn? Spawn;
            /// <summary>The despawn arrived but is shown later: the host no longer counts this one.</summary>
            public bool Doomed;
            /// <summary>The field groups received so far (what to write onto the object when it is made late).</summary>
            public ushort Seen;
            public FriendAnimState Anim = null!;
        }

        /// <summary>Spawns, removals, visuals and animator wholes wait here until the delayed host clock (positions' own) reaches the
        /// flush they came in (real sync M2): a pea appears when the shooter's head pushes it, a death shows after its trigger.</summary>
        static readonly DelayQueue<IMessage> _timed = new DelayQueue<IMessage>();
        static uint _markTick;

        static readonly EntityRegistry _ids = new EntityRegistry();
        static readonly Dictionary<uint, Mirrored> _m = new Dictionary<uint, Mirrored>();
        /// <summary>Test copies: every mirrored object by the host's id (the position probe).</summary>
        internal static IEnumerable<(uint Id, EntityKind Kind, Il2CppObjectBase Obj)> Objects() => _m.Values.Where(e => e.Obj != null).Select(e => (e.Id, e.Kind, e.Obj));
        static BoardState? _board;
        static bool _on;
        static int _created, _failedCreates;

        public static bool On => _on;
        public static int Count => _m.Values.Count(e => !e.Doomed);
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
            _ids.Clear(); _m.Clear(); _board = null; _seenHuge = -1; _seenFinal = -1; _flashUntil.Clear(); _timed.Clear(); _markTick = 0;
            AnimBases.Clear();   // the clip rates learned last level may have been wrong; learn them again
            ResetVisualCounts();
            int cleared = ClearOwnLawn();
            MpLog.I.Info(LogCat.SPAWN, $"mirror: friend lawn cleared ({cleared} own entities); waiting for the host's snapshot");
            _snapshotIn = false;
        }

        /// <summary>The level is over for this friend. The logic blocks stay on until the board is gone (<see cref="Release"/>),
        /// so nothing on the lawn wakes up during the teardown (review 3a).</summary>
        public static void End()
        {
            if (!_on) return;
            _on = false;
            _hostPaused = false; _hostMenu = false; _hostPausedBy = FusionMP.Core.Play.SharedPause.None;
            FusionMP.Level.EndingShow.Reset();
            TrophyShow.Reset();
            FusionMP.Play.GuestPauseMenu.End();
            Net.Join?.Mirror.Clear();
            MpLog.I.Info(LogCat.SPAWN, $"mirror: friend mirror off; {_m.Count} entities left to the teardown, {_created} made, {_failedCreates} failed, {MismatchesSent} mismatch(es)");
            LogVisualCounts();
            _ids.Clear(); _m.Clear(); _board = null; _seenHuge = -1; _seenFinal = -1; _flashUntil.Clear(); _timed.Clear(); _markTick = 0;
            ResetVisualCounts();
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
            // What came in a flush is shown when the delayed host clock reaches it (without a clock sample: at once).
            try
            {
                if (j.Clock.HasSample) { while (_timed.TryTakeDue(hostNow, FusionMP.Core.Play.BeltTimeline.DelayMs, out var due)) ShowTimed(due); }
                else { while (_timed.TryTakeDue(double.MaxValue, 0, out var due)) ShowTimed(due); }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "mirror timed: " + ex); }
            TrophyShow.Frame(j.Clock.HasSample, hostNow);
            double displayMs = hostNow - FusionMP.Core.Play.BeltTimeline.DelayMs;
            foreach (var e in _m.Values)
            {
                var c = (Component)(object)e.Obj;
                if (c == null || e.Path.Count == 0 || e.Obj is PrizeMgr && TrophyShow.Playing) continue;
                // Everything, a bullet too, is drawn on the same delayed host clock (a bullet used to be drawn at host-now minus the
                // latency, ~100 ms ahead of the rest: 0.6 units off in the measurements).
                var (x, y) = FriendPath.At(e.Path, e.Kind == EntityKind.Bullet, hostNow, e.Vx, e.Vy);
                c.transform.position = new Vector3(x, y, e.Z);
                if (e.Pinned != null) e.Pinned.position = e.PinnedAt;
                if (e.Anim.Track.Count > 0 && !(e.Obj is PrizeMgr)) { var an = AnimOf(e); if (an != null) FriendAnim.Steer(e.Id, e.Anim, an, displayMs); }
            }
            FlashFrame();
        }

        /// <summary>How late this friend applies the host's frames (running average of host now minus the batch's tick; the bot's
        /// status shows it).</summary>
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
            BoardState s => s.LevelSeq, SyncCheck s => s.LevelSeq, VisualBatch s => s.LevelSeq,
            FlushMark s => s.LevelSeq, AnimBatch s => s.LevelSeq, AnimFull s => s.LevelSeq, EndCue s => s.LevelSeq, _ => 0,
        };

        // ---------------------------------------------------------------- visuals (HostVisuals on the host)

        /// <summary>Zombies and plants whose flash is running: the game's own FlashUpdate runs it each frame (their
        /// Update/FixedUpdate, which normally do, are blocked here).</summary>
        /// <summary>The unscaled time each running flash started (it runs until its countdown ends, FlashRun).</summary>
        static readonly Dictionary<uint, float> _flashUntil = new Dictionary<uint, float>();
        public static int VisualsShown { get; private set; }
        /// <summary>Damage numbers from the host not replayed because this friend's own damage-number toggle is off.</summary>
        public static int PopsSkipped { get; private set; }

        /// <summary>The mirrored object's animator: found once and kept in <see cref="FriendAnimState.An"/>; looked for again if it
        /// is gone (Unity null test), an object without one only once a second.</summary>
        static Animator? AnimOf(Mirrored e)
        {
            var st = e.Anim;
            if (st.An != null && (UnityEngine.Object)st.An != null) return st.An;
            st.An = null;
            float now = Time.unscaledTime;
            if (now < st.NextLookS) return null;
            Animator? a = e.Obj is Entity en && en.anim != null ? en.anim : (e.Obj as Component)?.GetComponentInChildren<Animator>();
            if (a != null && (UnityEngine.Object)a != null) { st.An = a; return a; }
            st.NextLookS = now + 1f;
            return null;
        }

        // Per level, by kind: what came from the host, what was shown here, what could not be (effect sync: the bot's
        // visuals command and the end-of-level line).
        static readonly Dictionary<VisualKind, long> _got = new Dictionary<VisualKind, long>(), _shown = new Dictionary<VisualKind, long>(), _missed = new Dictionary<VisualKind, long>();
        // Shown Spawn(ParticleType) effects by type (the bot tells the doom cloud 25 from the DoomBlover splat 27).
        static readonly Dictionary<int, long> _shownEffect = new Dictionary<int, long>();

        static void ResetVisualCounts()
        {
            PopsSkipped = 0; _got.Clear(); _shown.Clear(); _missed.Clear(); _shownEffect.Clear(); _effectObjs.Clear(); _plantBeams.Clear(); LogicBlocks.SoundsSilenced = 0;
        }

        static void LogVisualCounts()
        {
            if (_got.Count == 0 && LogicBlocks.SoundsSilenced == 0) return;
            static string L(Dictionary<VisualKind, long> d) => string.Join(", ", d.Select(kv => kv.Key + " " + kv.Value));
            MpLog.I.Info(LogCat.STATE, $"mirror visuals this level (friend): received {L(_got)}; shown {L(_shown)}; not shown {L(_missed)}; own lawn sounds kept silent {LogicBlocks.SoundsSilenced}");
        }

        /// <summary>This level's visual counts (bot: the visuals command).</summary>
        public static Dictionary<string, long> VisualCounts()
        {
            var d = new Dictionary<string, long>();
            foreach (var kv in _got) d["received " + kv.Key] = kv.Value;
            foreach (var kv in _shown) d["shown " + kv.Key] = kv.Value;
            foreach (var kv in _missed) d["missed " + kv.Key] = kv.Value;
            foreach (var kv in _shownEffect) d["shown Effect " + kv.Key] = kv.Value;
            d["soundsSilenced"] = LogicBlocks.SoundsSilenced;
            d["effectsInMirrorCalls"] = LogicBlocks.EffectsInMirrorCalls;
            return d;
        }

        static void Tally(Dictionary<VisualKind, long> d, VisualKind k) => d[k] = d.GetValueOrDefault(k) + 1;

        static GameObject? _iceBurst;

        /// <summary>The ice-shroom burst as BoardAction.CreateFreeze makes it (ISIL 451-524): its prefab at (x, y, 0) under the
        /// board, its first child (the sprite) removed when the host's had none. The freeze itself is the host's.</summary>
        static bool IceBurst(VisualEvent v)
        {
            var b = Board.Instance;
            if (b == null) return false;
            if (_iceBurst == null) _iceBurst = Resources.Load<GameObject>("Particle/Prefabs/IceShroomExplode");
            if (_iceBurst == null) return false;
            var go = UnityEngine.Object.Instantiate(_iceBurst, new Vector3(v.X, v.Y, 0f), Quaternion.identity, b.transform);
            if (!v.Flag && go != null && go.transform.childCount > 0) UnityEngine.Object.Destroy(go.transform.GetChild(0).gameObject);
            return go != null;
        }

        /// <summary>A plant's own child (a sniper's aim marker) where the host's is: shown at its world place and angle, or hidden.</summary>
        // IceLaserUmbrella's lines on this lawn, by (plant, target key): made as its GetLineRenderer makes them (its lightPrefab
        // under the plant), set as the host's are; its LightUpdate (the zombie search) stays blocked.
        static readonly Dictionary<(uint, int), LineRenderer> _plantBeams = new Dictionary<(uint, int), LineRenderer>();
        static Color32 Rgba(int c) => new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
        static bool PlantBeam(VisualEvent v, Mirrored e)
        {
            var ilu = e.Obj is Plant pl ? pl.TryCast<IceLaserUmbrella>() : null;
            if (ilu == null) return false;
            _plantBeams.TryGetValue((v.Id, v.Hash), out var lr);
            if (lr == null)
            {
                if (!v.Flag) return true;
                if (ilu.lightPrefab == null) return false;
                var go = UnityEngine.Object.Instantiate(ilu.lightPrefab, ilu.transform);
                lr = go != null ? go.GetComponent<LineRenderer>() : null;
                if (lr == null) return false;
                _plantBeams[(v.Id, v.Hash)] = lr;
            }
            if (lr.gameObject.activeSelf != v.Flag) lr.gameObject.SetActive(v.Flag);
            if (!v.Flag) return true;
            if (lr.positionCount < 2) lr.positionCount = 2;
            SetLine(lr, v.X, v.Y, v.Rot.X, v.Rot.Y);
            lr.startWidth = v.F; lr.endWidth = v.F;
            lr.startColor = Rgba(v.A); lr.endColor = Rgba(v.B);
            return true;
        }

        /// <summary>A line's two ends from world points (a local-space line gets them in its own space).</summary>
        static void SetLine(LineRenderer lr, float ax, float ay, float bx, float by)
        {
            Vector3 a = new Vector3(ax, ay, 0), b = new Vector3(bx, by, 0);
            if (!lr.useWorldSpace) { a = lr.transform.InverseTransformPoint(a); b = lr.transform.InverseTransformPoint(b); a.z = lr.GetPosition(0).z; b.z = lr.GetPosition(1).z; }
            else { a.z = lr.GetPosition(0).z; b.z = lr.GetPosition(1).z; }
            lr.SetPosition(0, a); lr.SetPosition(1, b);
        }

        /// <summary>
        /// The Electric Onion's line, as its AnimShoot makes it: CreateLine, then Object.Destroy(line, 0.5f) (the constant at
        /// 0x182BFCB3C). CreateLine's last step spawns a splat with a plant field a friend's copy may not have set; it then
        /// throws after the line is already made and placed (the host's splat comes over as its own visual). The line is the
        /// board's newest child then: it gets the same 0.5 s (6 players 2026-12-10: those lines stayed on the friend).
        /// </summary>
        static void ElectricLine(Tower_electricOnion eo, VisualEvent v)
        {
            GameObject? line = null;
            try { line = eo.CreateLine(new Vector2(v.X, v.Y), new Vector2(v.Rot.X, v.Rot.Y), v.F); }
            catch (Exception)
            {
                var bt = Board.Instance != null ? Board.Instance.transform : null;
                string clone = eo.prism != null ? eo.prism.name + "(Clone)" : "";
                if (bt != null && bt.childCount > 0 && clone.Length > 0)
                {
                    var last = bt.GetChild(bt.childCount - 1);
                    if (last != null && last.name == clone) line = last.gameObject;
                }
                if (line == null) throw;
            }
            if (line != null) UnityEngine.Object.Destroy(line, 0.5f);
        }

        /// <summary>True only while the friend replays a host's burnt zombie (SetCarred): its own mission count stays.</summary>
        [ThreadStatic] public static bool InBurnReplay;

        /// <summary>After this frame's animators (FusionMPMod.OnLateUpdate): a boss's parts back to the host's state.</summary>
        public static void LateFrame()
        {
            if (_m.Count == 0) return;
            foreach (var e in _m.Values)
            {
                if (e.Parts == null || e.Parts.Count == 0) continue;
                foreach (var (part, on) in e.Parts.Values)
                    if (part != null && part.gameObject.activeSelf != on) part.gameObject.SetActive(on);
            }
        }

        static bool Beam(VisualEvent v, Mirrored e)
        {
            var tr = (e.Obj as Component)?.transform;
            var lr = tr != null ? tr.GetComponent<LineRenderer>() : null;
            if (tr == null || lr == null) return false;
            if (tr.gameObject.activeSelf != v.Flag) tr.gameObject.SetActive(v.Flag);
            if (!v.Flag) return true;
            SetLine(lr, v.X, v.Y, v.Rot.X, v.Rot.Y);
            var ps = tr.GetComponentInChildren<ParticleSystem>(true);
            if (ps != null) { var sp = ps.transform; sp.position = new Vector3(v.Rot.Z, v.Rot.W, sp.position.z); }
            return true;
        }

        static bool ChildPose(VisualEvent v, Mirrored e)
        {
            var c = (e.Obj as Component)?.transform;
            if (c == null) return false;
            foreach (int i in EffectPath.Unpack(v.Path))
            {
                if (i < 0 || i >= c.childCount) return false;
                c = c.GetChild(i);
            }
            if (c.gameObject.activeSelf != v.Flag) c.gameObject.SetActive(v.Flag);
            if (v.Flag) { c.position = new Vector3(v.X, v.Y, c.position.z); var ea = c.eulerAngles; c.eulerAngles = new Vector3(ea.x, ea.y, v.F); }
            if (e.Kind == EntityKind.Bullet) { e.Pinned = v.Flag ? c : null; e.PinnedAt = c.position; }   // not carried along by the flight
            return true;
        }

        /// <summary>One host visual on this lawn, with the same game call the host's game made.</summary>
        static void Visual(VisualEvent v)
        {
            Tally(_got, v.Kind);
            bool shown = true;
            try
            {
                LogicBlocks.MirrorCall = true;
                // Only a host effect replayed here passes the effect guards (a mirror create or upgrade makes none of its own).
                LogicBlocks.EffectReplay = v.Kind is VisualKind.Particle or VisualKind.Effect or VisualKind.EffectPrefab or VisualKind.Shake or VisualKind.Pop;
                Mirrored? e = null;
                if (v.Id != 0 && (!_m.TryGetValue(v.Id, out e) || (Component)(object)e.Obj == null)) { Tally(_missed, v.Kind); return; }   // not (or no longer) here
                switch (v.Kind)
                {
                    case VisualKind.Tower: ShowTower(e!, v.A, v.B); break;
                    case VisualKind.Trigger: AnimOf(e!)?.SetTrigger(v.Hash); if (AnimTrace.On) AnimTrace.Event(v.Id, $"trigger {v.Hash}"); break;
                    case VisualKind.Bool: AnimOf(e!)?.SetBool(v.Hash, v.A != 0); break;
                    case VisualKind.Float: AnimOf(e!)?.SetFloat(v.Hash, v.F); break;
                    case VisualKind.Int: AnimOf(e!)?.SetInteger(v.Hash, v.A); break;
                    // With the host's clock on this entity the speed comes from there (FriendAnim.Steer writes it each frame).
                    case VisualKind.AnimSpeed: { var a = e!.Anim.Track.Count > 0 ? null : AnimOf(e); if (a != null) a.speed = AnimSpeed.Clean(v.F); break; }
                    case VisualKind.ZombieFlash:
                        if (e!.Obj is Zombie z) { z.flashTime = 0.2f; _flashUntil[v.Id] = Time.unscaledTime; }
                        break;
                    case VisualKind.PlantFlash:
                        if (e!.Obj is Plant p) { p.FlashOnce(); _flashUntil[v.Id] = Time.unscaledTime; }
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
                    case VisualKind.Sound: SoundScope.Play(v.A, v.X, v.F); break;
                    case VisualKind.Effect: case VisualKind.EffectPrefab: shown = Effect(v, e); break;
                    case VisualKind.EffectHide:
                    {
                        // The host hid its doom cloud's sprite right after the spawn (BoardAction.SetDoom, ConfigureDoomParticle).
                        var pd = _effectObjs.TryGetValue(v.Hash, out var go) && go != null ? go.GetComponent<Particle_doom>() : null;
                        shown = pd != null;
                        if (shown) pd!.HideSprite();
                        break;
                    }
                    case VisualKind.Shake: ScreenShake.TriggerShake(v.F); break;
                    // A player's hammer swing (owner 2026-12-09): every other player sees a hammer swing there.
                    case VisualKind.ToolSwing: shown = FusionMP.Play.HammerSwings.Show(v); break;
                    case VisualKind.Charred:
                        // The host's zombie burnt to ash (Zombie.SetCarred, the look only); the host removes it later.
                        shown = e!.Obj is Zombie cz;
                        // Outside a mirror call: SetCarred's own way to the zombie's death and drops stays blocked here (6
                        // players 2026-12-10: it dropped a gift box on the friend alone); the host's removal and drops come over.
                        if (shown)
                        {
                            LogicBlocks.MirrorCall = false; InBurnReplay = true;
                            try { ((Zombie)e.Obj).SetCarred(); }
                            finally { LogicBlocks.MirrorCall = true; InBurnReplay = false; }
                        }
                        break;
                    // Missing effects (census 2026-12-10). Each is the look only: the game's own visual call, or its prefab.
                    case VisualKind.FireRow:
                    {
                        // BoardAction.CreateFireAnim: Instantiate the FireLine row under the board; FireLine only fades.
                        var ba = Board.Instance != null ? Board.Instance.boardAction : null;
                        shown = ba != null;
                        if (shown) ba!.CreateFireAnim(v.B);
                        break;
                    }
                    case VisualKind.IceBurst: shown = IceBurst(v); break;
                    case VisualKind.ElectricArc:
                    {
                        // Tower_electricOnion.CreateLine: its line prefab and LineRenderer (its splat is the host's, sent apart).
                        var eo = e!.Obj is Plant ep ? ep.TryCast<Tower_electricOnion>() : null;
                        shown = eo != null;
                        // AnimShoot destroys each line 0.5 s after making it (Object.Destroy(line, 0.5f), the constant at
                        // 0x182BFCB3C); without it a friend's lines stayed (6 players, 2026-12-10).
                        if (shown) ElectricLine(eo!, v);
                        break;
                    }
                    case VisualKind.FrozenPlant:
                    {
                        // FreezedPlant.InitFreezedPlant: the plant's picture inside the ice (CreatePlantPreview; no lawn call).
                        var fp = e!.Obj is GridItem gi ? gi.TryCast<FreezedPlant>() : null;
                        shown = fp != null;
                        if (shown) fp!.InitFreezedPlant((PlantType)v.A);
                        break;
                    }
                    case VisualKind.ChildPose: shown = ChildPose(v, e!); break;
                    case VisualKind.ChildActive:
                    {
                        var c = (e!.Obj as Component)?.transform;
                        foreach (int i in EffectPath.Unpack(v.Path)) { if (c == null || i < 0 || i >= c.childCount) { c = null; break; } c = c.GetChild(i); }
                        shown = c != null;
                        if (shown && c!.gameObject.activeSelf != v.Flag) c.gameObject.SetActive(v.Flag);
                        // Dr. Zomboss: its HeadUpdate holds these each frame on the host (an eye glow over its animation);
                        // a friend's boss runs none of it, so the host's state is held here after the animators (LateFrame).
                        // Only the eye glow is held: its parts are the boss's code's alone, while the rest also follow the boss's
                        // animation, which a held state would fight every frame (review 2026-12-11).
                        if (shown && e.Obj is Zombie bossZ && bossZ.TryCast<ZombieBoss>() != null && c!.parent != null && c.parent.name.Contains("eyeglow"))
                            (e.Parts ??= new Dictionary<IntPtr, (Transform, bool)>())[c.Pointer] = (c, v.Flag);
                        break;
                    }
                    case VisualKind.Laser:
                    {
                        // A lantern's laser: the game's own look calls only (Resources.Load, Instantiate, line points, colours);
                        // its damage (SetLaser) is the host's. LaserBullet.Update fades and removes it by itself.
                        var bd = Board.Instance;
                        shown = bd != null;
                        if (!shown) break;
                        var from = new Vector2(v.X, v.Y); var to = new Vector2(v.Rot.X, v.Rot.Y);
                        var lb = LaserBullet.CreateLaserGameObject(bd!, v.B, from, (to - from).normalized, v.F, v.Hash / 1000f);
                        var line = lb != null ? (lb.lineRenderer ?? lb.GetComponent<LineRenderer>()) : null;
                        if (line != null) LaserBullet.SetLaserColorGradient(line, (LaserBullet.HitType)v.A, from, new Vector2(v.Rot.Z, v.Rot.W), v.F);
                        break;
                    }
                    case VisualKind.Beam: shown = Beam(v, e!); break;
                    case VisualKind.PlantBeam: shown = PlantBeam(v, e!); break;
                    case VisualKind.Stage:
                    {
                        // UltimateFurnace.set_EssenceCount's look only (its setter can drop an essence: host logic).
                        var uf = e!.Obj is Plant sp2 ? sp2.TryCast<UltimateFurnace>() : null;
                        shown = uf != null;
                        if (!shown) break;
                        var es = new[] { uf!.es1, uf.es2, uf.es3 };
                        for (int i = 0; i < 3; i++) if (es[i] != null) es[i].SetActive(FurnaceStage.Shows(v.A, i + 1));
                        break;
                    }
                    case VisualKind.FogBlown:
                    {
                        // A Blover blew the host's fog away (FogMgr.Blown; this copy's own blow event is blocked). The fog
                        // comes back by the fog manager's own timer, which runs here too.
                        var fog = FogMgr.Instance;
                        shown = fog != null;
                        if (shown) fog!.Blown();
                        break;
                    }
                    case VisualKind.Pop:
                    {
                        var bo = Board.Instance;
                        if (bo == null) break;
                        // The friend's own damage-number toggle decides (co-op menus, goal 6). Read only. Neither shown nor missed.
                        var cfg = GameAPP.config;
                        if (cfg == null || !cfg.damagePop) { PopsSkipped++; return; }
                        uint c = unchecked((uint)v.A);
                        var col = new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
                        NumberPopManager.Instance?.SetPopUp(bo, new Vector2(v.X, v.Y), v.Text ?? "", col, (NumberPopManager.MoveType)v.B);
                        break;
                    }
                }
                if (shown) { VisualsShown++; Tally(_shown, v.Kind); if (v.Kind == VisualKind.Effect) _shownEffect[v.A] = _shownEffect.GetValueOrDefault(v.A) + 1; }
                else Tally(_missed, v.Kind);
            }
            catch (Exception ex) { Tally(_missed, v.Kind); if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.STATE, $"mirror: visual {v.Kind} on {v.Id}: {ex.Message}"); }
            finally { LogicBlocks.MirrorCall = false; LogicBlocks.EffectReplay = false; }
        }
        static int _visualErrors;

        // ---------------------------------------------------------------- effects (ParticleManager.Spawn on the host)

        /// <summary>The objects of recent host effects by the host's number (EffectHide names one).</summary>
        static readonly Dictionary<int, GameObject> _effectObjs = new Dictionary<int, GameObject>();

        /// <summary>The same Spawn the host's game made. With a parent: the same child of this copy of the entity, the place
        /// taken from it (it follows the entity as on the host). False when it could not be made here.</summary>
        static bool Effect(VisualEvent v, Mirrored? e)
        {
            var pm = ParticleManager.Instance;
            if (pm == null) return false;
            Transform? parent = null;
            var at = new Vector3(v.X, v.Y, v.F);
            if (e != null)
            {
                parent = Child(((Component)(object)e.Obj).transform, v.Path);
                if (parent == null) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.STATE, $"mirror: effect on {v.Id}: no child at path {string.Join("/", EffectPath.Unpack(v.Path))}"); return false; }
                at = parent.TransformPoint(at);
            }
            var rot = new Il2CppSystem.Nullable<Quaternion>(new Quaternion(v.Rot.X, v.Rot.Y, v.Rot.Z, v.Rot.W));
            GameObject? go;
            if (v.Kind == VisualKind.Effect) go = pm.Spawn((ParticleType)v.A, at, v.B, v.Flag, rot, parent);
            else
            {
                var prefab = PrefabOf(pm, v.Text ?? "");
                if (prefab == null) return false;
                go = pm.Spawn(prefab, at, v.B, v.Flag, rot, parent);
            }
            if (go == null) return false;
            if (_effectObjs.Count > 512) _effectObjs.Clear();
            _effectObjs[v.Hash] = go;
            return true;
        }

        static Transform? Child(Transform root, uint path)
        {
            var t = root;
            foreach (int i in EffectPath.Unpack(path))
            {
                if (t == null || i >= t.childCount) return null;
                t = t.GetChild(i);
            }
            return t;
        }

        // Effect prefabs by name: from the particle manager's pools first, else among the loaded assets (a prefab, not a
        // copy in the scene). A name not found is looked for again at most every 5 s (a mod's bundle may load later).
        static readonly Dictionary<string, GameObject> _prefabs = new Dictionary<string, GameObject>();
        static readonly Dictionary<string, float> _prefabMissAt = new Dictionary<string, float>();

        static GameObject? PrefabOf(ParticleManager pm, string key)
        {
            if (_prefabs.TryGetValue(key, out var known) && known != null) return known;
            if (_prefabMissAt.TryGetValue(key, out float at) && Time.unscaledTime - at < 5f) return null;
            GameObject? found = null;
            try
            {
                var pools = pm.prefabPools;
                if (pools != null)
                    foreach (var p in pools.Keys)
                        if (p != null && p.name == key) { found = p; break; }
                if (found == null)
                    foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
                        if (g != null && g.name == key && !g.scene.IsValid() && g.transform.parent == null) { found = g; break; }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: effect prefab " + key + " lookup: " + ex.Message); }
            if (found == null)
            {
                if (!_prefabMissAt.ContainsKey(key)) MpLog.I.Warn(LogCat.STATE, "mirror: effect prefab \"" + key + "\" is not loaded on this copy; that effect is not shown");
                _prefabMissAt[key] = Time.unscaledTime;
                return null;
            }
            _prefabMissAt.Remove(key);
            _prefabs[key] = found;
            return found;
        }

        /// <summary>Runs the running flashes (FlashUpdate: the game's own countdown and brightness).</summary>
        static void FlashFrame()
        {
            if (_flashUntil.Count == 0) return;
            float now = Time.unscaledTime;
            List<uint>? done = null;
            foreach (var kv in _flashUntil)
            {
                if (!_m.TryGetValue(kv.Key, out var e) || (Component)(object)e.Obj == null) { (done ??= new List<uint>()).Add(kv.Key); continue; }
                // Runs on game time like the host's: in slow motion a 0.2 s flash lasts longer than 0.25 s of the clock on the wall
                // (it stuck on once), so it runs until its own countdown is out (2 s at most).
                float left = 0f;
                try
                {
                    if (e.Obj is Zombie z) { z.FlashUpdate(Time.deltaTime); left = z.flashTime; }
                    else if (e.Obj is Plant p) { p.FlashUpdate(); left = p.flashCountDown; }
                }
                catch (Exception ex) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.STATE, "mirror: flash: " + ex.Message); }
                if (FlashRun.Done(left, now - kv.Value)) (done ??= new List<uint>()).Add(kv.Key);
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
                    // What waited is older than this snapshot: spawns, removals and animator wholes are in it (or superseded). Queued
                    // visuals are one-shot effects the snapshot cannot carry (particles, sounds, a death trigger): they stay.
                    _timed.RemoveWhere(m => m is not VisualBatch && m is not EndCue);   // the host's end screen is not older than the snapshot of a player who came in during it
                    foreach (var e in _m.Values.ToList()) Remove(e.Id, quiet: true);
                    foreach (var sp in s.Spawns) Spawn(sp, now: true);
                    RemoveUnboundGridItems();
                    foreach (var st in s.States) State(st, s.HostTick);
                    BoardIn(s.Board);
                    MpLog.I.Info(LogCat.SPAWN, $"mirror: snapshot applied ({s.Spawns.Length} entities, {_failedCreates} failed so far)");
                    _snapshotIn = true;
                    break;
                case FlushMark fm: _markTick = fm.HostTick; break;
                case EntitySpawn sp: Spawn(sp, now: false); break;
                case StateBatch b: NoteLatency(j, b.HostTick); foreach (var st in b.Entries) State(st, b.HostTick); break;
                case AnimBatch ab: AnimIn(ab); break;
                case AnimFull af: _timed.Add(af.HostTick, af); break;
                case EndCue ec: _timed.Add(ec.HostTick, ec); break;   // the host's lose or award screen, on the delayed host clock like every visual
                case EntityDespawn d:
                    if (_m.TryGetValue(d.Id, out var doomed)) doomed.Doomed = true;   // the host no longer counts it (the sync check)
                    _timed.Add(_markTick, d);
                    break;
                case BoardState bs: BoardIn(bs); break;
                case SyncCheck chk: Check(j, chk); break;
                case VisualBatch vb: _timed.Add(vb.HostTick, vb); break;
            }
        }

        /// <summary>The delayed host clock reached a flush's spawn, removal, visuals or animator whole: show it.</summary>
        static void ShowTimed(IMessage msg)
        {
            try
            {
                switch (msg)
                {
                    case EntitySpawn sp: if (_m.TryGetValue(sp.Id, out var pe) && pe.Pending) Realize(pe); break;
                    case EntityDespawn d: Remove(d.Id, quiet: false); break;
                    case VisualBatch vb: foreach (var v in vb.Events) Visual(v); break;
                    case EndCue ec: FusionMP.Level.EndingShow.Show(ec); break;
                    case AnimFull af:
                        foreach (var f in af.Entries)
                            if (_m.TryGetValue(f.Id, out var e) && !e.Pending && (Component)(object)e.Obj != null && AnimOf(e) is Animator a) FriendAnim.ApplyFull(e.Id, a, f);
                        break;
                }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "mirror show " + msg.Type + ": " + ex); }
        }

        /// <summary>The host's animation clock: kept per entity (placeholders too) and looked at each frame (FriendAnim.Steer).</summary>
        static void AnimIn(AnimBatch ab)
        {
            float ts = HostTimeScale;
            foreach (var s in ab.Samples)
                if (_m.TryGetValue(s.Id, out var e)) e.Anim.Track.Add(ab.HostTick, s.Hash, s.Time, s.Loop, s.Rate * ts, s.Speed);
        }

        /// <summary>The host made something. It is known at once (its states and animation clock land on it) and made on this lawn
        /// when the delayed host clock reaches its flush (<paramref name="now"/>: a snapshot makes it at once).</summary>
        static void Spawn(EntitySpawn sp, bool now)
        {
            if (_m.ContainsKey(sp.Id)) return;
            var e = new Mirrored { Id = sp.Id, Kind = sp.Kind, Type = sp.EntityType, Obj = null!, Pending = true, Spawn = sp, MoveWay = sp.Flags, Anim = new FriendAnimState(AnimBases.Shared(sp.Kind, sp.EntityType)) };
            e.Got = new EntityState(sp.Id, 0, sp.X, sp.Y, 0, 0, 0, 0, 0, 0, (sbyte)sp.Row, 0);
            _m[sp.Id] = e;
            if (now) Realize(e); else _timed.Add(_markTick, sp);
        }

        static void Realize(Mirrored pending)
        {
            var sp = pending.Spawn!;
            pending.Pending = false;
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
                // Kept as a placeholder with the host's values (it is one already), so one entity this game cannot show does not
                // make every check fail and rebuild the lawn each time; the error and FailedCreates still fail the test run.
                return;
            }
            var e = pending;
            var c = (Component)(object)obj;
            e.Obj = obj; e.Z = c.transform.position.z;
            // A new pea flies from its first frame with the velocity learned from earlier ones of its kind (shot polish:
            // it sat at the mouth ~50 ms until two samples gave a speed, then jumped ~1 unit).
            if (sp.Kind == EntityKind.Bullet && e.Vx == 0f && e.Vy == 0f && _bulletVel.TryGetValue((sp.EntityType, sp.Flags), out var bv)) { e.Vx = bv.Vx; e.Vy = bv.Vy; }
            c.transform.position = new Vector3(sp.X, sp.Y, e.Z);
            _ids.Bind(sp.Id, obj.Pointer.ToInt64(), sp.Kind);
            _created++;
            if (obj is Zombie z && z.rb != null) z.rb.velocity = Vector2.zero;
            // Made late: what the host's states said since goes onto the object now (a snapshot's states come after, as before).
            if (e.Seen != 0) { try { Write(e, e.Seen); } catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, $"mirror: write id {e.Id} when made: {ex.Message}"); } }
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
                case EntityKind.Bullet:
                {
                    var nb = CreateBullet.Instance.SetBullet(s.X, s.Y, s.Row, (BulletType)s.EntityType, (BulletMoveWay)(s.Flags & ~EntitySpawn.HeldBullet), false);
                    // The magnet nut's copy carries the name the nut gave it (SearchBullet: "MagnetSquashNut_{BulletType}").
                    if (nb != null && (s.Flags & EntitySpawn.HeldBullet) != 0) nb.gameObject.name = "MagnetSquashNut_" + ((BulletType)s.EntityType).ToString();
                    return nb;
                }
                case EntityKind.Coin:
                    var go = CreateItem.Instance.SetCoin(Math.Max((int)s.Col, 0), Math.Max((int)s.Row, 0), s.EntityType, 0, new Vector3(s.X, s.Y, 0), true);
                    if (go == null) return null;
                    return (Il2CppObjectBase?)go.GetComponent<CoinSun>() ?? go.GetComponent<CoinMoney>();
                case EntityKind.Mower: return CreateMower.Instance.SetMower((MowerType)s.EntityType, s.X, s.Row);
                case EntityKind.GridItem: return OwnGridItem(s) ?? GridItem.SetGridItem(s.Col, s.Row, (GridItemType)s.EntityType, (GraveType)s.Flags);
                // The win trophy: the game's own award call without killZombie, so the level does not end here. Its
                // Update/Click/Clicked are blocked on friends (LogicBlocks): a friend's click must never take them out.
                case EntityKind.Prize: return Lawnf.SetAward(Board.Instance, new Vector2(s.X, s.Y), false, s.EntityType == 1);
                case EntityKind.Helper: return MakeHelper(s);
            }
            return null;
        }

        // Helpers (missing effects 2026-12-10): the host's prefab by its name code, from a known Resources path or among the
        // prefabs this game has loaded (a wingman's or a cattail fly's prefab is held by its plant, loaded with it).
        static readonly Dictionary<int, GameObject?> _helperPrefabs = new Dictionary<int, GameObject?>();
        static float _helperScanAt = -100f;

        static GameObject? HelperPrefab(int code)
        {
            if (_helperPrefabs.TryGetValue(code, out var known) && known != null) return known;
            var path = HelperNames.PathOf(code);
            if (path != null)
            {
                var go = Resources.Load<GameObject>(path);
                if (go != null) return _helperPrefabs[code] = go;
            }
            if (Time.unscaledTime - _helperScanAt < 3f) return null;   // a full scan at most every 3 s
            _helperScanAt = Time.unscaledTime;
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (go == null || go.scene.IsValid() || go.transform.parent != null) continue;   // prefab roots only, not lawn objects
                int c = HelperNames.Code(go.name);
                if (!_helperPrefabs.TryGetValue(c, out var have) || have == null) _helperPrefabs[c] = go;
            }
            return _helperPrefabs.TryGetValue(code, out var found) ? found : null;
        }

        static Il2CppObjectBase? MakeHelper(EntitySpawn s)
        {
            var b = Board.Instance;
            var prefab = HelperPrefab(s.EntityType);
            if (b == null || prefab == null) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.SPAWN, $"mirror: helper {s.EntityType} not made (no {(b == null ? "board" : "prefab")})"); return null; }
            var go = UnityEngine.Object.Instantiate(prefab, new Vector3(s.X, s.Y, prefab.transform.position.z), prefab.transform.rotation, b.transform);
            // A boss ball grows in as the boss puts it down (AnimPutBall starts Bigger on the host's): the same scale animation here.
            var ball = go != null ? go.GetComponent<ZombieBall>() : null;
            if (ball != null) { try { if (s.Row >= 0) ball.theBallRow = s.Row; ball.StartCoroutine(ball.Bigger()); } catch (Exception ex) { if (_visualErrors++ < 20) MpLog.I.Warn(LogCat.SPAWN, "mirror: ball grow: " + ex.Message); } }
            return go != null ? go.transform : null;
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
                        if ((e.MoveWay & EntitySpawn.HeldBullet) != 0) { e.Vx = 0; e.Vy = 0; }   // a copy the magnet nut holds: no speed to learn or run on
                        else if (e.Path.Count == 1) _bulletVel[(e.Type, e.MoveWay)] = (e.Vx, e.Vy);   // a bullet's first measured speed: its launch velocity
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
            e.Seen |= (ushort)(m & ~(EntityState.Anim | EntityState.Pos | EntityState.SpeedBit));   // the animation clock is AnimBatch's now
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
                SoundScope.Play(sound);
                AnnouncementsShown++;
                MpLog.I.Info(LogCat.STATE, "mirror: shows the host's wave text " + prefab);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: wave text " + prefab + ": " + ex.Message); }
        }

        static bool _hostPaused, _hostMenu;

        /// <summary>The host's game is paused (any reason) / its own pause menu is up, from the last board state.
        /// GuestPauseMenu decides each frame what this friend shows for them (owner 2026-12-09).</summary>
        public static bool HostPaused => _on && _hostPaused;
        public static bool HostMenu => _on && _hostMenu;
        /// <summary>Who paused (player id, <see cref="FusionMP.Core.Play.SharedPause.None"/> when nobody) while the host's menu is up.</summary>
        public static byte HostPausedBy => _on && _hostMenu ? _hostPausedBy : FusionMP.Core.Play.SharedPause.None;
        static byte _hostPausedBy = FusionMP.Core.Play.SharedPause.None;

        /// <summary>The host's time scale from the last board state; the current one before the first.</summary>
        public static float HostTimeScale => _board != null ? _board.TimeScale / 100f : Time.timeScale;

        static void Paused(ushort flags, byte pausedBy)
        {
            bool paused = (flags & BoardFlags.HostPaused) != 0, menu = (flags & BoardFlags.HostPauseMenu) != 0;
            if (paused != _hostPaused) MpLog.I.Info(LogCat.LEVEL, paused ? "mirror: the host paused" : "mirror: the host resumed");
            if (menu != _hostMenu) MpLog.I.Info(LogCat.LEVEL, menu ? "mirror: the host opened its pause menu" : "mirror: the host left its pause menu");
            _hostPaused = paused; _hostMenu = menu; _hostPausedBy = menu ? pausedBy : FusionMP.Core.Play.SharedPause.None;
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
            // Tower defense: the level clock is the host's (Board.Update, which adds to it, does not run here).
            try
            {
                if (board != null && board.boardTag.isTowerDefence && board.boardStatistics != null)
                {
                    board.boardStatistics.gameDuration = b.Points;
                    InGameUI.Instance?.UpdateTowerDefenseTimer();
                }
            }
            catch (Exception ex) { if (!_towerClockWarned) { _towerClockWarned = true; MpLog.I.Warn(LogCat.LEVEL, "tower defense clock: " + ex.Message); } }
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
            Paused(b.Flags, b.PausedBy);
        }

        // The lawn was cleared at the start and the host's snapshot rebuilds it: a check that arrives in between compares the
        // host's lawn with an empty one (card-screen run 2026-12-10: the host froze 15 s at the start, its check came 8 ms before
        // the snapshot). Not a mismatch; skipped until the snapshot is in.
        static bool _snapshotIn = true;

        static void Check(Core.Session.JoinSession j, SyncCheck chk)
        {
            if (!_snapshotIn) { MpLog.I.Debug(LogCat.SYNC, $"sync check at host tick {chk.HostTick} skipped: the host's snapshot is not in yet"); return; }
            // What the host has removed since is not counted (its removal is shown a little later, on the delayed clock).
            var samples = _m.Values.Where(e => !e.Doomed).Select(e => new EntitySample(e.Id, e.Kind, e.Type, e.Got.Row, e.Got.X, e.Got.Y, e.Got.Health, e.Got.Armor1, e.Got.Armor2, e.Got.Status)).ToList();
            ulong mine = SyncHash.Of(samples, _board?.Sun ?? 0, _board?.Wave ?? 0);
            if (mine == chk.Hash) return;
            MismatchesSent++;
            MpLog.I.Warn(LogCat.SYNC, $"SYNC MISMATCH at host tick {chk.HostTick}: host {chk.Count} entities, mine {samples.Count}; my entities:\n  "
                + string.Join("\n  ", samples.OrderBy(s => s.Id).Take(200).Select(s => $"id {s.Id} {s.Kind} type {s.Type} row {s.Row} x {s.X:0.00} y {s.Y:0.00} health {s.Health} armor {s.Armor1}/{s.Armor2} status {s.Status}")));
            j.SendSyncDetail(new SyncDetail(chk.LevelSeq, chk.HostTick, samples.Select(s => (s.Id, s.Kind, SyncHash.OfOne(s))).ToArray()));
        }
    }
}

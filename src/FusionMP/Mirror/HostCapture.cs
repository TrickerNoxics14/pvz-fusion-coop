using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Plan 3a Task 8: the host's capture. Create hooks give each new lawn entity an id and a spawn message; remove hooks
    /// and a per-frame sweep give despawns; every 50 ms the changed fields go out, the board when it changes, and once a
    /// second the sync check. Only while the host's level is running (after Let's Rock). Main thread only.
    /// </summary>
    public static class HostCapture
    {
        public const int StateEveryMs = 50, HashEveryMs = 1000;

        sealed class Tracked
        {
            public uint Id; public EntityKind Kind; public Il2CppObjectBase Obj = null!; public EntityState Last; public bool Sent;
            /// <summary>Player who placed it (plan 3b): HostPlay.PlacingOwner while the host plants for a friend, else 0.</summary>
            public byte Owner;
            /// <summary>The type sent at its spawn when its Obj cannot tell (a helper's Transform: its name code; a magnet nut's
            /// swallowed bullet: the bullet type in its name; review 2026-12-10). The hash uses it too.</summary>
            public int? SpawnType; public short SpawnRow = -1;
            /// <summary>A plant's cell as last sent: the glove moves the same object to a new cell (stage 3e).</summary>
            public int Row = -1, Col = -1;
            /// <summary>A zombie whose Die ran: it is gone once its object is destroyed or hidden.</summary>
            public bool Dying;
            // The animation clock (real sync M2): the animator, what was last sent of it, and when the next sample is due.
            public Animator? An; public long AnimLookAt;
            public bool AnimSent; public int AHash; public float ASpeed, AState; public bool ALoop; public double AU;
            public long ANext, AFollow;
            /// <summary>A new entity's animator whole goes out once the animator has run a frame (its own Awake and the random start
            /// speed and phase are done by then).</summary>
            public readonly FullRetry Full = new FullRetry(); public int SpawnFrame;
        }

        /// <summary>The animation clock goes out at least this often, and on every state change (real sync M2: it was a second).</summary>
        public const int AnimEveryMs = 250, AnimFollowUpMs = 100;

        static readonly EntityRegistry _ids = new EntityRegistry();
        static readonly Dictionary<uint, Tracked> _live = new Dictionary<uint, Tracked>();
        static HostMirror? _mirror;
        static uint _seq;
        static long _nextState, _nextHash;
        static BoardState? _lastBoard;

        public static int Live => _live.Count;
        /// <summary>Test copies: every captured object by its id (the position probe).</summary>
        internal static IEnumerable<(uint Id, EntityKind Kind, Il2CppObjectBase Obj)> Objects() => _live.Values.Select(t => (t.Id, t.Kind, t.Obj));
        public static int Mismatches => _mirror?.Mismatches ?? 0;
        static bool Running => Net.Host is { LevelStarted: true } h && h.Level != null;

        // ---------------------------------------------------------------- hooks (Required on the host)

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static IEnumerable<bool> Steps(HarmonyLib.Harmony h, Action<string> fail)
        {
            var spawn = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(SpawnPost), BindingFlags.Static | BindingFlags.NonPublic));
            var die = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(DiePost), BindingFlags.Static | BindingFlags.NonPublic));
            void Hook(Type t, string m, HarmonyMethod post)
            {
                string name = t.Name + "." + m + " (mirror capture)";
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, null, post)) fail(name);
            }
            Hook(typeof(CreatePlant), "SetPlant", spawn); yield return true;
            Hook(typeof(CreateZombie), "SetZombie", spawn); yield return true;
            Hook(typeof(CreateZombie), "SetZombieWithMindControl", spawn); yield return true;
            Hook(typeof(CreateBullet), "SetBullet", spawn); yield return true;
            Hook(typeof(CreateItem), "SetCoin", spawn); yield return true;
            {
                string name = "CreateItem.SetCoin type (mirror coins)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(CreateItem), "SetCoin"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                var pre = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(CoinPre), BindingFlags.Static | BindingFlags.NonPublic));
                var fin = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(CoinFinal), BindingFlags.Static | BindingFlags.NonPublic));
                // Optional: without it a money coin still goes out with the prefab's own number.
                if (!Patches.TryPatch(h, target, name, pre, null, false, fin)) MpLog.I.Warn(LogCat.PATCH, name + " not attached: small coins show as big ones on friends");
                yield return true;
            }
            Hook(typeof(CreateMower), "SetMower", spawn); yield return true;
            Hook(typeof(GridItem), "SetGridItem", spawn); yield return true;
            Hook(typeof(Lawnf), "SetAward", spawn); yield return true;   // the win trophy (run B: the friend showed none); gone when destroyed (sweep)
            // The wave announcements: NewZombieUpdate parents a new HugeWavePrefab / FinalWavePrefab to the board (ISIL).
            {
                string name = "Board.NewZombieUpdate (mirror announcements)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(Board), "NewZombieUpdate"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                var pre = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(WavePre), BindingFlags.Static | BindingFlags.NonPublic));
                var post = new HarmonyMethod(typeof(HostCapture).GetMethod(nameof(WavePost), BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, pre, post)) fail(name); yield return true;
            }
            // Helpers (missing effects 2026-12-10): objects a plant puts on the lawn by itself (flies, a wingman, little squashes,
            // the doom star, items). Noted when made, sent on the next frame (their place is set after Instantiate). Optional.
            {
                void Helper(Type t, string m, string fn, bool prefix = false, Type[]? args = null)
                {
                    string name = t.Name + "." + m + " (mirror helpers)";
                    MethodBase? target = null;
                    try { target = args == null ? AccessTools.Method(t, m) : AccessTools.Method(t, m, args); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                    var hm = new HarmonyMethod(typeof(HostCapture).GetMethod(fn, BindingFlags.Static | BindingFlags.NonPublic));
                    if (!Patches.TryPatch(h, target, name, prefix ? hm : null, prefix ? null : hm)) MpLog.I.Warn(LogCat.PATCH, name + " not attached: friends do not see it");
                }
                Helper(typeof(LittleFly), "Awake", nameof(HelperMade)); yield return true;
                Helper(typeof(IFVWingman), "Awake", nameof(HelperMade)); yield return true;
                Helper(typeof(BigStar), "Awake", nameof(HelperMade)); yield return true;
                Helper(typeof(LittleSquash), "Awake", nameof(HelperMade)); yield return true;
                Helper(typeof(LittleCabbageSquash), "Start", nameof(HelperMade), prefix: true); yield return true;   // its Start crashes it
                Helper(typeof(Bucket), "Start", nameof(HelperMade)); yield return true;
                Helper(typeof(Fertilize), "Awake", nameof(HelperMade)); yield return true;
                // Dr. Zomboss's fire and ice balls (ZombieBoss.AnimPutBall instantiates them directly; level 77, 2026-12-10).
                Helper(typeof(ZombieBall), "Awake", nameof(HelperMade)); yield return true;
                // The magnet nut's swallowed bullets: copies with every script destroyed (SearchBullet ISIL 273-300), sent as bullets.
                Helper(typeof(MagnetSquashNut), "SearchBullet", nameof(NutSwallowed)); yield return true;
                Helper(typeof(Il2CppZenGarden.GardenPrize), "Awake", nameof(HelperMade)); yield return true;
                // FlyUpdate is compiled into its callers (never reached as a call): after them, the new fly is taken off the board.
                Helper(typeof(CattailLour), "AttributeEvent", nameof(CattailMade)); yield return true;
                Helper(typeof(CattailLour), "Supply", nameof(CattailMade)); yield return true;
            }
            Hook(typeof(Plant), "Die", die); yield return true;
            Hook(typeof(Zombie), "Die", die); yield return true;
            Hook(typeof(Bullet), "Die", die); yield return true;
            Hook(typeof(Mower), "Die", die); yield return true;
            Hook(typeof(CoinSun), "Die", die); yield return true;
            Hook(typeof(GridItem), "Die", die); yield return true;
        }

        static readonly List<Transform> _helpersLater = new List<Transform>();
        static void HelperMade(Component __instance)
        {
            if (Running && __instance != null && _helpersLater.Count < 256) _helpersLater.Add(__instance.transform);
        }
        static void NutSwallowed(MagnetSquashNut __instance)
        {
            if (!Running || __instance == null || __instance.projectiles == null) return;
            foreach (var sp in __instance.projectiles)
            {
                var go = sp?.visual;
                if (go == null || _ids.TryGet(go.transform.Pointer.ToInt64(), out _)) continue;
                string name = HelperNames.Clean(go.name);
                const string prefix = "MagnetSquashNut_";
                if (!name.StartsWith(prefix)) continue;
                string bt = name.Substring(prefix.Length);
                int type;
                if (Enum.TryParse<BulletType>(bt, out var parsed)) type = (int)parsed;
                else if (!int.TryParse(bt, out type)) continue;
                try { TrackAs(go.transform, EntityKind.Bullet, type, (short)__instance.thePlantRow); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "mirror capture swallowed bullet: " + ex.Message); }
            }
        }

        /// <summary>An object whose own components cannot say what it is: sent as <paramref name="kind"/> of <paramref name="type"/>.</summary>
        static void TrackAs(Transform obj, EntityKind kind, int type, short row)
        {
            long key = obj.Pointer.ToInt64();
            if (_ids.TryGet(key, out _)) return;
            uint id = _ids.Assign(key, kind);
            var t = new Tracked { Id = id, Kind = kind, Obj = obj, SpawnType = type, SpawnRow = row };
            _live[id] = t;
            NoteAnim(t);
            t.Full.Arm(); t.SpawnFrame = Time.frameCount;
            _mirror?.Spawn(SpawnOf(t, 0));
            if (kind == EntityKind.Bullet) HostVisuals.NoteHeld(id, obj);   // its parts as the copy took them (round 3)
        }

        static void CattailMade(CattailLour __instance)
        {
            if (!Running || __instance == null || __instance.flyPrefab == null) return;
            var b = Board.Instance;
            if (b == null) return;
            string clone = __instance.flyPrefab.name + "(Clone)";
            var bt = b.transform;
            for (int i = bt.childCount - 1, seen = 0; i >= 0 && seen < 64; i--, seen++)   // a new child is last
            {
                var c = bt.GetChild(i);
                if (c != null && c.name == clone && !_ids.TryGet(c.Pointer.ToInt64(), out _) && !_helpersLater.Contains(c) && _helpersLater.Count < 256) _helpersLater.Add(c);
            }
        }

        /// <summary>The helpers made since the last frame, now in place: tracked (one id each, the transform is the entity).</summary>
        // The laser umbrella's beams (round 2): LaserUmbrella keeps one channel object per target (made from its theLight
        // prefab under the board) in zombieChannels and plantChannels; the umbrellas are read four times a second.
        static float _beamScan; static int _beamErrors;
        static void FindBeams()
        {
            if (Time.unscaledTime < _beamScan) return;
            _beamScan = Time.unscaledTime + 0.25f;
            foreach (var t in _live.Values)
            {
                if (t.Kind != EntityKind.Plant) continue;
                var lu = t.Obj.TryCast<LaserUmbrella>();
                if (lu == null) continue;
                foreach (var list in new[] { lu.zombieChannels, lu.plantChannels })
                {
                    if (list == null) continue;
                    foreach (var ch in list)
                    {
                        var go = ch != null ? ch.gameObject : null;
                        if (go == null) continue;
                        var tr = go.transform;
                        if (!_ids.TryGet(tr.Pointer.ToInt64(), out _) && !_helpersLater.Contains(tr) && _helpersLater.Count < 256) _helpersLater.Add(tr);
                    }
                }
            }
        }

        static void TrackHelpers()
        {
            try { FindBeams(); } catch (Exception ex) { if (_beamErrors++ < 5) MpLog.I.Warn(LogCat.SPAWN, "mirror capture beams: " + ex.Message); }
            if (_helpersLater.Count == 0) return;
            foreach (var t in _helpersLater)
            {
                // A hidden helper is not sent (it would show on friends and never go); a beam may be off: its state says so.
                try { if (t != null && (t.gameObject.activeInHierarchy || HelperNames.Clean(t.name) == "theLight")) Track(t, EntityKind.Helper, parent: 0); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "mirror capture helper: " + ex.Message); }
            }
            _helpersLater.Clear();
        }

        /// <summary>The coin type the running SetCoin was asked for (-1 outside it): a money coin's spawn carries it.</summary>
        static int _coinArg = -1;
        static void CoinPre(int theItemType) => _coinArg = theItemType;
        static void CoinFinal() => _coinArg = -1;

        static void SpawnPost(object __result)
        {
            if (!Running || __result == null) return;
            try
            {
                var ent = AsEntity(__result);
                if (ent.obj != null) Track(ent.obj, ent.kind, parent: 0);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "mirror capture spawn: " + ex); }
        }

        public const string HugeWavePrefab = "HugeWavePrefab", FinalWavePrefab = "FinalWavePrefab";
        static int _childrenBefore = -1;
        static ushort _hugeWaves, _finalWaves;
        /// <summary>Wave texts the host has shown this level (for the bot).</summary>
        public static int WaveTexts => _hugeWaves + _finalWaves;

        /// <summary>True while the host's Board.NewZombieUpdate runs.</summary>
        public static bool InWaveCode { get; private set; }

        static void WavePre(Board __instance)
        {
            _childrenBefore = -1;
            InWaveCode = false;
            if (!Running || __instance == null) return;
            InWaveCode = true;
            try { _childrenBefore = __instance.transform.childCount; } catch { }
        }

        /// <summary>A board child added by this call whose name starts with a wave prefab's: the host just showed it.</summary>
        static void WavePost(Board __instance)
        {
            InWaveCode = false;
            if (!Running || __instance == null || _childrenBefore < 0) return;
            try
            {
                var tr = __instance.transform;
                for (int i = _childrenBefore; i < tr.childCount; i++)
                {
                    string n = tr.GetChild(i).name ?? "";
                    if (n.StartsWith(HugeWavePrefab)) { _hugeWaves++; MpLog.I.Info(LogCat.STATE, $"mirror: host shows the huge wave text (#{_hugeWaves})"); }
                    else if (n.StartsWith(FinalWavePrefab)) { _finalWaves++; MpLog.I.Info(LogCat.STATE, $"mirror: host shows the final wave text (#{_finalWaves})"); }
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "mirror: wave text watch: " + ex.Message); }
        }

        static void DiePost(Il2CppObjectBase __instance, MethodBase __originalMethod)
        {
            if (!Running || __instance == null) return;
            try
            {
                if (!_ids.TryGet(__instance.Pointer.ToInt64(), out uint id)) return;
                // A killed zombie stays: Die (reason 0) plays its death (GoDie) and the object lives on until a fade or
                // an animation event destroys it (ISIL wf_fc52a055-c82); mowed and off-lawn ones are destroyed at once.
                // Either way the sweep forgets it when the object is gone, so friends see the same death.
                if (_live.TryGetValue(id, out var tz) && tz.Kind == EntityKind.Zombie) { tz.Dying = true; return; }
                var reason = __originalMethod.DeclaringType == typeof(CoinSun) ? DespawnReason.Collected
                           : __originalMethod.DeclaringType == typeof(Mower) ? DespawnReason.Removed : DespawnReason.Died;
                Forget(id, reason);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "mirror capture despawn: " + ex); }
        }

        // ---------------------------------------------------------------- entities

        /// <summary>The entity a create function returned (SetCoin returns the coin's GameObject).</summary>
        static (Il2CppObjectBase? obj, EntityKind kind) AsEntity(object o)
        {
            switch (o)
            {
                case Plant p: return (p, EntityKind.Plant);
                case Zombie z: return (z, EntityKind.Zombie);
                case Bullet b: return (b, EntityKind.Bullet);
                case Mower m: return (m, EntityKind.Mower);
                case GridItem g: return (g, EntityKind.GridItem);
                case PrizeMgr pz: return (pz, EntityKind.Prize);
                case GameObject go:
                    var sun = go.GetComponent<CoinSun>(); if (sun != null) return (sun, EntityKind.Coin);
                    var money = go.GetComponent<CoinMoney>(); if (money != null) return (money, EntityKind.Coin);
                    return (null, EntityKind.Coin);
            }
            return (null, EntityKind.Plant);
        }

        static void Track(Il2CppObjectBase obj, EntityKind kind, uint parent)
        {
            long key = obj.Pointer.ToInt64();
            if (_ids.TryGet(key, out uint known))
            {
                // A create call that returned an object we already know: a glove move (the game's SetPlant with the held
                // plant as target moves it). Friends keep plants in their own grid, so it is sent again at its new cell.
                if (_live.TryGetValue(known, out var kt) && obj.TryCast<Plant>() is Plant mp && kt.Row >= 0 && (mp.thePlantRow != kt.Row || mp.thePlantColumn != kt.Col))
                    Moved(kt, mp);
                return;                                                      // fusion recursion, mind-control path: one id per object
            }
            uint id = _ids.Assign(key, kind);
            var t = new Tracked { Id = id, Kind = kind, Obj = obj, Owner = kind == EntityKind.Plant ? FusionMP.Play.HostPlay.PlacingOwner : (byte)0 };
            _live[id] = t;
            NoteAnim(t);
            t.Full.Arm(); t.SpawnFrame = Time.frameCount;
            if (obj.TryCast<Plant>() is Plant np) { t.Row = np.thePlantRow; t.Col = np.thePlantColumn; }
            var spawn = SpawnOf(t, parent);
            if (kind == EntityKind.Helper) t.SpawnType = spawn.EntityType;
            _mirror?.Spawn(spawn);
            // A cannon shot's shadow is moved by its own (on friends blocked) flight code: its pose is sent (round 3).
            if (kind == EntityKind.Bullet && spawn.Flags == (ushort)BulletMoveWay.Cannon && obj.TryCast<Bullet>() is Bullet cb) HostVisuals.NoteShadowed(id, cb);
        }

        /// <summary>A plant now on another cell: friends drop the old one and get it again (same owner, new id).</summary>
        static void Moved(Tracked old, Plant p)
        {
            MpLog.I.Info(LogCat.SPAWN, $"mirror: plant {old.Id} moved {old.Row},{old.Col} -> {p.thePlantRow},{p.thePlantColumn}");
            byte owner = old.Owner;
            Forget(old.Id, DespawnReason.Removed);
            uint id = _ids.Assign(p.Pointer.ToInt64(), EntityKind.Plant);
            var t = new Tracked { Id = id, Kind = EntityKind.Plant, Obj = p, Owner = owner, Row = p.thePlantRow, Col = p.thePlantColumn, SpawnFrame = Time.frameCount };
            t.Full.Arm();
            _live[id] = t;
            NoteAnim(t);
            _mirror?.Spawn(SpawnOf(t, 0));
        }

        // Animator pointer -> entity id: the visual hooks (HostVisuals) see only the Animator.
        static readonly Dictionary<IntPtr, uint> _animIds = new Dictionary<IntPtr, uint>();
        static readonly Dictionary<uint, IntPtr> _animOf = new Dictionary<uint, IntPtr>();

        static void NoteAnim(Tracked t)
        {
            try
            {
                var a = HostAnim.Find(t.Obj);
                if (a != null) { t.An = a; _animIds[a.Pointer] = t.Id; _animOf[t.Id] = a.Pointer; }
            }
            catch { }
        }

        /// <summary>True while the host streams a level (the visual hooks report only then).</summary>
        public static bool On => _mirror != null && Running;
        public static bool TryAnimId(IntPtr anim, out uint id) => _animIds.TryGetValue(anim, out id);
        public static bool TryId(IntPtr obj, out uint id) => _ids.TryGet(obj.ToInt64(), out id);
        /// <summary>The live object behind a mirror id (plan 3b: a friend names a plant or coin by it); null when gone.</summary>
        public static Il2CppObjectBase? ObjOf(uint id)
            => _live.TryGetValue(id, out var t) && (Component)(object)t.Obj != null ? t.Obj : null;
        public static byte OwnerOf(uint id) => _live.TryGetValue(id, out var t) ? t.Owner : (byte)0;
        /// <summary>The level the host streams now (its levelSeq).</summary>
        public static uint LevelSeq => _seq;
        public static void Visual(VisualEvent e) => _mirror?.Visual(e);

        static void Forget(uint id, DespawnReason reason)
        {
            if (!_live.Remove(id)) return;
            _ids.Remove(id);
            if (_animOf.Remove(id, out var ap)) _animIds.Remove(ap);
            HostVisuals.Forget(id);
            _mirror?.Despawn(new EntityDespawn(_seq, id, reason));
        }

        static EntitySpawn SpawnOf(Tracked t, uint parent)
        {
            var c = (Component)(object)t.Obj;
            var p = c.transform.position;
            int type = 0; short row = -1, col = -1; ushort flags = 0;
            switch (t.Obj)
            {
                case Plant pl: type = (int)pl.thePlantType; row = (short)pl.thePlantRow; col = (short)pl.thePlantColumn; break;
                case Zombie z: type = (int)z.theZombieType; row = (short)z.theZombieRow; flags = (ushort)(z.isMindControlled ? 1 : 0); break;
                case Bullet b: type = (int)b.theBulletType; row = (short)b.theBulletRow; flags = (ushort)b._moveWay; break;
                case CoinSun s: type = s.theCoinType; break;
                // Silver, gold and diamond (missing effects 2026-12-10: they came out as sun on friends): the type SetCoin was
                // asked for (the small 38 and 39 share the big coins' prefab and keep its number), else the coin's own.
                case CoinMoney cm: type = _coinArg >= 0 ? _coinArg : cm.theCoinType; break;
                case Mower m: type = (int)m.theMowerType; row = (short)m.theMowerRow; break;
                case GridItem g: type = (int)g.theItemType; row = (short)g.theItemRow; col = (short)g.theItemColumn; var gr = g.TryCast<Grave>(); if (gr != null) flags = (ushort)gr.graveType; break;
                case PrizeMgr pz: type = pz.fake ? 1 : 0; break;
            }
            if (t.Kind == EntityKind.Helper)
            {
                type = HelperNames.Code(c.gameObject.name);
                var zb = c.GetComponent<ZombieBall>();   // a boss ball's row: its sorting layer ("bullet" + row) on friends (review)
                if (zb != null) row = (short)zb.theBallRow;
            }
            else if (t.SpawnType is int fixedType) { type = fixedType; row = t.SpawnRow; flags = EntitySpawn.HeldBullet; }   // a still copy: friends learn no speed from it
            return new EntitySpawn(_seq, t.Id, t.Kind, type, row, col, p.x, p.y, parent, flags, t.Owner);
        }

        /// <summary>The fields the mirror streams and the sync check compares (research section 4).</summary>
        public static EntityState Read(uint id, Il2CppObjectBase obj, EntityKind kind)
        {
            var c = (Component)(object)obj;
            var p = c.transform.position;
            int hp = 0, a1 = 0, a2 = 0; ushort st = 0; sbyte row = 0;
            switch (obj)
            {
                case Plant pl: hp = pl.thePlantHealth; a1 = pl.theLevel; a2 = pl.theShieldHealth; st = (ushort)(int)pl.theStatus; row = (sbyte)pl.thePlantRow; break;
                case Zombie z: hp = (int)Math.Clamp(z.theHealth, int.MinValue, int.MaxValue); a1 = z.theFirstArmorHealth; a2 = z.theSecondArmorHealth; st = (ushort)((int)z.theStatus | (z.isMindControlled ? EntityState.MindStatus : 0)); row = (sbyte)z.theZombieRow; break;
                case Bullet b: st = (ushort)(int)b.theStatus; row = (sbyte)b.theBulletRow; break;
                case Mower m: row = (sbyte)m.theMowerRow; break;
                case GridItem g: st = EntityState.GridItemStatus(g.gameObject.activeSelf); break;
            }
            // The animation is not part of this state any more: it goes out as AnimBatch samples (AnimTick), for every kind.
            return new EntityState(id, EntityState.AllMask, p.x, p.y, hp, a1, a2, st, 0, 0f, row, 0f);
        }

        public static EntitySample Sample(EntityState s, EntityKind kind, int type)
            => new EntitySample(s.Id, kind, type, s.Row, s.X, s.Y, s.Health, s.Armor1, s.Armor2, s.Status);

        static ushort Changed(EntityState a, EntityState b)
        {
            ushort m = 0;
            if (Math.Abs(a.X - b.X) > 0.005f || Math.Abs(a.Y - b.Y) > 0.005f) m |= EntityState.Pos;
            if (a.Health != b.Health) m |= EntityState.HealthBit;
            if (a.Armor1 != b.Armor1) m |= EntityState.Armor1Bit;
            if (a.Armor2 != b.Armor2) m |= EntityState.Armor2Bit;
            if (a.Status != b.Status) m |= EntityState.StatusBit;
            if (a.Row != b.Row) m |= EntityState.RowBit;
            return m;
        }

        static int TypeOf(Il2CppObjectBase o) => o switch
        {
            Plant p => (int)p.thePlantType, Zombie z => (int)z.theZombieType, Bullet b => (int)b.theBulletType,
            CoinSun s => s.theCoinType, CoinMoney cm => cm.theCoinType, Mower m => (int)m.theMowerType, GridItem g => (int)g.theItemType, PrizeMgr pz => pz.fake ? 1 : 0, _ => 0,
        };

        /// <summary>I, Zombie: which rows still have their brain.</summary>
        static byte Brains()
        {
            int mask = 0;
            if (Level.HostDriver.ZombieCards)
                foreach (var brain in UnityEngine.Object.FindObjectsOfType<Brain>())
                    if (brain != null && brain.theRow >= 0 && brain.theRow < 8) mask |= 1 << brain.theRow;
            return (byte)mask;
        }

        static byte ChessMoves()
        {
            var chess = Board.Instance != null && Board.Instance.boardTag.isChess ? ChessManager.Instance : null;
            return chess != null ? (byte)Math.Clamp(chess.restMoveTimes, 0, 255) : (byte)0;
        }

        static short ChessFog()
        {
            var chess = Board.Instance != null && Board.Instance.boardTag.isChess ? ChessManager.Instance : null;
            var fog = chess != null ? chess.fog : null;
            return fog != null && fog.activeInHierarchy
                ? (short)Math.Clamp(Math.Round(fog.transform.localPosition.x * 100), short.MinValue + 1, short.MaxValue)
                : BoardState.NoFog;
        }

        static BoardState BoardNow(uint tick)
        {
            var b = Board.Instance;
            int sun = b != null ? b.theSun : 0;
            short wave = (short)(b != null ? b.theWave : 0), max = (short)(b != null ? b.theMaxWave : 0);
            ushort ts = (ushort)Math.Clamp(Math.Round(Time.timeScale * 100f), 0, 65535);
            ushort flags = 0;
            try
            {
                var ui = InGameUI.Instance;
                if (ui != null)
                {
                    if (ui.LevProgress != null && ui.LevProgress.activeSelf) flags |= BoardFlags.ProgressShown;
                    if (ui.LevelName2 != null && ui.LevelName2.gameObject.activeSelf) flags |= BoardFlags.LevelName2Shown;
                    if (ui.LevelName3 != null && ui.LevelName3.gameObject.activeSelf) flags |= BoardFlags.LevelName3Shown;
                    if (ui.progress2 != null && ui.progress2.activeSelf) flags |= BoardFlags.Progress2Shown;
                }
            }
            catch { }
            // The menu bit only for the host's own pause menu (or a screen opened from it): pauses the game makes by itself
            // (Blessings and Curses, votes, scratch cards) keep the friend's strip, not a menu (guest pause, owner 2026-12-09).
            bool menuUp = false;
            try { menuUp = FusionMP.Play.GuestPauseMenu.Where() != 0; }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "host pause menu check: " + ex.Message); }
            flags |= FusionMP.Core.Play.GuestPauseLogic.HostBits(FusionMP.Core.Play.GameMenu.HostPausedBit(FusionMP.Level.GameCalls.MenuUp(), FusionMP.Level.HostDriver.EndScreenUp), menuUp);
            return new BoardState(_seq, tick, sun, wave, max, 0, flags, ts, b != null ? b.enermyCount : 0, _hugeWaves, _finalWaves) { Brains = Brains(), Moves = ChessMoves(), FogX = ChessFog(), Points = Board.Instance != null ? (Board.Instance.boardTag.isTowerDefence ? (int)Board.Instance.boardStatistics.gameDuration : (int)Board.Instance.thePoints) : 0,
                PausedBy = !menuUp ? FusionMP.Core.Play.SharedPause.None : (FusionMP.Play.HostPauseShare.Owner == FusionMP.Core.Play.SharedPause.None ? FusionMP.Core.Play.SharedPause.HostId : FusionMP.Play.HostPauseShare.Owner) };
        }

        // ---------------------------------------------------------------- per frame

        static readonly Dictionary<uint, (int State, long At)> _towers = new Dictionary<uint, (int, long)>();

        /// <summary>Tower defense: each tower's upgrade step and facing, sent when they change and again every few seconds
        /// (for a friend who joined or rejoined since).</summary>
        static void CheckTowers(long now)
        {
            var board = Board.Instance;
            if (board == null || !board.boardTag.isTowerDefence) { if (_towers.Count > 0) _towers.Clear(); return; }
            foreach (var t in _live.Values)
            {
                if (t.Kind != EntityKind.Plant || t.Obj.TryCast<TowerPlant>() is not TowerPlant tower) continue;
                int up = (int)tower.upgradeType, towards = (int)tower.towards, state = up * 8 + towards;
                if (_towers.TryGetValue(t.Id, out var sent) && sent.State == state && now - sent.At < 3000) continue;
                _towers[t.Id] = (state, now);
                HostVisuals.Send(VisualEvent.Tower(t.Id, up, towards));
            }
        }

        public static void Frame()
        {
            var h = Net.Host;
            if (!Running) { if (_mirror != null) End(); return; }
            MainThread.Assert("HostCapture.Frame");
            if (_mirror == null) { _towers.Clear(); Begin(h!); }
            long now = Net.NowMs();
            uint tick = (uint)now;
            TrackHelpers();

            // The check hashes exactly what the friends have just been sent: on a check frame the changes go out first.
            bool hashDue = now >= _nextHash;
            if (now >= _nextState || hashDue)
            {
                HostVisuals.CheckEffects();
                CheckTowers(now);
                _nextState = now + StateEveryMs;
                // Anything gone without passing a hooked Die (an override that skips the base): removed. Only a pooled
                // bullet counts as gone when merely inactive; the pool's next SetBullet tracks it again as a new one.
                List<uint>? gone = null;
                foreach (var t in _live.Values)
                {
                    var c = (Component)(object)t.Obj;
                    // Hidden only counts for a pooled bullet and a zombie that has died (review: a live zombie hidden for a moment
                    // must not be forgotten; nothing would track it again).
                    if (c == null || ((t.Kind == EntityKind.Bullet || (t.Kind == EntityKind.Zombie && t.Dying)) && !c.gameObject.activeInHierarchy)) (gone ??= new List<uint>()).Add(t.Id);
                }
                if (gone != null) foreach (var id in gone) Forget(id, DespawnReason.Removed);
                // 2048: a slide moves plants with no create call, so look for plants on a new cell.
                if (Board.Instance != null && Board.Instance.boardTag.is2048)
                {
                    _mirror!.RemovalsFirst = true;
                    foreach (var t in _live.Values.ToList())
                        if (t.Row >= 0 && t.Obj.TryCast<Plant>() is Plant slid && (slid.thePlantRow != t.Row || slid.thePlantColumn != t.Col))
                            Moved(t, slid);
                }
                var changes = new List<EntityState>();
                foreach (var t in _live.Values)
                {
                    var s = Read(t.Id, t.Obj, t.Kind);
                    ushort m = t.Sent ? Changed(t.Last, s) : EntityState.AllMask;
                    if (m == 0) continue;
                    changes.Add(s with { Mask = m });
                    t.Last = s.OnWire(); t.Sent = true;
                }
                _mirror!.Changes(changes);
                AnimTick(now, tick);
                var board = BoardNow(tick);
                if (_lastBoard == null || board.Sun != _lastBoard.Sun || board.Wave != _lastBoard.Wave || board.MaxWave != _lastBoard.MaxWave
                    || board.Flags != _lastBoard.Flags || board.TimeScale != _lastBoard.TimeScale || board.Enemies != _lastBoard.Enemies
                    || board.Points != _lastBoard.Points || board.HugeWaves != _lastBoard.HugeWaves || board.FinalWaves != _lastBoard.FinalWaves)
                { _mirror.Board(board); _lastBoard = board; }
                _mirror.Flush(tick);
                HostVisuals.NextWindow();
            }
            if (hashDue)
            {
                _nextHash = now + HashEveryMs;
                var samples = _live.Values.Select(t => Sample(t.Last, t.Kind, t.SpawnType ?? TypeOf(t.Obj))).ToList();   // the values just sent
                var b = Board.Instance;
                _mirror!.Hash(tick, samples, b != null ? b.theSun : 0, b != null ? b.theWave : 0);
            }
            _mirror!.Pump(() => SnapshotNow(tick, rebase: false), FullsNow);   // to one friend: the others' baseline stays as sent
            // Stage 3e: a late player just started: its packets, then the whole lawn (after anything queued, so the next
            // changes follow on from this snapshot).
            while (h!.LateStarted.Count > 0)
            {
                byte late = h.LateStarted.Dequeue();
                FusionMP.Play.HostPlay.LateStart(late);
                _mirror.Flush(tick);
                var snap = SnapshotNow(tick, rebase: false);
                h.SendMirrorTo(late, snap);
                foreach (var part in AnimFull.Split(_seq, tick, FullsNow())) h.SendMirrorTo(late, part);
                foreach (var part in VisualBatch.Split(_seq, tick, HostVisuals.ActiveEffects().Concat(HostVisuals.CurrentLooks()).ToList())) h.SendMirrorTo(late, part);
                h.ResendEnding(late);   // the host is on its lose or award screen: so is this player, as soon as the lawn is up
                MpLog.I.Info(LogCat.SPAWN, $"mirror: lawn sent to late player {late} ({snap.Spawns.Length} entities)");
            }
        }

        // ---------------------------------------------------------------- the animation clock (real sync M2)

        static Animator? AnimatorOf(Tracked t, long now)
        {
            if (t.An != null && (UnityEngine.Object)t.An != null) return t.An;
            t.An = null;
            if (now < t.AnimLookAt) return null;
            t.AnimLookAt = now + 1000;   // an object with no animator is looked at again only once a second
            t.An = HostAnim.Find(t.Obj);
            if (t.An != null && (UnityEngine.Object)t.An != null) { _animIds[t.An.Pointer] = t.Id; _animOf[t.Id] = t.An.Pointer; return t.An; }
            t.An = null;
            return null;
        }

        /// <summary>Each state tick: every animated entity's layer 0 goes out when its state, speed or loop flag changed, when its phase
        /// jumped back (a restart), 100 ms after a change (a second point to learn the clip's rate from) and every 250 ms; a new
        /// entity's animator whole goes out once it has run a frame. Any kind with an Animator, not only an Entity.</summary>
        static void AnimTick(long now, uint tick)
        {
            foreach (var t in _live.Values)
            {
                var a = AnimatorOf(t, now);
                if (a == null) continue;
                if (t.Full.Wants() && Time.frameCount > t.SpawnFrame)
                {
                    // Cleared only once sent: an animator that could not be read this frame is tried again on the next ticks.
                    var full = HostAnim.Full(t.Id, a);
                    if (full != null) _mirror!.Full(full);
                    t.Full.Result(full != null);
                }
                if (!HostAnim.Sample(t.Id, a, out var s)) continue;
                bool changed = !t.AnimSent || s.Hash != t.AHash || s.Loop != t.ALoop
                    || Math.Abs(s.Speed - t.ASpeed) > 0.0005f || Math.Abs(s.StateSpeed - t.AState) > 0.0005f
                    || s.Time < t.AU - 0.05;   // a restart inside the same state
                bool follow = t.AFollow != 0 && now >= t.AFollow;
                if (!changed && !follow && now < t.ANext) continue;
                _mirror!.Anim(s);
                t.AnimSent = true; t.AHash = s.Hash; t.ALoop = s.Loop; t.ASpeed = s.Speed; t.AState = s.StateSpeed; t.AU = s.Time;
                t.ANext = now + AnimEveryMs;
                t.AFollow = changed ? now + AnimFollowUpMs : 0;
            }
        }

        /// <summary>Every live animator whole (a late joiner's lawn, a rebuilt friend lawn).</summary>
        static IReadOnlyList<AnimFullEntry> FullsNow()
        {
            var l = new List<AnimFullEntry>();
            long now = Net.NowMs();
            foreach (var t in _live.Values)
            {
                var a = AnimatorOf(t, now);
                if (a == null) continue;
                var f = HostAnim.Full(t.Id, a);
                if (f != null) l.Add(f);
            }
            return l;
        }

        /// <summary>Level started: track everything already on the lawn (mowers, graves, the first plants) and send it whole.</summary>
        static void Begin(FusionMP.Core.Session.HostSession h)
        {
            _ids.Clear(); _live.Clear(); _helpersLater.Clear(); _animIds.Clear(); _animOf.Clear(); HostVisuals.Reset(); _lastBoard = null; _hugeWaves = 0; _finalWaves = 0;
            _seq = h.LevelSeq;
            _mirror = new HostMirror(h, MpLog.I);
            foreach (var o in Existing()) { var e = AsEntity(o); if (e.obj != null) TrackQuiet(e.obj, e.kind); }
            uint tick = (uint)Net.NowMs();
            var snap = SnapshotNow(tick, rebase: true);
            h.SendMirror(snap);
            foreach (var part in AnimFull.Split(_seq, tick, FullsNow())) h.SendMirror(part);   // what is already on the lawn: the host's parameters, layers and speeds
            MpLog.I.Info(LogCat.SPAWN, $"mirror: level {_seq} running; first snapshot of {snap.Spawns.Length} entities sent");
        }

        static void TrackQuiet(Il2CppObjectBase obj, EntityKind kind)
        {
            long key = obj.Pointer.ToInt64();
            if (_ids.TryGet(key, out _)) return;
            uint id = _ids.Assign(key, kind);
            var t = new Tracked { Id = id, Kind = kind, Obj = obj };
            if (obj.TryCast<Plant>() is Plant p) { t.Row = p.thePlantRow; t.Col = p.thePlantColumn; }
            _live[id] = t;
            NoteAnim(t);
        }

        static IEnumerable<object> Existing()
        {
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Plant>()) yield return x;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Zombie>()) yield return x;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Bullet>()) yield return x;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<CoinSun>()) yield return x.gameObject;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<CoinMoney>()) yield return x.gameObject;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<Mower>()) yield return x;
            // Hidden ones too: Whack-a-Zombie's graves start hidden (their Status carries it, see EntityState.HiddenStatus).
            foreach (var x in UnityEngine.Object.FindObjectsOfType<GridItem>(true)) yield return x;
            foreach (var x in UnityEngine.Object.FindObjectsOfType<PrizeMgr>()) yield return x;
        }

        /// <param name="rebase">True only for the first snapshot to everyone. A snapshot to one friend sends the values
        /// already sent (t.Last), so every friend keeps the same baseline and the next check still matches.</param>
        static Snapshot SnapshotNow(uint tick, bool rebase)
        {
            var spawns = new List<EntitySpawn>(); var states = new List<EntityState>();
            // Destroyed since the last sweep: gone (with its despawn) before it is read (review: SpawnOf on a destroyed object).
            foreach (var id in _live.Values.Where(t => (Component)(object)t.Obj == null).Select(t => t.Id).ToList()) Forget(id, DespawnReason.Removed);
            foreach (var t in _live.Values)
            {
                spawns.Add(SpawnOf(t, 0));
                if (rebase || !t.Sent) { var s = Read(t.Id, t.Obj, t.Kind); t.Last = s.OnWire(); t.Sent = true; }
                states.Add(t.Last with { Mask = EntityState.AllMask });
            }
            return new Snapshot(_seq, tick, spawns.ToArray(), states.ToArray(), BoardNow(tick));
        }

        static void End()
        {
            MpLog.I.Info(LogCat.SPAWN, $"mirror: level {_seq} over on the host; {_live.Count} entities forgotten, {Mismatches} mismatch(es)");
            _mirror = null; _ids.Clear(); _live.Clear(); _helpersLater.Clear(); _animIds.Clear(); _animOf.Clear(); HostVisuals.Reset(); _lastBoard = null;
        }
    }
}

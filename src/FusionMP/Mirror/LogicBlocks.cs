using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Plan 3a Task 7: on a friend's game, nothing on the lawn runs its own logic; it only changes by the host's messages
    /// (design 6.3, research m3-mirror.md section 3). Patched when a friend first joins, a few each frame (all at once
    /// froze the game for 10 s), and kept until the game closes, so leaving and joining again cost nothing. The prefix lets everything run
    /// until <see cref="Blocking"/> is set, which the friend's mirror driver does only inside a started level.
    /// </summary>
    public static class LogicBlocks
    {
        /// <summary>True only on a friend inside a started level (set by the mirror driver).</summary>
        public static volatile bool Blocking;

        // 4.2 moved plants, zombies and bullets from Update to Tick (driven by Board.Update).
        static readonly string[] PerFrame = { "Tick", "TickInactive", "PlantUpdate", "Update", "FixedUpdate", "LateUpdate", "OnAnimatorMove",
            "OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D", "OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D" };

        // Animation events and timer starters named in the research (section 3): they act even with Update blocked.
        static readonly string[] Events = { "AnimShoot", "AnimSuperShoot", "AttributeEvent", "UpgradeEvent", "DieEvent", "LoseHeadEvent",
            "FirstArmorFall", "ProduceSun", "Produce", "ExtraBullet", "DelayDie", "DieAndExplode", "RecoverGarliced",
            // Invoke targets that make lawn objects (review 3a); the full starter list comes from the Task 1 probe.
            "CreateFly", "CreateMine", "Scream", "Action", "AnimRiseOver",
            // The Sunflower's produce animation calls this one (first visuals run: the mirrored trigger played it and
            // five suns appeared on the friend by themselves).
            "ProduceSunWithNoSound",
            // The other shoot events of Shooter (AnimShoot2 is the second shot, OnShoot the shoot hook).
            "AnimShoot2", "OnShoot",
            // Leigon's end clip calls Plant.Die from this event (review).
            "AnimDie",
            // Explosions and blows (effect sync 2026-12-09): the host's animator trigger plays the clip here too, and its
            // event would run the lawn logic again (DoomShroom.AnimExplode -> BoardAction.SetDoom: damage, the pit, the
            // cloud; Blover.AnimBlow -> FogMgr.Blown and DoomBlover's state). The host sends what they show (the effects,
            // sounds and shakes, and FogMgr.Blown as FogBlown).
            "AnimExplode", "Explode", "DieExplode", "ExplodeOnContact", "PlantExplode",
            "AnimBlow", "AnimStartBlow", "BlowZombie", "BlowEffect" };

        /// <summary>A real scan finds hundreds of methods; far fewer means the scan is broken, and a friend must not play with a live lawn.</summary>
        public const int MinTargets = 200;

        static readonly Type[] Bases = { typeof(Il2Cpp.Plant), typeof(Il2Cpp.Zombie), typeof(Il2Cpp.Bullet), typeof(Il2Cpp.Mower),
            typeof(Il2Cpp.CoinSun), typeof(Il2Cpp.CoinMoney), typeof(Il2Cpp.GridItem),
            typeof(Il2Cpp.ZombieBattleManager), typeof(Il2Cpp.ChessManager), typeof(Il2Cpp.Game2048Manager) };   // its own keys and zombie must not run on a friend

        static readonly Type[] HelperBases = { typeof(Il2Cpp.LittleFly), typeof(Il2Cpp.IFVWingman), typeof(Il2Cpp.BigStar), typeof(Il2Cpp.LittleSquash),
            typeof(Il2Cpp.LittleCabbageSquash), typeof(Il2Cpp.Bucket), typeof(Il2CppZenGarden.GardenPrize), typeof(Il2Cpp.ZombieBall) };
        static readonly Type[] StartBlocked = { typeof(Il2Cpp.LittleCabbageSquash), typeof(Il2Cpp.Bucket), typeof(Il2CppZenGarden.GardenPrize) };
        /// <summary>Not blocked on a helper: Unity's setup calls, and Bigger (a ZombieBall's grow-in scale, the look only).</summary>
        static readonly string[] HelperSetup = { "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy", "Bigger" };

        static readonly List<(MethodBase Method, MethodInfo Prefix)> _patched = new List<(MethodBase, MethodInfo)>();
        static HarmonyMethod? _prefix, _sharedPrefix, _noCreate, _noEffect, _noDie, _noSound, _noDrop;

        public static bool Applied => _complete;
        static bool _complete;
        public static List<string> Failed { get; } = new List<string>();

        static bool Block() => !Blocking || Allow;

        /// <summary>Set by the friend mirror around a game call it makes on purpose (armor and body damage visuals), so the
        /// blocked methods that call reaches (FirstArmorFall, LoseHeadEvent ...) run. Main thread only.</summary>
        [ThreadStatic] public static bool Allow;

        /// <summary>Creates skipped inside such a call (an override that would spawn, e.g. a Gargantuar's imp).</summary>
        public static int CreatesSkipped { get; private set; }

        /// <summary>Set by the friend mirror while it makes something itself (a host spawn, a host particle or number).</summary>
        [ThreadStatic] public static bool MirrorCall;

        /// <summary>Set by the friend mirror only while it replays a host effect (a particle, a damage number, a shake). The
        /// effect makers need this, not <see cref="MirrorCall"/>: a mirror create or upgrade runs game code that makes its own
        /// effects (Plant.Upgrade calls ParticleManager.Spawn) while the host sends its copy of them (review: shown twice).</summary>
        [ThreadStatic] public static bool EffectReplay;

        /// <summary>Effects a mirror create or upgrade tried to make and was refused (the host's copy of each comes).</summary>
        public static int EffectsInMirrorCalls { get; private set; }

        /// <summary>On the create functions: while a friend's lawn is blocked, only the mirror makes them; the host's messages
        /// are the only source (first visuals run: an animation event the blocks missed made suns). Anything else is refused
        /// and logged, so a missed path shows instead of acting.</summary>
        static bool NoCreate(MethodBase __originalMethod) => Guard(Core.Mirror.GuardKind.Create, __originalMethod);

        /// <summary>On the effect makers (particles, damage numbers, the screen shake): only a host effect's replay runs one.</summary>
        static bool NoEffect(MethodBase __originalMethod) => Guard(Core.Mirror.GuardKind.Effect, __originalMethod);

        /// <summary>On a zombie's drop makers (DropGardenPlant, DropItem ...): never on a blocked friend, not even inside a mirror
        /// call (6 players 2026-12-10: a burnt zombie's replay dropped a gift box on the friend alone).</summary>
        static bool NoDrop(MethodBase __originalMethod) => Guard(Core.Mirror.GuardKind.Drop, __originalMethod);

        static bool Guard(Core.Mirror.GuardKind kind, MethodBase __originalMethod)
        {
            if (Core.Mirror.FriendGuard.Runs(kind, Blocking, MirrorCall, EffectReplay)) return true;
            // Expected: a mirror create or upgrade reaching an effect maker (the host sends that effect). Counted apart from
            // the friend's own logic acting, which is a missed block.
            if (MirrorCall) { if (EffectsInMirrorCalls++ < 5) MpLog.I.Debug(LogCat.SPAWN, "friend: " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + " inside a mirror create or upgrade; skipped (the host sends its effect)"); return false; }
            if (CreatesSkipped++ < 20) MpLog.I.Warn(LogCat.SPAWN, "friend: the game tried to run " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + " by itself" + (Allow ? " (inside a damage visual)" : "") + "; skipped");
            return false;
        }

        /// <summary>A zombie's own Die: on a blocked friend only the mirror's own calls (the level-end teardown) run it.
        /// Animation events the blocks miss, and Jackbox-style overrides inside damage visuals, call it.</summary>
        static bool NoDie(MethodBase __originalMethod)
        {
            if (!Blocking || MirrorCall) return true;
            if (CreatesSkipped++ < 20) MpLog.I.Warn(LogCat.SPAWN, "friend: the game tried to run " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + " by itself" + (Allow ? " (inside a damage visual)" : "") + "; skipped");
            return false;
        }

        /// <summary>Own lawn sounds kept silent on this friend (the host's come as visuals), per level (FriendMirror logs it).</summary>
        public static int SoundsSilenced;

        /// <summary>GameAPP.PlaySound on a friend: its own lawn code is silent while blocked; the mirror's replays, its own
        /// clicks and menus (SoundScope) and its own win show play (SoundRule).</summary>
        static bool NoSound()
        {
            if (Core.Mirror.SoundRule.FriendPlays(Blocking, SoundScope.Replay, SoundScope.UiDepth, SoundScope.LawnDepth, TrophyShow.Playing || FusionMP.Level.EndingShow.Active, SoundScope.Ready)) return true;
            SoundsSilenced++;
            return false;
        }

        // (type, name, argument types or null when the name is unique, effect maker)
        static readonly (Type, string, Type[]?, bool)[] CreateFns = {
            (typeof(Il2Cpp.CreatePlant), "SetPlant", null, false), (typeof(Il2Cpp.CreateZombie), "SetZombie", null, false), (typeof(Il2Cpp.CreateZombie), "SetZombieWithMindControl", null, false),
            (typeof(Il2Cpp.CreateBullet), "SetBullet", null, false), (typeof(Il2Cpp.CreateItem), "SetCoin", null, false), (typeof(Il2Cpp.CreateMower), "SetMower", null, false),
            (typeof(Il2Cpp.GridItem), "SetGridItem", null, false), (typeof(Il2Cpp.Lawnf), "SetAward", null, false),
            // The host sends its particles and damage numbers (HostVisuals): a damage visual, create or upgrade here must not
            // add its own (NoEffect).
            (typeof(Il2Cpp.ParticleManager), "SetParticle", null, true), (typeof(Il2Cpp.NumberPopManager), "SetPopUp", null, true),
            // 4.2's other particle path and the screen shake (effect sync 2026-12-09): the host sends them too.
            (typeof(Il2Cpp.ParticleManager), "Spawn", HostVisuals.SpawnTypeArgs, true), (typeof(Il2Cpp.ParticleManager), "Spawn", HostVisuals.SpawnPrefabArgs, true),
            (typeof(Il2Cpp.ScreenShake), "TriggerShake", null, true) };
        // Damage and death are the host's: every Die and TakeDamage of the zombie and plant classes is guarded too (Apply).

        // Native class pointer -> is it a lawn class (Bases, GameLose, BoardVictory or a subclass). Main thread only.
        static readonly Dictionary<IntPtr, bool> _lawnClass = new Dictionary<IntPtr, bool>();
        static IntPtr[]? _lawnRoots;

        /// <summary>For a body that non-lawn classes share (see NativeCode): skip only on lawn objects.</summary>
        static bool BlockShared(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance)
        {
            if (!Blocking || Allow) return true;
            try
            {
                IntPtr obj = __instance == null ? IntPtr.Zero : __instance.Pointer;
                if (obj == IntPtr.Zero) return true;
                IntPtr cls = Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(obj);
                if (!_lawnClass.TryGetValue(cls, out bool lawn))
                {
                    _lawnRoots ??= Bases.Concat(new[] { typeof(Il2Cpp.GameLose), typeof(Il2CppGameLevel.BoardVictory), typeof(Il2Cpp.PrizeMgr), typeof(Il2Cpp.Board) })
                        .Select(t => Il2CppInterop.Runtime.Il2CppClassPointerStore.GetNativeClassPointer(t)).Where(p => p != IntPtr.Zero).ToArray();
                    lawn = _lawnRoots.Any(r => Il2CppInterop.Runtime.IL2CPP.il2cpp_class_is_assignable_from(r, cls));
                    _lawnClass[cls] = lawn;
                }
                return !lawn;
            }
            catch (Exception ex)
            {
                if (_sharedErrors++ < 5) MpLog.I.Error(LogCat.PATCH, "friend logic block type check failed (the method runs): " + ex.Message);
                return true;
            }
        }
        static int _sharedErrors;

        /// <summary>Native code address -> non-lawn methods with that body (only addresses some target has).</summary>
        static Dictionary<IntPtr, List<string>> ForeignSharers(List<MethodBase> targets)
        {
            var want = new HashSet<IntPtr>(targets.Select(NativeCode.Address).Where(a => a != IntPtr.Zero));
            // A target is never its own sharer (review: Board.NewZombieUpdate matched itself, got the class-checking
            // prefix, and ran on friends because a Board is not a lawn class).
            var self = new HashSet<MethodBase>(targets);
            var r = new Dictionary<IntPtr, List<string>>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Type[] types;
            try { types = typeof(Il2Cpp.Plant).Assembly.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
            int scanned = 0;
            foreach (var t in types)
            {
                if (t == null || Bases.Any(b => b.IsAssignableFrom(t)) || t == typeof(Il2Cpp.GameLose) || t == typeof(Il2CppGameLevel.BoardVictory) || t == typeof(Il2Cpp.PrizeMgr)) continue;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters || self.Contains(m)) continue;
                    scanned++;
                    IntPtr a = NativeCode.Address(m);
                    if (a == IntPtr.Zero || !want.Contains(a)) continue;
                    if (!r.TryGetValue(a, out var l)) r[a] = l = new List<string>();
                    l.Add(t.Name + "." + m.Name + (m.IsStatic ? " (static)" : ""));
                }
            }
            MpLog.I.Debug(LogCat.PATCH, $"friend logic blocks: {scanned} non-lawn methods scanned for shared bodies in {sw.ElapsedMilliseconds} ms");
            return r;
        }

        /// <summary>Every method to block, found by reflection over the game's classes (each override is its own native method).</summary>
        public static List<MethodBase> Targets()
        {
            var asm = typeof(Il2Cpp.Plant).Assembly;
            var list = new List<MethodBase>();
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
            foreach (var t in types)
            {
                if (t == null || !Bases.Any(b => b.IsAssignableFrom(t))) continue;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    // Events by name whatever they return: Shooter.AnimShoot returns the Bullet it made and was missed
                    // while only void methods were taken (visuals run 2: the friend's shoot animation fired peas).
                    if (((m.ReturnType == typeof(void) && PerFrame.Contains(m.Name)) || Events.Contains(m.Name)) && !m.IsAbstract && !m.ContainsGenericParameters) list.Add(m);
            }
            // Helpers (missing effects 2026-12-10): a plant's flies, wingman, little squashes, doom star and items are mirrored
            // as Helper entities; on a friend they only move where the host's are. Their own steering, shooting, crashing and
            // clicks are the host's (LittleCabbageSquash does its damage in Start; a Bucket or a prize registers in Start).
            foreach (var t in types)
            {
                if (t == null || !HelperBases.Any(b => b.IsAssignableFrom(t))) continue;
                // Every method of its own but its setup: animation events (LittleSquash.AnimCrash, CrashEvent, LastEvent ...) would
                // explode and shoot here (review 2026-12-10: names in a list miss some). Property accessors stay (fields only).
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsSpecialName || m.IsAbstract || m.ContainsGenericParameters || m.IsConstructor) continue;
                    if (HelperSetup.Contains(m.Name) && !(m.Name == "Start" && StartBlocked.Any(b => b.IsAssignableFrom(t)))) continue;
                    if (m.DeclaringType != t) continue;
                    list.Add(m);
                }
            }
            // Lose and victory checks run outside the entities' own methods.
            void Add(Type t, string n) { try { var m = AccessTools.Method(t, n); if (m != null) list.Add(m); else Failed.Add(t.Name + "." + n + " (not found)"); } catch (Exception ex) { Failed.Add(t.Name + "." + n + ": " + ex.Message); } }
            Add(typeof(Il2Cpp.GameLose), "HandleGameLose");
            Add(typeof(Il2Cpp.GameLose), "ProcessZombieEnter");
            Add(typeof(Il2Cpp.GameLose), "UpdateSecondChanceTimer");
            Add(typeof(Il2Cpp.GameLose), "OnTriggerEnter2D");
            Add(typeof(Il2CppGameLevel.BoardVictory), "OnUpdate");
            // The wave driver: it moves theWave and enermyCount on a friend by itself (run 4: the counter showed 3 against
            // the host's 1). Waves are the host's; the friend copies the numbers from the host's board state.
            Add(typeof(Il2Cpp.Board), "NewZombieUpdate");
            // A plant's fertilizer gift: an animation event on a child component (not a Plant, so not in Bases). A friend
            // plays the plant's animation too, and made a second bag by itself (6 players, 2026-12-10); the host's comes
            // over as a helper.
            Add(typeof(Il2Cpp.GiveFertilize), "AnimGive");
            // Dr. Zomboss (level 77, 144; 2026-12-10): its animation states call these (Boss_headLeave.OnStateExit calls
            // Skill: the next attack, a fire or ice ball, the bungee marks). A friend's boss plays the host's animation, so
            // its own choices showed (an ice ball on the host, a fire ball on the friend). The host's decisions come over.
            foreach (var bn in new[] { "Skill", "SetBungi", "AnimBungi", "AnimSpawn", "AnimPutBall", "AnimRv", "AnimCrash", "FootCrash",
                                       "RvPositionUpdate", "DieExplode", "DieAnimOver", "DriverDie", "BossUpdate", "SpawnUpdate", "HeadUpdate" })
                Add(typeof(Il2Cpp.ZombieBoss), bn);
            Add(typeof(Il2Cpp.ZombieBoss2), "AnimRv");
            // The mirrored win trophy: it moves by the host's positions, and a friend's click must not run the win
            // (Clicked leaves the level for the next menu).
            Add(typeof(Il2Cpp.PrizeMgr), "Update");
            Add(typeof(Il2Cpp.PrizeMgr), "Click");
            Add(typeof(Il2Cpp.PrizeMgr), "Clicked");
            // The end of the win animation (friends play the animation only): these change menus and levels.
            Add(typeof(Il2Cpp.PrizeMgr), "GoBack");
            Add(typeof(Il2Cpp.PrizeMgr), "RestartBoss2");
            return list;
        }

        static IEnumerator<bool>? _work;
        static string? _error;
        static int _done, _total;

        public static bool Working => _work != null;
        public static int Percent => _total == 0 ? 0 : Math.Min(99, _done * 100 / _total);

        /// <summary>Starts patching (nothing when already done or under way); <see cref="Step"/> does the work.</summary>
        public static void Begin(HarmonyLib.Harmony h)
        {
            if (Applied || Working) return;
            _error = null; _done = _total = 0;
            _work = Apply(h).GetEnumerator();
        }

        /// <summary>Patches for about this long. True once, when the work ends; <paramref name="error"/> is null when all
        /// attached, else a short text of what failed. Main thread.</summary>
        public static bool Step(int budgetMs, out string? error)
        {
            error = null;
            if (_work == null) return false;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (_work.MoveNext())
                    if (sw.ElapsedMilliseconds >= budgetMs) return false;
            }
            catch (Exception ex)
            {
                MpLog.I.Error(LogCat.ERROR, "friend logic blocks: " + ex);
                _error = ex.Message;
            }
            _work.Dispose(); _work = null;
            error = _error;
            return true;
        }

        /// <summary>Every target in turn; yields after each so the game keeps drawing.</summary>
        static IEnumerable<bool> Apply(HarmonyLib.Harmony h)
        {
            Failed.Clear();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _prefix ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(Block), BindingFlags.Static | BindingFlags.NonPublic));
            var targets = Targets();
            var byBase = new Dictionary<string, int>();
            // IL2CPP folds identical bodies into one native function and Harmony detours the function: one detour per
            // address, or the second one calls itself (stack overflow in the first probe run). See NativeCode.
            var byAddr = new Dictionary<IntPtr, MethodBase>();
            foreach (var p in HarmonyLib.Harmony.GetAllPatchedMethods())
            {
                IntPtr pa = NativeCode.Address(p);
                if (pa != IntPtr.Zero && !byAddr.ContainsKey(pa)) byAddr[pa] = p;
            }
            var foreign = ForeignSharers(targets);
            _sharedPrefix ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(BlockShared), BindingFlags.Static | BindingFlags.NonPublic));
            var mine = new HashSet<IntPtr>();
            foreach (var (km, _) in _patched) { IntPtr ka = NativeCode.Address(km); if (ka != IntPtr.Zero) { mine.Add(ka); byAddr[ka] = km; } }   // kept from a failed removal
            int covered = 0, folded = 0, merged = 0, empty = 0, checkedType = 0;
            var foldedNames = new List<string>();
            var keptForeign = new List<string>();
            var unblocked = new List<string>();
            _total = targets.Count;
            yield return true;
            foreach (var m in targets)
            {
                _done++;
                yield return true;
                string name = m.DeclaringType?.Name + "." + m.Name;
                try
                {
                    IntPtr a = NativeCode.Address(m);
                    if (a == IntPtr.Zero) { Failed.Add(name + ": native code address unknown"); continue; }
                    if (mine.Contains(a)) { covered++; folded++; if (foldedNames.Count < 30) foldedNames.Add(name + "=" + byAddr[a].DeclaringType?.Name + "." + byAddr[a].Name); continue; }
                    // A body that is only `ret` does nothing: nothing to block, and its code is shared by hundreds of methods.
                    if (NativeCode.IsEmpty(a)) { covered++; empty++; mine.Add(a); byAddr[a] = m; continue; }
                    var real = byAddr.TryGetValue(a, out var other) ? other : m;
                    if (real != m) merged++;
                    // Code shared with a non-lawn class: block only when the object really is a lawn object.
                    bool shared = foreign.TryGetValue(a, out var sharers);
                    // A static method with this body would reach the detour with no object: Il2CppInterop would wrap
                    // whatever its first argument is. Not patched; logged as a lawn method a friend still runs.
                    // A stub that only forwards to a method blocked anyway needs no detour of its own.
                    if (shared && sharers!.Any(s => s.EndsWith("(static)")) && NativeCode.TailTarget(a) is var to && to != IntPtr.Zero
                        && targets.Any(t => NativeCode.Address(t) == to)) { covered++; folded++; mine.Add(a); byAddr[a] = m; continue; }
                    if (shared && sharers!.Any(s => s.EndsWith("(static)"))) { unblocked.Add(name + " [code " + NativeCode.Hex(a) + "] <- " + sharers!.Count + " methods: " + string.Join("/", sharers!.Take(12))); mine.Add(a); byAddr[a] = m; continue; }
                    if (shared) { checkedType++; keptForeign.Add(name + " <- " + string.Join("/", sharers!)); }
                    var pre = shared ? _sharedPrefix : _prefix;
                    h.Patch(real, prefix: pre);
                    _patched.Add((real, pre.method));
                    mine.Add(a); byAddr[a] = real; covered++;
                    string b = Bases.FirstOrDefault(x => x.IsAssignableFrom(m.DeclaringType))?.Name ?? m.DeclaringType?.Name ?? "?";
                    byBase[b] = byBase.TryGetValue(b, out int n) ? n + 1 : 1;
                }
                catch (Exception ex) { Failed.Add(name + ": " + ex.Message); }
            }
            // The create functions refuse inside a mirror call (Allow); the mirror's own creates run outside one.
            _noCreate ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(NoCreate), BindingFlags.Static | BindingFlags.NonPublic));
            _noEffect ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(NoEffect), BindingFlags.Static | BindingFlags.NonPublic));
            // Every Die and TakeDamage of every zombie and plant class, the base and each override (each is its own native
            // method; review: 84 TakeDamage overrides skip the base, and Leigon.AnimDie calls Plant.Die).
            _noDie ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(NoDie), BindingFlags.Static | BindingFlags.NonPublic));
            _noDrop ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(NoDrop), BindingFlags.Static | BindingFlags.NonPublic));
            _noSound ??= new HarmonyMethod(typeof(LogicBlocks).GetMethod(nameof(NoSound), BindingFlags.Static | BindingFlags.NonPublic));
            var guarded = new List<(Type, string, MethodBase?, HarmonyMethod)>();
            foreach (var (ft, fn, fa, effect) in CreateFns)
            {
                MethodBase? fm = null;
                try { fm = fa == null ? AccessTools.Method(ft, fn) : AccessTools.Method(ft, fn, fa); } catch (Exception ex) { Failed.Add(ft.Name + "." + fn + " (create guard lookup): " + ex.Message); continue; }
                guarded.Add((ft, fn, fm, effect ? _noEffect : _noCreate));
            }
            // Lawn sounds (effect sync): the host sends them, this copy's own lawn code stays silent.
            guarded.Add((typeof(Il2Cpp.GameAPP), "PlaySound", AccessTools.Method(typeof(Il2Cpp.GameAPP), "PlaySound", new[] { typeof(int), typeof(float), typeof(float) }), _noSound));
            try
            {
                Type[] zt;
                try { zt = typeof(Il2Cpp.Zombie).Assembly.GetTypes(); } catch (ReflectionTypeLoadException ex) { zt = ex.Types.Where(t => t != null).ToArray()!; }
                foreach (var t in zt.Where(t => t != null && (typeof(Il2Cpp.Zombie).IsAssignableFrom(t) || typeof(Il2Cpp.Plant).IsAssignableFrom(t))))
                    foreach (var dm in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                 .Where(x => (x.Name == "Die" || x.Name == "TakeDamage") && !x.IsAbstract && !x.ContainsGenericParameters))
                        guarded.Add((t, dm.Name, dm, _noDie));
            }
            catch (Exception ex) { Failed.Add("Die/TakeDamage guards: " + ex.Message); }
            // A zombie's drops (Die calls DropGardenPlant and DropItem; DropItem the card, award and wheat drops). Not DropArmor:
            // that is the falling armor's look, which damage visuals make.
            foreach (var dn in new[] { "DropGardenPlant", "DropItem", "DropKilledAward", "ShootingDropSun", "DropWheat", "DropCardInRandomTravel", "DropCard" })
                guarded.Add((typeof(Il2Cpp.Zombie), dn, null, _noDrop));
            var guardAddrs = new HashSet<IntPtr>();
            _total = targets.Count + guarded.Count;
            foreach (var (ct, cn, known, guard) in guarded)
            {
                _done++;
                yield return true;
                try
                {
                    var cm = known ?? AccessTools.Method(ct, cn) ?? throw new MissingMethodException(ct.Name, cn);
                    IntPtr ca = NativeCode.Address(cm);
                    if (NativeCode.IsEmpty(ca)) continue;
                    if (ca != IntPtr.Zero && !guardAddrs.Add(ca)) continue;   // a folded body already guarded
                    var real = ca != IntPtr.Zero && byAddr.TryGetValue(ca, out var other) ? other : cm;   // one detour per address
                    h.Patch(real, prefix: guard);
                    _patched.Add((real, guard.method));
                    if (ca != IntPtr.Zero) byAddr[ca] = real;
                }
                catch (Exception ex) { Failed.Add(ct.Name + "." + cn + " (create guard): " + ex.Message); }
            }
            MpLog.I.Info(LogCat.PATCH, $"friend logic blocks: {covered}/{targets.Count} methods covered by {_patched.Count} detours in {sw.ElapsedMilliseconds} ms ("
                + string.Join(", ", byBase.Select(kv => kv.Key + " " + kv.Value)) + $"); {empty} empty bodies left alone, {folded} share code with another lawn method, {merged} with an existing hook, "
                + $"{checkedType} shared with non-lawn code (type-checked)"
                + (foldedNames.Count > 0 ? "; folded: " + string.Join(", ", foldedNames) : "")
                + (Failed.Count > 0 ? "; failed: " + string.Join("; ", Failed.Take(20)) : ""));
            if (keptForeign.Count > 0) MpLog.I.Info(LogCat.PATCH, "friend logic blocks shared with non-lawn code: " + string.Join("; ", keptForeign));
            if (unblocked.Count > 0)
            {
                // Fail closed (review): a friend with any live lawn method would drift from the host unseen.
                MpLog.I.Error(LogCat.PATCH, $"friend logic blocks: {unblocked.Count} lawn methods cannot be blocked (body shared with a static method): " + string.Join("; ", unblocked));
                Failed.Add($"{unblocked.Count} lawn method(s) share code with a static method and cannot be blocked");
            }
            if (Failed.Count == 0 && covered >= MinTargets) { _complete = true; yield break; }
            if (covered < MinTargets) Failed.Add($"only {covered} lawn methods found (expected at least {MinTargets})");
            Remove(h);
            _error = string.Join(", ", Failed.Take(5)) + (Failed.Count > 5 ? $" and {Failed.Count - 5} more" : "");
        }

        public static void Remove(HarmonyLib.Harmony h)
        {
            Blocking = false;
            _complete = false;
            if (_patched.Count == 0) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = 0;
            var kept = new List<(MethodBase, MethodInfo)>();
            foreach (var (m, pre) in _patched)
            {
                try { h.Unpatch(m, pre); n++; }
                catch (Exception ex) { kept.Add((m, pre)); MpLog.I.Warn(LogCat.PATCH, "unpatch " + m.DeclaringType?.Name + "." + m.Name + ": " + ex.Message); }
            }
            _patched.Clear();
            _patched.AddRange(kept);   // still attached: the next Apply must not patch them twice
            if (kept.Count > 0) MpLog.I.Error(LogCat.PATCH, $"friend logic blocks: {kept.Count} could not be removed; they stay attached (Blocking is off, so they let everything run)");
            MpLog.I.Info(LogCat.PATCH, $"friend logic blocks removed: {n} methods in {sw.ElapsedMilliseconds} ms");
        }
    }
}

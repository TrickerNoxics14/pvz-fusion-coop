using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.Level
{
    /// <summary>
    /// Every game hook of milestone 2. Task 1 (probe build): log-only postfixes that count and log each firing,
    /// so a game run shows which hooks fire and from where (research m2-level-flow.md section 9, A).
    /// </summary>
    public static class GameHooks
    {
        sealed record Hook(string Name, Type Type, string Method, Type[]? Args, bool PerFrame);

        static readonly Dictionary<string, int> _fired = new Dictionary<string, int>();
        static readonly List<string> _failed = new List<string>();
        static readonly List<string> _required = new List<string>();
        static readonly Dictionary<MethodBase, string> _names = new Dictionary<MethodBase, string>();
        const int LogFirst = 40; // per hook; later firings are only counted

        static readonly List<string> _optionalFailed = new List<string>();

        /// <summary>Hooks multiplayer depends on (behaviour and save blocks). If any failed, Host and Join are refused.</summary>
        public static IReadOnlyList<string> Required => _required;
        public static IReadOnlyList<string> Failed => _failed;
        /// <summary>Log-only probe hooks that failed: logged, never a reason to refuse a session.</summary>
        public static IReadOnlyList<string> OptionalFailed => _optionalFailed;
        public static IReadOnlyDictionary<string, int> Fired { get { lock (_fired) return new Dictionary<string, int>(_fired); } }

        /// <summary>The mod's Harmony instance (the friend logic blocks are patched and removed per session).</summary>
        public static HarmonyLib.Harmony? Harmony { get; private set; }

        /// <summary>The multiplayer hooks still to install (start-up work 2026-12-08: they took ~1.6 s before the game could
        /// show its main menu). They go in a slice per frame once the menu is up, in the same order as before; Host, Join
        /// and the lobby install whatever is left first (<see cref="FinishLater"/>). Without a session every one of them
        /// lets the game run as it would (hook review 2026-12-08), so a hook that is not in yet changes nothing.</summary>
        static FusionMP.Core.Util.StepQueue? _later;
        static readonly System.Diagnostics.Stopwatch _laterClock = System.Diagnostics.Stopwatch.StartNew();
        static int _laterFrames;
        const int LaterAfterFrames = 30;     // the menu has drawn (the probe hooks' frame-30 precedent, PlayProbe)
        const long LaterBudgetMs = 16;       // per frame; one hook takes ~12-18 ms

        /// <summary>Hooks not installed yet (0 once all are in).</summary>
        public static int HooksPending => _later?.Units ?? 0;

        /// <param name="later">Install the multiplayer hooks after the main menu shows (players); false = all now.</param>
        public static void Apply(HarmonyLib.Harmony h, bool later = false)
        {
            Harmony = h;
            List<Hook> hooks;
            try { hooks = List(); }
            catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "game hook list could not be built: " + ex); _failed.Add("(hook list)"); return; }
            // All but UIMgr.EnterGame only write a log line: players skip them, so the game opens sooner.
            if (!FusionMP.TestMode.TestCopy.Active || Environment.GetEnvironmentVariable("FUSIONMP_NOPROBE") == "1") hooks.RemoveAll(k => k.Name != "UIMgr.EnterGame");
            var post = new HarmonyMethod(typeof(GameHooks).GetMethod(nameof(Fire), BindingFlags.Static | BindingFlags.NonPublic));
            var postFrame = new HarmonyMethod(typeof(GameHooks).GetMethod(nameof(FireFrame), BindingFlags.Static | BindingFlags.NonPublic));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var k in hooks)
            {
                var m = Lookup(k.Type, k.Method, k.Args, k.Name);
                if (m != null) lock (_fired) _names[m] = k.Name;
                if (!Patches.TryPatch(h, m, k.Name + " (level probe)", null, k.PerFrame ? postFrame : post)) _optionalFailed.Add(k.Name);
            }
            long probeMs = clock.ElapsedMilliseconds;
            _probeCount = hooks.Count;
            ApplySaveBlocks(h);
            long saveMs = clock.ElapsedMilliseconds - probeMs;
            try { ApplyEarly(h, later); }
            catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "early behaviour hooks threw: " + ex); _failed.Add("(early hooks)"); }
            long earlyMs = clock.ElapsedMilliseconds - probeMs - saveMs;
            // A unit that throws skips the rest of it, as the one try around all behaviour hooks did before.
            _later = new FusionMP.Core.Util.StepQueue(() => _laterClock.ElapsedMilliseconds, (unit, ex) =>
            {
                MpLog.I.Error(LogCat.PATCH, "level " + unit + " hooks threw: " + ex);
                _failed.Add("(" + unit + " hooks)");
            });
            // The game assembly's address map first, a few types a frame: the first exclusive hook needs it (NativeCode).
            _later.Add("address map", NativeCode.MapSteps(typeof(Il2Cpp.Mouse).Assembly, 25));
            _later.Add("behaviour", BehaviourSteps(h));
            MpLog.I.Info(LogCat.PERF, $"hook timing: log-only {probeMs} ms ({hooks.Count}), save blocks {saveMs} ms, early behaviour {earlyMs} ms"
                + (later ? "; the rest once the main menu shows" : ""));
            if (!later) FinishLater("start-up");
        }

        static int _probeCount;
        static bool _allFusionsEarly;

        /// <summary>Every frame (FusionMPMod.OnUpdate): a slice of the hooks left, once the menu is up. Never while a join's
        /// own per-session patches go in (LogicBlocks): Join installs these first.</summary>
        public static void Frame()
        {
            var q = _later;
            if (q == null || q.Done) return;
            if (++_laterFrames < LaterAfterFrames || FusionMP.Mirror.LogicBlocks.Working) return;
            q.Step(LaterBudgetMs);
            if (q.Done) Installed(null);
        }

        /// <summary>Installs every hook still waiting, at once (Host, Join, the lobby, the bot). Main thread only.</summary>
        public static void FinishLater(string why)
        {
            var q = _later;
            if (q == null || q.Done) return;
            MainThread.Assert("GameHooks.FinishLater");
            long t0 = _laterClock.ElapsedMilliseconds;
            int n = q.FinishNow();
            if (why != "start-up") MpLog.I.Info(LogCat.PERF, $"hooks: {why} installed the last {n} at once in {_laterClock.ElapsedMilliseconds - t0} ms");
            if (q.Done) Installed(why);
        }

        static void Installed(string? forcedBy)
        {
            var q = _later!;
            MpLog.I.Info(LogCat.PERF, $"hooks: all in after {q.BusyMs} ms of work over {q.Slices} frame(s), {q.StepsRun} steps, longest frame {q.LongestSliceMs} ms" + (forcedBy != null ? ", finished by " + forcedBy : ""));
            MpLog.I.Info(LogCat.PATCH, $"level hooks: required {_required.Count - _failed.Count}/{_required.Count} applied"
                + (_failed.Count > 0 ? "; failed: " + string.Join(", ", _failed) : "")
                + $"; probe {_probeCount - _optionalFailed.Count}/{_probeCount}" + (_optionalFailed.Count > 0 ? " (failed: " + string.Join(", ", _optionalFailed) + ")" : ""));
        }

        static MethodBase? Lookup(Type t, string method, Type[]? args, string name)
        {
            try { return args == null ? AccessTools.Method(t, method) : AccessTools.Method(t, method, args); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); return null; }
        }

        static void Required1(HarmonyLib.Harmony h, Type t, string method, Type[]? args, string what, string? prefix, string? postfix, string? finalizer = null)
        {
            string name = t.Name + "." + method + " (" + what + ")";
            _required.Add(name);
            var m = Lookup(t, method, args, name);
            HarmonyMethod? Hm(string? n) => n == null ? null : new HarmonyMethod(typeof(GameHooks).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
            bool ok = Patches.TryPatch(h, m, name, Hm(prefix), Hm(postfix));
            if (ok && finalizer != null)
            {
                try { h.Patch(m, finalizer: Hm(finalizer)); MpLog.I.Info(LogCat.PATCH, "applied " + name + " finalizer"); }
                catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "failed " + name + " finalizer: " + ex); ok = false; }
            }
            if (!ok) _failed.Add(name);
        }

        // ---------------------------------------------------------------- level behaviour (Tasks 8 and 9)

        /// <summary>At start-up, before the menu: hooks that act without a session too (hook review 2026-12-08). All fusions
        /// is a single-player option; the other three keep Fusion+ / CustomizeLib from crashing and load its bundles fast.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplyEarly(HarmonyLib.Harmony h, bool later)
        {
            // Off (the default): it waits with the rest, and switching it on in the settings installs them (SettingsEntry).
            _allFusionsEarly = !later || Prefs.AllFusions;
            if (_allFusionsEarly) FusionMP.Play.AllFusions.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Compat.FusionPlusReload.Apply(h);
            FusionMP.Compat.CustomTabPages.Apply(h);
            FusionMP.Compat.BundleCache.Apply(h);
            FusionMP.Compat.ConsoleGuard.Apply(h);
        }

        /// <summary>The multiplayer hooks, one install per step (see <see cref="_later"/>). Order as before.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static IEnumerable<bool> BehaviourSteps(HarmonyLib.Harmony h)
        {
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterGame", null, "level enter", nameof(EnterGamePre), nameof(EnterGamePost)); yield return true;
            Required1(h, typeof(Il2Cpp.InitZombieList), "InitZombie", null, "wave list", null, nameof(InitZombiePost)); yield return true;
            Required1(h, typeof(Il2Cpp.InitBoard), "InitZombieFromList", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal)); yield return true;
            Required1(h, typeof(Il2Cpp.InitBoard._InitZombieFromList_d__31), "MoveNext", null, "shared seed: each preview zombie", nameof(PreviewStepPre), null, nameof(PreviewStepFinal)); yield return true;
            Required1(h, typeof(Il2Cpp.Board), "SetGrave", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal)); yield return true;
            Required1(h, typeof(Il2Cpp.Board), "SetFreezedPlant", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal)); yield return true;
            Required1(h, typeof(Il2Cpp.ScaryPotManager), "SetPots", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal)); yield return true;
            Required1(h, typeof(Il2Cpp.StartGameBtn), "OnMouseUp", null, "Let's Rock", nameof(LetsRockPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.InGameUI), "AddCardToBank", null, "taken plants", nameof(AddCardPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.InGameUI), "RemoveCardFromBank", null, "ready lock", nameof(RemoveCardPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterMainMenu", null, "level end", null, nameof(MainMenuPost)); yield return true;
            Required1(h, typeof(Il2Cpp.UIMgr), "BackToMenu", null, "level end", null, nameof(BackToMenuPost)); yield return true;
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterLoseMenu", null, "level end", null, nameof(LoseMenuPost)); yield return true;
            Required1(h, typeof(Il2Cpp.PrizeMgr), "Clicked", null, "level won", nameof(PrizePre), null); yield return true;
            Required1(h, typeof(Il2Cpp.PrizeMgr), "GoBack", null, "award screen", null, nameof(AwardScreenPost)); yield return true;
            // Joiner (Task 9): no own pre-select, View Lawn off while ready, and a frozen lawn after Let's Rock.
            Required1(h, typeof(Il2Cpp.InitBoard), "PreSelectCard", null, "joiner pre-select", nameof(PreSelectPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.InitBoard), "LookLawn", null, "joiner view lawn", nameof(LookLawnPre), null); yield return true;
            // A friend's replay of a burnt zombie (SetCarred) would count the host's burn in the friend's own adventure
            // missions (review 2026-12-10): skipped inside that replay only. Optional: without it the count is as before.
            foreach (var args in new[] { new[] { typeof(Il2Cpp.AdvantureLevel) }, new[] { typeof(Il2Cpp.AdvantureLevel), typeof(int) } })
            {
                const string missionName = "AdvantureMission.TryAddCount (friend burn replay)";
                var mm = Lookup(typeof(Il2Cpp.AdvantureMission), "TryAddCount", args, missionName);
                var hm = new HarmonyLib.HarmonyMethod(typeof(GameHooks).GetMethod(nameof(MissionCountPre), BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, mm, missionName, hm, null)) _optionalFailed.Add(missionName);
            }
            yield return true;
            // The opening pan's camera move is the second sync point (optional: without it only the release is synced).
            {
                const string moveName = "InitBoard.RightMoveCamera (pan move)";
                var mm = Lookup(typeof(Il2Cpp.InitBoard), "RightMoveCamera", null, moveName);
                var hm = new HarmonyLib.HarmonyMethod(typeof(GameHooks).GetMethod(nameof(RightMovePre), BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, mm, moveName, hm, null)) _optionalFailed.Add(moveName);
            }
            yield return true;
            // The host's own Zuma and Parallel Spacetime (no board): optional, friends are told "playing alone" (goal 13).
            {
                const string zName = "UIMgr.EnterZuma (host menu)", sName = "MainMenu.ToNewPvz (host menu)";
                var zm = Lookup(typeof(Il2Cpp.UIMgr), "EnterZuma", null, zName);
                var zh = new HarmonyLib.HarmonyMethod(typeof(GameHooks).GetMethod(nameof(ZumaPost), BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, zm, zName, null, zh)) _optionalFailed.Add(zName);
                var sm = Lookup(typeof(Il2Cpp.MainMenu), "ToNewPvz", null, sName);
                var sh = new HarmonyLib.HarmonyMethod(typeof(GameHooks).GetMethod(nameof(SpacetimePost), BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, sm, sName, null, sh)) _optionalFailed.Add(sName);
            }
            yield return true;
            Required1(h, typeof(Il2Cpp.Board), "Update", null, "joiner frozen", nameof(BoardFrozenPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.Mouse), "Update", null, "joiner frozen", nameof(MouseFrozenPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.InGameUI), "PauseGame", null, "joiner frozen", nameof(PauseGamePre), null); yield return true;
            Required1(h, typeof(Il2Cpp.InGameBtn), "SpeedTrigger", null, "joiner frozen", nameof(FrozenPre), null); yield return true;
            Required1(h, typeof(Il2Cpp.SlowTrigger), "TriggerSlow", null, "joiner frozen", nameof(FrozenPre), null); yield return true;
            // Stage 3a: the host's mirror capture (spawn and remove hooks).
            foreach (var step in FusionMP.Mirror.HostCapture.Steps(h, name => { _required.Add(name); _failed.Add(name); })) yield return step;
            foreach (var step in FusionMP.Mirror.HostVisuals.Steps(h, name => { _required.Add(name); _failed.Add(name); }, name => _optionalFailed.Add(name))) yield return step;
            // Effect sync: whose sound it is (a player's own clicks and menus, or the lawn's). Optional: without it the host
            // sends every level sound and friends play their own too.
            foreach (var step in FusionMP.Mirror.SoundScope.Steps(h, name => _optionalFailed.Add(name))) yield return step;
            // Stage 3b: the friend's clicks become requests. A failure here only keeps friends watching (FriendPlay.HooksOk),
            // so it is logged, not a reason to refuse a session.
            foreach (var step in FusionMP.Play.FriendPlay.Steps(h, name => _optionalFailed.Add(name))) yield return step;
            FusionMP.Play.HostBelt.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.FriendBelt.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            if (!_allFusionsEarly) { FusionMP.Play.AllFusions.Apply(h, name => _optionalFailed.Add(name)); yield return true; }
            GiftShare.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            PlantPool.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.PuzzleLine.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.VoteUi.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.ScratchUi.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.GuestPauseMenu.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            FusionMP.Play.HostPauseShare.Apply(h, name => _optionalFailed.Add(name)); yield return true;
            EndingShow.Apply(h, name => _optionalFailed.Add(name)); yield return true;
        }

        static void Guard(string where, Action a)
        {
            try { a(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, where + ": " + ex); }
        }

        static void EnterGamePre(Il2Cpp.LevelType levelType, int levelNumber) => Guard("EnterGame hook", () => { GameCalls.ForgetPreviewStream(); HostDriver.OnEnterGame((int)levelType, levelNumber); });
        static void EnterGamePost() => Guard("EnterGame post hook", () => HostDriver.OnEnteredGame());
        static void InitZombiePost() => Guard("InitZombie hook", () => { HostDriver.OnInitZombie(); JoinDriver.OnInitZombie(); });

        /// <summary>The game's opening camera move starts (and LookLawn's later ones: only the first after a held release counts, the drivers decide).</summary>
        static void RightMovePre() => Guard("camera move hook", () => { HostDriver.OnCameraMove(); JoinDriver.OnCameraMove(); });
        static bool PreSelectPre() { try { return JoinDriver.AllowPreSelectCard(); } catch { return true; } }
        static bool LookLawnPre() { try { return JoinDriver.AllowLookLawn(); } catch { return true; } }
        /// <summary>A friend's board, mouse, pause and speed stay off while frozen and while its level is being torn down (review 3a).</summary>
        static bool FrozenPre() => !(JoinDriver.Frozen || (JoinerTeardownPending && Net.Join != null));

        /// <summary>
        /// A friend's Board.Update is off while it mirrors (FrozenPre). In 4.2 that update also drives the effects' clock
        /// (Board.Update -> BoardEntity.Tick -> ParticleManager.Tick), so a friend's finished effects were never put back in the
        /// game's pool: they piled up (6 players, 30 s: 350 against the host's 4) and the looping ones ("Fire") stayed on
        /// screen (2026-12-10). The particle clock alone runs here instead, with the frame's time: ParticleManager.Tick only
        /// advances effect timers, fades, scales and releases or destroys effects (no lawn object is touched).
        /// </summary>
        static bool BoardFrozenPre()
        {
            if (FrozenPre()) return true;
            try
            {
                var pm = Il2Cpp.ParticleManager.Instance;
                // The frame time Board.Update gives BoardEntity.Tick: unscaled in a walnut Tetris level while time runs (review).
                float dt = Il2CppWalnutTetris.WalnutTetrisLevel.IsLevel && UnityEngine.Time.timeScale > 0f ? UnityEngine.Time.unscaledDeltaTime : UnityEngine.Time.deltaTime;
                if (pm != null && !JoinerTeardownPending) pm.Tick(dt);
            }
            catch (Exception ex) { if (_particleTickErrors++ < 5) MpLog.I.Warn(LogCat.STATE, "friend effects clock: " + ex.Message); }
            return false;
        }
        static int _particleTickErrors;
        static bool MissionCountPre() => !FusionMP.Mirror.FriendMirror.InBurnReplay;
        /// <summary>As <see cref="FrozenPre"/>, but a friend's pause menu may open for the host's (GuestPauseMenu).</summary>
        static bool PauseGamePre()
        {
            try
            {
                if (FusionMP.Play.GuestPauseMenu.AllowPauseGame()) return true;
                // A friend's MENU or Esc is a request to the host, never a menu of its own.
                if (FusionMP.Play.GuestPauseMenu.Guest) { FusionMP.Play.GuestPauseMenu.OnPausePressed(); return false; }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "PauseGame hook: " + ex); }
            return FrozenPre();
        }
        /// <summary>Stage 3b: a friend's mouse works in a started level where friend play is on (its lawn clicks become
        /// requests); still off before that, while frozen without friend play, and during teardown.</summary>
        static bool MouseFrozenPre() => !((JoinDriver.Frozen && !FusionMP.Play.FriendPlay.Active) || (JoinerTeardownPending && Net.Join != null));

        /// <summary>Same seed on every copy, a different salt per call so the order of the calls does not matter.</summary>
        static int? SeedFor(MethodBase m)
        {
            int? s = HostDriver.Seed ?? JoinDriver.Seed;
            if (s == null) return null;
            int salt = m.Name == "InitZombieFromList" ? 1 : m.Name == "SetGrave" ? 2 : 3;
            return unchecked(s.Value * 31 + salt);
        }

        static void PreviewStepPre() { try { GameCalls.PreviewStepBegin(SeedFor(PreviewMethod)); } catch { } }
        static readonly MethodBase PreviewMethod = AccessTools.Method(typeof(Il2Cpp.InitBoard), "InitZombieFromList");
        /// <summary>A finalizer: the game's random is given back even when the step throws.</summary>
        static Exception? PreviewStepFinal(Exception? __exception) { try { GameCalls.PreviewStepEnd(); } catch { } return __exception; }

        static void SeedPre(MethodBase __originalMethod)
            => Guard("seed hook", () => { if (__originalMethod.Name == "InitZombieFromList") GameCalls.ForgetPreviewStream(); var s = SeedFor(__originalMethod); if (s != null) { GameCalls.SeedRandom(s.Value); MpLog.I.Debug(LogCat.LEVEL, $"seeded {__originalMethod.Name} with {s}"); } });
        /// <summary>A finalizer runs even when the game's call throws, so Unity's random is always given back.</summary>
        static Exception? SeedFinal(MethodBase __originalMethod, Exception? __exception)
        {
            if (__originalMethod.Name == "InitZombieFromList") { try { GameCalls.KeepPreviewStream(); } catch { } }
            try { GameCalls.FingerprintRandom(__originalMethod.Name); } catch { }
            try { GameCalls.RestoreRandom(); } catch { }
            return __exception;
        }

        static bool LetsRockPre()
        {
            try { return Net.Host != null ? HostDriver.OnLetsRock() : Net.Join != null ? JoinDriver.OnLetsRock() : true; }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "Let's Rock hook: " + ex); return Net.Join == null; }   // a friend never starts on its own
        }

        static bool AddCardPre(Il2Cpp.CardUI card, ref bool __result)
        {
            try
            {
                if (card == null) return true;
                bool ok = Net.Host != null ? HostDriver.MayAddCard((int)card.theSeedType, card.isExtra) : Net.Join != null ? JoinDriver.MayAddCard((int)card.theSeedType, card.isExtra) : true;
                if (ok) return true;
                __result = false;
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "AddCardToBank hook: " + ex); return true; }
        }

        static bool RemoveCardPre(ref bool __result)
        {
            try
            {
                if (Net.Join == null || JoinDriver.MayRemoveCard()) return true;
                __result = false;
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "RemoveCardFromBank hook: " + ex); return true; }
        }

        static void ZumaPost() => Guard("EnterZuma hook", () => HostDriver.OnHostMenu(FusionMP.Core.Session.MenuSoloKind.Zuma));
        static void SpacetimePost() => Guard("ToNewPvz hook", () => HostDriver.OnHostMenu(FusionMP.Core.Session.MenuSoloKind.Spacetime));
        static void MainMenuPost() => Guard("EnterMainMenu hook", () => HostDriver.OnLeftLevel("EnterMainMenu", FusionMP.Core.Level.LevelEndReason.Left));
        static void BackToMenuPost() => Guard("BackToMenu hook", () => HostDriver.OnLeftLevel("BackToMenu", FusionMP.Core.Level.LevelEndReason.Left));
        static void LoseMenuPost(string reason) => Guard("EnterLoseMenu hook", () => HostDriver.OnLose(reason));
        static void AwardScreenPost(Il2Cpp.PrizeMgr __instance) => Guard("PrizeMgr.GoBack hook", () => HostDriver.OnAwardScreen(__instance != null && __instance.fake));
        static void PrizePre(Il2Cpp.PrizeMgr __instance) => Guard("PrizeMgr hook", () => HostDriver.OnPrizeClicked(__instance != null && __instance.fake));

        // ---------------------------------------------------------------- joiner save blocks (Task 7, research 5.3)

        static int _saveBlocks;
        /// <summary>Set by the joiner driver while it tears down a level, so saves stay blocked until the board is gone.</summary>
        public static bool JoinerTeardownPending { get; set; }
        public static int SaveBlocks => System.Threading.Volatile.Read(ref _saveBlocks);

        /// <summary>A joiner's game never saves during a session: nothing it does in a host's level is its own progress (stage 4 adds rewards).</summary>
        public static bool BlockJoinerSaves
        {
            get
            {
                var j = Net.Join;
                bool connected = j != null && (j.State == FusionMP.Core.Session.JoinState.Connecting || j.State == FusionMP.Core.Session.JoinState.InLobby);
                return connected || JoinerTeardownPending;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplySaveBlocks(HarmonyLib.Harmony h)
        {
            var pre = new HarmonyMethod(typeof(GameHooks).GetMethod(nameof(JoinerSaveBlock), BindingFlags.Static | BindingFlags.NonPublic));
            // Survival keeps a saved run: a friend following the host must neither load its own nor write one.
            foreach (var (t, m) in new[] { (typeof(Il2Cpp.SaveInfo), "SavePlayerData"), (typeof(Il2Cpp.PrizeMgr), "Clicked"),
                (typeof(Il2Cpp.SaveInfo), "GetSurvivalData"), (typeof(Il2Cpp.SaveMgr), "SaveBoard"), (typeof(Il2Cpp.SaveMgr), "LoadBoard"), (typeof(Il2Cpp.SaveMgr), "ClearBoard") })
            {
                string name = t.Name + "." + m + " (joiner block)";
                _required.Add(name);
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, pre)) _failed.Add(name);
            }
        }

        /// <summary>A catch-up could not be undone: nothing is saved again until the game is closed.</summary>
        public static bool AllSavesBlocked;

        /// <summary>A save of this game's player data was refused and none has gone through since.</summary>
        public static bool UnsavedChanges => FusionMP.Core.Progress.FriendLedger.Dirty;

        static bool JoinerSaveBlock(MethodBase __originalMethod)
        {
            try
            {
                if (AllSavesBlocked) { MpLog.I.Warn(LogCat.LEVEL, $"save blocked after a failed catch-up: {__originalMethod.Name}"); return false; }
                if ((CatchUpApply.Saving || FriendSave.Saving) && __originalMethod.Name == "SavePlayerData") return true;
                if (!BlockJoinerSaves || RewardApply.Saving && __originalMethod.Name == "SavePlayerData")
                {
                    if (__originalMethod.Name == "SavePlayerData") FusionMP.Core.Progress.FriendLedger.Clear();
                    return true;
                }
                if (__originalMethod.Name == "SavePlayerData") FriendSave.Capture();
                int n = System.Threading.Interlocked.Increment(ref _saveBlocks);
                MpLog.I.Warn(LogCat.LEVEL, $"joiner: blocked {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name} (#{n}) {GameCalls.Brief()}\n  "
                    + string.Join(" | ", Environment.StackTrace.Split('\n').Skip(2).Take(8).Select(s => s.Trim())));
                return false;
            }
            catch { return false; } // when in doubt during a session, do not save
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<Hook> List()
        {
            Hook H(Type t, string m, Type[]? a = null, bool frame = false, string? name = null)
                => new Hook(name ?? t.Name + "." + m, t, m, a, frame);
            return new List<Hook>
            {
                H(typeof(Il2Cpp.UIMgr), "EnterGame"),
                H(typeof(Il2Cpp.UIMgr), "EnterTravelGame", new[] { typeof(Il2Cpp.LevelType), typeof(int) }, name: "UIMgr.EnterTravelGame(type,int)"),
                H(typeof(Il2Cpp.UIMgr), "EnterTravelGame", Type.EmptyTypes, name: "UIMgr.EnterTravelGame()"),
                H(typeof(Il2Cpp.UIMgr), "EnterMainMenu"),
                H(typeof(Il2Cpp.UIMgr), "BackToMenu"),
                H(typeof(Il2Cpp.UIMgr), "EnterLoseMenu"),
                H(typeof(Il2Cpp.InitZombieList), "InitZombie"),
                H(typeof(Il2Cpp.InitBoard), "InitZombieFromList"),
                H(typeof(Il2Cpp.InitBoard), "PreSelectCard"),
                H(typeof(Il2Cpp.InitBoard), "CanSelectCard"),
                H(typeof(Il2Cpp.InitBoard), "LookLawn"),
                H(typeof(Il2Cpp.InitBoard), "PreSelect"),
                H(typeof(Il2Cpp.Board), "SetGrave"),
                H(typeof(Il2Cpp.Board), "SetFreezedPlant"),
                H(typeof(Il2Cpp.Board), "ClearTheBoard"),
                H(typeof(Il2Cpp.Board), "Die"),
                H(typeof(Il2Cpp.Board), "Update", frame: true),
                H(typeof(Il2Cpp.StartGameBtn), "OnMouseUp"),
                H(typeof(Il2Cpp.InGameUI), "AddCardToBank"),
                H(typeof(Il2Cpp.InGameUI), "RemoveCardFromBank"),
                H(typeof(Il2Cpp.InGameUI), "PauseGame"),
                H(typeof(Il2Cpp.InGameBtn), "SpeedTrigger"),
                H(typeof(Il2Cpp.SlowTrigger), "TriggerSlow"),
                H(typeof(Il2Cpp.Mouse), "Update", frame: true),
                H(typeof(Il2Cpp.PlantDataManager), "IsUnlocked", frame: true),
                H(typeof(Il2Cpp.PrizeMgr), "Clicked"),
                H(typeof(Il2Cpp.SaveInfo), "SavePlayerData"),
                H(typeof(Il2Cpp.AnimUIOver), "Die"),
            };
        }

        static string NameOf(MethodBase m)
        {
            lock (_fired) return _names.TryGetValue(m, out var n) ? n : m.DeclaringType?.Name + "." + m.Name;
        }

        static int Count(string name)
        {
            lock (_fired) { _fired.TryGetValue(name, out int n); _fired[name] = ++n; return n; }
        }

        static void Fire(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                string name = NameOf(__originalMethod);
                if (name == "UIMgr.EnterGame") GameCalls.NoteEnterGame();
                int n = Count(name);
                if (n > LogFirst) return;
                string args = __args == null || __args.Length == 0 ? "" : " args=(" + string.Join(", ", __args.Select(a => a?.ToString() ?? "null")) + ")";
                MpLog.I.Debug(LogCat.LEVEL, $"hook {name} #{n}{args} {GameCalls.Brief()}"
                    + (n <= 3 ? "\n  from: " + Environment.StackTrace.Split('\n').Skip(3).Take(6).Select(s => s.Trim()).Aggregate((a, b) => a + " | " + b) : ""));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "hook log failed: " + ex.Message); }
        }

        static void FireFrame(MethodBase __originalMethod)
        {
            try
            {
                string name = NameOf(__originalMethod);
                if (Count(name) == 1) MpLog.I.Debug(LogCat.LEVEL, $"hook {name} first firing {GameCalls.Brief()}");
            }
            catch { }
        }
    }
}

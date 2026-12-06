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

        public static void Apply(HarmonyLib.Harmony h)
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
            ApplySaveBlocks(h);
            long saveMs = clock.ElapsedMilliseconds - probeMs;
            try { ApplyBehaviour(h); }
            catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "level behaviour hooks threw: " + ex); _failed.Add("(behaviour hooks)"); }
            MpLog.I.Info(LogCat.PERF, $"hook timing: log-only {probeMs} ms ({hooks.Count}), save blocks {saveMs} ms, behaviour {clock.ElapsedMilliseconds - probeMs - saveMs} ms");
            MpLog.I.Info(LogCat.PATCH, $"level hooks: required {_required.Count - _failed.Count}/{_required.Count} applied"
                + (_failed.Count > 0 ? "; failed: " + string.Join(", ", _failed) : "")
                + $"; probe {hooks.Count - _optionalFailed.Count}/{hooks.Count}" + (_optionalFailed.Count > 0 ? " (failed: " + string.Join(", ", _optionalFailed) + ")" : ""));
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplyBehaviour(HarmonyLib.Harmony h)
        {
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterGame", null, "level enter", nameof(EnterGamePre), null);
            Required1(h, typeof(Il2Cpp.InitZombieList), "InitZombie", null, "wave list", null, nameof(InitZombiePost));
            Required1(h, typeof(Il2Cpp.InitBoard), "InitZombieFromList", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal));
            Required1(h, typeof(Il2Cpp.Board), "SetGrave", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal));
            Required1(h, typeof(Il2Cpp.Board), "SetFreezedPlant", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal));
            Required1(h, typeof(Il2Cpp.ScaryPotManager), "SetPots", null, "shared seed", nameof(SeedPre), null, nameof(SeedFinal));
            Required1(h, typeof(Il2Cpp.StartGameBtn), "OnMouseUp", null, "Let's Rock", nameof(LetsRockPre), null);
            Required1(h, typeof(Il2Cpp.InGameUI), "AddCardToBank", null, "taken plants", nameof(AddCardPre), null);
            Required1(h, typeof(Il2Cpp.InGameUI), "RemoveCardFromBank", null, "ready lock", nameof(RemoveCardPre), null);
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterMainMenu", null, "level end", null, nameof(MainMenuPost));
            Required1(h, typeof(Il2Cpp.UIMgr), "BackToMenu", null, "level end", null, nameof(BackToMenuPost));
            Required1(h, typeof(Il2Cpp.UIMgr), "EnterLoseMenu", null, "level end", null, nameof(LoseMenuPost));
            Required1(h, typeof(Il2Cpp.PrizeMgr), "Clicked", null, "level won", nameof(PrizePre), null);
            // Joiner (Task 9): no own pre-select, View Lawn off while ready, and a frozen lawn after Let's Rock.
            Required1(h, typeof(Il2Cpp.InitBoard), "PreSelectCard", null, "joiner pre-select", nameof(PreSelectPre), null);
            Required1(h, typeof(Il2Cpp.InitBoard), "LookLawn", null, "joiner view lawn", nameof(LookLawnPre), null);
            Required1(h, typeof(Il2Cpp.Board), "Update", null, "joiner frozen", nameof(FrozenPre), null);
            Required1(h, typeof(Il2Cpp.Mouse), "Update", null, "joiner frozen", nameof(MouseFrozenPre), null);
            Required1(h, typeof(Il2Cpp.InGameUI), "PauseGame", null, "joiner frozen", nameof(FrozenPre), null);
            Required1(h, typeof(Il2Cpp.InGameBtn), "SpeedTrigger", null, "joiner frozen", nameof(FrozenPre), null);
            Required1(h, typeof(Il2Cpp.SlowTrigger), "TriggerSlow", null, "joiner frozen", nameof(FrozenPre), null);
            // Stage 3a: the host's mirror capture (spawn and remove hooks).
            FusionMP.Mirror.HostCapture.Apply(h, name => { _required.Add(name); _failed.Add(name); });
            FusionMP.Mirror.HostVisuals.Apply(h, name => { _required.Add(name); _failed.Add(name); });
            // Stage 3b: the friend's clicks become requests. A failure here only keeps friends watching (FriendPlay.HooksOk),
            // so it is logged, not a reason to refuse a session.
            FusionMP.Play.FriendPlay.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Play.HostBelt.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Play.AllFusions.Apply(h, name => _optionalFailed.Add(name));
            GiftShare.Apply(h, name => _optionalFailed.Add(name));
            PlantPool.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Play.PuzzleLine.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Play.VoteUi.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Play.ScratchUi.Apply(h, name => _optionalFailed.Add(name));
            FusionMP.Compat.FusionPlusReload.Apply(h);
            FusionMP.Compat.BundleCache.Apply(h);
            FusionMP.Compat.ConsoleGuard.Apply(h);
        }

        static void Guard(string where, Action a)
        {
            try { a(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, where + ": " + ex); }
        }

        static void EnterGamePre(Il2Cpp.LevelType levelType, int levelNumber) => Guard("EnterGame hook", () => HostDriver.OnEnterGame((int)levelType, levelNumber));
        static void InitZombiePost() => Guard("InitZombie hook", () => { HostDriver.OnInitZombie(); JoinDriver.OnInitZombie(); });

        static bool PreSelectPre() { try { return JoinDriver.AllowPreSelectCard(); } catch { return true; } }
        static bool LookLawnPre() { try { return JoinDriver.AllowLookLawn(); } catch { return true; } }
        /// <summary>A friend's board, mouse, pause and speed stay off while frozen and while its level is being torn down (review 3a).</summary>
        static bool FrozenPre() => !(JoinDriver.Frozen || (JoinerTeardownPending && Net.Join != null));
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

        static void SeedPre(MethodBase __originalMethod)
            => Guard("seed hook", () => { var s = SeedFor(__originalMethod); if (s != null) { GameCalls.SeedRandom(s.Value); MpLog.I.Debug(LogCat.LEVEL, $"seeded {__originalMethod.Name} with {s}"); } });
        /// <summary>A finalizer runs even when the game's call throws, so Unity's random is always given back.</summary>
        static Exception? SeedFinal(MethodBase __originalMethod, Exception? __exception)
        {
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

        static void MainMenuPost() => Guard("EnterMainMenu hook", () => HostDriver.OnLeftLevel("EnterMainMenu", FusionMP.Core.Level.LevelEndReason.Left));
        static void BackToMenuPost() => Guard("BackToMenu hook", () => HostDriver.OnLeftLevel("BackToMenu", FusionMP.Core.Level.LevelEndReason.Left));
        static void LoseMenuPost() => Guard("EnterLoseMenu hook", () => HostDriver.OnLeftLevel("EnterLoseMenu", FusionMP.Core.Level.LevelEndReason.Lost));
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
        public static bool UnsavedChanges;

        static bool JoinerSaveBlock(MethodBase __originalMethod)
        {
            try
            {
                if (AllSavesBlocked) { MpLog.I.Warn(LogCat.LEVEL, $"save blocked after a failed catch-up: {__originalMethod.Name}"); return false; }
                if (CatchUpApply.Saving && __originalMethod.Name == "SavePlayerData") return true;
                if (!BlockJoinerSaves || RewardApply.Saving && __originalMethod.Name == "SavePlayerData")
                {
                    if (__originalMethod.Name == "SavePlayerData") UnsavedChanges = false;
                    return true;
                }
                if (__originalMethod.Name == "SavePlayerData") UnsavedChanges = true;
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

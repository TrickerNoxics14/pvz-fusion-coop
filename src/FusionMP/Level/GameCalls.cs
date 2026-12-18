using System;
using System.Collections.Generic;
using System.Reflection;
using FusionMP.Core.Logging;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Level
{
    /// <summary>Thin wrappers for every game call and read of milestone 2. Main thread only.</summary>
    public static class GameCalls
    {
        /// <summary>True while a board exists that the mod itself entered (only such a board may be torn down by the mod).</summary>
        public static bool OwnBoard { get; private set; }

        public static bool BoardAlive() => GameAPP.board != null;

        /// <summary>A game menu is up: pause menu, settings or almanac. The single game-side definition; menus own the time scale.</summary>
        public static bool MenuUp()
        {
            var s = GameAPP.theGameStatus;
            return FusionMP.Core.Play.GameMenu.IsUp(s == GameStatus.Pause, s == GameStatus.OpenOptions, s == GameStatus.Almanac);
        }

        /// <summary>At the main menu. Probe 2026-12-02: the menu reports status InGame, not OutGame; what marks it is no board and level type -1 (set by EnterMainMenu).</summary>
        public static bool AtMenu() => !BoardAlive() && (int)GameAPP.theBoardType == -1;

        static bool _entering;
        static int _ownType = -1, _ownNumber = -1;

        /// <summary>From the EnterGame hook: a level the game itself loads (restart, retry, next level, a menu button) is not the mod's board.</summary>
        public static void NoteEnterGame()
        {
            if (_entering || !OwnBoard) return;
            // Survival: the game itself enters the next round of the same level; that is still the level the mod entered.
            if (GameAPP.theBoardType == LevelType.Survival && (int)GameAPP.theBoardType == _ownType && GameAPP.theBoardLevel == _ownNumber) return;
            OwnBoard = false;
            MpLog.I.Info(LogCat.LEVEL, "the game entered a level itself; that board is not the mod's to tear down");
        }

        /// <summary>One line for hook logs.</summary>
        public static string Brief()
        {
            try { return $"status={GameAPP.theGameStatus} type={GameAPP.theBoardType} level={GameAPP.theBoardLevel} board={(BoardAlive() ? "alive" : "none")}"; }
            catch (Exception ex) { return "status=? (" + ex.GetType().Name + ")"; }
        }

        public static Dictionary<string, object?> ReadLevelInfo()
        {
            var d = new Dictionary<string, object?>
            {
                ["type"] = (int)GameAPP.theBoardType,
                ["number"] = GameAPP.theBoardLevel,
                ["status"] = GameAPP.theGameStatus.ToString(),
                ["board"] = BoardAlive(),
            };
            var b = Board.Instance;
            if (b != null)
            {
                d["cardCountLimit"] = b.cardCountLimit;
                d["sceneType"] = b.sceneType.ToString();
                d["maxWave"] = b.theMaxWave;
                d["flags"] = ReadTags(b.boardTag);
            }
            var ui = InGameUI.Instance;
            if (ui != null)
            {
                var m = ui.CardSlotManager;
                if (m != null) d["maxCardCount"] = m._maxCardCount;
                var seeds = ui.seed;
                if (seeds != null)
                {
                    int vis = 0;
                    for (int i = 0; i < seeds.Count; i++) if (seeds[i] != null && seeds[i].activeSelf) vis++;
                    d["slotObjects"] = seeds.Count;
                    d["visibleSlots"] = vis;
                }
                var cards = ui.Cards;
                if (cards != null) d["bankCards"] = cards.Count;
            }
            var ib = InitBoard.Instance;
            if (ib != null)
            {
                d["canSelectCard"] = ib.CanSelectCard();
                d["initReady"] = ib.ready;
            }
            try { d["hasLevelData"] = Il2CppGameLevel.LevelManager.TryGetLevelData(out _); } catch (Exception ex) { d["hasLevelData"] = "error: " + ex.Message; }
            try { d["hasTutor"] = UnityEngine.Object.FindObjectOfType<TutorManager>() != null; } catch (Exception ex) { d["hasTutor"] = "error: " + ex.Message; }
            d["zhouMu"] = GameAPP.advantureZhouMu;
            d["waves"] = Il2Cpp.InitZombieList.zombieList?.Count ?? -1;
            return d;
        }

        /// <summary>Every bool field of BoardTag by name.</summary>
        public static Dictionary<string, bool> ReadTags(Board.BoardTag tag)
        {
            var r = new Dictionary<string, bool>(StringComparer.Ordinal);
            object boxed = tag;
            foreach (var f in typeof(Board.BoardTag).GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (f.FieldType == typeof(bool)) r[f.Name] = (bool)f.GetValue(boxed)!;
            return r;
        }

        /// <summary>Loads a level the way the game's own buttons do. The caller has checked the game is at the menu.</summary>
        public static void EnterGame(int type, int number)
        {
            if (BoardAlive()) throw new InvalidOperationException("a board already exists");
            OwnBoard = true;
            _ownType = type; _ownNumber = number;
            _entering = true;
            try { UIMgr.EnterGame((LevelType)type, number, -1, null); }
            finally { _entering = false; }
        }

        /// <summary>Tears down a board the mod entered (classic Adventure only). Never a board the player or game made.</summary>
        public static string? TeardownOwnBoard()
        {
            if (!OwnBoard) return "not a board the mod entered";
            if (!FusionMP.Core.Level.LevelEligibility.CanTearDown((int)GameAPP.theBoardType)) return "not an Adventure, challenge, puzzle or tower defense board";
            var b = Board.Instance;
            try { if (b != null) b.ClearTheBoard(); } catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "teardown ClearTheBoard: " + ex.Message); }
            try { GameAPP.UIManager?.PopAll(); } catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "teardown PopAll: " + ex.Message); }
            try { if (b != null) b.Die(); } catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "teardown Die: " + ex.Message); }
            GameAPP.board = null;
            try { UIMgr.EnterMainMenu(); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "teardown EnterMainMenu: " + ex.Message); }
            finally { OwnBoard = false; }
            MpLog.I.Info(LogCat.LEVEL, "teardown of own board done");
            return null;
        }

        // ---------------------------------------------------------------- Task 8/9: level reads and writes

        /// <summary>The MENU button as the game runs it (a Puzzle level has its own bottom menu): music paused, the menu pushed, status Pause.</summary>
        public static void PressMenu()
        {
            try
            {
                var iz = IZBottomMenu.Instance;
                var ui = InGameUI.Instance;
                if (iz != null && iz.isActiveAndEnabled) iz.PauseGame();
                else if (ui != null) ui.PauseGame();
                else UIMgr.EnterPauseMenu();
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: pressing MENU: " + ex.Message); }
        }

        public static int NewSeed() => System.Random.Shared.Next();

        /// <summary>On the card screen and not yet started: the InitBoard exists, status Selecting, Let's Rock not pressed.</summary>
        public static bool OnCardScreen()
        {
            var ib = InitBoard.Instance;
            return ib != null && GameAPP.theGameStatus == GameStatus.Selecting && !ib.ready;
        }

        /// <summary>Every menu type in every layer of the game's menu stack (empty on any exception).</summary>
        public static int[] MenuTypesUp()
        {
            try
            {
                var res = new System.Collections.Generic.List<int>();
                var stack = GameAPP.UIManager?.menuStack;
                if (stack == null) return System.Array.Empty<int>();
                var e = stack.GetEnumerator();
                while (e.MoveNext())
                {
                    var layer = e.Current;
                    for (int i = 0; layer != null && i < layer.Count; i++)
                        if (layer[i] != null) res.Add((int)layer[i].uIType);
                }
                return res.ToArray();
            }
            catch { return System.Array.Empty<int>(); }
        }

        /// <summary>The game's screen stack holds a screen of this type (any layer).</summary>
        public static bool ScreenOpen(Il2Cpp.UIType type) => System.Array.IndexOf(MenuTypesUp(), (int)type) >= 0;

        public static bool AlmanacUp() => FusionMP.Core.Level.CardScreenMenus.AlmanacUp(MenuTypesUp());

        public static FusionMP.Core.Level.LevelFlags ReadFlags()
        {
            var b = Board.Instance;
            var tags = b != null ? ReadTags(b.boardTag) : new Dictionary<string, bool>();
            bool canSelect = false;
            try { var ib = InitBoard.Instance; canSelect = ib != null && ib.CanSelectCard(); } catch { }
            bool levelData = false, tutor = false;
            try { levelData = Il2CppGameLevel.LevelManager.TryGetLevelData(out _); } catch { }
            try { tutor = UnityEngine.Object.FindObjectOfType<TutorManager>() != null; } catch { }
            return new FusionMP.Core.Level.LevelFlags((int)GameAPP.theBoardType, canSelect, levelData, tutor, tags);
        }

        /// <summary>The wave list the game just rolled (InitZombieList), as (zombie type, row) per wave.</summary>
        public static (int Zombie, int Row)[][] ReadWaves()
        {
            var l = Il2Cpp.InitZombieList.zombieList;
            if (l == null) return Array.Empty<(int, int)[]>();
            var r = new (int, int)[l.Count][];
            for (int i = 0; i < l.Count; i++)
            {
                var w = l[i];
                int n = w == null ? 0 : w.Count;
                r[i] = new (int, int)[n];
                for (int k = 0; k < n; k++) { var z = w![k]; r[i][k] = z == null ? (-1, -1) : ((int)z.zombieType, z.row); }
            }
            return r;
        }

        /// <summary>Zombie types for the preview, in this game's enumeration order (the joiner refills in exactly this order).</summary>
        public static int[] ReadZombieTypes()
        {
            var s = Il2Cpp.InitZombieList.zombieTypeList;
            var r = new List<int>();
            if (s != null) foreach (var t in s) r.Add((int)t);
            return r.ToArray();
        }

        public static int ReadMaxWave() => Il2Cpp.InitZombieList.theMaxWave;

        /// <summary>The card-slot limit of this level, read after PreSelectCard (probe: 14 on every classic level).</summary>
        public static int ReadTotalSlots()
        {
            var m = InGameUI.Instance?.CardSlotManager;
            return m != null ? m._maxCardCount : Board.Instance?.cardCountLimit ?? 0;
        }

        /// <summary>New Game+ cards the game forces into the bank (research 2): only when advantureZhouMu > 1 and pre-select is not disabled.</summary>
        public static int[] ReadForced()
        {
            if (GameAPP.advantureZhouMu <= 1) return Array.Empty<int>();
            var cfg = GameAPP.config;
            if (cfg != null && cfg.disablePreSelectInAdv) return Array.Empty<int>();
            var l = GameAPP.randomPlantInZhouMu;
            var r = new List<int>();
            if (l != null) for (int i = 0; i < l.Count; i++) r.Add((int)l[i]);
            return r.ToArray();
        }

        public static int Difficulty() { try { return GameAPP.config?.difficulty ?? 0; } catch { return 0; } }
        public static int Round() => GameAPP.advantureZhouMu;

        /// <summary>The seed bank's cards. A Puzzle level has its own screen (InGameUI_IZ) in place of InGameUI.</summary>
        public static Il2CppSystem.Collections.Generic.List<CardUI>? BankCards()
        {
            if (GameAPP.theBoardType == LevelType.IZ)
            {
                var iz = InGameUI_IZ.Instance;
                if (iz != null) return iz.Cards;
            }
            return InGameUI.Instance?.Cards;
        }

        /// <summary>The cards in this player's seed bank, in slot order.</summary>
        public static FusionMP.Core.Level.Pick[] ReadBank()
        {
            var cards = BankCards();
            if (cards == null) return Array.Empty<FusionMP.Core.Level.Pick>();
            var r = new List<FusionMP.Core.Level.Pick>();
            for (int i = 0; i < cards.Count; i++) { var c = cards[i]; if (c != null) r.Add(new FusionMP.Core.Level.Pick(c.theSeedType, c.isExtra)); }
            return r.ToArray();
        }

        /// <summary>Every plant this save has unlocked (the game's own check).</summary>
        /// <summary>This game's Adventure progress, or null when it cannot be read.</summary>
        public static Core.Progress.AdvProgress? ReadProgress()
        {
            if (!Completion.Ready) return null;
            var d = Completion.Copy(Il2Cpp.LevelType.Advanture, Core.Progress.CatchUp.Length);
            d[0] = false;
            return new Core.Progress.AdvProgress(Il2Cpp.GameAPP.advantureZhouMu, Il2Cpp.GameAPP.advantureLevel, d);
        }

        public static int[] ReadUnlocked()
        {
            var r = new List<int>();
            foreach (PlantType p in Enum.GetValues(typeof(PlantType)))
            {
                try { if (PlantDataManager.IsUnlocked(p)) r.Add((int)p); } catch { }
            }
            return r.ToArray();
        }

        /// <summary>Limit this player's bank to their share: the slot limit the game checks, and the slot objects shown.</summary>
        public static void ApplyShare(int share)
        {
            var ui = InGameUI.Instance;
            if (ui == null) return;
            var m = ui.CardSlotManager;
            if (m != null) m._maxCardCount = share;
            var seeds = ui.seed;
            if (seeds != null) for (int i = 0; i < seeds.Count; i++) if (seeds[i] != null) seeds[i].SetActive(i < share);
            MpLog.I.Info(LogCat.LEVEL, "share applied: " + share + " slots");
        }

        /// <summary>Takes one card out of this bank through the game's own call. False if it is not there or the game refused.</summary>
        public static bool RemoveFromBank(FusionMP.Core.Level.Pick p)
        {
            var ui = InGameUI.Instance;
            var cards = ui?.Cards;
            if (cards == null) return false;
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i];
                if (c == null || c.theSeedType != p.Plant || c.isExtra != p.IsExtra) continue;
                bool ok = false;
                try { ok = ui!.RemoveCardFromBank(c, true); } catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "RemoveCardFromBank threw: " + ex.Message); }
                MpLog.I.Info(LogCat.LEVEL, $"remove card {p.Plant}{(p.IsExtra ? "x" : "")} from bank: {(ok ? "ok" : "refused by the game")}");
                return ok;
            }
            return false;
        }

        /// <summary>Puts a dealt (forced) card into this bank the way the game's own New Game+ pre-select does.</summary>
        public static bool PreSelect(int plant)
        {
            try
            {
                var c = InitBoard.Instance?.PreSelect((PlantType)plant);
                MpLog.I.Info(LogCat.LEVEL, $"dealt card {plant} " + (c != null ? "placed" : "not available in this library"));
                return c != null;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"dealt card {plant} failed: " + ex.Message); return false; }
        }

        static UnityEngine.Random.State _savedRandom;
        static bool _randomSaved;

        /// <summary>Seed Unity's random for one game call (preview zombies, graves), so every copy rolls the same; restored after.</summary>
        public static void SeedRandom(int seed)
        {
            _savedRandom = UnityEngine.Random.state; _randomSaved = true;
            UnityEngine.Random.InitState(seed);
        }

        /// <summary>Per seeded call, a number drawn from Unity's random right after the call (then thrown away by the restore).
        /// Equal on two copies = they made the same rolls from the same seed, so the preview and graves are placed the same.</summary>
        public static Dictionary<string, int> SeedChecks { get; } = new Dictionary<string, int>();

        public static void FingerprintRandom(string call)
        {
            if (!_randomSaved) return;
            int v = UnityEngine.Random.Range(0, int.MaxValue);
            SeedChecks[call] = v;
            MpLog.I.Info(LogCat.SYNC, $"seeded {call}: fingerprint {v}");
        }

        public static void RestoreRandom()
        {
            if (!_randomSaved) return;
            UnityEngine.Random.state = _savedRandom; _randomSaved = false;
        }

        // The preview zombies are placed one per frame (InitZombieFromList is async: a UniTask.Yield between zombies), so the seed
        // of the first call covers only the first zombie. The rest of the routine draws from its own stream, which carries on from
        // where the seeded call stopped: every copy places the same zombies at the same places, and the game's own random (used by
        // everything else between those frames) is untouched (2026-12-10).
        static UnityEngine.Random.State _preview, _previewGame;
        static bool _hasPreview, _inPreviewStep;

        /// <summary>Right after the seeded first call: keep the preview's stream for its later steps.</summary>
        public static void KeepPreviewStream()
        {
            if (!_randomSaved) return;
            _preview = UnityEngine.Random.state; _hasPreview = true;
        }

        public static void ForgetPreviewStream() { _hasPreview = false; _inPreviewStep = false; }

        /// <summary>A step of the preview routine: its draws come from the preview's stream. The first step starts the stream from the
        /// level's shared seed (<paramref name="seed"/>; null alone: the game's own random). The routine's own call is not always
        /// reached by its hook (the game's compiled code calls it in place), so the steps carry the seeding.</summary>
        public static void PreviewStepBegin(int? seed)
        {
            if (_randomSaved || _inPreviewStep) return;   // inside the seeded call itself: already the shared stream
            if (!_hasPreview)
            {
                if (seed == null) return;
                var own = UnityEngine.Random.state;
                UnityEngine.Random.InitState(seed.Value);
                _preview = UnityEngine.Random.state; _hasPreview = true;
                UnityEngine.Random.state = own;
                MpLog.I.Info(LogCat.SYNC, $"preview zombies: shared stream from seed {seed.Value}");
            }
            _previewGame = UnityEngine.Random.state;
            UnityEngine.Random.state = _preview;
            _inPreviewStep = true;
        }

        public static void PreviewStepEnd()
        {
            if (!_inPreviewStep) return;
            _preview = UnityEngine.Random.state;
            UnityEngine.Random.state = _previewGame;
            _inPreviewStep = false;
        }

        /// <summary>Call every frame: forgets OwnBoard once the board is gone by any route.</summary>
        public static void Frame()
        {
            if (OwnBoard && AtMenu()) OwnBoard = false;
        }
    }
}

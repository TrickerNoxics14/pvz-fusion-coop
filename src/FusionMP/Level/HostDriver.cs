using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Level
{
    /// <summary>
    /// The host's side of a level (plan Task 8). Main thread only: called from game hooks and once per frame.
    /// The rules live in HostLevel (FusionMP.Core); this class only reads the game and calls the session.
    /// </summary>
    public static class HostDriver
    {
        static bool _pending;          // EnterGame ran in a session; LevelEnter not sent yet
        static int _seed;
        static (int, int)[][] _waves = Array.Empty<(int, int)[]>();
        static int[] _types = Array.Empty<int>();
        static int _maxWave;
        static int _type, _number;
        static bool _won;
        static bool _lost;          // the host's lose screen opened in this level
        internal static bool EndScreenUp => _endScreen;
        static bool _endScreen;     // the host is on a lose or award screen: nothing may restart the game's time under it
        static string _lastBank = "";
        static int _hostShare;
        static readonly HashSet<int> _dealTried = new HashSet<int>();   // re-dealt cards tried once per level (a locked plant cannot be placed)

        /// <summary>The last refusal of Let's Rock, for the waiting line (Task 10).</summary>
        public static string? LastRefusal { get; private set; }
        /// <summary>The running level has no card pick (hammer, stage 3f): every player uses the level's own cards.</summary>
        public static bool NoPick { get; private set; }
        /// <summary>The level's cards are zombies (I, Zombie).</summary>
        public static bool ZombieCards { get; private set; }

        /// <summary>Cards lie on the lawn for anyone to take (Vasebreaker, seed rain).</summary>
        public static bool Drops { get; private set; }

        /// <summary>The level is an Adventure conveyor level: its cards are dealt from the host's belt.</summary>
        public static bool Belt { get; private set; }

        /// <summary>The seed every copy uses for this level's preview and graves (null outside a session level).</summary>
        public static int? Seed => Net.Host != null && (_pending || Net.Host.InLevel) ? _seed : (int?)null;

        static HostSession? H => Net.Host;

        // Goal 13: the host in Zuma / Parallel Spacetime (no board). Friends get the "playing alone" notice meanwhile.
        static readonly MenuSolo _menuSolo = new MenuSolo();

        /// <summary>EnterZuma / ToNewPvz ran on the host. Does nothing in or while loading a real level.</summary>
        public static void OnHostMenu(MenuSoloKind kind)
        {
            var h = H;
            if (h == null || h.InLevel || _pending || !_menuSolo.Enter(kind, h.InLevel, _pending)) return;
            MpLog.I.Info(LogCat.LEVEL, "host: left for " + kind + "; friends told");
            h.BeginSolo(kind == MenuSoloKind.Zuma ? UserText.ZumaWhy : UserText.SpacetimeWhy);
        }

        static void MenuSoloFrame(HostSession h)
        {
            if (!_menuSolo.Active) return;
            if (h.Level != null || _pending) { _menuSolo.Reset(); return; }
            bool there = _menuSolo.Kind == MenuSoloKind.Zuma
                ? GameCalls.ScreenOpen(Il2Cpp.UIType.ZumaUI)
                : UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "NewPVZ" || Il2CppNewPVZ.Board.Instance != null;
            if (_menuSolo.Frame(there))
            {
                MpLog.I.Info(LogCat.LEVEL, "host: back from " + _menuSolo.Kind + "; friends return to the lobby");
                h.EndLevel(LevelEndReason.Left);
            }
        }

        public static void OnEnterGame(int type, int number)
        {
            MainThread.Assert("HostDriver.OnEnterGame");
            ReleaseHold("a new level"); _moveArmed = false; ReleaseMove("a new level");
            var h = H; if (h == null) return;
            _menuSolo.Reset();   // a real level ends any Zuma / Spacetime solo below (h.InLevel); MenuSoloFrame must not touch it later
            if (h.InLevel)
            {
                // Restart, retry, next level, or any other new level: the old one is over for everyone.
                h.EndLevel(EndingRules.Reason(_won, _lost, LevelEndReason.Left));
            }
            _lost = false; _endScreen = false;
            GameCalls.SeedChecks.Clear(); _dealTried.Clear();
            FusionMP.Play.PuzzleLine.Reset();   // before the new level draws its own
            Drops = false;
            _won = false; _moneyAtStart = Il2Cpp.GameAPP.theMoneyCount; _pending = true; _sawCardScreen = false; _noScreenSince = 0f; _seed = GameCalls.NewSeed(); _type = type; _number = number;
            _waves = Array.Empty<(int, int)[]>(); _types = Array.Empty<int>(); _maxWave = 0; _lastBank = ""; LastRefusal = null;
            MpLog.I.Info(LogCat.LEVEL, $"host: entering type={type} number={number} seed={_seed}");
        }

        // ---------------------------------------------------------------- the opening camera pan (2026-12-10)
        // Right after EnterGame the host's time stands still (the game's pan code runs on scaled time). The level is offered to the
        // friends at once; when every copy is built the host names one moment on its clock and everyone lets go together.

        static bool _hold, _holdSent;
        static float _holdSince, _holdScale = 1f;
        static bool _grace; static float _graceSince;
        static LevelFlags? _earlyLook;     // what the early offer was decided from; checked again at the card screen / InGame
        static Action? _afterCardScreen;   // what Begin does to the host's own cards, once its card screen exists
        const float HoldWatchdogS = 15f;
        static readonly bool _panOff = Environment.GetEnvironmentVariable("FUSIONMP_NOPAN") == "1";

        public static bool Holding => _hold;
        /// <summary>The opening pan or the camera move holds this copy's time at zero (a pause on top of it would end it early).</summary>
        internal static bool HoldsTime => _hold || _moveHold;

        /// <summary>From the EnterGame hook, after the game built the level (its pan has started on a frozen clock).</summary>
        public static void OnEnteredGame()
        {
            MainThread.Assert("HostDriver.OnEnteredGame");
            var h = H;
            if (h == null || !_pending || _hold || _panOff || !LevelEligibility.PanSync(_type, _number) || h.JoinOrder.Count == 0) return;
            _hold = true; _holdSent = false; _holdSince = UnityEngine.Time.unscaledTime;
            _holdScale = UnityEngine.Time.timeScale > 0f ? UnityEngine.Time.timeScale : 1f;
            UnityEngine.Time.timeScale = 0f;
            FusionMP.TestMode.IntroProbe.PanHold();
            MpLog.I.Info(LogCat.LEVEL, $"host: opening pan held for {h.JoinOrder.Count} friend(s) (time {_holdScale})");
        }

        static void ReleaseHold(string why)
        {
            if (!_hold) return;
            _hold = false; _holdSent = false;
            _moveArmed = why == "the host's moment";   // the first camera move after this release is the second sync point
            if (!Paused()) UnityEngine.Time.timeScale = FusionMP.TestMode.IntroProbe.Scale(_holdScale);   // a pause menu keeps its own scale
            _grace = true; _graceSince = UnityEngine.Time.unscaledTime;
            FusionMP.TestMode.IntroProbe.Mark("pan_release");
            MpLog.I.Info(LogCat.LEVEL, $"host: opening pan released ({why}), time back to {_holdScale}");
        }

        /// <summary>The host's pan runs on its own for a moment: friends still finishing their own intro are not waited for yet
        /// (the pause for latecomers would freeze this pan while theirs runs).</summary>
        static bool PanGrace
        {
            get
            {
                if (!_grace) return false;
                bool over = UnityEngine.Time.unscaledTime - _graceSince > 12f || !GameCalls.BoardAlive() || Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame;
                if (over) _grace = false;
                return !over;
            }
        }

        /// <summary>Any game menu is up: pause, settings, almanac.</summary>
        static bool Paused() => GameCalls.MenuUp();

        // ---------------------------------------------------------------- the camera's own move (second sync point, protocol 22)
        // The game waits a different time per copy before the camera starts to move (InitBoard.StartInit). The first RightMoveCamera
        // after the release stands still here (time 0: the pan's timer is scaled), the friends are told one moment 350 ms ahead,
        // and every copy lets the camera go then.

        static bool _moveArmed, _moveHold;
        static float _moveSince, _moveScale = 1f;
        static uint _moveTick;
        const float MoveWatchdogS = 2f;

        public static bool MoveHolding => _moveHold;

        /// <summary>From the RightMoveCamera hook (before the game's code runs).</summary>
        public static void OnCameraMove()
        {
            if (!_moveArmed) return;
            _moveArmed = false;   // only the first call after the release counts (LookLawn's later ones never)
            var h = H;
            if (h == null || _hold || _moveHold || Paused() || !GameCalls.BoardAlive()) return;
            uint tick = h.SendPanMove();
            if (tick == 0) return;   // alone, or the level was not held: the camera goes now
            _moveHold = true; _moveTick = tick; _moveSince = UnityEngine.Time.unscaledTime;
            _moveScale = UnityEngine.Time.timeScale > 0f ? UnityEngine.Time.timeScale : 1f;
            UnityEngine.Time.timeScale = 0f;
            FusionMP.TestMode.IntroProbe.PanMoveHold();
            MpLog.I.Info(LogCat.LEVEL, $"host: opening pan camera held until host tick {tick}");
        }

        static void ReleaseMove(string why)
        {
            if (!_moveHold) return;
            _moveHold = false;
            if (!Paused()) UnityEngine.Time.timeScale = _moveScale;   // a pause menu keeps its own scale
            FusionMP.TestMode.IntroProbe.PanMoveRelease();
            MpLog.I.Info(LogCat.LEVEL, $"host: opening pan camera let go ({why}), time back to {_moveScale}");
        }

        /// <summary>True while the camera stays held this frame (the rest of the frame waits).</summary>
        static bool MoveFrame(HostSession h)
        {
            if (!Paused()) UnityEngine.Time.timeScale = 0f;
            if (GameCalls.AtMenu() || !GameCalls.BoardAlive() || !h.InLevel) { ReleaseMove("the level is gone"); return false; }
            if (UnityEngine.Time.unscaledTime - _moveSince > MoveWatchdogS) { MpLog.I.Warn(LogCat.LEVEL, "host: the camera was held too long; going on"); ReleaseMove("watchdog"); return false; }
            if (EndingTiming.PanDue(h.HostMs, _moveTick)) { ReleaseMove("the host's moment"); return false; }
            return true;
        }

        /// <summary>True while the host stays held this frame (the rest of the frame waits).</summary>
        static bool HoldFrame(HostSession h)
        {
            if (!Paused()) UnityEngine.Time.timeScale = 0f;   // the game may have touched it; an open pause menu owns the scale
            float held = UnityEngine.Time.unscaledTime - _holdSince;
            if (GameCalls.AtMenu() || !h.InLevel && _holdSent) { ReleaseHold("the level is gone"); return false; }
            if (!_holdSent)
            {
                if (!GameCalls.BoardAlive() || Il2Cpp.InitBoard.Instance == null)
                {
                    if (held > 2f) { ReleaseHold("no board to read"); return false; }
                    return true;
                }
                var early = GameCalls.ReadFlags();
                switch (LevelEligibility.EarlyRead(early, GameCalls.ReadTotalSlots(), LevelEligibility.Proven(_type, _number, out _)))
                {
                    case EarlyReading.Wait:
                        if (held > 2f) { ReleaseHold("no board to read"); return false; }
                        return true;
                    case EarlyReading.Release:
                        ReleaseHold("not a card level by the flags; as before"); return false;
                }
                // The level is offered now, from what the board says right after EnterGame; one that would be solo goes the old way.
                if (!Begin(h, cardScreen: early.CanSelectCard, early: true)) { ReleaseHold("not shared early; as before"); return false; }
                _earlyLook = early;
                _holdSent = true;
                h.BeginPanHold();
                return true;
            }
            if (h.PanReleased)
            {
                if (EndingTiming.PanDue(h.HostMs, h.PanTick)) { ReleaseHold("the host's moment"); return false; }
                return true;
            }
            if (held > HoldWatchdogS) { MpLog.I.Warn(LogCat.LEVEL, "host: the pan was held too long; going on"); ReleaseHold("watchdog"); return false; }
            return true;
        }

        public static void OnInitZombie()
        {
            if (H == null || !_pending) return;
            _waves = GameCalls.ReadWaves(); _types = GameCalls.ReadZombieTypes(); _maxWave = GameCalls.ReadMaxWave();
            MpLog.I.Info(LogCat.LEVEL, $"host: zombie list captured: {_waves.Length} waves, {_types.Length} types, max wave {_maxWave}");
        }

        /// <summary>Let's Rock on the host. False = the game must not start yet.</summary>
        public static bool OnLetsRock()
        {
            MainThread.Assert("HostDriver.OnLetsRock");
            var h = H;
            if (h == null || h.Level == null || h.LevelStarted) return true;
            var v = h.TryStart();
            LastRefusal = v.Start ? null : v.Refusal;
            if (!v.Start) { MpLog.I.Info(LogCat.LEVEL, "host: Let's Rock held: " + v.Refusal); return false; }
            FusionMP.TestMode.IntroProbe.Mark("lets_rock");
            return true;
        }

        /// <summary>The host may not take a plant a teammate holds.</summary>
        public static bool MayAddCard(int plant, bool extra)
        {
            var h = H;
            if (h?.Level == null || h.LevelStarted) return true;
            var s = h.Level.State();
            // A card dealt to me is mine even when a teammate was dealt the same one (Plant Gacha).
            if (!extra && s.Players.Any(p => p.Id == 0 && p.Forced.Contains(plant))) return true;
            bool taken = s.Players.Any(p => p.Id != 0 && (p.Picks.Any(x => x.Plant == plant && x.IsExtra == extra) || !extra && p.Forced.Contains(plant)));
            if (taken) MpLog.I.Info(LogCat.INPUT, $"host: card {plant} refused, a teammate holds it");
            return !taken;
        }

        public static void OnPrizeClicked(bool fake)
        {
            if (H == null || !H.InLevel) return;
            _won = true;
            // Friends are rewarded at the trophy itself, so one who leaves during the result screen still has it.
            if (!fake && (_type == 0 || _type == 1 || _type == 2 || _type == 3 || _type == LevelEligibility.TowerType)) H.LevelWon(Il2Cpp.GameAPP.theMoneyCount - _moneyAtStart);
        }

        static long _moneyAtStart;

        /// <summary>The host's lose screen opened (UIMgr.EnterLoseMenu). In a started shared level it stays open: friends get the
        /// game's lose screen too, and the level ends when the host leaves it (Main Menu, Retry), as the game does alone.</summary>
        public static void OnLose(string reason)
        {
            var h = H; if (h == null || (!h.InLevel && !_pending)) return;
            FusionMP.TestMode.IntroProbe.Mark("lose_screen");
            if (_won || !EndingRules.LoseKeepsLevelOpen(h.InLevel && h.Level != null, h.LevelStarted)) { OnLeftLevel("EnterLoseMenu", LevelEndReason.Lost); return; }
            _lost = true; _endScreen = true;
            MpLog.I.Info(LogCat.LEVEL, "host: lose screen (" + reason + "); friends get it, the level ends when the host leaves it");
            h.Lose(reason ?? "");
        }

        /// <summary>The host's "Level Complete" screen opened (PrizeMgr.GoBack ran). Friends get theirs, with these numbers.</summary>
        public static void OnAwardScreen(bool fake)
        {
            var h = H; if (h == null || !h.InLevel || h.Level == null || !h.LevelStarted || fake) return;
            if (UnityEngine.Object.FindObjectOfType<Il2Cpp.LevelResultMenu>() == null) { MpLog.I.Info(LogCat.LEVEL, "host: no award screen opened (the game went on); friends get none"); return; }
            FusionMP.TestMode.IntroProbe.Mark("award_screen");
            _endScreen = true;
            var n = EndingShow.ReadStats();
            MpLog.I.Info(LogCat.LEVEL, "host: award screen; friends get it" + (n == null ? " without numbers" : ""));
            h.ResultScreen(n ?? new long[ResultStats.Count]);
        }

        public static void OnLeftLevel(string route, LevelEndReason reason)
        {
            var h = H; if (h == null || (!h.InLevel && !_pending)) return;
            _menuSolo.Reset();
            MpLog.I.Info(LogCat.LEVEL, "host: level left by " + route);
            _pending = false; _endScreen = false; _afterCardScreen = null; _earlyLook = null;
            ReleaseHold("level left"); _moveArmed = false; ReleaseMove("level left");
            h.EndLevel(EndingRules.Reason(_won, _lost, reason));
        }

        public static void Frame()
        {
            var h = H;
            if (h == null) { _menuSolo.Reset(); _pending = false; ReleaseHold("session gone"); _moveArmed = false; ReleaseMove("session gone"); return; }
            MainThread.Assert("HostDriver.Frame");
            // Friends who are behind compare themselves with this (catch up or borrow); only while friends bring their own plants.
            if (UnityEngine.Time.unscaledTime >= _nextProgress)
            {
                _nextProgress = UnityEngine.Time.unscaledTime + 1f;
                h.SetProgress(Prefs.FriendsOwnPlants ? GameCalls.ReadProgress() : null);
            }

            while (h.Left.Count > 0)
            {
                string who = h.Left.Dequeue();
                if (GameCalls.BoardAlive()) LevelUi.ShowNotice(UserText.PlayerLeft(who), 4f);   // in the lobby the player list already shows it
            }
            MenuSoloFrame(h);

            if (_hold && HoldFrame(h)) return;
            if (_moveHold && MoveFrame(h)) return;

            // Travel Survival opens the next round's card screen on the same board, with no EnterGame: a new round.
            if (!_pending && h.Level != null && h.LevelStarted && _type == 3 && GameCalls.OnCardScreen()
                && GameCalls.ReadFlags().BoardTags.TryGetValue("isTravel", out bool travel) && travel)
            {
                MpLog.I.Info(LogCat.LEVEL, $"host: next Travel round of {_type}-{_number}");
                h.EndLevel(LevelEndReason.Finished);
                long moneyFromFirstRound = _moneyAtStart;
                OnEnterGame(_type, _number);
                _moneyAtStart = moneyFromFirstRound;   // the trophy pays friends for every round, not only the last
                OnInitZombie();
            }

            if (_pending && LevelEligibility.HostPicks(_type, _number))
            {
                // The host picks alone; friends are called in once the level runs with the chosen cards.
                if (GameCalls.OnCardScreen())
                {
                    if (!_sawCardScreen) h.BeginSolo(UserText.PickingWhy);   // friends are told why they wait
                    _sawCardScreen = true;
                }
                else if (_sawCardScreen && GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame && GameCalls.ReadBank().Length > 0)
                    Begin(h, cardScreen: false);
                else if (!_sawCardScreen && GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame)
                {
                    // Running with no card screen (the status shows InGame for a moment before one): play alone, and say so.
                    if (_noScreenSince == 0f) _noScreenSince = UnityEngine.Time.unscaledTime;
                    else if (UnityEngine.Time.unscaledTime - _noScreenSince > 8f)
                    {
                        // A tower level (9) that starts without a card screen shares its running level (with the host's cards, if it has any).
                        if (_type == LevelEligibility.TowerType)
                        {
                            MpLog.I.Info(LogCat.LEVEL, "host: tower level started without a card screen; sharing it with the host's cards");
                            Begin(h, cardScreen: false);
                        }
                        else { _pending = false; MpLog.I.Warn(LogCat.LEVEL, "host: no card screen on a host-picks level"); h.BeginSolo("no card pick"); }
                    }
                }
                else if (GameCalls.AtMenu()) { _pending = false; MpLog.I.Info(LogCat.LEVEL, "host: level load abandoned"); }
                return;
            }
            if (_pending)
            {
                if (GameCalls.OnCardScreen()) Begin(h, cardScreen: true);
                else if (GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame) Begin(h, cardScreen: false); // started by itself (conveyor)
                else if (GameCalls.AtMenu()) { _pending = false; MpLog.I.Info(LogCat.LEVEL, "host: level load abandoned"); }
                return;
            }

            // The early offer was read right after EnterGame: look again once the level shows itself, and if the answer differs, play alone.
            if (_earlyLook != null && h.Level != null && (GameCalls.OnCardScreen() || GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame))
            {
                var first = _earlyLook; _earlyLook = null;
                if (!LevelEligibility.EarlyLookAgrees(first, GameCalls.ReadFlags()))
                {
                    MpLog.I.Warn(LogCat.LEVEL, "host: the early look at the level was wrong; ending the offer, playing alone");
                    _afterCardScreen = null; Belt = false; NoPick = false; ZombieCards = false;
                    h.EndLevel(LevelEndReason.Finished);
                    h.BeginSolo("level looked different");
                    return;
                }
            }

            if (h.Level != null && !h.LevelStarted && GameCalls.OnCardScreen())
            {
                if (_afterCardScreen != null) { var run = _afterCardScreen; _afterCardScreen = null; run(); }
                // Someone left or failed to load: the host's share and dealt cards may have changed (driver review 2026-12-02).
                var me = h.Level.State().Players.FirstOrDefault(p => p.Id == 0);
                if (me != null)
                {
                    if (me.Share != _hostShare) { _hostShare = me.Share; GameCalls.ApplyShare(_hostShare); }
                    var have = GameCalls.ReadBank();
                    foreach (int plant in me.Forced)
                        if (!have.Any(x => x.Plant == plant && !x.IsExtra) && _dealTried.Add(plant)) GameCalls.PreSelect(plant);
                }
                var bank = GameCalls.ReadBank();
                string key = string.Join(",", bank.Select(p => p.Plant + (p.IsExtra ? "x" : "")));
                if (key != _lastBank) { _lastBank = key; h.SetHostPicks(bank); }
            }

            PauseWhileWaiting(h);

            // Safety net for exits the hooks miss: in a level, but the board is gone and we are at the menu.
            if (h.InLevel && !_menuSolo.Active && GameCalls.AtMenu()) OnLeftLevel("board gone (frame check)", LevelEndReason.Left);
        }

        static float? _timeScaleBefore;

        /// <summary>Stage 3e: while the host waits for a dropped or joining player, the game stands still (design 5).</summary>
        static void PauseWhileWaiting(HostSession h)
        {
            // Not under an end screen: the game's time is stopped there already, and starting it again would run the lawn behind it.
            var waiting = h.Level != null && h.LevelStarted && GameCalls.BoardAlive() && !_endScreen && !_hold && !PanGrace ? h.WaitingFor : Array.Empty<string>();
            // One rule set (WaitHold, unit-tested): never write the time scale while a game menu is up, never save a menu's 0 as "the old scale".
            var act = FusionMP.Core.Play.WaitHold.Step(waiting.Count > 0, _timeScaleBefore != null, GameCalls.MenuUp(), _endScreen);
            switch (act)
            {
                case FusionMP.Core.Play.WaitAction.Begin:
                    _timeScaleBefore = UnityEngine.Time.timeScale > 0f ? UnityEngine.Time.timeScale : 1f;
                    MpLog.I.Info(LogCat.LEVEL, "host: paused, waiting for " + string.Join(", ", waiting));
                    UnityEngine.Time.timeScale = 0f;
                    ShowWaitingStrip(h, waiting);
                    break;
                case FusionMP.Core.Play.WaitAction.Hold:
                    UnityEngine.Time.timeScale = 0f;
                    ShowWaitingStrip(h, waiting);
                    break;
                case FusionMP.Core.Play.WaitAction.Nothing:
                    if (waiting.Count > 0) ShowWaitingStrip(h, waiting);   // a menu owns the time: the strip stays, no time write
                    break;
                case FusionMP.Core.Play.WaitAction.Defer:
                    LevelUi.HideWaiting();   // nobody is waited for any more; the saved scale is kept until the menu closes
                    break;
                case FusionMP.Core.Play.WaitAction.Restore:
                    UnityEngine.Time.timeScale = _timeScaleBefore!.Value;
                    _timeScaleBefore = null;
                    LevelUi.HideWaiting();
                    MpLog.I.Info(LogCat.LEVEL, "host: running again");
                    break;
                case FusionMP.Core.Play.WaitAction.Drop:
                    // Under an end screen the game owns the time (0 there): the saved scale is dropped, not restored.
                    _timeScaleBefore = null;
                    LevelUi.HideWaiting();
                    MpLog.I.Info(LogCat.LEVEL, "host: end screen; wait dropped, time left to the game");
                    break;
            }
        }

        static void ShowWaitingStrip(HostSession h, IReadOnlyList<string> waiting) =>
            LevelUi.ShowWaiting(UserText.WaitingFor(string.Join(", ", waiting)), () => { MpLog.I.Info(LogCat.LEVEL, "ui: continue without them"); h.ContinueWithout(); });

        /// <summary>Setting off (the default): friends pick from everything the host has unlocked. On: from their own.</summary>
        static int[] FriendPool() => Prefs.FriendsOwnPlants ? Array.Empty<int>() : GameCalls.ReadUnlocked();
        static int[] HostPlants() => Prefs.FriendsOwnPlants ? GameCalls.ReadUnlocked() : Array.Empty<int>();
        static float _nextProgress;

        static bool _sawCardScreen;
        static float _noScreenSince;

        /// <param name="early">Called while the pan is held, before the card screen exists: the level is offered with PanHold, a level that
        /// would be solo is left alone (false, and the old flow decides later), and what touches the host's own cards waits for its card screen.</param>
        static bool Begin(HostSession h, bool cardScreen, bool early = false)
        {
            _pending = false;
            var flags = GameCalls.ReadFlags();
            bool noPick = LevelEligibility.NoCardPick(flags);
            string? why = cardScreen || noPick ? LevelEligibility.WhyNot(flags) : "no card pick";
            if (LevelEligibility.TravelStaysSolo(_type, _number)) why = "isTravel";
            // 4.2 modes whose lawn is not mirrored yet.
            if (Il2Cpp.HoverGardenManager.IsLevel || Il2Cpp.TravelRogueManager.IsLevel) why = "new 4.2 mode";
            if (LevelEligibility.Proven(_type, _number, out bool provenNoPick)) { why = null; noPick = provenNoPick; }
            NoPick = noPick && why == null;
            ZombieCards = NoPick && LevelEligibility.ZombieCards(flags);
            Belt = NoPick && LevelEligibility.IsConveyor(flags);
            // Seed packets lying on the lawn are listed to friends on every shared level (owner 2026-12-05): not only
            // Vasebreaker and seed rain drop them.
            Drops = why == null;
            MpLog.I.Info(LogCat.LEVEL, $"host: level {_type}-{_number} flags tutor={flags.HasTutor} levelData={flags.HasLevelData} canSelect={flags.CanSelectCard}"
                + " true tags: " + string.Join(",", flags.BoardTags.Where(kv => kv.Value).Select(kv => kv.Key)));
            if (why == null && Belt && !FusionMP.Play.HostBelt.HooksOk) why = "isConvey";   // the belt cannot be dealt: alone, as before
            if (why == null && LevelEligibility.ScratchCards(_type, _number) && !FusionMP.Play.ScratchUi.HooksOk) why = "isScratch";   // the card cannot be shared: alone
            if (why != null)
            {
                Belt = false;
                if (early) { _pending = true; MpLog.I.Info(LogCat.LEVEL, "host: early look at the level says solo (" + why + "); the pan is not held"); return false; }
                h.BeginSolo(why); return true;
            }
            if (NoPick)
            {
                int slots = Math.Max(1, Math.Min(GameCalls.ReadTotalSlots(), LevelCaps.MaxSlots));
                var w = _waves.Length <= LevelCaps.MaxWaves ? _waves : _waves.Take(LevelCaps.MaxWaves).ToArray();
                h.BeginStartedLevel(seq => new LevelEnter(seq, _type, _number, _seed, _maxWave, w, _types.Take(LevelCaps.MaxZombieTypes).ToArray(), (byte)slots,
                    new[] { ((byte)0, (byte)slots) },
                    LevelEligibility.HostPicks(_type, _number) ? GameCalls.ReadBank().Select(p => ((byte)0, p.Plant)).ToArray() : Array.Empty<(byte, int)>(), GameCalls.Difficulty(), GameCalls.Round()) { Pool = FriendPool(), HostPlants = HostPlants(), PanHold = early });
                return true;
            }

            var order = new List<byte> { 0 }; order.AddRange(h.JoinOrder);
            int total = Math.Min(GameCalls.ReadTotalSlots(), LevelCaps.MaxSlots);
            var shares = SlotSplit.Shares(total, order);
            // A challenge's own cards (e.g. 162) are in the host's bank already: they are dealt like New Game+ cards.
            var forced = _type == 1 ? GameCalls.ReadBank().Where(p => !p.IsExtra).Select(p => p.Plant).ToArray() : GameCalls.ReadForced();
            bool gacha = LevelEligibility.IsPlantGacha(flags);
            if (gacha) forced = new[] { LevelEligibility.GiftPlant };
            var (dealt, dropped) = SlotSplit.Deal(forced, order, shares);
            if (dropped.Count > 0) MpLog.I.Warn(LogCat.LEVEL, "host: forced cards with no room: " + string.Join(",", dropped));
            var forcedInOrder = new List<(byte, int)>();
            foreach (int card in forced)
                foreach (var kv in dealt)
                    if (kv.Value.Contains(card) && !forcedInOrder.Contains((kv.Key, card))) { forcedInOrder.Add((kv.Key, card)); break; }

            if (gacha) { forcedInOrder.Clear(); forcedInOrder.AddRange(LevelEligibility.GachaCards(order)); }

            var waves = _waves.Length <= LevelCaps.MaxWaves ? _waves : _waves.Take(LevelCaps.MaxWaves).ToArray();
            h.BeginLevel(seq => new LevelEnter(seq, _type, _number, _seed, _maxWave, waves, _types.Take(LevelCaps.MaxZombieTypes).ToArray(), (byte)total,
                order.Select(id => (id, (byte)shares[id])).ToArray(), forcedInOrder.ToArray(), GameCalls.Difficulty(), GameCalls.Round()) { Pool = FriendPool(), HostPlants = HostPlants(), PanHold = early });

            void TakeHostCards()
            {
                _hostShare = shares[0];
                GameCalls.ApplyShare(_hostShare);
                // The host's game put every forced card in its own bank; those dealt to others come out again.
                foreach (var (id, plant) in forcedInOrder)
                    if (!gacha && id != 0 && !GameCalls.RemoveFromBank(new Pick(plant, false)))
                        MpLog.I.Warn(LogCat.LEVEL, $"host: forced card {plant} is dealt to player {id} but could not be taken out of the host's bank");
            }
            if (early) _afterCardScreen = TakeHostCards; else TakeHostCards();
            return true;
        }
    }
}

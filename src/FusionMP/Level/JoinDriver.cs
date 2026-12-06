using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.Ui;
using UnityEngine;

namespace FusionMP.Level
{
    /// <summary>
    /// A friend's side of the host's level (plan Task 9). Main thread only: hooks and once per frame.
    /// Never simulates the level: after Let's Rock the friend's lawn is frozen until the host's level ends (owner choice 6).
    /// </summary>
    public static class JoinDriver
    {
        enum S { Idle, Loading, Picking, StartWaiting, Starting, AwaitStart, Frozen, Solo, TearingDown }

        const float LoadTimeoutS = 60f, StartTimeoutS = 15f;
        static object? _session;      // a new session starts from level 0 again (driver review 2026-12-02)
        static float _phaseAt;

        static S _s = S.Idle;
        static uint _seq;             // the level this driver is acting on
        static int _lastChanges = -1;
        static bool _ready;
        static string _lastSent = "";
        static string _lastStateKey = "";
        static string _waitingShown = "";
        static string? _endMessage;
        static float _startWaitLogged;

        /// <summary>Set while the driver calls the game's own Let's Rock or EnterGame, so the hooks let it through.</summary>
        public static bool Bypass { get; private set; }

        /// <summary>The friend's lawn after Let's Rock: no sun, no waves, no clicks, no pause or speed.</summary>
        // A level without a card pick runs at once on this copy: it is frozen from then on, before the host says start.
        public static bool Frozen => _s == S.Frozen || _s == S.AwaitStart;

        /// <summary>The level's shared seed while this friend loads or plays it (preview zombies, graves).</summary>
        public static int? Seed { get; private set; }

        /// <summary>The level's cards are zombies (I, Zombie, Puzzle).</summary>
        public static bool ZombieCards => _s != S.Idle && J?.Level.Enter?.LevelType is 1 or 2 && Core.Level.LevelEligibility.ZombieCards(GameCalls.ReadFlags());

        public static bool InCardPick => _s == S.Picking || _s == S.StartWaiting;
        public static bool IsReady => _ready;

        static JoinSession? J => Net.Join;

        static byte MyId => J?.MyId ?? 255;

        static string HostName()
        {
            var j = J;
            var p = j?.Players.FirstOrDefault(x => x.Id == 0);
            return p?.Name ?? UserText.TheHost;
        }

        // ---------------------------------------------------------------- hooks

        /// <summary>Joiner: replace the game's own rolled wave list with the host's, before the preview is built.</summary>
        public static void OnInitZombie()
        {
            if (_s != S.Loading) return;
            var e = J?.Level.Enter;
            if (e == null || e.LevelSeq != _seq) return;
            try
            {
                var list = Il2Cpp.InitZombieList.zombieList;
                list.Clear();
                foreach (var wave in e.Waves)
                {
                    var w = new Il2CppSystem.Collections.Generic.List<Il2Cpp.ZombieSpawnData>();
                    foreach (var (z, row) in wave) { var d = new Il2Cpp.ZombieSpawnData((Il2Cpp.ZombieType)z); d.row = row; w.Add(d); }
                    list.Add(w);
                }
                var types = Il2Cpp.InitZombieList.zombieTypeList;
                types.Clear();
                foreach (int t in e.ZombieTypes) types.Add((Il2Cpp.ZombieType)t);   // host's order: the preview enumerates this set
                Il2Cpp.InitZombieList.theMaxWave = e.MaxWave;
                var b = Il2Cpp.Board.Instance; if (b != null) b.theMaxWave = e.MaxWave;
                MpLog.I.Info(LogCat.LEVEL, $"joiner: wave list replaced with the host's ({e.Waves.Length} waves, {e.ZombieTypes.Length} types, max {e.MaxWave})");
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "joiner: replacing the wave list failed: " + ex); }
        }

        /// <summary>Joiner: the game's own New Game+ pre-select is skipped; the host's dealt cards are applied instead.</summary>
        public static bool AllowPreSelectCard() => _s != S.Loading || J?.Level.Enter?.LevelType is 1 or 2;   // challenges: the level's own cards

        /// <summary>Joiner's Let's Rock is Ready / Cancel. False = do not run the game's start.</summary>
        public static bool OnLetsRock()
        {
            if (Bypass) return true;
            if (!InCardPick) return J == null;   // in a session but not picking (frozen, loading): never start on our own
            if (HostPicked(J?.Level.Enter)) return false;   // the host's cards: nothing to ready or cancel
            _ready = !_ready;
            MpLog.I.Info(LogCat.INPUT, "joiner: " + (_ready ? "ready" : "not ready"));
            SendBank(force: true);
            return false;
        }

        /// <summary>Joiner may not take a teammate's plant, nor change cards while ready.</summary>
        public static bool MayAddCard(int plant, bool extra)
        {
            if (!InCardPick) return true;
            if (!Bypass && HostPicked(J?.Level.Enter)) return false;
            if (_ready) { MpLog.I.Info(LogCat.INPUT, $"joiner: card {plant} refused while ready"); return false; }
            if (Bypass) return true;   // the driver placing a dealt card
            var s = J?.Level.State;
            if (!extra && s != null && s.Players.Any(p => p.Id == MyId && p.Forced.Contains(plant))) return true;
            bool taken = s != null && s.Players.Any(p => p.Id != MyId && (p.Picks.Any(x => x.Plant == plant && x.IsExtra == extra) || !extra && p.Forced.Contains(plant)));
            if (taken) MpLog.I.Info(LogCat.INPUT, $"joiner: card {plant} refused, a teammate holds it");
            return !taken;
        }

        /// <summary>While ready a friend's cards are locked: no removing either (only the driver's own reconcile may).</summary>
        public static bool MayRemoveCard()
        {
            if (Bypass || !InCardPick || !_ready && !HostPicked(J?.Level.Enter)) return true;
            MpLog.I.Info(LogCat.INPUT, "joiner: card removal refused while ready");
            return false;
        }

        /// <summary>View Lawn is off while ready, so Let's Rock from the host can never land on the lawn view (research risk 4).</summary>
        public static bool AllowLookLawn() => !(InCardPick && _ready) && !Frozen;

        // ---------------------------------------------------------------- frame

        /// <summary>With friends bringing their own plants: a friend behind the host uses the host's (or both).</summary>
        static int[] FriendPlants(int[] host)
        {
            var standing = CatchUpAsk.Standing(Net.Join?.HostProgress);
            MpLog.I.Info(LogCat.LEVEL, $"joiner: standing {standing} (host sent {host.Length} plants)");
            return Core.Progress.PlantChoice.Pool(standing, GameCalls.ReadUnlocked(), host);
        }

        public static void Frame()
        {
            var j = J;
            // The host's plant list holds only inside its level, however that level was left (review 2026-12-04).
            if (j == null || _s == S.Idle || _s == S.Solo) PlantPool.Clear();
            if (j == null)
            {
                if (_s != S.Idle && _s != S.TearingDown) { MpLog.I.Info(LogCat.LEVEL, "joiner: session gone; tearing down"); BeginTeardown(null); }
                if (_s == S.TearingDown) FinishTeardown();
                return;
            }
            RewardApply.Take(j);
            GiftShare.Take(j);
            MainThread.Assert("JoinDriver.Frame");
            if (!ReferenceEquals(j, _session)) { _session = j; _seq = 0; _lastChanges = -1; }
            if (_s == S.TearingDown)
            {
                if (j.State == JoinState.Lost) _endMessage = UserText.HostLost;
                FinishTeardown();
                return;
            }

            if (j.State == JoinState.Lost || j.State == JoinState.Refused)
            {
                if (_s != S.Idle) BeginTeardown(UserText.HostLost);
                return;
            }

            var lv = j.Level;
            // A level waits until this game is ready to mirror one (the patching right after the first join).
            if (_s is S.Idle or S.Solo && lv.Enter != null && !FusionMP.Mirror.LogicBlocks.Applied) return;
            if (lv.Changes != _lastChanges)
            {
                _lastChanges = lv.Changes;
                OnLevelChanged(j, lv);
                if (_s == S.TearingDown) return;
            }

            switch (_s)
            {
                case S.Loading:
                    if (Time.unscaledTime - _phaseAt > LoadTimeoutS)
                    {
                        MpLog.I.Error(LogCat.LEVEL, "joiner: the level did not reach the card screen within " + LoadTimeoutS + " s (" + GameCalls.Brief() + ")");
                        j.SendLoaded(false, "load timed out", Array.Empty<int>());
                        BeginTeardown(UserText.LevelOver);
                    }
                    else if (HostPicked(lv.Enter))
                    {
                        if (GameCalls.OnCardScreen()) TakeHostCards(j, lv.Enter!);
                    }
                    else if (lv.Enter != null && lv.Enter.LevelType == 1 && GameCalls.BoardAlive() && (Core.Level.LevelEligibility.IsVasebreaker(GameCalls.ReadFlags()) || Core.Level.LevelEligibility.Is2048(GameCalls.ReadFlags())))
                    {
                        // Vasebreaker and 2048 have no cards at all; Vasebreaker passes through the card screen's status for a moment.
                        if (Il2Cpp.GameAPP.theGameStatus != Il2Cpp.GameStatus.InGame) break;
                        _s = S.AwaitStart;
                        MpLog.I.Info(LogCat.LEVEL, "joiner: level without cards; frozen, waiting for the host's start");
                        j.SendLoaded(true, "", GameCalls.ReadUnlocked());
                        j.SendPicks(Array.Empty<Core.Level.Pick>(), true);
                    }
                    else if (Core.Level.LevelEligibility.Trial && GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame
                        && !GameCalls.ReadFlags().CanSelectCard)
                    {
                        _s = S.AwaitStart;
                        MpLog.I.Info(LogCat.LEVEL, "joiner: TRIAL level without a card pick; frozen, waiting for the host's start");
                        j.SendLoaded(true, "", GameCalls.ReadUnlocked());
                        j.SendPicks(Array.Empty<Core.Level.Pick>(), true);
                    }
                    else if (GameCalls.OnCardScreen()) OnCardScreen(j, lv);
                    else if (lv.Enter != null && lv.Enter.LevelType is 1 or 2 && GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame
                        && GameCalls.ReadBank().Count() > 0 && !Core.Level.LevelEligibility.IsPlainChallenge(GameCalls.ReadFlags())
                        && !Core.Level.LevelEligibility.IsConveyor(GameCalls.ReadFlags()))   // the level puts its cards in the bank a moment after starting
                    {
                        // Hammer (3f): no card pick, the level is already running here: freeze now and tell the host.
                        _s = S.AwaitStart;
                        MpLog.I.Info(LogCat.LEVEL, "joiner: level without a card pick; frozen, waiting for the host's start");
                        j.SendLoaded(true, "", GameCalls.ReadUnlocked());
                        j.SendPicks(Array.Empty<Core.Level.Pick>(), true);
                    }
                    else if (lv.Enter != null && lv.Enter.LevelType is 0 or 1 && GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame
                        && Core.Level.LevelEligibility.IsConveyor(GameCalls.ReadFlags()))
                    {
                        if (Il2Cpp.ConveyManager.Instance == null) break;   // the belt comes a moment after the start
                        _s = S.AwaitStart;
                        MpLog.I.Info(LogCat.LEVEL, "joiner: conveyor level; frozen, waiting for the host's start");
                        j.SendLoaded(true, "", GameCalls.ReadUnlocked());
                        j.SendPicks(Array.Empty<Core.Level.Pick>(), true);
                    }
                    else if (GameCalls.BoardAlive() && Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame && lv.Enter?.LevelType is not (1 or 2))
                    {
                        MpLog.I.Warn(LogCat.LEVEL, "joiner: level started by itself without a card screen; leaving it");
                        j.SendLoaded(false, "no card screen", Array.Empty<int>());
                        BeginTeardown(null);
                    }
                    break;
                case S.Picking:
                    if (!GameCalls.BoardAlive()) { BoardLost(); break; }
                    SendBank(force: false);
                    break;
                case S.StartWaiting:
                    if (!GameCalls.BoardAlive()) { BoardLost(); break; }
                    TryStartNow();
                    break;
                case S.Starting:
                    if (!GameCalls.BoardAlive()) { BoardLost(); break; }
                    // Blessings and Curses opens its difficulty menu the moment the level starts, and that menu pauses the
                    // game: the vote takes its place here, so the friend's own copy of it is dropped.
                    bool choiceUp = Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.Pause && j.Level.Enter is { } en
                        && FusionMP.Core.Level.LevelEligibility.ChoiceVotes(en.LevelType, en.LevelNumber) && FusionMP.Play.VoteUi.DropChoiceMenu();
                    if (choiceUp || Il2Cpp.GameAPP.theGameStatus == Il2Cpp.GameStatus.InGame)
                    {
                        _s = S.Frozen;
                        MpLog.I.Info(LogCat.LEVEL, "joiner: level running; lawn frozen, mirroring the host");
                        FusionMP.Mirror.FriendMirror.Begin();
                        LevelUi.ShowFrozen(FusionMP.Play.FriendPlay.HooksOk ? UserText.PlayingOn(HostName()) : UserText.HostWatching(HostName()));
                    }
                    else if (Time.unscaledTime - _phaseAt > StartTimeoutS)
                    {
                        MpLog.I.Error(LogCat.LEVEL, "joiner: the level did not start within " + StartTimeoutS + " s (" + GameCalls.Brief() + ")");
                        BeginTeardown(UserText.LevelOver);
                    }
                    break;
                case S.AwaitStart:
                    if (!GameCalls.BoardAlive()) BoardLost();
                    break;
                case S.Frozen:
                    if (!GameCalls.BoardAlive()) BoardLost();
                    break;
            }
        }

        static void OnLevelChanged(JoinSession j, JoinLevel lv)
        {
            if (lv.Ended != null)
            {
                RewardApply.Take(j);   // sent before the end: apply while this level's board is still here
                var r = lv.Ended.Value;
                MpLog.I.Info(LogCat.LEVEL, "joiner: level " + lv.Seq + " ended: " + r);
                lv.Clear();
                if (_s == S.Solo) { _s = S.Idle; LobbyScreen.SetMessage(null); return; }
                if (_s != S.Idle) BeginTeardown(r == LevelEndReason.StartedWithoutYou ? UserText.StartedWithoutYou : RewardApply.Given ? UserText.LevelRewarded : UserText.LevelOver);
                RewardApply.Given = false;
                return;
            }
            if (lv.Phase == JoinPhase.Solo && lv.Seq != _seq)
            {
                if (_s != S.Idle) { BeginTeardown(null); return; }
                _seq = lv.Seq; _s = S.Solo;
                LobbyScreen.OpenWithMessage(UserText.SoloNotice(HostName(), lv.SoloWhy));
                return;
            }
            if (lv.Enter != null && lv.Seq != _seq)
            {
                if (_s != S.Idle && _s != S.Solo)
                {
                    // A new level (restart, retry, next) while we still show the old one: tear down first, load on a later frame.
                    MpLog.I.Info(LogCat.LEVEL, "joiner: new level " + lv.Seq + " while in " + _seq + "; tearing down first");
                    BeginTeardown(null, keepLevel: true);
                    return;
                }
                StartLoad(j, lv.Enter);
                return;
            }
            if (lv.Phase == JoinPhase.Started && _s == S.AwaitStart && lv.Seq == _seq)
            {
                _s = S.Frozen;
                MpLog.I.Info(LogCat.LEVEL, "joiner: in the running level; mirroring the host");
                FusionMP.Mirror.FriendMirror.Begin();
                LevelUi.ShowFrozen(FusionMP.Play.FriendPlay.HooksOk ? UserText.PlayingOn(HostName()) : UserText.HostWatching(HostName()));
                return;
            }
            if (lv.Phase == JoinPhase.Started && InCardPick && lv.Seq == _seq)
            {
                _s = S.StartWaiting;
                TryStartNow();
                return;
            }
            if (lv.State != null && lv.Seq == _seq && InCardPick && !HostPicked(lv.Enter)) Reconcile(lv.State);
            // Stage 3h: in the running level the host's waiting line ("Waiting for Dave...") shows in the friend's strip.
            if (lv.State != null && lv.Seq == _seq && _s == S.Frozen && lv.State.Waiting != _waitingShown)
            {
                _waitingShown = lv.State.Waiting;
                LevelUi.ShowPlayText(_waitingShown, _waitingShown.Length > 0 ? 3600f : 0f);
            }
        }

        static void StartLoad(JoinSession j, Core.Net.LevelEnter e)
        {
            _seq = e.LevelSeq;
            if (GameCalls.BoardAlive() && !GameCalls.OwnBoard)
            {
                MpLog.I.Warn(LogCat.LEVEL, "joiner: a board of my own is open; cannot follow the host");
                j.SendLoaded(false, "busy in another level", Array.Empty<int>());
                return;
            }
            if (!GameCalls.AtMenu())
            {
                j.SendLoaded(false, "not at the main menu", Array.Empty<int>());
                return;
            }
            _ready = false; _lastSent = ""; _lastStateKey = ""; _waitingShown = ""; _endMessage = null;
            GameCalls.SeedChecks.Clear();
            Seed = unchecked(e.Seed);
            _s = S.Loading; _phaseAt = Time.unscaledTime;
            if (LobbyScreen.IsOpen) LobbyScreen.Close();
            MpLog.I.Info(LogCat.LEVEL, $"joiner: following the host into {e.LevelType}-{e.LevelNumber} (level {e.LevelSeq})");
            try
            {
                CatchUpAsk.LevelStarting();
                PlantPool.Clear();       // so this game's own unlocks are read below
                PlantPool.Set(e.Pool.Length > 0 ? e.Pool : FriendPlants(e.HostPlants));   // before the level builds its card list
                Bypass = true;
                GameCalls.EnterGame(e.LevelType, e.LevelNumber);
            }
            catch (Exception ex)
            {
                MpLog.I.Error(LogCat.ERROR, "joiner: EnterGame failed: " + ex);
                j.SendLoaded(false, "the level failed to load", Array.Empty<int>());
                _s = S.Idle; Seed = null;
                PlantPool.Clear();
                LobbyScreen.OpenWithMessage(UserText.LevelOver);
            }
            finally { Bypass = false; }
        }

        static void OnCardScreen(JoinSession j, JoinLevel lv)
        {
            var e = lv.Enter!;
            int share = e.Shares.FirstOrDefault(s => s.Id == MyId).Share;
            GameCalls.ApplyShare(share);
            // A challenge puts its own cards in every bank; only the ones the host dealt to me stay.
            if (e.LevelType == 1 && Core.Level.LevelEligibility.IsPlainChallenge(GameCalls.ReadFlags()))
            {
                var mine = e.Forced.Where(f => f.Id == MyId).Select(f => f.Plant).ToHashSet();
                try
                {
                    Bypass = true;
                    foreach (var p in GameCalls.ReadBank()) if (!mine.Contains(p.Plant)) GameCalls.RemoveFromBank(p);
                }
                finally { Bypass = false; }
            }
            var ib = Il2Cpp.InitBoard.Instance;
            var have = GameCalls.ReadBank().Select(p => p.Plant).ToHashSet();
            foreach (var (id, plant) in e.Forced.Where(f => f.Id == MyId && !have.Contains(f.Plant)))
            {
                try { var c = ib?.PreSelect((Il2Cpp.PlantType)plant); MpLog.I.Info(LogCat.LEVEL, $"joiner: forced card {plant} " + (c != null ? "placed" : "not available in my library")); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"joiner: forced card {plant} failed: " + ex.Message); }
            }
            _s = S.Picking;
            j.SendLoaded(true, "", GameCalls.ReadUnlocked());
            SendBank(force: true);
        }

        static bool HostPicked(Core.Net.LevelEnter? e) => e != null && Core.Level.LevelEligibility.HostPicks(e.LevelType, e.LevelNumber);

        static float _cardsTakenAt;

        /// <summary>The Gods levels: this copy's card screen gets the host's cards, in the host's order, then starts.</summary>
        static void TakeHostCards(JoinSession j, Core.Net.LevelEnter e)
        {
            var ib = Il2Cpp.InitBoard.Instance;
            // As many slots as the host's, and only the host's cards: upgrades are matched by place in the bank.
            if (e.Shares.Length > 0) GameCalls.ApplyShare(e.Shares[0].Share);
            try
            {
                Bypass = true;
                foreach (var p in GameCalls.ReadBank()) GameCalls.RemoveFromBank(p);
            }
            finally { Bypass = false; }
            foreach (var (id, plant) in e.Forced)
            {
                if (GameCalls.ReadBank().Any(p => p.Plant == plant)) continue;
                try { var c = ib?.PreSelect((Il2Cpp.PlantType)plant); MpLog.I.Info(LogCat.LEVEL, $"joiner: host card {plant} " + (c != null ? "placed" : "not available in my library")); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"joiner: host card {plant} failed: " + ex.Message); }
            }
            _cardsTakenAt = Time.unscaledTime;
            _s = S.Picking;
            _ready = true;
            j.SendLoaded(true, "", GameCalls.ReadUnlocked());
            j.SendPicks(Array.Empty<Core.Level.Pick>(), true);
        }

        static void SendBank(bool force)
        {
            var j = J; if (j == null || HostPicked(j.Level.Enter)) return;
            var bank = GameCalls.ReadBank();
            var e = j.Level.Enter;
            var forced = e == null ? Array.Empty<int>() : e.Forced.Where(f => f.Id == MyId).Select(f => f.Plant).ToArray();
            var picks = bank.Where(p => !(forced.Contains(p.Plant) && !p.IsExtra)).ToArray();   // dealt cards are counted by the host already
            string key = string.Join(",", picks.Select(p => p.Plant + (p.IsExtra ? "x" : ""))) + "|" + _ready;
            if (!force && key == _lastSent) return;
            _lastSent = key;
            j.SendPicks(picks, _ready);
        }

        /// <summary>A card a teammate holds (the host gave it to them first) comes out of my bank.</summary>
        static void Reconcile(Core.Net.PickState s)
        {
            string key = Core.Level.PickSync.StateKey(s, MyId);
            if (key == _lastStateKey) return;
            _lastStateKey = key;
            var me = s.Players.FirstOrDefault(p => p.Id == MyId);
            ushort rev = J?.PicksRev ?? 0;
            if (me != null && me.Ready != _ready && !Core.Level.PickSync.AdoptHostReady(rev, me))
                MpLog.I.Info(LogCat.LEVEL, $"joiner: host state says ready={me.Ready} for my message {me.Rev} (last sent {rev}); kept ready={_ready}");
            else if (me != null && me.Ready != _ready)
            {
                MpLog.I.Info(LogCat.LEVEL, "joiner: host says ready=" + me.Ready + " (shares changed)");
                _ready = me.Ready;
            }
            var others = s.Players.Where(p => p.Id != MyId).SelectMany(p => p.Picks.Select(x => (x.Plant, x.IsExtra)).Concat(p.Forced.Select(f => (f, false)))).ToHashSet();
            try
            {
                Bypass = true;   // the friend's own ready lock does not stop the host's verdict
                foreach (var p in GameCalls.ReadBank())
                    if (others.Contains((p.Plant, p.IsExtra)) && !(me != null && !p.IsExtra && me.Forced.Contains(p.Plant))) GameCalls.RemoveFromBank(p);
                // A dealt card can move to me when a player leaves the card pick: place it.
                if (me != null)
                {
                    var have = GameCalls.ReadBank().Where(p => !p.IsExtra).Select(p => p.Plant).ToHashSet();
                    foreach (int plant in me.Forced)
                        if (!have.Contains(plant)) GameCalls.PreSelect(plant);
                }
            }
            finally { Bypass = false; }
            if (me != null)
            {
                var ui = Il2Cpp.InGameUI.Instance;
                if (ui?.CardSlotManager != null && ui.CardSlotManager._maxCardCount != me.Share) GameCalls.ApplyShare(me.Share);
            }
        }

        static void TryStartNow()
        {
            if (HostPicked(J?.Level.Enter) && Time.unscaledTime - _cardsTakenAt < 1.5f) return;   // the cards are still flying to the bank
            if (!GameCalls.OnCardScreen())
            {
                if (Time.unscaledTime - _startWaitLogged > 2f) { _startWaitLogged = Time.unscaledTime; MpLog.I.Info(LogCat.LEVEL, "joiner: start deferred: not on card screen (" + GameCalls.Brief() + ")"); }
                return;
            }
            var go = GameObject.Find("CanvasUp/InGameUI(Clone)/Bottom/SeedLibrary/StartGameButton");
            var btn = go != null ? go.GetComponent<Il2Cpp.StartGameBtn>() : null;
            if (btn == null) { MpLog.I.Error(LogCat.ERROR, "joiner: Let's Rock button not found; cannot start"); return; }
            MpLog.I.Info(LogCat.LEVEL, "joiner: starting with the host");
            try { Bypass = true; btn.OnMouseUp(); }
            catch (Exception ex)
            {
                Bypass = false;
                MpLog.I.Error(LogCat.ERROR, "joiner: Let's Rock failed: " + ex);
                BeginTeardown(UserText.LevelOver);
                return;
            }
            finally { Bypass = false; }
            _s = S.Starting; _phaseAt = Time.unscaledTime;   // frozen once the level runs (plan Task 9 step 4)
        }

        static void BoardLost()
        {
            FusionMP.Mirror.FriendMirror.End();
            FusionMP.Mirror.FriendMirror.Release();   // the board is already gone
            MpLog.I.Info(LogCat.LEVEL, "joiner: my level was closed from inside the game; leaving the session");
            _s = S.Idle; Seed = null;
            PlantPool.Clear();
            LevelUi.HideAll();
            Net.Leave();
        }

        static bool _keepLevel;

        static void BeginTeardown(string? message, bool keepLevel = false)
        {
            FusionMP.Mirror.FriendMirror.End();
            _endMessage = message; _keepLevel = keepLevel;
            FusionMP.Mirror.TrophyShow.Reset();
            GameHooks.JoinerTeardownPending = true;
            LevelUi.HideAll();
            _s = S.TearingDown;
            if (GameCalls.BoardAlive())
            {
                // The game's own board clear may call Die and the like: a mirror call, so the friend guards let it run.
                string? err;
                FusionMP.Mirror.LogicBlocks.MirrorCall = true;
                try { err = GameCalls.TeardownOwnBoard(); }
                finally { FusionMP.Mirror.LogicBlocks.MirrorCall = false; }
                if (err != null) MpLog.I.Warn(LogCat.LEVEL, "joiner: teardown: " + err);
            }
        }

        static void FinishTeardown()
        {
            PlantPool.Clear();
            if (GameCalls.BoardAlive())
            {
                if (GameCalls.OwnBoard) return;   // still going away
                // A board the mod did not create must never be torn down (research 5.2): leave the session instead of waiting forever.
                MpLog.I.Warn(LogCat.LEVEL, "joiner: a board that is not the mod's is open; leaving the session");
                GameHooks.JoinerTeardownPending = false;
                _s = S.Idle; Seed = null; _ready = false;
                Net.Leave();
                return;
            }
            GameHooks.JoinerTeardownPending = false;
            Seed = null; _ready = false;
            // The board is gone: the lawn classes may run again, and blocks left from a session that ended mid-level go.
            FusionMP.Mirror.FriendMirror.Release();
            var j = J;
            if (_keepLevel && j != null && j.State == JoinState.InLobby && j.Level.Enter != null)
            {
                _s = S.Idle; _keepLevel = false;
                MpLog.I.Info(LogCat.LEVEL, "joiner: teardown done; loading the host's new level");
                StartLoad(j, j.Level.Enter);
                return;
            }
            // _seq stays the level just left: a newer level that arrived during the teardown still differs from it and loads
            // next frame (the ended level was cleared, so nothing reloads). Final self-review 2026-12-02.
            _s = S.Idle; _keepLevel = false;
            _lastChanges = -1;   // re-read the level state on the next frame
            if (j != null && (j.State == JoinState.InLobby || _endMessage != null)) LobbyScreen.OpenWithMessage(_endMessage ?? UserText.LevelOver);
            else if (_endMessage != null) LobbyScreen.OpenWithMessage(_endMessage);
            MpLog.I.Info(LogCat.LEVEL, "joiner: teardown done; back in the lobby");
        }
    }
}

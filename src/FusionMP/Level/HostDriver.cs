using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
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

        public static void OnEnterGame(int type, int number)
        {
            MainThread.Assert("HostDriver.OnEnterGame");
            var h = H; if (h == null) return;
            if (h.InLevel)
            {
                // Restart, retry, next level, or any other new level: the old one is over for everyone.
                h.EndLevel(_won ? LevelEndReason.Finished : LevelEndReason.Left);
            }
            GameCalls.SeedChecks.Clear(); _dealTried.Clear();
            FusionMP.Play.PuzzleLine.Reset();   // before the new level draws its own
            Drops = false;
            _won = false; _moneyAtStart = Il2Cpp.GameAPP.theMoneyCount; _pending = true; _sawCardScreen = false; _noScreenSince = 0f; _seed = GameCalls.NewSeed(); _type = type; _number = number;
            _waves = Array.Empty<(int, int)[]>(); _types = Array.Empty<int>(); _maxWave = 0; _lastBank = ""; LastRefusal = null;
            MpLog.I.Info(LogCat.LEVEL, $"host: entering type={type} number={number} seed={_seed}");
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
            if (!fake && (_type == 0 || _type == 1 || _type == 2 || _type == 3)) H.LevelWon(Il2Cpp.GameAPP.theMoneyCount - _moneyAtStart);
        }

        static long _moneyAtStart;

        public static void OnLeftLevel(string route, LevelEndReason reason)
        {
            var h = H; if (h == null || (!h.InLevel && !_pending)) return;
            MpLog.I.Info(LogCat.LEVEL, "host: level left by " + route);
            _pending = false;
            h.EndLevel(_won ? LevelEndReason.Finished : reason);
        }

        public static void Frame()
        {
            var h = H;
            if (h == null) { _pending = false; return; }
            MainThread.Assert("HostDriver.Frame");
            // Friends who are behind compare themselves with this (catch up or borrow); only while friends bring their own plants.
            if (UnityEngine.Time.unscaledTime >= _nextProgress)
            {
                _nextProgress = UnityEngine.Time.unscaledTime + 1f;
                h.SetProgress(Prefs.FriendsOwnPlants ? GameCalls.ReadProgress() : null);
            }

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
                    else if (UnityEngine.Time.unscaledTime - _noScreenSince > 8f) { _pending = false; MpLog.I.Warn(LogCat.LEVEL, "host: no card screen on a host-picks level"); h.BeginSolo("no card pick"); }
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

            if (h.Level != null && !h.LevelStarted && GameCalls.OnCardScreen())
            {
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
            if (h.InLevel && GameCalls.AtMenu()) OnLeftLevel("board gone (frame check)", LevelEndReason.Left);
        }

        static float? _timeScaleBefore;

        /// <summary>Stage 3e: while the host waits for a dropped or joining player, the game stands still (design 5).</summary>
        static void PauseWhileWaiting(HostSession h)
        {
            var waiting = h.Level != null && h.LevelStarted && GameCalls.BoardAlive() ? h.WaitingFor : Array.Empty<string>();
            if (waiting.Count > 0)
            {
                if (_timeScaleBefore == null)
                {
                    _timeScaleBefore = UnityEngine.Time.timeScale > 0f ? UnityEngine.Time.timeScale : 1f;
                    MpLog.I.Info(LogCat.LEVEL, "host: paused, waiting for " + string.Join(", ", waiting));
                }
                UnityEngine.Time.timeScale = 0f;
                LevelUi.ShowWaiting(UserText.WaitingFor(string.Join(", ", waiting)), () => { MpLog.I.Info(LogCat.LEVEL, "ui: continue without them"); h.ContinueWithout(); });
            }
            else if (_timeScaleBefore != null)
            {
                UnityEngine.Time.timeScale = _timeScaleBefore.Value;
                _timeScaleBefore = null;
                LevelUi.HideWaiting();
                MpLog.I.Info(LogCat.LEVEL, "host: running again");
            }
        }

        /// <summary>Setting off (the default): friends pick from everything the host has unlocked. On: from their own.</summary>
        static int[] FriendPool() => Prefs.FriendsOwnPlants ? Array.Empty<int>() : GameCalls.ReadUnlocked();
        static int[] HostPlants() => Prefs.FriendsOwnPlants ? GameCalls.ReadUnlocked() : Array.Empty<int>();
        static float _nextProgress;

        static bool _sawCardScreen;
        static float _noScreenSince;

        static void Begin(HostSession h, bool cardScreen)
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
            if (why != null) { Belt = false; h.BeginSolo(why); return; }
            if (NoPick)
            {
                int slots = Math.Max(1, Math.Min(GameCalls.ReadTotalSlots(), LevelCaps.MaxSlots));
                var w = _waves.Length <= LevelCaps.MaxWaves ? _waves : _waves.Take(LevelCaps.MaxWaves).ToArray();
                h.BeginStartedLevel(seq => new LevelEnter(seq, _type, _number, _seed, _maxWave, w, _types.Take(LevelCaps.MaxZombieTypes).ToArray(), (byte)slots,
                    new[] { ((byte)0, (byte)slots) },
                    LevelEligibility.HostPicks(_type, _number) ? GameCalls.ReadBank().Select(p => ((byte)0, p.Plant)).ToArray() : Array.Empty<(byte, int)>(), GameCalls.Difficulty(), GameCalls.Round()) { Pool = FriendPool(), HostPlants = HostPlants() });
                return;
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
                order.Select(id => (id, (byte)shares[id])).ToArray(), forcedInOrder.ToArray(), GameCalls.Difficulty(), GameCalls.Round()) { Pool = FriendPool(), HostPlants = HostPlants() });

            _hostShare = shares[0];
            GameCalls.ApplyShare(_hostShare);
            // The host's game put every forced card in its own bank; those dealt to others come out again.
            foreach (var (id, plant) in forcedInOrder)
                if (!gacha && id != 0 && !GameCalls.RemoveFromBank(new Pick(plant, false)))
                    MpLog.I.Warn(LogCat.LEVEL, $"host: forced card {plant} is dealt to player {id} but could not be taken out of the host's bank");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Ui;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Travel Survival: everyone votes on the modifier cards (design approved 2026-12-05). Friends see the game's own
    /// card screen filled with the host's cards; a dot in each player's colour beside a card shows who picked it. The host's click on a card is the host's vote, not a pick; when
    /// the vote ends the host's game takes the winner itself. Main thread.
    /// </summary>
    public static class VoteUi
    {
        // ---------------------------------------------------------------- host

        static ModifierVote? _vote;
        static TravelBuffMenu? _menu;
        static List<TravelBuffOptionButton> _cards = new List<TravelBuffOptionButton>();
        static string[] _options = Array.Empty<string>();
        static string _key = "", _done = "";
        static ushort _voteId;
        static float _next;
        static bool _applying, _skipless;
        const long ShowMs = 2000;
        static long _decideAt;
        static string _sent = "";
        static readonly System.Random Dice = new System.Random();

        // The Rush shop: the same vote, one purchase (or closing) at a time. Friends see the same shop screen.
        const string CloseShop = "Close the shop";
        const string Sep = "\u001f";

        // By hand: Unity's own colour-to-text helpers are stripped from this game.
        static string Hex(Color colour)
        {
            Color32 c = colour;
            return $"{c.r:X2}{c.g:X2}{c.b:X2}{c.a:X2}";
        }

        /// <summary>A slot's or card's labels, the longest (its description) first, the others in their own order.</summary>
        static List<TMP_Text> Labels(GameObject g)
        {
            var all = g.GetComponentsInChildren<TMP_Text>(true).Where(t => t != null).ToList();
            var main = all.OrderByDescending(t => (t.text ?? "").Length).FirstOrDefault();
            if (main != null) { all.Remove(main); all.Insert(0, main); }
            return all;
        }

        static GameObject? CloseButton(TravelStore store)
        {
            var label = store.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t.text == "Close" || t.text == "\u5173\u95ed");
            return label != null ? label.transform.parent.gameObject : null;
        }

        static bool _loggedClose;

        /// <summary>Once: what the shop's Close button is made of (so its click is known to reach the vote).</summary>
        static void LogCloseButton(TravelStore store)
        {
            if (_loggedClose) return;
            _loggedClose = true;
            var b = CloseButton(store);
            MpLog.I.Info(LogCat.LEVEL, "shop vote: close button " + (b == null ? "not found" : b.name + " ["
                + string.Join(",", b.GetComponents<Component>().Select(c => c.GetIl2CppType().Name)) + "]"));
        }
        static TravelStore? _store;
        static List<TravelStoreWindow> _windows = new List<TravelStoreWindow>();

        static bool Buyable(int option) => option >= _windows.Count || _windows[option] != null && !_windows[option].sold && _windows[option].canBuy;

        static bool BuyPre(TravelStoreWindow window)
        {
            if (Net.Join != null)
            {
                int mine = _ownWindows.FindIndex(w => w != null && w.Pointer == window.Pointer);
                if (mine >= 0) Choose(mine);
                return false;   // a friend never buys: a click is a vote
            }
            if (_vote == null || _applying || _store == null) return true;
            int i = _windows.FindIndex(w => w != null && w.Pointer == window.Pointer);
            if (i >= 0 && Buyable(i)) { _vote.Cast(ModifierVote.HostId, i); MpLog.I.Info(LogCat.INPUT, $"shop vote: the host chose item {i}"); }
            return false;
        }

        static bool ExitPre()
        {
            if (Net.Join != null)
            {
                if (Net.Join.Ballot is { } open) Choose(open.Options.Length - 1);
                return false;
            }
            if (_vote == null || _applying || _store == null) return true;
            _vote.Cast(ModifierVote.HostId, _windows.Count);
            MpLog.I.Info(LogCat.INPUT, "shop vote: the host chose to close");
            return false;
        }

        static void ShopFrame(Core.Session.HostSession h, byte[] present)
        {
            _windows = new List<TravelStoreWindow>();
            foreach (var list in new[] { _store!.buyPlantWindows, _store.buyBuffWindows })
                if (list != null)
                    for (int i = 0; i < list.Count; i++)
                        if (list[i] != null && list[i].set && list[i].gameObject.activeInHierarchy) _windows.Add(list[i]);
            if (_windows.Count == 0 || _windows.Count >= ModifierBallot.MaxOptions) return;
            var texts = _windows.Select(w => Core.Logging.TextLimit.Utf8(string.Join(Sep, Labels(w.gameObject).Select((t, k) => k == 0 ? (t.text ?? "").Trim() : Hex(t.color) + (t.text ?? "").Trim())), 500))
                .Append(CloseShop).ToArray();
            LogCloseButton(_store);
            string key = "shop\n" + string.Join("\n", texts);
            if (key != _key)
            {
                _key = key; _voteId++; _skipless = false;
                _options = texts;
                _vote = new ModifierVote(_options.Length, Net.NowMs());
                MpLog.I.Info(LogCat.INPUT, $"shop vote {_voteId}: {_windows.Count} items, {present.Length} voters");
            }
            while (h.Casts.Count > 0)
            {
                var (player, c) = h.Casts.Dequeue();
                if (c.VoteId == _voteId && c.Option < _options.Length && Buyable(c.Option)) _vote!.Cast(player, c.Option);
            }
            long now = Net.NowMs();
            var counts = _vote!.Counts(present);
            var ballot = new ModifierBallot(h.LevelSeq, _voteId, _options, counts, (byte)_vote.Waiting(present), (byte)_vote.SecondsLeft(now)) { Votes = _vote.Picks(present), Cards = _windows.Select(w => Identity(w.buff)).ToArray() };
            ShowDots(_store, _windows.Select(w => w.gameObject).ToList(), CloseButton(_store), ballot.Votes);
            string state = $"{_voteId}:{string.Join(",", counts)}:{ballot.Waiting}:{ballot.Seconds}:{string.Join(",", present)}";
            if (state != _sent) { _sent = state; h.SendMirror(ballot); }
            ShowHostLine(counts, ballot.Waiting, ballot.Seconds);
            var winner = _vote.Result(present, now, Dice);
            if (winner == null) { _decideAt = 0; return; }
            if (_decideAt == 0) { _decideAt = now + ShowMs; return; }
            if (now < _decideAt) return;
            var store = _store;
            var item = winner.Value < _windows.Count ? _windows[winner.Value] : null;
            MpLog.I.Info(LogCat.INPUT, $"shop vote {_voteId}: option {winner} wins ({string.Join(",", counts)})");
            EndHost();
            _applying = true;
            try
            {
                if (item != null) store.SelectBuff(item, true);   // 4.2: bought without asking again
                else store.Exit();
            }
            finally { _applying = false; }
        }

        // ---------------------------------------------------------------- the game's multiple-choice screen

        static MultipleChoiceMenu? _choice;
        static List<BaseWindow> _choiceWindows = new List<BaseWindow>();

        /// <summary>The windows showing an option, left to right, and what each says (its title, then its text).</summary>
        static List<(BaseWindow Window, string Text)> ChoiceOptions(MultipleChoiceMenu menu)
        {
            var list = new List<(BaseWindow, string)>();
            var windows = menu.windows;
            for (int i = 0; windows != null && i < windows.Count; i++)
            {
                var w = windows[i];
                if (w == null || !w.gameObject.activeInHierarchy || w.title == null || string.IsNullOrWhiteSpace(w.title.text)) continue;
                list.Add((w, Core.Logging.TextLimit.Utf8(w.title.text.Trim() + "\n" + (w.introduce != null ? (w.introduce.text ?? "").Trim() : ""), 400)));
            }
            return list.OrderBy(x => x.Item1.transform.position.x).ToList();
        }

        static void ChoiceFrame(Core.Session.HostSession h, MultipleChoiceMenu menu, byte[] present)
        {
            var shown = ChoiceOptions(menu);
            if (shown.Count == 0 || shown.Count >= ModifierBallot.MaxOptions) return;
            _choice = menu; _choiceWindows = shown.Select(x => x.Window).ToList();
            var texts = shown.Select(x => x.Text).ToArray();
            string key = "choice\n" + string.Join("\n", texts);
            if (key != _key)
            {
                _key = key; _voteId++; _skipless = true;
                _options = texts;
                _vote = new ModifierVote(_options.Length, Net.NowMs());
                MpLog.I.Info(LogCat.INPUT, $"choice vote {_voteId}: {texts.Length} options, {present.Length} voters");
            }
            while (h.Casts.Count > 0)
            {
                var (player, c) = h.Casts.Dequeue();
                if (c.VoteId == _voteId && c.Option < _options.Length) { _vote!.Cast(player, c.Option); MpLog.I.Info(LogCat.INPUT, $"choice vote {_voteId}: player {player} chose option {c.Option}"); }
            }
            long now = Net.NowMs();
            var counts = _vote!.Counts(present);
            var ballot = new ModifierBallot(h.LevelSeq, _voteId, _options, counts, (byte)_vote.Waiting(present), (byte)_vote.SecondsLeft(now)) { Votes = _vote.Picks(present) };
            ShowDots(menu, _choiceWindows.Select(w => w.gameObject).ToList(), null, ballot.Votes);
            string state = $"{_voteId}:{string.Join(",", counts)}:{ballot.Waiting}:{ballot.Seconds}:{string.Join(",", present)}";
            if (state != _sent) { _sent = state; h.SendMirror(ballot); }
            ShowHostLine(counts, ballot.Waiting, ballot.Seconds);
            var winner = _vote.Result(present, now, Dice);
            if (winner == null) { _decideAt = 0; return; }
            if (_decideAt == 0) { _decideAt = now + ShowMs; return; }
            if (now < _decideAt) return;
            _decideAt = 0;
            MpLog.I.Info(LogCat.INPUT, $"choice vote {_voteId}: option {winner} wins ({string.Join(",", counts)})");
            _done = _key;
            var picked = _choiceWindows[winner.Value];
            int index = -1;
            for (int i = 0; menu.windows != null && i < menu.windows.Count; i++) if (menu.windows[i] != null && menu.windows[i].Pointer == picked.Pointer) index = i;
            EndHost();
            _applying = true;
            try { if (index >= 0) menu.SelectWindow(index); }
            finally { _applying = false; }
        }

        // ---------------------------------------------------------------- Odyssey Investment's mode box (WarningMenu_travel)

        /// <summary>The box's two choices: Casual (WarningMenu.Cancel, the button "Normal") and Challenge (EnableChallengeMode).</summary>
        public const string ModeCasual = "1: Casual Mode", ModeChallenge = "Challenge Mode";
        static WarningMenu? _warn;

        /// <summary>Owner 2026-12-10 ("Do 3"): everyone votes Casual or Challenge; the host's game applies the winner with the
        /// box's own button call (Challenge gives the run its buffs and debuffs: the host's game only).</summary>
        static void ModeFrame(Core.Session.HostSession h, WarningMenu menu, byte[] present)
        {
            _warn = menu;
            // The box's own rules text (it changes: after a Challenge click it shows the Hard Mode rules to confirm); friends
            // read it in their vote box, so it goes with the Challenge option, and a new text is a new vote.
            var rules = Labels(menu.gameObject).FirstOrDefault(t => t.gameObject.activeInHierarchy && (t.text ?? "").Length > 40)?.text ?? "";
            rules = Regex.Replace(Regex.Replace(rules, "<.*?>", " "), @"\s+", " ").Trim();
            string key = "mode\n" + menu.GetInstanceID() + "\n" + rules;
            if (key != _key)
            {
                _key = key; _voteId++; _skipless = true;
                _options = new[] { ModeCasual, Core.Logging.TextLimit.Utf8(ModeChallenge + Sep + rules, 400) };
                _vote = new ModifierVote(_options.Length, Net.NowMs());
                MpLog.I.Info(LogCat.INPUT, $"mode vote {_voteId}: {present.Length} voters");
            }
            while (h.Casts.Count > 0)
            {
                var (player, c) = h.Casts.Dequeue();
                if (c.VoteId == _voteId && c.Option < _options.Length) { _vote!.Cast(player, c.Option); MpLog.I.Info(LogCat.INPUT, $"mode vote {_voteId}: player {player} chose option {c.Option}"); }
            }
            long now = Net.NowMs();
            var counts = _vote!.Counts(present);
            var ballot = new ModifierBallot(h.LevelSeq, _voteId, _options, counts, (byte)_vote.Waiting(present), (byte)_vote.SecondsLeft(now)) { Votes = _vote.Picks(present) };
            var buttons = new List<GameObject>();
            foreach (var name in new[] { "Normal", "Challenge" }) { var t = menu.transform.Find(name); if (t != null) buttons.Add(t.gameObject); }
            if (buttons.Count == 2) ShowDots(menu, buttons, null, ballot.Votes);
            string state = $"{_voteId}:{string.Join(",", counts)}:{ballot.Waiting}:{ballot.Seconds}:{string.Join(",", present)}";
            if (state != _sent) { _sent = state; h.SendMirror(ballot); }
            ShowHostLine(counts, ballot.Waiting, ballot.Seconds);
            var winner = _vote.Result(present, now, Dice);
            if (winner == null) { _decideAt = 0; return; }
            if (_decideAt == 0) { _decideAt = now + ShowMs; return; }
            if (now < _decideAt) return;
            _decideAt = 0;
            MpLog.I.Info(LogCat.INPUT, $"mode vote {_voteId}: {(winner.Value == 1 ? "Challenge" : "Casual")} wins ({string.Join(",", counts)})");
            _done = _key;
            EndHost();
            _applying = true;
            // The winning button's own click (its clickEvent: the mode call and whatever else the game's button does).
            try
            {
                var bt = menu.transform.Find(winner.Value == 1 ? "Challenge" : "Normal");
                var ub = bt != null ? bt.GetComponent<UIButton>() : null;
                if (ub != null && ub.clickEvent != null) ub.clickEvent.Invoke();
                else if (winner.Value == 1) menu.EnableChallengeMode(); else menu.Cancel();
            }
            finally { _applying = false; _warn = null; }
        }

        /// <summary>The host's click on Casual or Challenge while the vote runs is a vote.</summary>
        static bool ModeCasualPre(WarningMenu __instance) => ModeClick(__instance, 0);
        static bool ModeChallengePre(WarningMenu __instance) => ModeClick(__instance, 1);
        static bool ModeClick(WarningMenu menu, int option)
        {
            if (_applying) return true;   // the vote's own call (the host applying the winner, a friend closing its box)
            // A friend's own box: its click is a vote sent to the host, never its own mode (before the ballot came: nothing;
            // Challenge's buffs are the host's game's, review 2026-12-11).
            if (Net.Join != null) { if (Net.Join.Ballot is { } jb && IsModeBallot(jb.Options)) Choose(option); return false; }
            if (_vote == null || _applying || _warn == null || _warn.Pointer != menu.Pointer) return true;
            _vote.Cast(ModifierVote.HostId, option);
            MpLog.I.Info(LogCat.INPUT, $"mode vote: the host chose option {option}");
            return false;
        }

        // ---------------------------------------------------------------- Odyssey Investment's modifier pick (TravelInvestMenu)

        static TravelInvestMenu? _invest;
        static float _nextDrop;
        static int _droppedMode;
        static List<TravelBuffOptionButton> _investCards = new List<TravelBuffOptionButton>();
        public const string InvestTag = "[Investment] ";

        /// <summary>The investment cards at the start of round 2 (owner 2026-12-10): everyone votes, the host's game takes the
        /// winner with the menu's own SelectBuff. The host's reroll changes the cards (a new vote). No skip: the game has none.</summary>
        static void InvestFrame(Core.Session.HostSession h, TravelInvestMenu menu, byte[] present)
        {
            _invest = menu;
            var opts = menu.options;
            var cards = new List<TravelBuffOptionButton>();
            for (int i = 0; opts != null && i < opts.Count; i++) if (opts[i] != null && opts[i].gameObject.activeInHierarchy) cards.Add(opts[i]);
            cards = cards.OrderBy(c => c.transform.position.x).ToList();
            if (cards.Count == 0 || cards.Count >= ModifierBallot.MaxOptions) return;
            var texts = cards.Select(CardText).ToArray();
            if (texts.Any(t => t.Length == 0)) return;
            string key = "invest\n" + string.Join("\n", texts);
            if (key == _done) return;
            if (key != _key)
            {
                _key = key; _voteId++; _skipless = true;
                _investCards = cards;
                _options = texts.Select(t => InvestTag + t).ToArray();
                _vote = new ModifierVote(_options.Length, Net.NowMs());
                MpLog.I.Info(LogCat.INPUT, $"invest vote {_voteId}: {cards.Count} cards, {present.Length} voters");
            }
            while (h.Casts.Count > 0)
            {
                var (player, c) = h.Casts.Dequeue();
                if (c.VoteId == _voteId && c.Option < _options.Length) { _vote!.Cast(player, c.Option); MpLog.I.Info(LogCat.INPUT, $"invest vote {_voteId}: player {player} chose option {c.Option}"); }
            }
            long now = Net.NowMs();
            var counts = _vote!.Counts(present);
            var picks = _vote.Picks(present);
            var ballot = new ModifierBallot(h.LevelSeq, _voteId, _options, counts, (byte)_vote.Waiting(present), (byte)_vote.SecondsLeft(now)) { Votes = picks };
            ShowDots(menu, _investCards.Select(c => c.gameObject).ToList(), null, picks);
            string state = $"{_voteId}:{string.Join(",", counts)}:{ballot.Waiting}:{ballot.Seconds}:{string.Join(",", present)}";
            if (state != _sent) { _sent = state; h.SendMirror(ballot); }
            ShowHostLine(counts, ballot.Waiting, ballot.Seconds);
            var winner = _vote.Result(present, now, Dice);
            if (winner == null) { _decideAt = 0; return; }
            if (_decideAt == 0) { _decideAt = now + ShowMs; return; }
            if (now < _decideAt) return;
            _decideAt = 0;
            MpLog.I.Info(LogCat.INPUT, $"invest vote {_voteId}: option {winner} wins ({string.Join(",", counts)})");
            var pick = _investCards[winner.Value];
            _done = _key;
            EndHost();
            _applying = true;
            try { menu.SelectBuff(pick); }
            finally { _applying = false; _invest = null; }
        }

        /// <summary>The host's click on an investment card while the vote runs is a vote; a friend's own menu is never used.</summary>
        static bool InvestSelectPre(TravelInvestMenu __instance, TravelBuffOptionButton option)
        {
            if (_applying) return true;
            if (Net.Join != null)   // a friend's own investment cards: never in a voted level (elsewhere the game's own)
                return !(Net.Join.Level?.Enter is { } le && le.LevelType == 3 && FusionMP.Core.Level.LevelEligibility.ChoiceVotes(le.LevelType, le.LevelNumber));
            if (_vote == null || _invest == null || _invest.Pointer != __instance.Pointer) return true;
            int i = _investCards.FindIndex(c => c != null && c.Pointer == option.Pointer);
            if (i >= 0) { _vote.Cast(ModifierVote.HostId, i); MpLog.I.Info(LogCat.INPUT, $"invest vote: the host chose option {i}"); }
            return false;
        }

        /// <summary>A friend's own investment menu (its own cards) goes: the host's cards are voted on in the vote box.</summary>
        public static bool DropInvestMenu()
        {
            var menu = UnityEngine.Object.FindObjectOfType<TravelInvestMenu>();
            if (menu == null || !menu.gameObject.activeInHierarchy) return false;
            try
            {
                var ui = GameAPP.UIManager;
                if (ui != null && InStack(ui, menu) == 2) ui.Pop();
                else UnityEngine.Object.Destroy(menu.gameObject);
                MpLog.I.Info(LogCat.LEVEL, "vote: the friend's own investment menu closed (the host's cards are voted on)");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: closing the friend's own investment menu: " + ex.Message); }
            return true;
        }

        /// <summary>
        /// A friend whose own choice menu went for a vote (the multiple-choice screen, Investment's mode box) kept the game's
        /// Pause status that menu set: the game leaves it through the menu's own close, which a friend never runs (2026-12-10,
        /// level 40: the friend's game stayed "Pause" while it mirrored the running level). Once no vote, no own menu and no
        /// pause of the host's is left, it is the host's status again: running.
        /// </summary>
        static void ResumeAfterChoice()
        {
            if (!FusionMP.Mirror.FriendMirror.On || FusionMP.Mirror.FriendMirror.HostPaused || GameAPP.theGameStatus != GameStatus.Pause) return;
            if (!(Net.Join?.Level?.Enter is { } le && FusionMP.Core.Level.LevelEligibility.ChoiceVotes(le.LevelType, le.LevelNumber))) return;
            if (PauseMenu.Instance != null && PauseMenu.Instance.gameObject.activeInHierarchy) return;
            var mc = UnityEngine.Object.FindObjectOfType<MultipleChoiceMenu>();
            if (mc != null && mc.gameObject.activeInHierarchy && !mc.poped) return;
            if (UnityEngine.Object.FindObjectOfType<WarningMenu>() is { } w && w.gameObject.activeInHierarchy && w.GetInstanceID() != _droppedMode) return;
            // Any other game menu open (settings from the pause menu, the almanac ...): its own close decides (review).
            foreach (var bm in UnityEngine.Object.FindObjectsOfType<BaseMenu>())
                if (bm != null && bm.gameObject.activeInHierarchy && bm.TryCast<InGameUI>() == null) return;
            if (UnityEngine.Object.FindObjectOfType<TravelInvestMenu>() is { } im && im.gameObject.activeInHierarchy) return;
            GameAPP.theGameStatus = GameStatus.InGame;
            MpLog.I.Info(LogCat.LEVEL, "vote: the friend's game runs again after the vote (its own menu had paused it)");
        }

        static bool IsModeBallot(string[] options) => options.Length == 2 && options[0] == ModeCasual && options[1].StartsWith(ModeChallenge);

        /// <summary>A friend never runs its own mode box: it goes, the vote box is theirs. True when one was there.</summary>
        public static bool DropModeMenu()
        {
            var menu = UnityEngine.Object.FindObjectOfType<WarningMenu>();
            if (menu == null || !menu.gameObject.activeInHierarchy) return false;
            // Once per box: its Cancel destroys it at the end of the frame, and a second Cancel in the same frame took the
            // game's HUD off the menu stack (2026-12-10).
            if (menu.GetInstanceID() == _droppedMode) return true;
            _droppedMode = menu.GetInstanceID();
            // Closed by its own Casual call (Cancel: time back on, the box off the game's menu stack): a plain Destroy left the
            // friend's clicks blocked (2026-12-10). The mode itself is the host's (EnableChallengeMode runs there only).
            _applying = true;
            try { menu.Cancel(); MpLog.I.Info(LogCat.LEVEL, "vote: the friend's own mode box closed (the vote replaces it)"); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: closing the friend's own mode box: " + ex.Message); try { UnityEngine.Object.Destroy(menu.gameObject); } catch { } }
            finally { _applying = false; }
            return true;
        }

        /// <summary>A friend never plays the game's multiple-choice screen: it closes here, the vote box is theirs. True when one was there.</summary>
        public static bool DropChoiceMenu()
        {
            var menu = UnityEngine.Object.FindObjectOfType<MultipleChoiceMenu>();
            if (menu == null || menu.poped || !menu.gameObject.activeInHierarchy) return false;
            try
            {

                var ui = GameAPP.UIManager;
                if (ui != null && InStack(ui, menu) == 2) ui.Pop();
                else UnityEngine.Object.Destroy(menu.gameObject);
                MpLog.I.Info(LogCat.LEVEL, "vote: the friend's own difficulty menu closed (the vote replaces it)");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: closing the friend's own menu: " + ex.Message); }
            return true;
        }

        /// <summary>The host's click on a window of the vote is a vote.</summary>
        static bool SelectWindowPre(MultipleChoiceMenu __instance, int index)
        {
            if (_vote == null || _applying || _choice == null || _choice.Pointer != __instance.Pointer) return true;
            var windows = __instance.windows;
            if (windows == null || index < 0 || index >= windows.Count || windows[index] == null) return true;
            int i = _choiceWindows.FindIndex(w => w != null && w.Pointer == windows[index].Pointer);
            if (i >= 0) { _vote.Cast(ModifierVote.HostId, i); MpLog.I.Info(LogCat.INPUT, $"choice vote: the host chose option {i}"); }
            return false;
        }

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            {
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(MultipleChoiceMenu), "SelectWindow"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup MultipleChoiceMenu.SelectWindow (vote): " + ex.Message); }
                if (!Patches.TryPatch(h, target, "MultipleChoiceMenu.SelectWindow (vote)", new HarmonyMethod(typeof(VoteUi).GetMethod(nameof(SelectWindowPre), BindingFlags.Static | BindingFlags.NonPublic)))) failed("MultipleChoiceMenu.SelectWindow (vote)");
            }
            {
                const string name = "TravelInvestMenu.SelectBuff (invest vote)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(TravelInvestMenu), "SelectBuff"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, new HarmonyMethod(typeof(VoteUi).GetMethod(nameof(InvestSelectPre), BindingFlags.Static | BindingFlags.NonPublic)))) failed(name);
            }
            foreach (var (method, prefix) in new[] { ("Cancel", nameof(ModeCasualPre)), ("EnableChallengeMode", nameof(ModeChallengePre)) })
            {
                string name = "WarningMenu." + method + " (mode vote)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(WarningMenu), method); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, new HarmonyMethod(typeof(VoteUi).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)))) failed(name);
            }
            foreach (var (method, prefix) in new[] { ("SelectBuff", nameof(BuyPre)), ("Exit", nameof(ExitPre)) })
            {
                string name = "TravelStore." + method + " (vote)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(TravelStore), method, method == "SelectBuff" ? new[] { typeof(TravelStoreWindow) } : Type.EmptyTypes); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, new HarmonyMethod(typeof(VoteUi).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)))) failed(name);
            }
            foreach (var (method, prefix) in new[] { ("SelectBuff", nameof(SelectPre)), ("GiveUpBuff", nameof(SkipPre)), ("RefeshOptions", nameof(RefreshPre)) })
            {
                string name = "TravelBuffMenu." + method + " (vote)";
                MethodBase? target = null;
                try { target = AccessTools.Method(typeof(TravelBuffMenu), method); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, new HarmonyMethod(typeof(VoteUi).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)))) failed(name);
            }
        }

        static bool SelectPre(TravelBuffOptionButton option)
        {
            if (Net.Join != null && _own != null)
            {
                int mine = _ownCards.FindIndex(c => c != null && c.Pointer == option.Pointer);
                if (mine >= 0) Choose(mine);
                return false;   // a friend's click is only a vote
            }
            if (_vote == null || _applying) return true;
            int i = _cards.FindIndex(c => c != null && c.Pointer == option.Pointer);
            if (i >= 0) { _vote.Cast(ModifierVote.HostId, i); MpLog.I.Info(LogCat.INPUT, $"vote: the host chose option {i}"); }
            return false;
        }

        static bool SkipPre()
        {
            if (Net.Join != null && _own != null)
            {
                if (Net.Join.Ballot is { } open) Choose(open.Cards.Length);
                return false;
            }
            // A zombie card cannot be skipped: the game says so itself.
            if (_vote == null || _applying || _skipless) return true;
            _vote.Cast(ModifierVote.HostId, _options.Length - 1);
            MpLog.I.Info(LogCat.INPUT, "vote: the host chose Skip");
            return false;
        }

        public static void Frame()
        {
            try
            {
                if (Net.Host != null) HostFrame();
                else if (_vote != null) EndHost();
                if (Net.Host == null && Net.Join == null) HideHostLine();
                FriendFrame();
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: " + ex.Message); }
        }

        static void HostFrame()
        {
            var h = Net.Host!;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.2f;
            bool travel = h.Level != null && h.LevelStarted && Board.Instance != null
                && (Board.Instance.boardTag.isTravel && GameAPP.theBoardType == LevelType.Survival
                    || h.Level.Enter is { } e && FusionMP.Core.Level.LevelEligibility.CardVotes(e.LevelType, e.LevelNumber));
            if (h.Level != null && h.LevelStarted && Board.Instance != null && h.Level.Enter is { } ce && FusionMP.Core.Level.LevelEligibility.ChoiceVotes(ce.LevelType, ce.LevelNumber))
            {
                var who = h.Players.Select(p => p.Id).Where(id => id == ModifierVote.HostId || h.MirrorsTo(id)).ToArray();
                var choice = who.Length > 1 ? UnityEngine.Object.FindObjectOfType<MultipleChoiceMenu>() : null;
                if (choice != null && !choice.poped && choice.gameObject.activeInHierarchy) { ChoiceFrame(h, choice, who); return; }
                var warn = who.Length > 1 ? UnityEngine.Object.FindObjectOfType<WarningMenu>() : null;
                if (warn != null && warn.gameObject.activeInHierarchy) { ModeFrame(h, warn, who); return; }
                var invest = who.Length > 1 ? UnityEngine.Object.FindObjectOfType<TravelInvestMenu>() : null;
                if (invest != null && invest.gameObject.activeInHierarchy) { InvestFrame(h, invest, who); return; }
            }
            // Voters: the host and the friends who are in the running level and can see the box.
            var present = travel ? h.Players.Select(p => p.Id).Where(id => id == ModifierVote.HostId || h.MirrorsTo(id)).ToArray() : Array.Empty<byte>();
            _menu = travel && present.Length > 1 ? UnityEngine.Object.FindObjectOfType<TravelBuffMenu>() : null;
            _store = travel && _menu == null && present.Length > 1 && TravelStore.Instance is { } s && s != null && s.gameObject.activeInHierarchy ? s : null;
            if (_menu == null && _store != null) { ShopFrame(h, present); return; }
            if (_menu == null) { EndHost(); _done = ""; h.Casts.Clear(); return; }
            _cards = UnityEngine.Object.FindObjectsOfType<TravelBuffOptionButton>().Where(c => c != null && c.transform.IsChildOf(_menu.transform))
                .OrderBy(c => c.transform.position.x).ToList();
            if (_cards.Count == 0 || _cards.Count >= ModifierBallot.MaxOptions) return;
            var texts = _cards.Select(CardText).ToArray();
            if (texts.Any(t => t.Length == 0)) return;   // the cards are still filling in
            bool skipless = _menu.isDebuff;              // a zombie card cannot be skipped
            string key = (skipless ? "zombie\n" : "") + string.Join("\n", texts);
            if (key == _done) return;                    // taken; the menu is closing
            _done = "";                                  // another card: the same texts may come back later
            if (key != _key)                             // a new card, or the host rerolled: votes start over
            {
                _key = key; _voteId++;
                _skipless = skipless;
                _options = skipless ? texts : texts.Append("Skip").ToArray();
                _vote = new ModifierVote(_options.Length, Net.NowMs());
                MpLog.I.Info(LogCat.INPUT, $"vote {_voteId}: {_cards.Count} cards{(skipless ? "" : " and Skip")}, {present.Length} voters");
            }
            if (_vote == null) return;
            while (h.Casts.Count > 0)
            {
                var (player, c) = h.Casts.Dequeue();
                if (c.VoteId == _voteId) { _vote.Cast(player, c.Option); MpLog.I.Info(LogCat.INPUT, $"vote {_voteId}: player {player} chose option {c.Option}"); }
            }
            long now = Net.NowMs();
            var counts = _vote.Counts(present);
            var picks = _vote.Picks(present);
            var ballot = new ModifierBallot(h.LevelSeq, _voteId, _options, counts, (byte)_vote.Waiting(present), (byte)_vote.SecondsLeft(now))
                { Cards = _cards.Select(Identity).ToArray(), Votes = picks };
            ShowDots(_menu, _cards.Select(c => c.gameObject).ToList(), _menu.cancelButton, picks);
            // Who can see it is part of the state, so a friend who arrives late gets the box too.
            string state = $"{_voteId}:{string.Join(",", counts)}:{ballot.Waiting}:{ballot.Seconds}:{string.Join(",", present)}";
            if (state != _sent) { _sent = state; h.SendMirror(ballot); }
            ShowHostLine(counts, ballot.Waiting, ballot.Seconds);
            var winner = _vote.Result(present, now, Dice);
            if (winner == null) { _decideAt = 0; return; }
            // Decided: a moment for everyone to see the last dot (a changed vote still counts).
            if (_decideAt == 0) { _decideAt = now + ShowMs; return; }
            if (now < _decideAt) return;
            _decideAt = 0;
            MpLog.I.Info(LogCat.INPUT, $"vote {_voteId}: option {winner} wins ({string.Join(",", counts)})");
            var menu = _menu;
            _done = _key;
            EndHost();
            _applying = true;
            try
            {
                if (winner.Value >= _cards.Count) menu.GiveUpBuff();
                else menu.SelectBuff(_cards[winner.Value]);
            }
            finally { _applying = false; }
        }

        static void EndHost()
        {
            ClearDots();
            if (_vote == null) { HideHostLine(); return; }
            _vote = null; _key = ""; _sent = ""; _decideAt = 0;
            var h = Net.Host;
            if (h?.Level != null && h.LevelStarted) h.SendMirror(new ModifierBallot(h.LevelSeq, _voteId, Array.Empty<string>(), Array.Empty<byte>(), 0, 0));
            HideHostLine();
        }

        static string CardText(TravelBuffOptionButton card)
        {
            var t = card.GetComponentsInChildren<TMP_Text>(true).Select(x => x.text ?? "").OrderByDescending(x => x.Length).FirstOrDefault() ?? "";
            return Core.Logging.TextLimit.Utf8(t.Trim(), 500);   // with its colours and layout, as the card shows it
        }

        // ---------------------------------------------------------------- the host's line: the counts

        static GameObject? _hostLine;
        static UiLabel? _hostLabel;

        static void ShowHostLine(byte[] counts, int waiting, int seconds)
        {
            var text = "VOTE - click a card to vote.  " + string.Join("   ", _options.Select((o, i) => $"{Title(o)}: {counts[i]}")) + $"   ({waiting} to vote, {seconds} s)";
            if (_hostLine == null)
            {
                var tpl = UiKit.LoadTemplates();
                var ui = InGameUI.Instance;
                if (tpl == null || ui == null) return;
                _hostLine = OnTop("FusionMP_VoteLine", ui.transform);
                _hostLabel = UiKit.Label(tpl, _hostLine.transform, "Counts", text, -150, _store != null || _ownWindows.Count > 0 ? -505 : 335, 1350, 56, 28, TextAlignmentOptions.Center);
                UiKit.KeepInside(_hostLabel.T, 16, 2);
                try { _hostLabel.T.color = Color.white; _hostLabel.T.outlineWidth = 0.25f; _hostLabel.T.outlineColor = new Color32(0, 0, 0, 255); } catch { }
            }
            _hostLabel?.Set(text);
        }

        static void HideHostLine()
        {
            if (_hostLine != null) { UnityEngine.Object.Destroy(_hostLine); _hostLine = null; _hostLabel = null; }
        }

        static string Title(string option)
        {
            option = Regex.Replace(option.Split(Sep[0])[0], "<.*?>", "").Trim();
            int end = option.IndexOf(']');
            // Several shop items share the heading "[Unlock Modifier]": name them by what they unlock.
            if (option.StartsWith("[Unlock Modifier]", StringComparison.Ordinal))
                option = option.Substring(end + 1).Trim().Split(':', (char)10)[0].Replace("Unlock ", "").Trim();
            end = option.IndexOf(']');
            return option.StartsWith("[", StringComparison.Ordinal) && end > 1 ? option.Substring(1, end - 1) : option.Length > 24 ? option.Substring(0, 24) : option;
        }

        static GameObject OnTop(string name, Transform parent)
        {
            var g = UiKit.NewRect(name, parent, parent.gameObject.layer);
            UiKit.Stretch(g, parent, 0, 0, 0, 0);
            var canvas = g.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            var layers = SortingLayer.layers;
            if (layers.Length > 0) canvas.sortingLayerID = layers[layers.Length - 1].id;
            canvas.sortingOrder = 31500;
            return g;
        }

        // ---------------------------------------------------------------- friend

        static GameObject? _box;
        static string _boxKey = "";
        static readonly List<(UiButton Button, UiLabel Count)> Rows = new List<(UiButton, UiLabel)>();
        static UiLabel? _footer;
        static int _mine = -1;
        static ushort _boxVote;

        /// <summary>A friend's vote (its box button, or a test command). False when no vote is open.</summary>
        public static bool Choose(int option)
        {
            var j = Net.Join; var b = j?.Ballot;
            if (j == null || b == null || option < 0 || option >= b.Options.Length) return false;
            _mine = option;
            j.SendCast(new ModifierCast(b.LevelSeq, b.VoteId, (byte)option));
            MpLog.I.Info(LogCat.INPUT, $"vote {b.VoteId}: I chose option {option}");
            return true;
        }

        static BaseMenu? _own;
        static List<TravelStoreWindow> _ownWindows = new List<TravelStoreWindow>();
        static List<TravelBuffOptionButton> _ownCards = new List<TravelBuffOptionButton>();
        static string _ownKey = "";
        static float _ownSince, _timeScaleBefore;
        static bool _ownFilled, _ownFailed;
        /// <summary>This copy shows its own card screen for a vote (a friend's pause menu never opens over it).</summary>
        internal static bool OwnScreenUp => _own != null;

        /// <summary>The friend's screen keeps the host's cards: no reshuffle of its own once filled.</summary>
        static bool RefreshPre() => !(Net.Join != null && _own != null && _ownFilled);

        /// <summary>The game's card screen with the host's cards. False: it cannot be drawn (the simple box then).</summary>
        static bool OwnScreen(ModifierBallot b)
        {
            if (_ownFailed || b.Cards.Length == 0 || b.Cards.Any(c => c.Kind.Length == 0)) return false;
            string key = b.VoteId + "\n" + string.Join("\n", b.Options);
            if (_own == null)
            {
                _timeScaleBefore = Time.timeScale;
                _own = GameAPP.UIManager?.Push(UIType.TravelBuffMenu, false);
                if (_own == null) { _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, "vote: the card screen did not open here"); return false; }
                _ownSince = Time.unscaledTime; _ownKey = ""; _ownFilled = false;
                return true;
            }
            if (_own.TryCast<TravelBuffMenu>() == null) { CloseOwn(); return true; }
            if (Time.unscaledTime - _ownSince < 0.6f) return true;   // the game fills it with its own cards first
            if (key != _ownKey)
            {
                _ownCards = UnityEngine.Object.FindObjectsOfType<TravelBuffOptionButton>().Where(c => c != null && c.transform.IsChildOf(_own.transform))
                    .OrderBy(c => c.transform.position.x).ToList();
                if (_ownCards.Count < b.Cards.Length)
                {
                    if (Time.unscaledTime - _ownSince < 3f) return true;
                    _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, $"vote: {_ownCards.Count} card places here for {b.Cards.Length} cards"); CloseOwn(); return false;
                }
                _ownFilled = false;
                for (int i = 0; i < _ownCards.Count; i++)
                {
                    _ownCards[i].gameObject.SetActive(i < b.Cards.Length);
                    if (i >= b.Cards.Length) continue;
                    var buff = Box(b.Cards[i].Kind, b.Cards[i].Value);
                    if (buff == null) { _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, "vote: unknown card kind " + b.Cards[i].Kind); CloseOwn(); return false; }
                    _ownCards[i].SetBuff(buff, false);
                    _ownCards[i].SetPlant();   // the picture: the game draws it after the card's opening animation, which is over here
                    var words = _ownCards[i].GetComponentsInChildren<TMP_Text>(true).OrderByDescending(t => (t.text ?? "").Length).FirstOrDefault();
                    if (words != null) words.text = b.Options[i];
                }
                // A zombie card cannot be skipped: no Skip button then.
                if (_own.TryCast<TravelBuffMenu>() is { } cardsMenu && cardsMenu.cancelButton != null) cardsMenu.cancelButton.SetActive(b.Options.Length > b.Cards.Length);
                HideRefresh(_own);
                _ownKey = key; _ownFilled = true;
                MpLog.I.Info(LogCat.LEVEL, $"vote {b.VoteId}: the host's {b.Cards.Length} cards are on this screen");
            }
            // Every frame: it redraws only on a change, and a colour may be learned after the vote arrived.
            ShowDots(_own, _ownCards.Take(b.Cards.Length).Select(c => c.gameObject).ToList(), _own.TryCast<TravelBuffMenu>()?.cancelButton, b.Votes);
            _options = b.Options;
            ShowHostLine(b.Counts, b.Waiting, b.Seconds);
            return true;
        }

        /// <summary>Only the host rerolls, and the button here would count the friend's own rerolls: not shown.</summary>
        static void HideRefresh(BaseMenu menu)
        {
            // The button is the label's parent (the game's own kind of button, not a Unity one).
            foreach (var text in menu.GetComponentsInChildren<TMP_Text>(true))
                if ((text.text ?? "").StartsWith("Refresh", StringComparison.Ordinal))
                    text.transform.parent.gameObject.SetActive(false);
        }

        /// <summary>The game's shop screen with the host's slots. False: it cannot be drawn (the list box then).</summary>
        static bool OwnShop(ModifierBallot b)
        {
            if (_ownFailed || b.Cards.Length == 0 || b.Cards.Any(c => c.Kind.Length == 0)) return false;
            if (_own == null)
            {
                _timeScaleBefore = Time.timeScale;
                _own = GameAPP.UIManager?.Push(UIType.TravelStore, false);
                if (_own == null) { _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, "shop vote: the shop did not open here"); return false; }
                _ownSince = Time.unscaledTime; _ownKey = ""; _ownFilled = false;
                return true;
            }
            var store = _own.TryCast<TravelStore>();
            if (store == null) { CloseOwn(); return true; }   // the other screen is still up: close it first
            if (Time.unscaledTime - _ownSince < 0.6f) return true;
            string key = b.VoteId + "\n" + string.Join("\n", b.Options);
            if (key != _ownKey)
            {
                _ownWindows = new List<TravelStoreWindow>();
                foreach (var list in new[] { store.buyPlantWindows, store.buyBuffWindows })
                    if (list != null)
                        for (int i = 0; i < list.Count; i++)
                            if (list[i] != null) _ownWindows.Add(list[i]);
                if (_ownWindows.Count < b.Cards.Length)
                {
                    if (Time.unscaledTime - _ownSince < 3f) return true;
                    _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, $"shop vote: {_ownWindows.Count} slots here for {b.Cards.Length}"); CloseOwn(); return false;
                }
                for (int i = 0; i < _ownWindows.Count; i++)
                {
                    _ownWindows[i].gameObject.SetActive(i < b.Cards.Length);
                    if (i >= b.Cards.Length) continue;
                    var buff = Box(b.Cards[i].Kind, b.Cards[i].Value);
                    if (buff == null) { _ownFailed = true; MpLog.I.Warn(LogCat.LEVEL, "shop vote: unknown slot kind " + b.Cards[i].Kind); CloseOwn(); return false; }
                    _ownWindows[i].Clear();
                    _ownWindows[i].SetType(buff);
                    var words = b.Options[i].Split(Sep[0]);
                    var labels = Labels(_ownWindows[i].gameObject);
                    for (int k = 0; k < labels.Count && k < words.Length; k++)
                    {
                        // Beside the description each label carries the host's colour (a price is red when it cannot be paid).
                        if (k == 0 || words[k].Length < 8) { labels[k].text = words[k]; continue; }
                        if (uint.TryParse(words[k].Substring(0, 8), System.Globalization.NumberStyles.HexNumber, null, out uint v))
                            labels[k].color = new Color32((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                        labels[k].text = words[k].Substring(8);
                    }
                }
                _ownKey = key;
                MpLog.I.Info(LogCat.LEVEL, $"shop vote {b.VoteId}: the host's {b.Cards.Length} slots are on this screen");
            }
            ShowDots(store, _ownWindows.Take(b.Cards.Length).Select(w => w.gameObject).ToList(), CloseButton(store), b.Votes);
            _options = b.Options;
            ShowHostLine(b.Counts, b.Waiting, b.Seconds);
            return true;
        }

        /// <summary>Where a menu sits in the game's menu stack: 2 on top, 1 under another one, 0 not there.</summary>
        internal static int InStack(UIResourcesLoader ui, BaseMenu menu)
        {
            bool Holds(Il2CppSystem.Collections.Generic.List<BaseMenu> list)
            {
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++) if (list[i] != null && list[i].Pointer == menu.Pointer) return true;
                return false;
            }
            var stack = ui.menuStack;
            if (stack == null || stack.Count == 0) return 0;
            if (Holds(ui.Peak())) return 2;
            var each = stack.GetEnumerator();
            while (each.MoveNext()) if (Holds(each.Current)) return 1;
            return 0;
        }

        /// <summary>Only our own menu is ever popped: after a teardown the main menu is on top, and the game's Pop takes
        /// whatever that is. Under another menu, we wait until it is gone.</summary>
        static void CloseOwn()
        {
            if (_own == null) return;
            ClearDots();
            HideHostLine();
            var menu = _own;
            try
            {
                var ui = GameAPP.UIManager;
                if (menu != null && ui != null)
                {
                    int where = InStack(ui, menu);
                    if (where == 1) return;
                    if (where == 2) ui.Pop();
                }
                if (menu != null && menu.gameObject != null) UnityEngine.Object.Destroy(menu.gameObject);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: closing the card screen: " + ex.Message); }
            _own = null; _ownFilled = false; _ownCards = new List<TravelBuffOptionButton>(); _ownWindows = new List<TravelStoreWindow>();
            // Back to the level's speed; never while the level itself is being left.
            if (Net.Join?.Level.Phase == Core.Level.JoinPhase.Started) Time.timeScale = _timeScaleBefore;
        }

        // ---------------------------------------------------------------- a card's identity (an enum value in the game)

        static (string, int) Identity(TravelBuffOptionButton card) => Identity(card.buff);

        static (string, int) Identity(Il2CppSystem.Object? o)
        {
            try
            {
                if (o == null) return ("", 0);
                IntPtr cls = IL2CPP.il2cpp_object_get_class(o.Pointer);
                if (!IL2CPP.il2cpp_class_is_enum(cls)) return ("", 0);
                string name = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(cls)) ?? "";
                string space = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_namespace(cls)) ?? "";
                return (space + "|" + name, Marshal.ReadInt32(IL2CPP.il2cpp_object_unbox(o.Pointer)));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "vote: card identity: " + ex.Message); return ("", 0); }
        }

        static Il2CppSystem.Object? Box(string kind, int value)
        {
            var parts = kind.Split('|');
            if (parts.Length != 2) return null;
            IntPtr cls = IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", parts[0], parts[1]);
            if (cls == IntPtr.Zero || !IL2CPP.il2cpp_class_is_enum(cls)) return null;
            IntPtr memory = Marshal.AllocHGlobal(8);
            try
            {
                Marshal.WriteInt64(memory, value);
                return new Il2CppSystem.Object(IL2CPP.il2cpp_value_box(cls, memory));
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        // ---------------------------------------------------------------- dots: who picked what

        static readonly List<GameObject> Dots = new List<GameObject>();

        static void ClearDots()
        {
            foreach (var d in Dots) if (d != null) UnityEngine.Object.Destroy(d);
            Dots.Clear();
            _dotsShown = "";
        }

        static string _dotsShown = "";

        static void ShowDots(BaseMenu menu, List<GameObject> cards, GameObject? skip, (byte Player, byte Option)[] votes)
        {
            var colours = votes.Select(v => ColourOf(v.Player)).ToArray();
            string key = menu.Pointer + ":" + string.Join(",", votes.Select((v, i) => v.Player + "=" + v.Option + colours[i]));
            if (key == _dotsShown) return;
            ClearDots();
            _dotsShown = key;
            var used = new Dictionary<int, int>();
            for (int i = 0; i < votes.Length; i++)
            {
                int option = votes[i].Option;
                GameObject? target = option < cards.Count ? cards[option] : skip;
                // Beside the button: the card's shortest label is its "Select".
                var label = target?.GetComponentsInChildren<TMP_Text>(true).Where(t => t.text.Length > 0).OrderBy(t => t.text.Length).FirstOrDefault();
                var button = label != null ? label.transform.parent.TryCast<RectTransform>() : null;
                if (button == null) { MpLog.I.Warn(LogCat.LEVEL, "vote: no button for a dot on option " + option); continue; }
                int k = used.TryGetValue(option, out var n) ? n : 0;
                used[option] = k + 1;
                var dot = UiKit.NewRect("FusionMP_VoteDot", button, button.gameObject.layer);
                var rt = dot.GetComponent<RectTransform>();
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                float size = Math.Max(button.rect.height * 0.55f, 0.2f);
                rt.sizeDelta = new Vector2(size, size);
                // Three side by side at the button's right end, then a second row.
                rt.anchoredPosition = new Vector2((k % 3 + 0.15f) * size * 0.8f - size * 0.9f, k / 3 * -size);
                var image = dot.AddComponent<UnityEngine.UI.Image>();
                image.sprite = CursorView.DotSprite(colours[i]);
                image.raycastTarget = false;
                Dots.Add(dot);
            }
        }

        static Color ColourOf(byte player)
        {
            byte me = Net.Host != null ? (byte)0 : Net.Join?.MyId ?? 255;
            int choice = player == me ? Prefs.CursorColour : CursorView.Choices.TryGetValue(player, out var c) ? c : 0;
            var (r, g, b) = Core.Session.CursorColors.Get(choice, player);
            return new Color32(r, g, b, 255);
        }

        static void FriendFrame()
        {
            var b = Net.Join?.Ballot;
            var ui = InGameUI.Instance;
            // Odyssey Investment: the mode and the investments are the host's (by vote); a friend's own box or menu goes when it
            // shows (its game shows the mode box again each round). Once its level runs: the first box is how JoinDriver sees the start.
            if (FusionMP.Mirror.FriendMirror.On && Net.Join?.Level?.Enter is { } le && le.LevelType == 3 && FusionMP.Core.Level.LevelEligibility.ChoiceVotes(le.LevelType, le.LevelNumber) && Time.unscaledTime >= _nextDrop)
            {
                _nextDrop = Time.unscaledTime + 0.25f;
                DropModeMenu(); DropInvestMenu();
            }
            if (b == null || ui == null) { CloseOwn(); CloseBox(); _ownFailed = false; ResumeAfterChoice(); return; }
            Level.LevelUi.HideWaiting();   // "the host paused" came first: the vote is what to show
            if (IsModeBallot(b.Options)) DropModeMenu();
            bool shop = b.Options.Length > 0 && b.Options[b.Options.Length - 1] == CloseShop;
            if (shop ? OwnShop(b) : OwnScreen(b)) { CloseBox(); return; }
            string key = b.VoteId + "\n" + string.Join("\n", b.Options);
            if (_box == null || key != _boxKey)
            {
                var tpl = UiKit.LoadTemplates();
                if (tpl == null) return;
                if (b.VoteId != _boxVote) { _mine = -1; _boxVote = b.VoteId; }
                CloseBox();
                _boxKey = key;
                _box = OnTop("FusionMP_Vote", ui.transform);
                var back = UiKit.Clone(tpl.Background, "Back");
                for (int i = back.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(back.transform.GetChild(i).gameObject);
                foreach (var t in back.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
                int n = b.Options.Length;
                float rowH = Math.Min(130f, 850f / n), height = n * rowH + 190;
                UiKit.Place(back, _box.transform, 0, 0, 1500, height);
                UiKit.Label(tpl, back.transform, "Head", b.Options[n - 1] == CloseShop ? "Vote in the shop" : IsModeBallot(b.Options) ? "Vote for the mode" : b.Options[0].StartsWith(InvestTag) ? "Vote for an investment" : "Vote for a modifier", 0, height / 2 - 70, 900, 60, 42, TextAlignmentOptions.Center);
                for (int i = 0; i < n; i++)
                {
                    int option = i;
                    float y = height / 2 - 160 - i * rowH;
                    var button = UiKit.Button(tpl, tpl.ButtonSmall, back.transform, "Vote" + i, Title(b.Options[i]), -520, y, 340, 96, 30, () => Choose(option));
                    var text = b.Options[i] == "Skip" ? "Take no modifier." : Regex.Replace(Regex.Replace(b.Options[i].Replace(Sep, ": "), "<.*?>", " "), @"\s+", " ").Trim();
                    var line = UiKit.Label(tpl, back.transform, "Text" + i, text, 80, y, 780, 112, 26, TextAlignmentOptions.Left);
                    UiKit.KeepInside(line.T, 14, 4);
                    var count = UiKit.Label(tpl, back.transform, "Count" + i, "", 600, y, 200, 60, 30, TextAlignmentOptions.Center);
                    Rows.Add((button, count));
                }
                _footer = UiKit.Label(tpl, back.transform, "Footer", "", 0, -height / 2 + 45, 900, 50, 28, TextAlignmentOptions.Center);
            }
            for (int i = 0; i < Rows.Count && i < b.Counts.Length; i++)
                Rows[i].Count.Set(b.Counts[i] + (b.Counts[i] == 1 ? " vote" : " votes") + (i == _mine ? "  (you)" : ""));
            _footer?.Set($"{b.Waiting} still to vote - {b.Seconds} s");
        }

        static void CloseBox()
        {
            foreach (var r in Rows) UiKit.Forget(r.Button);
            Rows.Clear();
            _footer = null; _boxKey = "";
            if (_box != null) { UnityEngine.Object.Destroy(_box); _box = null; }
        }
    }
}

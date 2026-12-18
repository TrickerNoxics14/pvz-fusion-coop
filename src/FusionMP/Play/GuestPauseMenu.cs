using System;
using System.Collections.Generic;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;
using FusionMP.Level;
using FusionMP.Mirror;
using HarmonyLib;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// A friend's pause menu follows the host's (owner 2026-12-09). When the host opens its pause menu, the friend gets the
    /// game's own menu (the tombstone MENU: volume sliders, Settings, UI Settings, Statistics, Almanac, Resume) in place of
    /// the "X paused the game." strip. The rules are GuestPauseLogic's (Core, tested); this class is the game side.
    /// On a friend the menu cannot change the shared game: Restart, save and the jigsaw switch are hidden and blocked, and
    /// Main Menu asks "Leave the session?" and then leaves as the Leave button does. Settings and volume stay on this copy
    /// (the save block keeps them in memory until the next allowed save). Main thread only.
    /// </summary>
    public static class GuestPauseMenu
    {
        static readonly GuestPauseLogic _logic = new GuestPauseLogic();
        static bool _bypass;     // our own PauseGame call: the joiner-frozen hook lets it through
        static bool _ours;       // the open menu was opened for the host's pause
        static bool _strip;      // we show the waiting strip
        static int _dressed, _asked;   // instance ids of the menu and the quit question already changed
        static readonly ResumeGate _gate = new ResumeGate();
        static readonly SettingKeep _speed = new SettingKeep();
        static long _lastAsk = -100000;
        static int _reqSent;
        static byte _labelFor = SharedPause.None;
        /// <summary>Test copies: pause requests this copy has sent to the host.</summary>
        internal static int RequestsSent => _reqSent;

        /// <summary>Without these hooks a friend keeps the strip only (a menu with Restart in it must never open).</summary>
        public static bool HooksOk { get; private set; }

        /// <summary>Test copies: the buttons hidden on the last menu, and how the quit question was changed.</summary>
        internal static readonly List<string> Hidden = new List<string>();
        internal static string AskedWith { get; private set; } = "";
        internal static GuestPauseAction LastAction { get; private set; }
        internal static bool Ours => _ours;
        internal static bool StripShown => _strip;

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            void Hook(Type type, string method, string? pre, string? post)
            {
                string name = type.Name + "." + method + " (guest pause)";
                MethodBase? target = null;
                try { target = AccessTools.Method(type, method, Type.EmptyTypes); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                HarmonyMethod? Of(string? n) => n == null ? null : new HarmonyMethod(typeof(GuestPauseMenu).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (!Patches.TryPatch(h, target, name, Of(pre), Of(post))) { HooksOk = false; failed(name); }
            }
            HooksOk = true;
            Hook(typeof(UIMgr), "EnterPauseMenu", nameof(EnterPausePre), nameof(EnterPausePost));
            Hook(typeof(UIMgr), "BackToGame", nameof(BackToGamePre), nameof(BackToGamePost));
            Hook(typeof(UIMgr), "EnterMainMenu", nameof(MainMenuPre), null);
            Hook(typeof(UIMgr), "BackToMenu", nameof(MainMenuPre), null);
            // The level's own Main Menu button (InGameBtn "BackToMenu") kills the board itself before it calls UIMgr.EnterMainMenu
            // (isil InGameBtn.txt:856 vs 876+), so the question must come before the button's handler. Its own hook: if it cannot be
            // applied, the pause menu still works (only the card-screen question is lost), so HooksOk is not touched.
            try
            {
                var btn = AccessTools.Method(typeof(InGameBtn), "OnMouseUpAsButton", Type.EmptyTypes);
                if (!Patches.TryPatch(h, btn, "InGameBtn.OnMouseUpAsButton (Main Menu question)", new HarmonyMethod(typeof(GuestPauseMenu).GetMethod(nameof(BackBtnPre), BindingFlags.Static | BindingFlags.NonPublic)), null))
                    failed("InGameBtn.OnMouseUpAsButton (Main Menu question)");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "Main Menu question hook: " + ex.Message); }
            // Restart has two paths (the board's EnterGame and HoverGardenManager.RestartRun); both start in this method.
            Hook(typeof(PauseMenu_Btn), "Restart", nameof(SharedGamePre), null);
            Hook(typeof(PauseMenu), "SwitchJigs", nameof(SharedGamePre), null);
        }

        /// <summary>A friend in a running level: the mirror is on and no teardown is under way.</summary>
        internal static bool Guest => Net.Join != null && FriendMirror.On && !Level.GameHooks.JoinerTeardownPending;

        /// <summary>Where this copy's PauseMenu is in the game's menu stack: 2 on top, 1 under a screen opened from it, 0 not there.</summary>
        internal static int Where()
        {
            var ui = GameAPP.UIManager;
            var pm = PauseMenu.Instance;
            return ui == null || pm == null ? 0 : VoteUi.InStack(ui, pm);
        }

        /// <summary>The host's pause menu is up and this friend has none open: its Esc and MENU may open the menu again.</summary>
        public static bool AllowPauseGame() => _bypass || (Guest && HooksOk && FriendMirror.HostMenu && Where() == 0);

        // ---------------------------------------------------------------- per frame

        public static void Frame()
        {
            if (!Guest) return;
            MainThread.Assert("GuestPauseMenu.Frame");
            int where = Where();
            if (GameAPP.config != null) _speed.Remember(GameAPP.config.gameSpeed);
            if (where == 0) { _ours = false; _gate.Reset(); }
            else { Dress(); AskLeave(); DressLive(); }
            bool ownScreen = VoteUi.OwnScreenUp || ScratchUi.CardUp || Net.Join?.Ballot != null || Net.Join?.Scratch != null;
            var a = _logic.Step(new GuestPauseInput(FriendMirror.HostPaused, FriendMirror.HostMenu, ownScreen, where != 0, where != 0 && _ours, where == 1, FusionMP.Level.EndingShow.OnScreen != null));
            if (a == GuestPauseAction.Open && !HooksOk) { _logic.OpenFailed(); a = GuestPauseAction.ShowStrip; }
            LastAction = a;
            if (a == GuestPauseAction.Open) Open();
            else if (a == GuestPauseAction.Close) Close();
            Strip(a == GuestPauseAction.ShowStrip);
        }

        /// <summary>The friend's level ends (FriendMirror.End). The teardown's PopAll takes the menu with it.</summary>
        public static void End()
        {
            _logic.Reset();
            _ours = false; _bypass = false;
            _gate.Reset(); _labelFor = SharedPause.None;
            // The friend's own saved game speed is never changed by a session (the menu's slider is hidden); put it back in memory if it moved.
            if (GameAPP.config != null && _speed.Restore(GameAPP.config.gameSpeed) is float v)
            {
                GameAPP.config.gameSpeed = v;
                MpLog.I.Warn(LogCat.LEVEL, "pause: the friend's game speed changed during the session; put back");
            }
            _speed.Clear();
            Strip(false);
        }

        static void Strip(bool show)
        {
            if (show)
            {
                var host = System.Linq.Enumerable.FirstOrDefault(Net.Join?.Players ?? (IReadOnlyList<Core.Session.PlayerEntry>)Array.Empty<Core.Session.PlayerEntry>(), p => p.Id == 0)?.Name ?? UserText.TheHost;
                Level.LevelUi.ShowWaiting(UserText.HostPaused(host), null);
                _strip = true;
            }
            else if (_strip) { _strip = false; Level.LevelUi.HideWaiting(); }
        }

        /// <summary>The same path as the host's own MENU button: music paused, the menu pushed, status Pause. A Puzzle level
        /// has its own bottom menu for that.</summary>
        static void Open()
        {
            _bypass = true;
            try { GameCalls.PressMenu(); }
            finally { _bypass = false; }
            if (Where() == 0)
            {
                _logic.OpenFailed();
                MpLog.I.Warn(LogCat.LEVEL, "pause: the game's pause menu did not open here; the strip stands in");
            }
            else MpLog.I.Info(LogCat.LEVEL, "pause: the host opened its pause menu; opened this copy's");
        }

        /// <summary>Only from the menu's top page: BackToGame pops whatever is on top of the stack.</summary>
        static void Close()
        {
            if (Where() != 2) return;
            _bypass = true;
            try
            {
                UIMgr.BackToGame();
                MpLog.I.Info(LogCat.LEVEL, "pause: the host resumed; closed this copy's pause menu");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: closing the pause menu: " + ex.Message); }
            finally { _bypass = false; }
        }

        // ---------------------------------------------------------------- asking the host (anyone can pause everyone)

        static bool OwnScreen() => VoteUi.OwnScreenUp || ScratchUi.CardUp || Net.Join?.Ballot != null || Net.Join?.Scratch != null || FusionMP.Level.EndingShow.OnScreen != null;

        /// <summary>This friend's MENU or Esc: a request to the host to pause for everyone. It never opens a menu here and never
        /// touches the time scale or the game status; the menu comes when the host's pause arrives.</summary>
        internal static void RequestPause()
        {
            if (!Guest || !HooksOk || FriendMirror.HostPaused || Where() != 0 || OwnScreen()) return;
            long now = Net.NowMs();
            if (now - _lastAsk < 1000) return;
            _lastAsk = now;
            Net.Join!.SendPause(PauseOp.Pause);
            _reqSent++;
            MpLog.I.Info(LogCat.LEVEL, "pause: asked the host to pause");
        }

        /// <summary>The Resume button or Esc on this friend's pause menu: the one who paused resumes with one click, anyone else with two.</summary>
        internal static void ResumeClick()
        {
            if (Where() != 2) return;
            bool mine = FriendMirror.HostPausedBy == Net.Join!.MyId;
            var r = _gate.Click(mine, Net.NowMs());
            MpLog.I.Info(LogCat.LEVEL, "pause: resume click (" + (mine ? "mine" : "not mine") + "): " + r);
            if (r == Core.Play.ResumeClick.Resume) Net.Join.SendPause(PauseOp.Resume);
        }

        internal static void OnPausePressed() { if (Where() == 0) RequestPause(); else ResumeClick(); }

        /// <summary>Per frame on an open menu: the Resume text while the second click is awaited, the who-paused line for a new owner.</summary>
        static void DressLive()
        {
            var pm = PauseMenu.Instance;
            if (pm == null) return;
            try
            {
                PauseMenuText.SetResume(pm, _gate.Armed(Net.NowMs()));
                byte by = FriendMirror.HostPausedBy;
                if (by != _labelFor && by != SharedPause.None) { _labelFor = by; PauseMenuText.SetLabel(pm, WhoLine(by)); }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: updating the friend's pause menu text: " + ex.Message); }
        }

        static string WhoLine(byte by) => UserText.PausedBy(PauseText.Who(by, Net.Join!.Players, UserText.TheHost));

        internal static string? PausedByText() { var pm = PauseMenu.Instance; return pm == null ? null : PauseMenuText.LabelText(pm); }
        internal static string? ResumeText() { var pm = PauseMenu.Instance; return pm == null ? null : PauseMenuText.ResumeTmp(pm)?.text; }
        internal static bool Armed => _gate.Armed(Net.NowMs());

        /// <summary>Hides what would change the shared game. A new menu each time (Pop destroys it), so each is dressed once.</summary>
        static void Dress()
        {
            var pm = PauseMenu.Instance;
            if (pm == null || pm.GetInstanceID() == _dressed) return;
            _dressed = pm.GetInstanceID();
            Hidden.Clear();
            void Off(GameObject? go, string what)
            {
                if (go == null || !go.activeSelf) return;
                go.SetActive(false);
                Hidden.Add(what);
            }
            try
            {
                _labelFor = FriendMirror.HostPausedBy;
                if (_labelFor != SharedPause.None) PauseMenuText.SetLabel(pm, WhoLine(_labelFor));
                // Game speed is this player's own saved setting: the shared game runs at the host's, so the slider is not offered.
                Off(pm.GetComponentInChildren<GameSpeedMgr>(true)?.gameObject, "SpeedValue");
                Off(pm.btnRestart, "btnRestart");
                Off(pm.checkRestart, "checkRestart");
                Off(pm.save, "save");
                // The jigsaw switch (and any other Restart button) is a UI button whose click calls the method by name.
                foreach (var b in pm.GetComponentsInChildren<UnityEngine.UI.Button>(true))
                {
                    if (b == null) continue;
                    var click = b.onClick;
                    for (int i = 0; click != null && i < click.GetPersistentEventCount(); i++)
                    {
                        string m = click.GetPersistentMethodName(i);
                        if (m == "SwitchJigs" || m == "Restart") { Off(b.gameObject, b.name + " (" + m + ")"); break; }
                    }
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: hiding the menu's shared-game buttons: " + ex.Message); }
            MpLog.I.Info(LogCat.LEVEL, "pause: friend's pause menu; hidden: " + (Hidden.Count > 0 ? string.Join(", ", Hidden) : "nothing"));
        }

        /// <summary>Main Menu's question on a friend: "Leave the session?" (its answer leaves, see <see cref="MainMenuPre"/>).
        /// The question is the longest text in the quit panel that is not on one of its buttons.</summary>
        static void AskLeave()
        {
            GameObject? root = null;
            try
            {
                var top = GameAPP.UIManager?.Peak();
                for (int i = 0; top != null && i < top.Count && root == null; i++)
                    if (top[i] != null && top[i].uIType == UIType.PauseMenu_checkQuit) root = top[i].gameObject;
                var pm = PauseMenu.Instance;
                if (root == null && pm != null && pm.checkQuit != null && pm.checkQuit.activeInHierarchy) root = pm.checkQuit;
                if (root == null || root.GetInstanceID() == _asked) return;
                _asked = root.GetInstanceID();
                TMP_Text? best = null;
                UnityEngine.UI.Text? bestUi = null;
                int len = 0;
                foreach (var t in root.GetComponentsInChildren<TMP_Text>())
                    if (t != null && !OnButton(t.transform, root.transform) && (t.text?.Length ?? 0) > len) { best = t; bestUi = null; len = t.text!.Length; }
                foreach (var t in root.GetComponentsInChildren<UnityEngine.UI.Text>())
                    if (t != null && !OnButton(t.transform, root.transform) && (t.text?.Length ?? 0) > len) { bestUi = t; best = null; len = t.text!.Length; }
                if (best != null) { AskedWith = "text " + best.name + " was \"" + best.text + "\""; best.text = UserText.LeaveSessionAsk; }
                else if (bestUi != null) { AskedWith = "text " + bestUi.name + " was \"" + bestUi.text + "\""; bestUi.text = UserText.LeaveSessionAsk; }
                else
                {
                    // Only pictures: a line of our own over the panel.
                    var tpl = Ui.UiKit.LoadTemplates();
                    if (tpl == null) { AskedWith = "none (no templates)"; MpLog.I.Warn(LogCat.LEVEL, "pause: no text in the quit panel to ask with"); return; }
                    Ui.UiKit.Label(tpl, root.transform, "FusionMP_LeaveAsk", UserText.LeaveSessionAsk, 0, 0, 700, 100, 44, TextAlignmentOptions.Center);
                    AskedWith = "own label";
                }
                MpLog.I.Info(LogCat.LEVEL, "pause: friend's quit question is \"" + UserText.LeaveSessionAsk + "\" (" + AskedWith + ")");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: changing the quit question: " + ex.Message); }
        }

        static bool OnButton(Transform t, Transform root)
        {
            for (var x = t; x != null && x.Pointer != root.Pointer; x = x.parent)
                if (x.GetComponent<UnityEngine.UI.Button>() != null || x.GetComponent<PauseMenu_Btn>() != null) return true;
            return false;
        }

        // ---------------------------------------------------------------- hooks

        /// <summary>The game's own entry to the pause menu (Esc and MENU, from IZBottomMenu.Update, Mouse.Update and the PauseGame calls).
        /// On a friend it is a request to the host, or a resume click when the menu is already up; the menu itself opens only for
        /// the host's pause (the mod's own call, or this copy's menu being gone while the host's is still up).</summary>
        static bool EnterPausePre()
        {
            try
            {
                if (!Guest || _bypass) return true;
                if (FriendMirror.HostMenu && Where() == 0) return true;
                OnPausePressed();
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: EnterPauseMenu pre hook: " + ex); return false; }   // never open a menu on a friend by accident
        }

        /// <summary>Resume (button and Esc) on a friend: the host decides. The local menu closes only when the host has already resumed
        /// or when the mod itself closes it.</summary>
        static bool BackToGamePre()
        {
            try
            {
                if (!Guest || _bypass) return true;
                if (!FriendMirror.HostMenu || Where() != 2) return true;
                ResumeClick();
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: BackToGame pre hook: " + ex); return true; }
        }

        /// <summary>A friend's menu opened for the host's pause is closed by the mod when the host resumes; one the friend
        /// opened for itself at another time is left to the friend.</summary>
        static void EnterPausePost()
        {
            try
            {
                if (!Guest) return;
                _ours = true;   // the only menu a friend can have is the shared one
                Dress();
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: EnterPauseMenu hook: " + ex); }
        }

        /// <summary>BackToGame sets this copy's own speed (config.gameSpeed); the friend's lawn runs at the host's.</summary>
        static void BackToGamePost()
        {
            try { if (Guest) Time.timeScale = FriendMirror.HostTimeScale; }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: BackToGame hook: " + ex); }
        }

        /// <summary>Main Menu from a friend's pause menu: exactly the Leave button (Net.Leave); the teardown then goes to the
        /// menu. Any other way to the main menu is left alone.</summary>
        /// <summary>The level's Main Menu button: the same rules as the menu calls it makes, asked before it kills the board.</summary>
        static bool BackBtnPre(InGameBtn __instance)
        {
            try { if (__instance == null || __instance.gameObject.name != "BackToMenu") return true; }
            catch (Exception) { return true; }
            return MainMenuPre();
        }

        static bool MainMenuPre()
        {
            try
            {
                if (Guest && Where() != 0)
                {
                    MpLog.I.Info(LogCat.LEVEL, "pause: Main Menu on the friend's pause menu; leaving the session as Leave does");
                    Net.Leave();
                    return false;
                }
                // The card screen's own Main Menu button: a friend is asked first (the game alone and the host are never touched).
                var v = FusionMP.Core.Level.CardScreenMenus.MainMenu(Net.Join != null, JoinDriver.InCardPick, GameHooks.JoinerTeardownPending, JoinDriver.Bypass, LevelUi.AskUp);
                if (v == FusionMP.Core.Level.MainMenuVerdict.Ask)
                {
                    MpLog.I.Info(LogCat.LEVEL, "pause: Main Menu on the card screen; asking");
                    LevelUi.ShowLeaveAsk(() => { MpLog.I.Info(LogCat.LEVEL, "pause: leaving as Leave does"); Net.Leave(); });
                    return false;
                }
                return v != FusionMP.Core.Level.MainMenuVerdict.Swallow;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: Main Menu hook: " + ex); return true; }
        }

        /// <summary>Restart and the jigsaw switch never run on a friend: they would change a level that is the host's.</summary>
        static bool SharedGamePre(MethodBase __originalMethod)
        {
            if (Net.Join == null) return true;
            try
            {
                if (!(Level.JoinDriver.Frozen || FriendMirror.On)) return true;
                MpLog.I.Info(LogCat.LEVEL, "pause: " + __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name + " blocked on a friend");
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "guest pause: shared-game hook: " + ex); return false; }   // in a session: never on a friend
        }
    }

    /// <summary>Text changes on the game's own pause menu, shared by the friend's and the host's (a friend's pause): no new menu, no
    /// new style. The who-paused line is a copy of the menu's own "name" text; the Resume text is the button's own, swapped while a
    /// second click is awaited and put back exactly.</summary>
    internal static class PauseMenuText
    {
        const string LabelName = "FusionMP_PausedBy";
        static int _resumeInst; static string? _resumeOrig;

        internal static TMP_Text? ResumeTmp(PauseMenu pm) => pm.backToGame == null ? null : pm.backToGame.GetComponentInChildren<TMP_Text>(true);

        internal static TMP_Text? Label(PauseMenu pm)
        {
            foreach (var t in pm.GetComponentsInChildren<TMP_Text>(true)) if (t != null && t.gameObject.name == LabelName) return t;
            return null;
        }

        internal static string? LabelText(PauseMenu pm) => Label(pm)?.text;

        internal static void SetLabel(PauseMenu pm, string text)
        {
            var lbl = Label(pm);
            if (lbl == null)
            {
                // A copy of the menu's own slider label ("BGM": same font, size and colour), centred on the stone between its
                // engraved "MENU" title and the BGM row, where the game has empty stone: no new style, nothing covered.
                var music = pm.transform.Find("MusicValue"); var sound = pm.transform.Find("SoundValue");
                var src = music != null ? music.Find("text")?.GetComponent<TMP_Text>() : null;
                if (src == null || sound == null) { MpLog.I.Warn(LogCat.LEVEL, "pause: no BGM label on the pause menu to copy for the who-paused line"); return; }
                var go = UnityEngine.Object.Instantiate(src.gameObject, pm.transform);
                go.name = LabelName;
                lbl = go.GetComponent<TMP_Text>();
                float row = music.position.y - sound.position.y;
                go.transform.position = new Vector3(pm.transform.position.x, music.position.y + row * 0.78f, src.transform.position.z);
                var rt = go.GetComponent<RectTransform>();
                if (rt != null) rt.sizeDelta = new Vector2(Math.Max(rt.sizeDelta.x * 4f, 600f), rt.sizeDelta.y);
                lbl.enableWordWrapping = false;
                lbl.fontSize = src.fontSize * 0.85f;
                lbl.alignment = TextAlignmentOptions.Center;
            }
            lbl.text = text;
            lbl.gameObject.SetActive(true);
        }

        /// <summary>The Resume button's text: "Click Again" while armed, its own text otherwise.</summary>
        internal static void SetResume(PauseMenu pm, bool armed)
        {
            var t = ResumeTmp(pm);
            if (t == null) return;
            int id = pm.GetInstanceID();
            if (id != _resumeInst) { _resumeInst = id; _resumeOrig = t.text; }
            string want = armed ? UserText.ClickAgainToResume : (_resumeOrig ?? t.text);
            if (t.text != want) t.text = want;
        }
    }
}

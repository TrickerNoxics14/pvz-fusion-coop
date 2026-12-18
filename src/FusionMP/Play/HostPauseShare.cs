using System;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;
using FusionMP.Level;
using HarmonyLib;
using Il2Cpp;

namespace FusionMP.Play
{
    /// <summary>
    /// The host's side of "anyone can pause everyone" (owner 2026-12-10). The host's real game is the only pause there is: a friend's
    /// MENU or Esc arrives as a <see cref="PauseRequest"/>, the rules are <see cref="SharedPause"/>'s (Core, tested), and an accepted
    /// request presses the host's own MENU. Resume: the host's menu closes for a friend's resume request once it is on top, and the
    /// host itself resumes a friend's pause with two clicks (<see cref="ResumeGate"/>). Nothing here changes without a session;
    /// a pause the host made itself, or the game made by itself, leaves the host's menu as the game has it. Main thread only.
    /// </summary>
    public static class HostPauseShare
    {
        static readonly SharedPause _logic = new SharedPause();
        static readonly ResumeGate _gate = new ResumeGate();
        static bool _ourClose;
        static int _dressed;
        /// <summary>Test copies: the host is waiting for a second click on Resume.</summary>
        internal static bool Armed => Net.Host != null && _gate.Armed(Net.NowMs());

        /// <summary>Who paused: a player id, <see cref="SharedPause.None"/> when nobody has a menu up here. Not on a friend.</summary>
        public static byte Owner => Net.Host == null ? SharedPause.None : _logic.Owner;

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            const string name = "UIMgr.BackToGame (shared pause)";
            MethodBase? target = null;
            try { target = AccessTools.Method(typeof(UIMgr), "BackToGame", Type.EmptyTypes); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
            var pre = new HarmonyMethod(typeof(HostPauseShare).GetMethod(nameof(BackToGamePre), BindingFlags.Static | BindingFlags.NonPublic));
            if (!Patches.TryPatch(h, target, name, pre, null)) failed(name);
        }

        public static void Frame()
        {
            MainThread.Assert("HostPauseShare.Frame");
            var h = Net.Host;
            if (h == null) { _logic.Reset(); _gate.Reset(); return; }
            while (h.Pauses.Count > 0)
            {
                var (player, req) = h.Pauses.Dequeue();
                _logic.Offer(player, req.Op, Net.NowMs());
            }
            // The friend who paused left: the pause is the host's (one click to resume), and the host's menu looks as the game's own.
            byte owner0 = _logic.Owner;
            if (owner0 != SharedPause.None && owner0 != SharedPause.HostId && !h.Players.Any(p => p.Id == owner0))
            {
                _logic.PlayerLeft(owner0);
                _gate.Reset();
                try
                {
                    var pm0 = PauseMenu.Instance;
                    if (pm0 != null) { PauseMenuText.SetLabel(pm0, ""); PauseMenuText.SetResume(pm0, false); }
                }
                catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: undressing the host's menu: " + ex.Message); }
                _dressed = 0;
                MpLog.I.Info(LogCat.LEVEL, $"pause: player {owner0} paused and left; the pause is the host's now");
            }
            int where = GuestPauseMenu.Where();
            bool menuUp = where != 0;
            if (!menuUp) _gate.Reset();   // a new menu starts un-armed
            bool running = h.Level != null && h.LevelStarted && GameCalls.BoardAlive() && !GameCalls.OnCardScreen();
            bool busy = HostDriver.HoldsTime || h.WaitingFor.Count > 0 || VoteUi.OwnScreenUp || ScratchUi.CardUp
                || (!menuUp && GameAPP.theGameStatus != GameStatus.InGame);
            var action = _logic.Step(new SharedPauseState(running, HostDriver.EndScreenUp, busy, menuUp, where == 2));
            if (action == SharedPauseAction.OpenMenu)
            {
                GameCalls.PressMenu();
                if (GuestPauseMenu.Where() == 0)
                {
                    MpLog.I.Warn(LogCat.LEVEL, "pause: a friend asked to pause but the host's menu did not open");
                    _logic.Reset();
                }
                else MpLog.I.Info(LogCat.LEVEL, "pause: " + PauseText.Who(_logic.Owner, h.Players, UserText.TheHost) + " paused the game");
            }
            else if (action == SharedPauseAction.CloseMenu)
            {
                _ourClose = true;
                try { UIMgr.BackToGame(); MpLog.I.Info(LogCat.LEVEL, "pause: a friend resumed; closed the host's pause menu"); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: closing the host's menu: " + ex.Message); }
                finally { _ourClose = false; }
            }
            Dress(h, _logic.Owner);
        }

        /// <summary>Only for a friend's pause: who paused, and the Resume text while the second click is awaited.</summary>
        static void Dress(HostSession h, byte owner)
        {
            var pm = PauseMenu.Instance;
            if (pm == null || GuestPauseMenu.Where() == 0 || owner == SharedPause.None || owner == SharedPause.HostId) return;
            try
            {
                if (pm.GetInstanceID() != _dressed)
                {
                    _dressed = pm.GetInstanceID();
                    PauseMenuText.SetLabel(pm, UserText.PausedBy(PauseText.Who(owner, h.Players, UserText.TheHost)));
                }
                PauseMenuText.SetResume(pm, _gate.Armed(Net.NowMs()));
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "pause: dressing the host's menu: " + ex.Message); }
        }

        /// <summary>The Resume button and the Esc key (both end in BackToGame). A friend's pause needs two clicks from the host.</summary>
        static bool BackToGamePre()
        {
            try
            {
                if (_ourClose || Net.Host == null || !Net.Host.LevelStarted) return true;
                var owner = Owner;
                if (owner == SharedPause.None || owner == SharedPause.HostId) return true;   // the host's own pause: the game alone
                if (GuestPauseMenu.Where() != 2) return true;
                return _gate.Click(false, Net.NowMs()) == ResumeClick.Resume;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "host pause: BackToGame hook: " + ex); return true; }
        }
    }
}

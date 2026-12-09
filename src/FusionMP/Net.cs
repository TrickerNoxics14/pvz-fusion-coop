using System;
using System.Diagnostics;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using UnityEngine;

namespace FusionMP
{
    /// <summary>The only place that creates or destroys sessions. Main thread only, except the *Provider members.</summary>
    public static class Net
    {
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static volatile HostSession? _host;
        static volatile JoinSession? _join;
        static long _frame;
        static bool _prevRunInBackground, _bgApplied;

        public static HostSession? Host => _host;
        public static JoinSession? Join => _join;

        /// <summary>Process-wide monotonic ms.</summary>
        public static long NowMs() => Clock.ElapsedMilliseconds;
        public static long FrameProvider() => System.Threading.Interlocked.Read(ref _frame);
        public static uint HostTickProvider() => _host?.HostTick ?? 0;
        public static double HostTimeProvider()
        {
            var h = _host; if (h != null) return h.HostMs;
            var j = _join; if (j != null && j.Clock.HasSample) return j.Clock.HostNowMs(NowMs());
            return -1;
        }

        public static bool Active
        {
            get
            {
                if (_host != null) return true;
                var j = _join;
                return j != null && (j.State == JoinState.Connecting || j.State == JoinState.InLobby);
            }
        }

        public static string SessionName()
        {
            MainThread.Assert("Net.SessionName");
            string raw = Prefs.Name;
            if (string.IsNullOrWhiteSpace(raw)) raw = GameInfo.PlayerNameFromSave();
            return JoinRules.CleanName(raw, "Player");
        }

        /// <summary>Returns an error text for the player (no session is created), or null on success.</summary>
        public static string? StartHost()
        {
            MainThread.Assert("Net.StartHost");
            Leave();
            if (!GameInfo.BuildOk) return "Can't start: the game files could not be checked (" + GameInfo.BuildError + ").";
            FusionMP.Level.GameHooks.FinishLater("Host");
            string? pre = Preflight(); if (pre != null) return pre;
            var h = new HostSession(SessionName(), Prefs.Password, GameInfo.Build.Hash, GameInfo.Build.Files, NowMs, MpLog.I);
            string? err;
            try { err = h.Start(Prefs.Port); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "host start failed: " + ex); err = "Couldn't start hosting: " + ex.Message; }
            if (err != null) { h.Dispose(); return err; }
            _host = h;
            UpdateBackground();
            return null;
        }

        /// <summary>Returns an error text for the player, or null when the join attempt began (status via Join.StatusText).</summary>
        public static string? StartJoin(string ip)
        {
            MainThread.Assert("Net.StartJoin");
            Leave();
            if (!GameInfo.BuildOk) return "Can't join: the game files could not be checked (" + GameInfo.BuildError + ").";
            // Before LogicBlocks: it skips methods already hooked, so every start-up hook must be in first (review 2026-12-08).
            FusionMP.Level.GameHooks.FinishLater("Join");
            string? pre = Preflight(); if (pre != null) return pre;
            // A friend's lawn never runs its own logic (stage 3a mirror): blocks for the length of the session.
            var hm = FusionMP.Level.GameHooks.Harmony;
            if (hm == null) return UserText.PatchesMissing("no Harmony instance");
            FusionMP.Mirror.LogicBlocks.Begin(hm);   // a few patches each frame (Tick), so joining does not freeze
            var j = new JoinSession(SessionName(), Prefs.JoinPassword, GameInfo.Build.Hash, GameInfo.Build.Files, NowMs, MpLog.I);
            _join = j;
            try { j.Begin(ip, Prefs.JoinPort); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "join start failed: " + ex); }
            Prefs.LastIp = ip;
            UpdateBackground();
            return null;
        }

        /// <summary>Before any session: every required game hook attached, and the save backed up (design 6.3, 6.5).</summary>
        static string? Preflight()
        {
            if (FusionMP.Level.GameHooks.HooksPending > 0)
            {
                MpLog.I.Error(LogCat.PATCH, "session refused: game hooks still installing");
                return UserText.PatchesMissing("still installing");
            }
            var missing = FusionMP.Level.GameHooks.Failed;
            if (missing.Count > 0)
            {
                MpLog.I.Error(LogCat.PATCH, "session refused, required hooks missing: " + string.Join(", ", missing));
                return UserText.PatchesMissing(string.Join(", ", missing));
            }
            return SaveBackup.Run();
        }

        public static void Leave()
        {
            MainThread.Assert("Net.Leave");
            var h = _host; var j = _join;
            _host = null; _join = null;
            bool had = h != null || j != null;
            try { j?.Leave(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "leave failed: " + ex); }
            try { h?.Stop("host left"); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "host stop failed: " + ex); }
            try { j?.Dispose(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "join dispose failed: " + ex); }
            try { h?.Dispose(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "host dispose failed: " + ex); }
            if (had) { MpLog.I.Flush(); MpLog.I.SetSession(""); }
            UpdateBackground();
        }

        /// <summary>Called from OnUpdate after MainThread.Pump.</summary>
        public static void Tick()
        {
            MainThread.Assert("Net.Tick");
            System.Threading.Interlocked.Exchange(ref _frame, Time.frameCount);
            if (FusionMP.Mirror.LogicBlocks.Step(30, out var failed) && failed != null && _join != null)
            {
                Leave();
                FusionMP.Ui.LobbyScreen.OpenWithMessage(UserText.PatchesMissing(failed));
            }
            _host?.Tick();
            _join?.Tick();
            UpdateBackground();
        }

        static void UpdateBackground()
        {
            bool want = Active;
            if (want && !_bgApplied)
            {
                _prevRunInBackground = Application.runInBackground;
                Application.runInBackground = true;
                _bgApplied = true;
            }
            else if (!want && _bgApplied)
            {
                Application.runInBackground = _prevRunInBackground;
                _bgApplied = false;
            }
        }
    }
}

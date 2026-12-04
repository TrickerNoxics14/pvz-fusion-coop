using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.TestMode;
using FusionMP.Ui;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(FusionMP.FusionMPMod), "FusionMP", "0.1.0", "FusionMP")]
[assembly: MelonGame("LanPiaoPiao", "PlantsVsZombiesRH")]

namespace FusionMP
{
    public class FusionMPMod : MelonMod
    {
        long _lastFlushMs;
        bool _logReady;

        public override void OnInitializeMelon()
        {
            var hash = typeof(FusionMPMod).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "GitHash")?.Value ?? "dev";
            MainThread.Init();
            try { GameInfo.Init(); } catch (Exception ex) { MelonLogger.Error("FusionMP GameInfo init failed: " + ex); }
            // Test-copy isolation comes first and fails closed: any problem here ends the process before the game can touch a save.
            bool testMode = false;
            try
            {
                TestCopy.Load();
                if (TestCopy.Broken) TestCopy.FailClosed("testcopy.json is present but invalid: " + TestCopy.BrokenReason);
                else if (TestCopy.Active)
                {
                    if (!ApplyIsolation()) TestCopy.FailClosed("save isolation failed");
                    else { testMode = true; NoCrashDialog(); }
                }
            }
            catch (Exception ex) { TestCopy.FailClosed("test mode init threw: " + ex); }
            try { Prefs.Init(); }
            catch (Exception ex) { MelonLogger.Error("FusionMP prefs init failed: " + ex); }
            try
            {
                string name = JoinRules.CleanName(
                    string.IsNullOrWhiteSpace(Prefs.Name) ? GameInfo.PlayerNameFromSave() : Prefs.Name, "Player");
                if (!Enum.TryParse<LogLevel>(Prefs.LogLevel, true, out var lvl)) lvl = LogLevel.Debug;
                var dir = Path.Combine(GameInfo.GameDir, "UserData", "FusionMP", "logs");
                var early = MpLog.I.SnapshotRing(); // entries logged before the log files existed (isolation setup)
                MpLog.I.Configure(dir, name, lvl, () => DateTime.Now, Net.HostTimeProvider, Net.FrameProvider, Net.HostTickProvider);
                _logReady = true;
                MpLog.I.Info(LogCat.STATE, $"FusionMP 0.1.0 loaded (build {hash}) name=\"{name}\" logLevel={lvl} instance={MpLog.I.Instance}");
                WatchUnhandled();
                foreach (var e in early) MpLog.I.Write(e.Cat, e.Level, "(early) " + e.Message);
                GameInfo.ComputeBuild();
                Overlay.Init();
                UiKit.Init();
                // Test copies only, to find which side a freeze is on (level 31, 2026-12-03): save isolation and the bot stay,
                // every multiplayer and probe hook is left out.
                bool bare = testMode && Environment.GetEnvironmentVariable("FUSIONMP_BARE") == "1";
                if (bare) MpLog.I.Warn(LogCat.PATCH, "BARE test copy: no multiplayer or probe hooks (save isolation only)");
                FusionMP.Play.HostPointer.Init(HarmonyInstance);
                if (!bare)
                {
                    try { FusionMP.Level.GameHooks.Apply(HarmonyInstance); }
                    catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "level hooks threw: " + ex); }
                }
                // FUSIONMP_NOPROBE=1: multiplayer hooks on, test-only probe hooks off (only the injected click stays), so a
                // run matches what players get.
                bool noProbe = testMode && !bare && Environment.GetEnvironmentVariable("FUSIONMP_NOPROBE") == "1";
                if (noProbe)
                {
                    MpLog.I.Warn(LogCat.PATCH, "NOPROBE test copy: multiplayer hooks on, probe hooks off");
                    FusionMP.Play.PlayProbe.ApplyInputOnly(HarmonyInstance);
                }
                if (testMode && !bare && !noProbe)
                {
                    try { FusionMP.Mirror.MirrorProbe.Apply(HarmonyInstance); }
                    catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "mirror probe hooks threw: " + ex); }
                    try { FusionMP.Play.PlayProbe.Apply(HarmonyInstance); }
                    catch (Exception ex) { MpLog.I.Error(LogCat.PATCH, "play probe hooks threw: " + ex); }
                }
                if (testMode)
                {
                    MpLog.I.Info(LogCat.STATE, $"test copy {TestCopy.Id} window=[{string.Join(",", TestCopy.Window)}] mute={TestCopy.Mute}");
                    BotPipe.Start();
                }
            }
            catch (Exception ex) { MelonLogger.Error("FusionMP log init failed: " + ex); }
            MelonLogger.Msg($"FusionMP 0.1.0 loaded (build {hash})");
        }

        // Error entries write an incident file on their own, so logging these also keeps the last 30 s.
        static void WatchUnhandled()
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                try { MpLog.I.Error(LogCat.ERROR, "unhandled exception: " + e.ExceptionObject); MpLog.I.Flush(); } catch { }
            };
            // A faulted task nobody awaited (possibly another mod's): kept, but it is not an error of this session.
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                try
                {
                    string what = "unobserved task exception: " + e.Exception.GetBaseException();
                    MpLog.I.Warn(LogCat.ERROR, what);
                    MpLog.I.Incident("unhandled", what);
                }
                catch { }
            };
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

        /// <summary>Test copies only: a crash ends the process without the Windows "System Error" box, which otherwise popped
        /// up on the owner's screen (2026-12-03, twice). The crash is still in the Windows event log and our logs.</summary>
        static void NoCrashDialog()
        {
            const uint SEM_FAILCRITICALERRORS = 0x0001, SEM_NOGPFAULTERRORBOX = 0x0002, SEM_NOOPENFILEERRORBOX = 0x8000;
            try { SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX); }
            catch (Exception ex) { MelonLogger.Warning("FusionMP: SetErrorMode failed: " + ex.Message); }
        }

        // Il2Cpp type loads happen inside SaveIsolation.Apply's helpers; a failure to load them lands here and counts as isolation failure.
        bool ApplyIsolation()
        {
            try { return SaveIsolation.Apply(HarmonyInstance); }
            catch (Exception ex)
            {
                MelonLogger.Error("FusionMP save isolation threw: " + ex);
                return false;
            }
        }

        public override void OnLateUpdate()
        {
            if (!_logReady) return;
            // After the animators of this frame (test copies only: the probe records nothing unless a bot started it).
            try { FusionMP.Mirror.AnimTrace.Frame(); } catch (Exception ex) { Err("AnimTrace.Frame", ex); }
        }

        public override void OnUpdate()
        {
            if (!_logReady) return;
            try { MainThread.Pump(); } catch (Exception ex) { Err("Pump", ex); }
            try { Net.Tick(); } catch (Exception ex) { Err("Net.Tick", ex); }
            try { Perf.Frame(); } catch (Exception ex) { Err("Perf.Frame", ex); }
            try { FusionMP.Level.GameCalls.Frame(); } catch (Exception ex) { Err("GameCalls.Frame", ex); }
            try { FusionMP.Level.HostDriver.Frame(); } catch (Exception ex) { Err("HostDriver.Frame", ex); }
            try { FusionMP.Play.HostPlay.Frame(); } catch (Exception ex) { Err("HostPlay.Frame", ex); }
            try { FusionMP.Level.JoinDriver.Frame(); } catch (Exception ex) { Err("JoinDriver.Frame", ex); }
            try { FusionMP.Level.LevelUi.Frame(); } catch (Exception ex) { Err("LevelUi.Frame", ex); }
            try { FusionMP.Mirror.HostCapture.Frame(); } catch (Exception ex) { Err("HostCapture.Frame", ex); }
            try { FusionMP.Mirror.FriendMirror.Frame(); } catch (Exception ex) { Err("FriendMirror.Frame", ex); }
            try { FusionMP.Play.FriendPlay.Frame(); } catch (Exception ex) { Err("FriendPlay.Frame", ex); }
            try { FusionMP.Play.CursorView.Frame(); } catch (Exception ex) { Err("CursorView.Frame", ex); }
            try { TestCopy.Update(); BotCommands.Frame(); } catch (Exception ex) { Err("TestMode.Update", ex); }
            try { FusionMP.Play.PlayProbe.Frame(); } catch (Exception ex) { Err("PlayProbe.Frame", ex); }
            try { Overlay.Update(); } catch (Exception ex) { Err("Overlay.Update", ex); }
            try { MenuEntry.Update(); } catch (Exception ex) { Err("MenuEntry.Update", ex); }
            try { SettingsEntry.Update(); } catch (Exception ex) { Err("SettingsEntry.Update", ex); }
            try { LobbyScreen.Update(); } catch (Exception ex) { Err("LobbyScreen.Update", ex); }
            try
            {
                long now = Net.NowMs();
                if (now - _lastFlushMs >= 200) { _lastFlushMs = now; MpLog.I.Flush(); }
            }
            catch (Exception ex) { Err("Flush", ex); }
        }

        public override void OnGUI()
        {
            if (!_logReady) return;
            try { Overlay.Draw(); } catch (Exception ex) { Err("Overlay.Draw", ex); }
            try { MenuEntry.OnGUI(); LobbyScreen.OnGUI(); } catch (Exception ex) { Err("Lobby.OnGUI", ex); }
        }

        public override void OnApplicationQuit()
        {
            try { BotPipe.Stop(); } catch { }
            try { Net.Leave(); } catch (Exception ex) { Err("Net.Leave", ex); }
            try { MpLog.I.Flush(); } catch (Exception ex) { MelonLogger.Error("FusionMP flush failed: " + ex); }
        }

        static readonly ErrorThrottle Throttle = new ErrorThrottle(Net.NowMs);

        static void Err(string where, Exception ex)
        {
            try
            {
                var line = Throttle.Line(where, ex);
                if (line != null) MpLog.I.Error(LogCat.ERROR, line);
            }
            catch { MelonLogger.Error("FusionMP " + where + " failed: " + ex); }
        }
    }
}

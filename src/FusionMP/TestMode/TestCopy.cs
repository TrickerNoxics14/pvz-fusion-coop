using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FusionMP.Core.Session;
using FusionMP.Core.Logging;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Test-copy identity (UserData/FusionMP/testcopy.json) and window placement. Active only for the P1..P4 test copies.</summary>
    public static class TestCopy
    {
        public static bool Active { get; private set; }
        /// <summary>testcopy.json exists but is unusable. The mod must exit: a broken test copy must never run against the real save.</summary>
        public static bool Broken { get; private set; }
        public static string BrokenReason { get; private set; } = "";
        public static string Id { get; private set; } = "";
        public static int[] Window { get; private set; } = new[] { 0, 0, 960, 540 };
        public static bool Mute { get; private set; }
        public static string SaveDir => Path.Combine(GameInfo.GameDir, "UserData", "FusionMP", "TestSave");

        /// <summary>Reads testcopy.json. Absent file = normal game (inactive). Present but invalid or unreadable = Broken.</summary>
        public static void Load()
        {
            TestCopyConfig cfg;
            if (string.IsNullOrWhiteSpace(GameInfo.GameDir) || !Path.IsPathRooted(GameInfo.GameDir))
            {
                // Can't tell whether this is a test copy: treat as broken rather than silently running as a normal game.
                Broken = true; BrokenReason = "game directory could not be determined"; return;
            }
            try
            {
                string file = Path.Combine(GameInfo.GameDir, "UserData", "FusionMP", "testcopy.json");
                cfg = TestCopyConfig.Parse(File.Exists(file) ? File.ReadAllText(file) : null);
            }
            catch (Exception ex) { cfg = new TestCopyConfig(TestCopyKind.Invalid, "", Window, false, "cannot read file: " + ex.Message); }
            switch (cfg.Kind)
            {
                case TestCopyKind.Valid:
                    Id = cfg.Id; Window = cfg.Window; Mute = cfg.Mute; Active = true; break;
                case TestCopyKind.Invalid:
                    Broken = true; BrokenReason = cfg.Reason; break;
            }
        }

        /// <summary>Logs the reason, flushes, and ends the process immediately (Application.Quit is deferred and too weak).</summary>
        public static void FailClosed(string reason)
        {
            try { MelonLoader.MelonLogger.Error("FusionMP FATAL (test copy): " + reason); } catch { }
            try
            {
                var early = MpLog.I.SnapshotRing(); // keep the specific cause (patch failures etc.) logged before this point
                string root = !string.IsNullOrWhiteSpace(GameInfo.GameDir) && Path.IsPathRooted(GameInfo.GameDir)
                    ? Path.Combine(GameInfo.GameDir, "UserData", "FusionMP", "logs")
                    : Path.Combine(Path.GetTempPath(), "FusionMP-fatal");
                Directory.CreateDirectory(root);
                MpLog.I.Configure(root, "fatal", LogLevel.Debug, () => DateTime.Now, () => -1, () => 0, () => 0);
                foreach (var e in early) MpLog.I.Write(e.Cat, e.Level, "(earlier) " + e.Message);
                MpLog.I.Error(LogCat.ERROR, "FATAL (test copy): " + reason + "; exiting so the real save is never touched");
                MpLog.I.Flush();
            }
            catch { }
            HardExit.Run(() => Environment.Exit(1), KillSelf, TimeSpan.FromSeconds(3));
            // Neither ended the process: never return into the game, which would go on to use the real save.
            Thread.Sleep(Timeout.Infinite);
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint exitCode);

        static void KillSelf()
        {
            try { Process.GetCurrentProcess().Kill(); }
            catch { TerminateProcess(GetCurrentProcess(), 1); }
        }

        // ---- window placement ----
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        static int _frames;
        static bool _audioDone;
        static int _placeTries;

        /// <summary>Main thread, every frame. Does the window work a few frames in, and again once Unity has settled.</summary>
        public static void Update()
        {
            if (!Active) return;
            _frames++;
            if (_frames == 1) Application.runInBackground = true;
            if (Mute && !_audioDone && _frames >= 2) { AudioListener.volume = 0f; _audioDone = true; }
            if (_frames == 5) { try { Screen.fullScreen = false; } catch (Exception ex) { MpLog.I.Warn(LogCat.ERROR, "windowed mode failed: " + ex.Message); } }
            if ((_frames == 10 || _frames == 60) && _placeTries < 4) { _placeTries++; Place(); }
            if (_frames == 120) Application.runInBackground = true; // belt and braces: Net may have restored a stale value
        }

        static IntPtr FindMainWindow()
        {
            uint me = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != me || !IsWindowVisible(h)) return true;
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, 64);
                if (sb.ToString() == "UnityWndClass") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static void Place()
        {
            try
            {
                var h = FindMainWindow();
                if (h == IntPtr.Zero) { MpLog.I.Warn(LogCat.STATE, "test window: game window not found yet"); return; }
                // FUSIONMP_OFFSCREEN: out of sight, as the launcher left it (this placement used to bring it back).
                int x = Environment.GetEnvironmentVariable("FUSIONMP_OFFSCREEN") != null ? -6000 : Window[0];
                bool ok = SetWindowPos(h, IntPtr.Zero, x, Window[1], Window[2], Window[3], SWP_NOZORDER | SWP_NOACTIVATE);
                GetWindowRect(h, out var r);
                MpLog.I.Info(LogCat.STATE, $"test window {Id}: wanted [{Window[0]},{Window[1]},{Window[2]},{Window[3]}] SetWindowPos={ok} final rect x={r.L} y={r.T} w={r.R - r.L} h={r.B - r.T}");
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "window placement failed: " + ex); }
        }
    }
}

using System;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Level
{
    /// <summary>
    /// The host's end screens on a friend (endings 2026-12-10). The host decides everything: when the host's game opens its lose
    /// screen or its "Level Complete" screen, the friend's copy opens the game's own screen too, at the same moment on the
    /// mirror's delayed host clock (EndCue, shown by FriendMirror). The friend's buttons on those screens do nothing but say who
    /// decides: Main Menu, Retry and Close are the host's (the friend follows into the next level or the lobby as always).
    /// Main thread only.
    /// </summary>
    public static class EndingShow
    {
        /// <summary>A friend's own lawn sounds are silent; the game's own lose sound is let through while this is set.</summary>
        public static bool Active { get; private set; }

        /// <summary>This friend shows the host's lose or award screen now.</summary>
        public static EndCueKind? OnScreen { get; private set; }

        /// <summary>Hooks that stop a friend's own buttons on an end screen (the screens would leave the session's level by themselves).</summary>
        public static bool HooksOk { get; private set; }

        public static void Reset()
        {
            if (OnScreen != null)
            {
                OnScreen = null;
                try { Time.timeScale = 1f; } catch { }   // the lose screen stops the game's time; the next screen starts it again
            }
        }

        // ---------------------------------------------------------------- the friend

        /// <summary>The delayed host clock reached the host's end screen (FriendMirror.ShowTimed).</summary>
        public static void Show(EndCue cue)
        {
            try
            {
                if (Net.Join == null || !GameCalls.BoardAlive()) { MpLog.I.Info(LogCat.LEVEL, "ending: no board here; the " + cue.Kind + " screen is not shown"); return; }
                if (OnScreen != null) return;
                if (cue.Kind == EndCueKind.Lose) ShowLose(cue.Text);
                else ShowAward(cue.Numbers);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "ending: " + cue.Kind + " screen failed: " + ex); }
        }

        static void ShowLose(string reason)
        {
            // The game's own call: BoardStatistics.GameOver, every other menu closed, the game's time stopped, music paused, the
            // lose screen with the reason, its sound.
            Active = true;
            try { UIMgr.EnterLoseMenu(reason); }
            finally { Active = false; }
            OnScreen = EndCueKind.Lose;
            FusionMP.TestMode.IntroProbe.Mark("lose_screen");
            MpLog.I.Info(LogCat.LEVEL, "ending: the host's lose screen is on this copy (" + reason + ")");
        }

        static void ShowAward(long[] n)
        {
            var board = Board.Instance;
            var ui = GameAPP.UIManager;
            if (board == null || ui == null) return;
            BoardStatistics? stats = board.boardStatistics;
            if (stats == null) stats = new BoardStatistics(board);
            if (ResultStats.Valid(n)) Fill(stats, n);
            LevelResultMenu.boardStatistics = stats;   // the menu reads it when it starts
            // PrizeMgr.GoBack, without its save, its Board.Die and its next menu (the host's alone): everything else is the game's own.
            ui.PopAll();
            var menu = ui.Push(UIType.LevelResultMenu, false);
            var result = menu?.TryCast<LevelResultMenu>();
            if (result == null) { MpLog.I.Warn(LogCat.LEVEL, "ending: the award screen did not open"); return; }
            result.damageReporter = board.damageReporter;
            // GoBack's Board.Die removes the lawn on the host, the trophy and its white light with it; this copy keeps its board
            // for the level's end (LevelEnd tears it down), but hidden, or the light covers the screen.
            board.gameObject.SetActive(false);
            GameAPP.Instance?.PlayMusic((MusicType)16);   // as GoBack does
            OnScreen = EndCueKind.Result;
            FusionMP.TestMode.IntroProbe.Mark("award_screen");
            MpLog.I.Info(LogCat.LEVEL, "ending: the host's award screen is on this copy");
        }

        static void Fill(BoardStatistics s, long[] n)
        {
            s.gameResult = GameResult.Victory;
            s.startTimeTicks = 0; s.endTimeTicks = n[ResultStats.RealTicks];
            s.gameDuration = n[ResultStats.Duration] / 1000f;
            s.currentWave = (int)n[ResultStats.Wave]; s.maxWave = (int)n[ResultStats.MaxWave]; s.mowerUsedCount = (int)n[ResultStats.Mowers];
            s.zombiesKilled = (int)n[ResultStats.Kills]; s.zombiesMindControlled = (int)n[ResultStats.Charmed]; s.totalZombieDamage = n[ResultStats.Damage];
            s.plantsPlanted = (int)n[ResultStats.Planted]; s.plantsDeath = (int)n[ResultStats.Lost]; s.plantsShoveled = (int)n[ResultStats.Shoveled];
            s.finalSun = (int)n[ResultStats.FinalSun]; s.sunProduced = (int)n[ResultStats.SunProduced]; s.sunConsumed = (int)n[ResultStats.SunConsumed];
            s.finalMoney = (int)n[ResultStats.FinalMoney]; s.moneyEarned = (int)n[ResultStats.MoneyEarned]; s.moneyConsumed = (int)n[ResultStats.MoneyConsumed];
        }

        // ---------------------------------------------------------------- the host

        /// <summary>The numbers of the host's "Level Complete" screen (null when the game made none).</summary>
        public static long[]? ReadStats()
        {
            var s = LevelResultMenu.boardStatistics;
            if (s == null) return null;
            static long P(long v) => v < 0 ? 0 : Math.Min(v, ResultStats.Limit);
            var n = new long[ResultStats.Count];
            n[ResultStats.Duration] = P((long)(s.gameDuration * 1000f));
            n[ResultStats.RealTicks] = P(s.endTimeTicks - s.startTimeTicks);
            n[ResultStats.Wave] = P(s.currentWave); n[ResultStats.MaxWave] = P(s.maxWave); n[ResultStats.Mowers] = P(s.mowerUsedCount);
            n[ResultStats.Kills] = P(s.zombiesKilled); n[ResultStats.Charmed] = P(s.zombiesMindControlled); n[ResultStats.Damage] = P((long)s.totalZombieDamage);
            n[ResultStats.Planted] = P(s.plantsPlanted); n[ResultStats.Lost] = P(s.plantsDeath); n[ResultStats.Shoveled] = P(s.plantsShoveled);
            n[ResultStats.FinalSun] = P(s.finalSun); n[ResultStats.SunProduced] = P(s.sunProduced); n[ResultStats.SunConsumed] = P(s.sunConsumed);
            n[ResultStats.FinalMoney] = P(s.finalMoney); n[ResultStats.MoneyEarned] = P(s.moneyEarned); n[ResultStats.MoneyConsumed] = P(s.moneyConsumed);
            return n;
        }

        // ---------------------------------------------------------------- hooks (optional: without them a friend's end screen buttons work as the game's do)

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            HooksOk = true;
            void Hook(Type t, string m, string pre)
            {
                string name = t.Name + "." + m + " (end screen)";
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (!Patches.TryPatch(h, target, name, new HarmonyMethod(typeof(EndingShow).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic)))) { HooksOk = false; failed(name); }
            }
            Hook(typeof(LoseMenuBtn), "OnMouseUp", nameof(LoseButtonPre));
            Hook(typeof(UIResourcesLoader), "Pop", nameof(PopPre));
        }

        /// <summary>Retry and Main Menu on a friend's lose screen: the host's choice.</summary>
        static bool LoseButtonPre()
        {
            try
            {
                if (OnScreen != EndCueKind.Lose || Net.Join == null) return true;
                Hint();
                return false;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "lose button hook: " + ex); return true; }
        }

        /// <summary>Close on a friend's award screen (the game pops the menu, and its pop runs the next-level step).</summary>
        static bool PopPre(UIResourcesLoader __instance)
        {
            try
            {
                if (OnScreen != EndCueKind.Result || Net.Join == null) return true;
                var top = __instance.Peak();
                if (top == null) return true;
                for (int i = 0; i < top.Count; i++)
                    if (top[i] != null && top[i].TryCast<LevelResultMenu>() != null) { Hint(); return false; }
                return true;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "award pop hook: " + ex); return true; }
        }

        static float _hintAt;

        static void Hint()
        {
            if (Time.unscaledTime - _hintAt < 1f) return;
            _hintAt = Time.unscaledTime;
            string host = JoinDriver.HostName();
            MpLog.I.Info(LogCat.INPUT, "ending: a button on the end screen was pressed; the host decides");
            LevelUi.ShowPlayText(UserText.HostChooses(host), 3f);
        }
    }
}

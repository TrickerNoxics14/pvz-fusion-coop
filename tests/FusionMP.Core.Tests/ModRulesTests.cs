using System;
using System.Threading;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    /// <summary>The decisions the mod takes around Fusion's objects, kept pure so they can be tested.</summary>
    public static class ModRulesTests
    {
        [Test]
        public static void GameScripts_OnlyTheGamesOwnImages()
        {
            foreach (var game in new[] { "Assembly-CSharp.dll", "Assembly-CSharp", "assembly-csharp.dll", "Assembly-CSharp-firstpass.dll" })
                Check.True(GameScripts.IsGameImage(game), game + " is a game script");
            // what draws the cloned pieces and takes their input, other mods, and injected classes
            foreach (var keep in new[] { "UnityEngine.UI.dll", "Unity.TextMeshPro.dll", "UnityEngine.CoreModule.dll",
                "InjectedMonoTypes.dll", "PvZ_Fusion_Translator.dll", "Assembly-CSharpX.dll", "", null })
                Check.True(!GameScripts.IsGameImage(keep), (keep ?? "null") + " stays");
        }

        [Test]
        public static void MenuEntry_NeverInstallsWhenNothingCanClick()
        {
            foreach (var has in new[] { false, true })
                foreach (var failed in new[] { false, true })
                    Check.Equal(MenuEntryAction.Fallback, MenuEntryRules.Decide(false, has, failed), "no click component");
            Check.Equal(MenuEntryAction.Install, MenuEntryRules.Decide(true, false, false));
            Check.Equal(MenuEntryAction.Installed, MenuEntryRules.Decide(true, true, false));
            Check.Equal(MenuEntryAction.Wait, MenuEntryRules.Decide(true, false, true));
        }

        [Test]
        public static void HardExit_KillsWhenExitReturns()
        {
            int exits = 0, kills = 0;
            HardExit.Run(() => exits++, () => Interlocked.Increment(ref kills), TimeSpan.FromSeconds(30));
            Check.Equal(1, exits);
            Check.Equal(1, kills);
        }

        [Test]
        public static void HardExit_KillsWhenExitThrows()
        {
            int kills = 0;
            HardExit.Run(() => throw new InvalidOperationException("shutdown hook"), () => Interlocked.Increment(ref kills), TimeSpan.FromSeconds(30));
            Check.Equal(1, kills);
        }

        [Test]
        public static void HardExit_KillsWhenExitHangs()
        {
            using var killed = new ManualResetEventSlim(false);
            bool exitSawKill = false;
            // exit "hangs" until the watchdog's kill releases it (a real kill would end the process instead)
            HardExit.Run(() => exitSawKill = killed.Wait(5000), () => killed.Set(), TimeSpan.FromMilliseconds(100));
            Check.True(exitSawKill, "killed while exit was still running");
        }
    }
}

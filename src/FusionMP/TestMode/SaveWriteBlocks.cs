using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Test copies only. Game code that builds paths from Application.persistentDataPath (the owner's real
    /// save folder) instead of SaveInfo.GetDataPath is blocked here. Found by reading every caller of
    /// get_persistentDataPath in the game's code (Cpp2IL dump, Fusion 4.0.5.2):
    ///   PlayerSaveMenu (the "If this is not you" profile list): create, delete, rename, reset, list profiles.
    ///   OpenBLive ConnectViaCode.Connect: writes a settings file and opens a web page.
    ///   RhythmEditorDataManager.SaveAsJSON / GetSavedCharts: write charts, create a folder.
    ///   RhythmGameChartEditorUI.OpenFile / LoadFromJSON: read the owner's charts (blocked so a test copy never shows them).
    /// SaveInfo.Awake and LoadLastSelectedSave also read the path but only call Directory.Exists.
    /// Every block must attach or the copy is not isolated (caller exits).
    /// </summary>
    public static class SaveWriteBlocks
    {
        static int _blocked;
        public static int Blocked => System.Threading.Volatile.Read(ref _blocked);

        /// <summary>Returns the names of blocks that failed to attach (empty = all attached).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static List<string> Apply(HarmonyLib.Harmony h)
        {
            var failed = new List<string>();
            var skip = new HarmonyMethod(typeof(SaveWriteBlocks).GetMethod(nameof(Skip)));

            var menu = typeof(Il2Cpp.PlayerSaveMenu);
            Add(h, failed, Find(menu, "Awake"), "PlayerSaveMenu.Awake", new HarmonyMethod(typeof(SaveWriteBlocks).GetMethod(nameof(MenuAwake))));
            foreach (var name in new[] { "SetupDefaultPlayerButton", "ResetName", "CreatePlayerData", "DeletePlayerData", "OK",
                                         "NewPlayerData", "RemovePlayerData", "RenamePlayerData", "OnPlayerButtonClicked",
                                         "RefreshPlayerList", "_SetupDefaultPlayerButton_b__8_0", "_DeletePlayerData_b__11_0" })
                Add(h, failed, Find(menu, name), "PlayerSaveMenu." + name, skip);
            Add(h, failed, Find(menu, "GetPath"), "PlayerSaveMenu.GetPath", new HarmonyMethod(typeof(SaveWriteBlocks).GetMethod(nameof(MenuGetPath))));

            Add(h, failed, Find(typeof(Il2CppOpenBLive.Runtime.ConnectViaCode), "Connect"), "ConnectViaCode.Connect", skip);

            // 4.2's NewPVZ mode keeps its own saves under persistentDataPath, past SaveInfo.GetDataPath: the mode stays
            // closed in a test copy, and its folder points inside the test save if anything still asks.
            // FUSIONMP_NEWPVZ=1 opens the mode for study. Its writers are then also skipped outright, so nothing is
            // written even if the folder redirect below is passed by.
            if (Environment.GetEnvironmentVariable("FUSIONMP_NEWPVZ") != "1")
                Add(h, failed, Find(typeof(Il2Cpp.MainMenu), "ToNewPvz"), "MainMenu.ToNewPvz", skip);
            foreach (var (type, name) in new[] { (typeof(Il2CppNewPVZ.GameLevel.NewPlayerSave), "TryWrite"), (typeof(Il2CppNewPVZ.GameLevel.NewPlayerSave), "ReplaceFile"),
                                                 (typeof(Il2CppNewPVZ.GameLevel.SurvivalSave), "TryWrite"), (typeof(Il2CppNewPVZ.GameLevel.SurvivalSave), "TryDelete"),
                                                 (typeof(Il2CppNewPVZ.GameLevel.DaytimeProgress), "WriteProgress") })
                Add(h, failed, Find(type, name), type.Name + "." + name, skip);
            var own = new HarmonyMethod(typeof(SaveWriteBlocks).GetMethod(nameof(NewSaveDir)));
            Add(h, failed, Find(typeof(Il2CppNewPVZ.GameLevel.NewPlayerSave), "GetPlayerSaveDirectory"), "NewPlayerSave.GetPlayerSaveDirectory", own);
            Add(h, failed, Find(typeof(Il2CppNewPVZ.GameLevel.PlayerSaveDirectory), "GetDirectory"), "PlayerSaveDirectory.GetDirectory", own);

            var rhythm = typeof(Il2CppRhythmGameEditor.RhythmEditorDataManager);
            Add(h, failed, Find(rhythm, "SaveAsJSON"), "RhythmEditorDataManager.SaveAsJSON", skip);
            Add(h, failed, Find(rhythm, "GetSavedCharts"), "RhythmEditorDataManager.GetSavedCharts", new HarmonyMethod(typeof(SaveWriteBlocks).GetMethod(nameof(NoCharts))));
            // Read-only, but they list and load the owner's own charts (review 2026-12-02): a test copy shows none.
            var chartUi = typeof(Il2CppRhythmGameEditor.RhythmGameChartEditorUI);
            Add(h, failed, Find(chartUi, "OpenFile"), "RhythmGameChartEditorUI.OpenFile", skip);
            Add(h, failed, Find(chartUi, "LoadFromJSON"), "RhythmGameChartEditorUI.LoadFromJSON", skip);
            return failed;
        }

        /// <summary>Exactly one declared method with this name, else null (an unexpected overload is a failure, not a guess).</summary>
        static MethodInfo? Find(Type t, string name)
        {
            MethodInfo? found = null;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (m.Name != name) continue;
                if (found != null) return null;
                found = m;
            }
            return found;
        }

        static void Add(HarmonyLib.Harmony h, List<string> failed, MethodInfo? target, string name, HarmonyMethod prefix)
        {
            if (!Patches.TryPatch(h, target, name + " (test copy block)", prefix)) failed.Add(name);
        }

        static void Note(string what)
        {
            System.Threading.Interlocked.Increment(ref _blocked);
            MpLog.I.Warn(LogCat.STATE, "test copy: blocked " + what + " (it would use the owner's real save folder)");
        }

        public static bool Skip(MethodBase __originalMethod)
        {
            Note(__originalMethod.DeclaringType?.Name + "." + __originalMethod.Name);
            return false;
        }

        /// <summary>The profile menu never opens in a test copy.</summary>
        public static bool MenuAwake(Il2Cpp.PlayerSaveMenu __instance)
        {
            Note("the profile menu");
            try { if (__instance != null) UnityEngine.Object.Destroy(__instance.gameObject); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "could not remove the profile menu: " + ex.Message); }
            return false;
        }

        /// <summary>Points inside the test save even if something still asks.</summary>
        public static bool MenuGetPath(string name, ref string __result)
        {
            Note("PlayerSaveMenu.GetPath");
            __result = Path.Combine(TestCopy.SaveDir, "blocked-profile-menu", Path.GetFileName(name ?? "") ?? "");
            return false;
        }

        public static bool NewSaveDir(ref string __result)
        {
            Note("the NewPVZ save folder");
            __result = Path.Combine(TestCopy.SaveDir, "NewPvz");
            return false;
        }

        public static bool NoCharts(ref Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray __result)
        {
            Note("RhythmEditorDataManager.GetSavedCharts");
            __result = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(0);
            return false;
        }
    }
}

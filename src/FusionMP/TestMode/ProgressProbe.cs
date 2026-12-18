using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;

namespace FusionMP.TestMode
{
    /// <summary>Test copies only: read, change, save and reload Adventure progress (catch-up probes, 2026-12-05).</summary>
    static class ProgressProbe
    {
        public static Dictionary<string, object?> Read()
        {
            var done = FusionMP.Level.Completion.Copy(LevelType.Advanture, Core.Progress.CatchUp.Length);
            return new Dictionary<string, object?>
            {
                ["round"] = GameAPP.advantureZhouMu, ["towerLevel"] = GameAPP.towerLevel, ["money"] = GameAPP.theMoneyCount, ["current"] = GameAPP.advantureLevel,
                ["done"] = Enumerable.Range(0, done.Length).Where(i => done[i]).ToArray(),
                ["length"] = done.Length,
                ["unlocked"] = FusionMP.Level.GameCalls.ReadUnlocked(),
                ["path"] = SaveInfo.GetDataPath(),
            };
        }

        public static Dictionary<string, object?> Set(int round, int current, string done)
        {
            // Replace, not add: a leftover mark 45 on round 1 is a state the game never has, which CatchUp.Valid rightly rejects.
            for (int i = 1; i < FusionMP.Core.Progress.CatchUp.Length; i++) FusionMP.Level.Completion.Mark(LevelType.Advanture, i, false);
            foreach (var s in done.Split(',', StringSplitOptions.RemoveEmptyEntries)) FusionMP.Level.Completion.Mark(LevelType.Advanture, int.Parse(s));
            GameAPP.advantureLevel = current;
            GameAPP.advantureZhouMu = round;
            PlantDataManager.UpdateUnlockStatus();
            return Read();
        }

        public static Dictionary<string, object?> Save() { SaveInfo.Instance.SavePlayerData(); return Read(); }

        public static Dictionary<string, object?> Load() { SaveInfo.Instance.LoadPlayerData(); PlantDataManager.UpdateUnlockStatus(); return Read(); }
    }
}

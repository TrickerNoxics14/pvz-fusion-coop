using System;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using HarmonyLib;
using Il2Cpp;
using Il2CppZenGarden;

namespace FusionMP.Level
{
    /// <summary>
    /// Gift boxes in co-op (owner 2026-12-04, "A"): when the host opens one (GardenPrize.Active rolls a Zen Garden plant),
    /// every friend in the level gets that same plant in its own garden, saved at once with the game's own calls. Coins
    /// need nothing: a level's coins are the level's own money and are not saved (probe 2026-12-04). Main thread.
    /// </summary>
    public static class GiftShare
    {
        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            const string name = "GardenPrize.Active (gifts)";
            MethodBase? target = null;
            try { target = AccessTools.Method(typeof(GardenPrize), "Active"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
            HarmonyMethod M(string n) => new HarmonyMethod(typeof(GiftShare).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
            if (!Patches.TryPatch(h, target, name, M(nameof(Before)), M(nameof(After)), exclusive: true)) failed(name);
        }

        static int Count()
        {
            var all = GardenUI.Data?.allPlants;
            return all == null ? -1 : all.Count;
        }

        static void Before(out int __state)
        {
            __state = -1;
            try { if (FusionMP.Net.Host != null) __state = Count(); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "gift: " + ex.Message); }
        }

        static void After(int __state)
        {
            try
            {
                var h = FusionMP.Net.Host;
                if (h == null || __state < 0) return;
                int n = Count();
                if (n <= __state) { MpLog.I.Info(LogCat.LEVEL, "gift: the host's garden took no plant; nothing to share"); return; }
                var plant = GardenUI.Data!.allPlants[n - 1];
                // The game writes the garden only on a later garden action; saved now so the host's copy cannot be lost
                // while the friends' are already on disk (owner 2026-12-04).
                GardenUI.Data.Save("co-op gift");
                MpLog.I.Info(LogCat.LEVEL, $"gift: the host got {plant.thePlantType}");
                h.Gift((int)plant.thePlantType);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "gift: " + ex); }
        }

        /// <summary>The friend's side: the same plant into its own garden, and the garden saved.</summary>
        public static void Take(JoinSession j)
        {
            while (j.Gifts.Count > 0)
            {
                var gift = j.Gifts.Dequeue();
                try
                {
                    var garden = GardenUI.Data;
                    if (garden == null) { MpLog.I.Error(LogCat.ERROR, "gift: no garden; plant " + gift.Plant + " not saved"); continue; }
                    var wish = new Il2CppSystem.Nullable<PlantType>((PlantType)gift.Plant);
                    if (!garden.TryAddPlantData(out var data, wish, new Il2CppSystem.Nullable<int>()))
                    {
                        MpLog.I.Warn(LogCat.LEVEL, $"gift: no room in the garden for {(PlantType)gift.Plant}");
                        LevelUi.ShowPlayText(UserText.GiftGardenFull, 4f);
                        continue;
                    }
                    garden.Save("co-op gift");
                    MpLog.I.Info(LogCat.LEVEL, $"gift: {data.thePlantType} added to the garden (asked {(PlantType)gift.Plant}) and saved; {garden.allPlants.Count} plant(s)");
                    LevelUi.ShowPlayText(UserText.GiftSaved, 4f);
                }
                catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "gift: plant " + gift.Plant + ": " + ex); }
            }
        }
    }
}

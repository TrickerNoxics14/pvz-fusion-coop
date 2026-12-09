using System;
using FloatingPot.Rules;
using HarmonyLib;
using Il2Cpp;

namespace FloatingPot
{
    /// <summary>
    /// Where things may be planted (spec 2026-12-09), on top of the game's own CreatePlant.CheckBox:
    /// the Floating Pot itself goes on an empty tile where a Flower Pot or a Lily Pad fits (land, roof, pool);
    /// on a tile holding a Floating Pot only one water plant may go. Every other tile keeps the game's answer.
    /// </summary>
    [HarmonyPatch(typeof(CreatePlant), nameof(CreatePlant.CheckBox))]
    static class PlacementPatch
    {
        static bool _inside;   // CheckBox is asked again below for the Flower Pot and the Lily Pad
        static bool _warned;

        static void Postfix(CreatePlant __instance, int __0, int __1, PlantType __2, ref bool __result)
        {
            if (_inside || !FloatingPotMod.Registered) return;
            _inside = true;
            try
            {
                int col = __0, row = __1;
                bool hasPot = false, other = false;
                var plants = Lawnf.Get1x1Plants(col, row);
                if (plants != null)
                    for (int i = 0; i < plants.Count; i++)
                    {
                        var p = plants[i];
                        if (p == null) continue;
                        if (p.thePlantType == FloatingPotMod.Type) hasPot = true; else other = true;
                    }
                if (__2 == FloatingPotMod.Type && !hasPot)
                {
                    __result = FloatPotRule.CanPlacePot(other, __instance.CheckBox(col, row, PlantType.Pot), __instance.CheckBox(col, row, PlantType.LilyPad));
                    return;
                }
                bool? d = FloatPotRule.Decide(hasPot, other, FloatingPotMod.FitsInPot(__2), __2 == FloatingPotMod.Type);
                if (d.HasValue) __result = d.Value;
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; FloatingPotMod.Log.Warning("Floating Pot placement check failed, the game's answer is kept: " + ex.Message); }
            }
            finally { _inside = false; }
        }
    }
}

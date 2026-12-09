using System;
using System.Collections.Generic;
using FloatingPot.Rules;
using HarmonyLib;
using Il2Cpp;

namespace FloatingPot
{
    /// <summary>
    /// When a Floating Pot is destroyed off water (eaten, crushed, shovelled), the water plant on it goes too, so nothing
    /// is left on a tile where it could never be planted (seen on P1 2026-12-09). The Floating Pot's component is the
    /// game's Pot, which overrides DieEventMustExecute; only Floating Pots are acted on.
    /// </summary>
    [HarmonyPatch(typeof(Pot), nameof(Pot.DieEventMustExecute))]
    static class DiePatch
    {
        static bool _warned;

        static void Postfix(Pot __instance)
        {
            try
            {
                if (__instance == null || __instance.thePlantType != FloatingPotMod.Type) return;
                var board = Board.Instance;
                if (board == null) return;
                int col = __instance.thePlantColumn, row = __instance.thePlantRow;
                if (!FloatPotRule.TopGoesWithPot(FloatPotRule.IsWaterTile(board.GetBoxType(col, row).ToString()))) return;
                var plants = Lawnf.Get1x1Plants(col, row);
                if (plants == null) return;
                var top = new List<Plant>();
                for (int i = 0; i < plants.Count; i++)
                {
                    var p = plants[i];
                    if (p != null && p.Pointer != __instance.Pointer && p.thePlantType != FloatingPotMod.Type) top.Add(p);
                }
                foreach (var p in top) p.Die();
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; FloatingPotMod.Log.Warning("Floating Pot: could not remove the plant on a destroyed pot: " + ex.Message); }
            }
        }
    }
}

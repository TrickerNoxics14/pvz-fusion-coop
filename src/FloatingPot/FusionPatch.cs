using System;
using FloatingPot.Rules;
using HarmonyLib;
using Il2Cpp;

namespace FloatingPot
{
    /// <summary>
    /// Review 2026-12-09: the game runs a fusion (CreatePlant.CheckMix) even when placement (CheckBox) said no, so the
    /// Floating Pot's rules are also applied to fusions through the game's own veto, CreatePlant.MixFail (true = this
    /// fusion is skipped). A Floating Pot is only made from a bare Flower Pot; on a Floating Pot the plant on top may only
    /// fuse into another plant that fits in the pot. Every other fusion keeps the game's answer.
    /// </summary>
    [HarmonyPatch(typeof(CreatePlant), nameof(CreatePlant.MixFail))]
    static class FusionPatch
    {
        static bool _warned;

        /// <summary>The tile MixFail is checking that should read as water (a Floating Pot under a water result), or none.</summary>
        internal static (int Col, int Row)? WaterCell;

        static bool HasPot(int col, int row)
        {
            var plants = Lawnf.Get1x1Plants(col, row);
            for (int i = 0; plants != null && i < plants.Count; i++) if (plants[i] != null && plants[i].thePlantType == FloatingPotMod.Type) return true;
            return false;
        }

        static void Prefix(int __0, int __1, PlantType __2)
        {
            WaterCell = null;
            if (!FloatingPotMod.Registered) return;
            try { if (FloatPotRule.FusionSeesWater(HasPot(__0, __1), FloatingPotMod.FitsInPot(__2))) WaterCell = (__0, __1); }
            catch (Exception ex) { if (!_warned) { _warned = true; FloatingPotMod.Log.Warning("Floating Pot fusion check failed, the game's answer is kept: " + ex.Message); } }
        }

        static void Finalizer() => WaterCell = null;

        static void Postfix(int __0, int __1, PlantType __2, ref bool __result)
        {
            if (__result || !FloatingPotMod.Registered) return;
            try
            {
                bool hasPot = false; int other = 0;
                var plants = Lawnf.Get1x1Plants(__0, __1);
                if (plants != null)
                    for (int i = 0; i < plants.Count; i++)
                    {
                        var p = plants[i];
                        if (p == null) continue;
                        var t = p.thePlantType;
                        if (t == FloatingPotMod.Type) hasPot = true;
                        else if (t != PlantType.Pot && t != PlantType.LilyPad) other++;
                    }
                bool isNew = __2 == FloatingPotMod.Type;
                if (!isNew && !hasPot) return;
                if (FloatPotRule.MixRefused(isNew, other, hasPot, FloatingPotMod.FitsInPot(__2))) __result = true;
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; FloatingPotMod.Log.Warning("Floating Pot fusion check failed, the game's answer is kept: " + ex.Message); }
            }
        }
    }
}

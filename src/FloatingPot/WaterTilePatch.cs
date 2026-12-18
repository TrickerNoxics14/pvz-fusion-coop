using HarmonyLib;
using Il2Cpp;

namespace FloatingPot
{
    /// <summary>
    /// While the game checks a fusion on a Floating Pot whose result fits in the pot (FusionPatch.WaterCell), that tile is
    /// water: CreatePlant.MixFail refuses a water plant's fusion where GridSystem.GetBoxType is not Water ("This cannot be fused
    /// on land.", owner 2026-12-11). Only inside that check and only for that tile; everywhere else the game's answer.
    /// </summary>
    [HarmonyPatch(typeof(GridSystem), nameof(GridSystem.GetBoxType))]
    static class WaterTilePatch
    {
        static void Postfix(int __0, int __1, ref BoxType __result)
        {
            if (FusionPatch.WaterCell is { } w && w.Col == __0 && w.Row == __1) __result = BoxType.Water;
        }
    }
}

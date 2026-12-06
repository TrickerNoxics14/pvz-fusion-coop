using System;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.Compat
{
    /// <summary>
    /// Fusion+'s library (CustomizeLib) registers its plants again whenever the game reloads, e.g. back from Parallel
    /// Spacetime. The second time it throws "same key" before the game's own LoadResources runs, the reload is cut short,
    /// and the sound sliders stop doing anything (owner 2026-12-06; gone without Fusion+). The plants are registered
    /// already, so that one error is dropped and the game finishes loading.
    /// </summary>
    public static class FusionPlusReload
    {
        public static void Apply(HarmonyLib.Harmony h)
        {
            try
            {
                var target = AccessTools.TypeByName("CustomizeLib.MelonLoader.GameAPPPatch") is { } type ? AccessTools.Method(type, "Prefix") : null;
                if (target == null) return;   // no Fusion+ here
                h.Patch(target, finalizer: new HarmonyMethod(typeof(FusionPlusReload), nameof(Finalizer)));
                MpLog.I.Info(LogCat.PATCH, "Fusion+ reload guard applied");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "Fusion+ reload guard not applied: " + ex.Message); }
        }

        static Exception? Finalizer(Exception? __exception)
        {
            if (__exception == null || !__exception.Message.Contains("same key")) return __exception;
            MpLog.I.Info(LogCat.STATE, "Fusion+ tried to register its plants again on a reload; ignored");
            return null;
        }
    }
}

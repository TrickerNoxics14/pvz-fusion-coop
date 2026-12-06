using System;
using System.IO;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.Compat
{
    /// <summary>
    /// With the loader's console hidden, setting Console.OutputEncoding fails ("the handle is invalid"). Fusion+'s library does
    /// it first thing when it builds its card button, so the button was never made (owner 2026-12-05: hiding the console
    /// broke it). Hiding the console is worth having: a stray click that selects text in the visible console window freezes
    /// the whole game until the selection is cleared (found by the author of another co-op mod, 2026-12-05). That one error is
    /// dropped here; nothing else about the console changes.
    /// </summary>
    public static class ConsoleGuard
    {
        public static void Apply(HarmonyLib.Harmony h)
        {
            try
            {
                var setter = typeof(Console).GetProperty(nameof(Console.OutputEncoding))?.GetSetMethod();
                if (setter == null) return;
                h.Patch(setter, finalizer: new HarmonyMethod(typeof(ConsoleGuard), nameof(Finalizer)));
                MpLog.I.Info(LogCat.PATCH, "console guard applied");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "console guard not applied: " + ex.Message); }
        }

        static bool _said;

        static Exception? Finalizer(Exception? __exception)
        {
            if (__exception is not IOException) return __exception;
            if (!_said) { _said = true; MpLog.I.Info(LogCat.STATE, "console guard: the hidden console refused its encoding, ignored (" + __exception.Message + ")"); }
            return null;
        }
    }
}

using System;
using System.Reflection;
using FusionMP.Core.Logging;
using HarmonyLib;
using Il2Cpp;

namespace FusionMP.Play
{
    /// <summary>
    /// "All fusions" option (owner 2026-12-03; in single player too 2026-12-04): with it on, the three unlock checks inside the game's
    /// fusion refusal (CreatePlant.MixFail) answer "not locked": Lim (beat a challenge first), AdvantureConfig.MixLimit
    /// (star rewards) and LimTravel (travel and ultimate plants). Count caps and water cells stay. Nothing is written to
    /// any save. In a session the host runs the game, so friends' plantings follow the host's option, not their own.
    /// </summary>
    public static class AllFusions
    {
        [ThreadStatic] static bool _inMixFail;   // LimTravel also serves the seed library and pots: only fusion is opened

        static bool On => Prefs.AllFusions && FusionMP.Net.Join == null;   // alone or hosting; a friend follows the host

        public static bool HooksOk { get; private set; }

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            bool all = true;
            void Hook(Type t, string m, string? pre, string? finalizer)
            {
                string name = t.Name + "." + m + " (all fusions)";
                HarmonyMethod? M(string? n) => n == null ? null : new HarmonyMethod(typeof(AllFusions).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                MethodBase? target = null;
                try { target = AccessTools.Method(t, m); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                if (Patches.TryPatch(h, target, name, M(pre), null, exclusive: true, finalizer: M(finalizer))) return;   // runs even when the game throws
                all = false;
                failed(name);
            }
            Hook(typeof(CreatePlant), "MixFail", nameof(MixPre), nameof(MixPost));
            Hook(typeof(CreatePlant), "Lim", nameof(UnlockedPre), null);
            Hook(typeof(AdvantureConfig), "MixLimit", nameof(UnlockedPre), null);
            Hook(typeof(CreatePlant), "LimTravel", nameof(TravelPre), null);
            HooksOk = all;
        }

        static void MixPre() => _inMixFail = true;
        static void MixPost() => _inMixFail = false;

        static bool UnlockedPre(ref bool __result)
        {
            if (!On) return true;
            __result = false;
            return false;
        }

        static bool TravelPre(ref bool __result) => !_inMixFail || UnlockedPre(ref __result);
    }
}

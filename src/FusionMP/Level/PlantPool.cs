using System;
using System.Collections.Generic;
using System.Reflection;
using FusionMP.Core.Logging;
using HarmonyLib;
using Il2Cpp;

namespace FusionMP.Level
{
    /// <summary>
    /// A friend in a level whose host does not let friends bring their own plants (setting off, owner 2026-12-04): this
    /// game answers "unlocked" for exactly the host's plants, so its card list offers those, also ones this save has not
    /// unlocked. Only while in that level; nothing is written to the save. Main thread.
    /// </summary>
    public static class PlantPool
    {
        static HashSet<int>? _pool;

        public static bool HooksOk { get; private set; }

        public static void Set(int[] pool)
        {
            _pool = pool.Length > 0 ? new HashSet<int>(pool) : null;
            if (_pool != null) MpLog.I.Info(LogCat.LEVEL, $"joiner: picking from the host's {_pool.Count} plant(s)");
        }

        public static void Clear() => _pool = null;

        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            const string name = "PlantDataManager.IsUnlocked (host's plants)";
            MethodBase? target = null;
            try { target = AccessTools.Method(typeof(PlantDataManager), "IsUnlocked"); } catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
            var pre = new HarmonyMethod(typeof(PlantPool).GetMethod(nameof(Pre), BindingFlags.Static | BindingFlags.NonPublic));
            HooksOk = Patches.TryPatch(h, target, name, pre, exclusive: true);
            if (!HooksOk) failed(name);
        }

        static bool Pre(PlantType plantType, ref bool __result)
        {
            var pool = _pool;
            if (pool == null || RewardApply.Saving) return true;   // the reward's save sees this game's own unlocks
            __result = pool.Contains((int)plantType);
            return false;
        }
    }
}

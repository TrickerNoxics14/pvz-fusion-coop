using System;
using System.Runtime.InteropServices;
using FusionMP.Core.Util;
using HarmonyLib;

namespace FusionMP.Compat
{
    /// <summary>
    /// Start-up work 2026-12-08. For every game hook (Il2CppInterop's DetourTo) Harmony's DelegateTypeFactory writes a
    /// one-type assembly with Cecil and loads it: ~9 ms a hook, ~3.8 s of Fusion+'s ~400 hooks, ~0.5 s of CustomizeLib's.
    /// The type it makes depends only on the return type, the argument types and the calling convention (the name is
    /// just a counter), so a type already made for the same shape is handed back instead. Every hook still gets its own
    /// trampoline, delegate and native detour, exactly as before; only the delegate's type object is shared, as with any
    /// Action&lt;T&gt;. Harmony's NativeDetourMethodPatcher (hooks on methods without a body) reaches the same overload
    /// and shares types the same way; it too only uses the type's Invoke signature.
    /// Installed from OnEarlyInitializeMelon. MelonLoader runs that inside each mod's registration, and every mod's
    /// OnInitializeMelon later, so CustomizeLib's and Fusion+'s hooks (both HarmonyDontPatchAll, hooks made in
    /// OnInitializeMelon) use it. A mod that patches while it registers and sorts before FusionMP would just not get the speed-up.
    /// Checked 2026-12-08 by a hook dump (all 789 hooks identical with it on and off), Fusion+'s and CustomizeLib's logs
    /// (identical, same order) and two independent reviews of the decompiled callers. It is only switched on for the
    /// Harmony build that was checked (0Harmony 2.10.2.0); any other leaves Harmony as it is. FUSIONMP_NO_TYPE_CACHE=1 turns it off.
    /// </summary>
    public static class DelegateTypeCache
    {
        static readonly object Gate = new object();
        static readonly ShapeCache<Type> Cache = new ShapeCache<Type>();
        static readonly Version Checked = new Version(2, 10, 2, 0);
        static bool _on;
        public static string Status { get; private set; } = "not installed";

        public static void Install(HarmonyLib.Harmony h)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("FUSIONMP_NO_TYPE_CACHE") == "1") { Status = "off (FUSIONMP_NO_TYPE_CACHE)"; return; }
                var version = typeof(DelegateTypeFactory).Assembly.GetName().Version;
                if (version != Checked) { Status = $"off: Harmony {version} is not the checked {Checked}"; return; }
                var target = AccessTools.DeclaredMethod(typeof(DelegateTypeFactory), nameof(DelegateTypeFactory.CreateDelegateType),
                    new[] { typeof(Type), typeof(Type[]), typeof(CallingConvention?) });
                if (target == null) { Status = "not installed: DelegateTypeFactory.CreateDelegateType(Type, Type[], CallingConvention?) not found"; return; }
                h.Patch(target, prefix: new HarmonyMethod(typeof(DelegateTypeCache), nameof(Prefix)),
                    postfix: new HarmonyMethod(typeof(DelegateTypeCache), nameof(Postfix)));
                _on = true;
                Status = "on";
            }
            catch (Exception ex) { Status = "not installed: " + ex.Message; }
        }

        /// <summary>For the log: how many hooks reused a type and how many types were made.</summary>
        public static string Summary()
        {
            lock (Gate) return _on ? $"delegate types: {Cache.Hits} reused, {Cache.Count} made" : "delegate type cache " + Status;
        }

        static bool Prefix(Type returnType, Type[] argTypes, CallingConvention? convention, ref Type __result)
        {
            if (!_on || returnType == null || argTypes == null) return true;
            try
            {
                lock (Gate)
                    if (Cache.TryGet(returnType, argTypes, (int?)convention, out var t)) { __result = t; return false; }
            }
            catch (Exception) { }
            return true;
        }

        // Harmony runs postfixes after a skipping prefix too; storing is first-one-wins, so a reused type is not stored again.
        static void Postfix(Type returnType, Type[] argTypes, CallingConvention? convention, Type __result)
        {
            if (!_on || returnType == null || argTypes == null || __result == null) return;
            try { lock (Gate) Cache.Add(returnType, argTypes, (int?)convention, __result); }
            catch (Exception) { }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using FusionMP.Core.Logging;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.MethodInfo;
using Il2CppInterop.Runtime.Startup;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Test copies only (FUSIONMP_PATCH_PROFILE=1), start-up work 2026-12-08: Fusion+ installs ~400 game hooks at ~10 ms each
    /// (~4.3 s of its ~5.8 s). This times the steps of each hook install so we know which one is slow.
    /// It runs Il2CppInterop's own DetourTo steps, in the same order with the same calls, with a clock between them
    /// (Il2CppInterop.HarmonySupport 1.5.1, Il2CppDetourMethodPatcher.DetourTo). A first try hooked the hooking code itself
    /// (MonoMod's Detour.Apply while it ran) and crashed the copy; nothing here is on the stack while it is patched.
    /// </summary>
    internal static class PatchProfile
    {
        static readonly string[] Steps = { "undo old detour", "copy original (Cecil)", "add the patches (Harmony IL)", "compile patched method", "build trampoline", "compile trampoline", "delegate type", "create delegate", "native hook (MelonLoader)", "managed detour (MonoMod)" };
        static readonly long[] Ticks = new long[Steps.Length];
        static int _calls, _repeats, _reports;
        static long _ctorTicks; static int _ctors;
        static bool _on;

        static FieldInfo? _nativeDetour, _modified, _original, _delegateCache, _detourCache;
        static MethodInfo? _trampoline, _generate, _createType, _copy, _manipulate;
        static PropertyInfo? _definition, _originalMethod;
        static ConstructorInfo? _ilContext, _monoDetour;
        static MethodInfo? _monoApply;
        static object? _factory;

        public static void Install(HarmonyLib.Harmony h)
        {
            if (Environment.GetEnvironmentVariable("FUSIONMP_PATCH_PROFILE") != "1") return;
            try
            {
                var t = Type.GetType("Il2CppInterop.HarmonySupport.Il2CppDetourMethodPatcher, Il2CppInterop.HarmonySupport", true)!;
                var dmd = Type.GetType("MonoMod.Utils.DynamicMethodDefinition, MonoMod.Utils", true)!;
                var ilc = Type.GetType("MonoMod.Cil.ILContext, MonoMod.Utils", true)!;
                var md = Type.GetType("Mono.Cecil.MethodDefinition, Mono.Cecil", true)!;
                var det = Type.GetType("MonoMod.RuntimeDetour.Detour, MonoMod.RuntimeDetour", true)!;
                var dtf = typeof(HarmonyLib.Harmony).Assembly.GetType("HarmonyLib.DelegateTypeFactory", true)!;
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                _nativeDetour = t.GetField("nativeDetour", all);
                _modified = t.GetField("modifiedNativeMethodInfo", all);
                _original = t.GetField("originalNativeMethodInfo", all);
                _delegateCache = t.GetField("DelegateCache", all);
                _detourCache = t.GetField("DetourCache", all);
                _trampoline = t.GetMethod("GenerateNativeToManagedTrampoline", all);
                _copy = t.GetMethod("CopyOriginal", Type.EmptyTypes);
                _manipulate = typeof(HarmonyManipulator).GetMethod("Manipulate", new[] { typeof(MethodBase), typeof(PatchInfo), ilc });
                _generate = dmd.GetMethod("Generate", Type.EmptyTypes);
                _definition = dmd.GetProperty("Definition");
                _originalMethod = dmd.GetProperty("OriginalMethod");
                _ilContext = ilc.GetConstructor(new[] { md });
                _monoDetour = det.GetConstructor(new[] { typeof(MethodBase), typeof(MethodBase) });
                _monoApply = det.GetMethod("Apply", Type.EmptyTypes);
                _factory = dtf.GetField("instance", all)?.GetValue(null);
                _createType = dtf.GetMethod("CreateDelegateType", new[] { typeof(MethodInfo), typeof(CallingConvention?) });
                var missing = new (string, object?)[] { ("nativeDetour", _nativeDetour), ("modified", _modified), ("original", _original), ("DelegateCache", _delegateCache),
                    ("DetourCache", _detourCache), ("trampoline", _trampoline), ("CopyOriginal", _copy), ("Manipulate", _manipulate), ("Generate", _generate), ("Definition", _definition), ("OriginalMethod", _originalMethod),
                    ("ILContext", _ilContext), ("Detour ctor", _monoDetour), ("Detour.Apply", _monoApply), ("factory", _factory), ("CreateDelegateType", _createType) }
                    .Where(x => x.Item2 == null).Select(x => x.Item1).ToList();
                if (missing.Count > 0) { MpLog.I.Warn(LogCat.PERF, "patch profile off, not found: " + string.Join(", ", missing)); return; }
                h.Patch(t.GetMethod("DetourTo", new[] { typeof(MethodBase) }), prefix: new HarmonyMethod(typeof(PatchProfile), nameof(DetourTo)));
                var ctor = t.GetConstructor(new[] { typeof(MethodBase) });
                if (ctor != null) h.Patch(ctor, prefix: new HarmonyMethod(typeof(PatchProfile), nameof(CtorPre)), postfix: new HarmonyMethod(typeof(PatchProfile), nameof(CtorPost)));
                _on = true;
                MpLog.I.Info(LogCat.PERF, "patch profile on (Il2CppDetourMethodPatcher.DetourTo timed step by step)");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PERF, "patch profile not installed: " + ex.Message); }
        }

        static void CtorPre(out long __state) => __state = Stopwatch.GetTimestamp();
        static void CtorPost(long __state) { _ctorTicks += Stopwatch.GetTimestamp() - __state; _ctors++; }

        /// <summary>Il2CppDetourMethodPatcher.DetourTo, the same steps with a clock between them.</summary>
        static bool DetourTo(MethodPatcher __instance, ref MethodBase __result)
        {
            if (!_on) return true;
            long t = Stopwatch.GetTimestamp();
            void Lap(int i) { long n = Stopwatch.GetTimestamp(); Ticks[i] += n - t; t = n; }
            _calls++;
            var modified = (INativeMethodInfoStruct)_modified!.GetValue(__instance)!;
            var original = (INativeMethodInfoStruct)_original!.GetValue(__instance)!;
            var old = (IDetour?)_nativeDetour!.GetValue(__instance);
            if (old != null)
            {
                _repeats++;
                modified.MethodPointer = original.MethodPointer;
                old.Dispose();
            }
            Lap(0);
            object dmd = _copy!.Invoke(__instance, null)!;
            Lap(1);
            var om = (MethodBase)_originalMethod!.GetValue(dmd)!;
            _manipulate!.Invoke(null, new object[] { om, om.GetPatchInfo(), _ilContext!.Invoke(new[] { _definition!.GetValue(dmd) }) });
            Lap(2);
            var hooked = (MethodInfo)_generate!.Invoke(dmd, null)!;
            Lap(3);
            object trampolineDmd = _trampoline!.Invoke(__instance, new object[] { hooked })!;
            Lap(4);
            var trampoline = (MethodInfo)_generate.Invoke(trampolineDmd, null)!;
            Lap(5);
            var delegateType = (Type)_createType!.Invoke(_factory, new object[] { trampoline, (CallingConvention?)CallingConvention.Cdecl })!;
            Lap(6);
            Delegate del = trampoline.CreateDelegate(delegateType);
            ((IList)_delegateCache!.GetValue(null)!).Add(del);
            Lap(7);
            var native = Il2CppInteropRuntime.Instance.DetourProvider.Create(original.MethodPointer, del);
            _nativeDetour.SetValue(__instance, native);
            native.Apply();
            modified.MethodPointer = native.OriginalTrampoline;
            Lap(8);
            object detour = _monoDetour!.Invoke(new object[] { __instance.Original, hooked });
            _monoApply!.Invoke(detour, null);
            ((IList)_detourCache!.GetValue(null)!).Add(detour);
            Lap(9);
            __result = hooked;
            return false;
        }

        static bool _dumped;

        /// <summary>
        /// FUSIONMP_PATCH_DUMP=&lt;file&gt; (test copies): once every hook is in, writes every hooked method with each patch
        /// (kind, owner, priority, order, patch method) sorted, so two runs can be compared line by line.
        /// </summary>
        public static void Frame()
        {
            if (_dumped) return;
            string? file = Environment.GetEnvironmentVariable("FUSIONMP_PATCH_DUMP");
            if (string.IsNullOrEmpty(file)) { _dumped = true; return; }
            if (FusionMP.Level.GameHooks.HooksPending > 0 || UnityEngine.Time.frameCount < 200) return;
            _dumped = true;
            try
            {
                var lines = new List<string>();
                foreach (var m in HarmonyLib.Harmony.GetAllPatchedMethods())
                {
                    var info = HarmonyLib.Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    // HarmonyX's Patches keeps Prefixes, Postfixes, Transpilers, Finalizers and ILManipulators as public fields.
                    var kinds = info.GetType().GetFields().Where(f => typeof(IEnumerable<Patch>).IsAssignableFrom(f.FieldType));
                    foreach (var k in kinds)
                        foreach (var pt in (IEnumerable<Patch>?)k.GetValue(info) ?? Array.Empty<Patch>())
                            lines.Add($"{m.FullDescription()} | {k.Name} | owner={pt.owner} | priority={pt.priority} | index={pt.index} | before={string.Join(",", pt.before ?? new string[0])} | after={string.Join(",", pt.after ?? new string[0])} | {pt.PatchMethod.FullDescription()}");
                }
                lines.Sort(StringComparer.Ordinal);
                System.IO.File.WriteAllLines(file, lines);
                MpLog.I.Info(LogCat.PERF, $"patch dump: {lines.Count} patches written to {file}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PERF, "patch dump failed: " + ex.Message); }
        }

        /// <summary>Writes the table at each scene load (the main menu's is the one that counts), at most three times.</summary>
        public static void Report(string when)
        {
            if (!_on || _reports >= 3) return;
            _reports++;
            double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
            long total = Ticks.Sum();
            var lines = Steps.Select((s, i) => (s, i)).OrderByDescending(x => Ticks[x.i])
                .Select(x => $"{x.s}: {Ms(Ticks[x.i]):0} ms ({Ms(Ticks[x.i]) / Math.Max(1, _calls):0.00} ms each)");
            MpLog.I.Info(LogCat.PERF, $"patch profile ({when}): {_calls} hook installs ({_repeats} on a method hooked before), {Ms(total):0} ms in DetourTo, "
                + $"{_ctors} patcher objects {Ms(_ctorTicks):0} ms\n  " + string.Join("\n  ", lines));
        }
    }
}

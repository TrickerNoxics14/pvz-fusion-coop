using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP
{
    public static class Patches
    {
        static readonly object Lock = new object();
        static readonly Dictionary<string, bool> Map = new Dictionary<string, bool>();

        /// <summary>Snapshot of name -> applied.</summary>
        public static IReadOnlyDictionary<string, bool> Results { get { lock (Lock) return new Dictionary<string, bool>(Map); } }
        public static int FailedCount { get { lock (Lock) return Map.Count(kv => !kv.Value); } }

        public static bool TryPatch(HarmonyLib.Harmony h, MethodBase? target, string name, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null, bool exclusive = false, HarmonyMethod? finalizer = null)
        {
            try
            {
                if (target == null) throw new ArgumentNullException(nameof(target), "target method not found");
                // exclusive: refused when any other method has the same native code (it would run this hook with its own
                // arguments; two copies crashed that way, 2026-12-03). Overloads of the same name count as other methods.
                if (exclusive)
                {
                    var others = NativeCode.SharedWith(target);
                    if (others.Count > 0)
                        throw new InvalidOperationException($"its native code is shared with {others.Count} other method(s): " + string.Join(", ", others.Take(5)) + (others.Count > 5 ? ", ..." : ""));
                }
                // Two methods with one native body cannot have two detours (see NativeCode), and adding this hook to the
                // other method's detour would fire it under the wrong __originalMethod (review 3a): refused, fail closed.
                var real = NativeCode.Canonical(target, out bool shared);
                if (shared) throw new InvalidOperationException("same native code as the already hooked " + real.DeclaringType?.Name + "." + real.Name);
                // On disk before the detour is made: a crash inside Patch names its hook in the log (startup only, ~200 flushes).
                MpLog.I.Info(LogCat.PATCH, "patching " + name + " at 0x" + NativeCode.Address(target).ToString("X"));
                MpLog.I.Flush();
                if (finalizer == null) h.Patch(target, prefix, postfix);
                else
                {
                    var processor = h.CreateProcessor(target);
                    if (prefix != null) processor.AddPrefix(prefix);
                    if (postfix != null) processor.AddPostfix(postfix);
                    processor.AddFinalizer(finalizer);
                    processor.Patch();
                }
                lock (Lock) Map[name] = true;
                MpLog.I.Info(LogCat.PATCH, "applied " + name);
                return true;
            }
            catch (Exception ex)
            {
                lock (Lock) Map[name] = false;
                MpLog.I.Error(LogCat.PATCH, "failed " + name + ": " + ex);
                return false;
            }
        }
    }
}

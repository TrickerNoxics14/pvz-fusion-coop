using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using FusionMP.Core.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Which zombies a friend may show damage on with the game's own calls (armor and body damage). The base Zombie code
    /// and most overrides only change visuals, but some overrides act on the lawn (ISIL review, workflow wf_d3e93b9e-4ef):
    /// Jackbox_a/_c explode and die at head loss, WhiteFootball dies and spawns, UltimatePaperZombie turns other zombies
    /// from an async task, RandomZombie changes waves and unlocks, DollZombie summons ... For every zombie class the
    /// implementation each call reaches is looked up in the game (virtual dispatch); if any belongs to a class below, the
    /// friend skips that visual for the class (logged once), and the host's values are still written.
    /// </summary>
    public static class DamageVisuals
    {
        public enum Kind { Armor1, Armor2, Body }

        /// <summary>Classes whose override of a reached method does more than visuals, or cannot be cleared.</summary>
        public static readonly HashSet<string> Unsafe = new HashSet<string>(StringComparer.Ordinal)
        {
            "Jackbox_a", "Jackbox_c", "WhiteFootball", "UltimatePaperZombie", "Zombie9527", "JacksonDriver",
            "RandomGargantuar", "DollZombie", "RandomZombie", "LostMachine", "LostMachineII", "IceZombie", "SuperHorse",
        };

        /// <summary>Zombie types whose damage visual is skipped on friends whatever it reaches: level 21 crashed the friend's
        /// copy (0xC0000005) twice, about 0.4 s after a Snorkel zombie's body damage was shown (2026-12-03).</summary>
        public static readonly HashSet<string> UnsafeZombies = new HashSet<string>(StringComparer.Ordinal) { "SnorkleZombie" };

        /// <summary>The virtual methods each visual call reaches (ISIL: TakeDamage -> Broken/Fall; BodyTakeDamage ->
        /// FindAndReplaceArmUpperSprite, AnimLoseActive, LoseHeadEvent, SecondArmorFall).</summary>
        static readonly Dictionary<Kind, string[]> Reached = new Dictionary<Kind, string[]>
        {
            [Kind.Armor1] = new[] { "FirstArmorTakeDamage", "FirstArmorBroken", "FirstArmorFall" },
            [Kind.Armor2] = new[] { "SecondArmorTakeDamage", "SecondArmorBroken", "SecondArmorFall" },
            [Kind.Body] = new[] { "BodyTakeDamage", "FindAndReplaceArmUpperSprite", "AnimLoseActive", "LoseHeadEvent", "SecondArmorFall" },
        };

        static readonly Dictionary<string, IntPtr> _base = new Dictionary<string, IntPtr>();
        static readonly Dictionary<(IntPtr, Kind), bool> _safe = new Dictionary<(IntPtr, Kind), bool>();

        static IntPtr BaseInfo(string name)
        {
            if (_base.TryGetValue(name, out var p)) return p;
            p = IntPtr.Zero;
            try
            {
                var m = typeof(Il2Cpp.Zombie).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(x => x.Name == name);
                var f = m == null ? null : Il2CppInterop.Common.Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(m);
                if (f?.GetValue(null) is IntPtr v) p = v;
            }
            catch { }
            if (p == IntPtr.Zero) MpLog.I.Warn(LogCat.STATE, "damage visuals: no method info for Zombie." + name + " (the visual is skipped for every zombie)");
            return _base[name] = p;
        }

        /// <summary>True when every method this visual reaches on this zombie is the base one or a cleared override.</summary>
        public static bool SafeFor(Il2Cpp.Zombie z, Kind kind)
        {
            IntPtr obj = z.Pointer, cls = IL2CPP.il2cpp_object_get_class(obj);
            if (_safe.TryGetValue((cls, kind), out bool ok)) return ok;
            ok = true;
            var by = new List<string>();
            string zc = Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(cls)) ?? "?";
            if (UnsafeZombies.Contains(zc)) { ok = false; by.Add(zc + " (crashes friends)"); }
            foreach (var name in Reached[kind])
            {
                IntPtr bm = BaseInfo(name);
                if (bm == IntPtr.Zero) { ok = false; by.Add(name + " (unknown)"); continue; }
                IntPtr vm = IL2CPP.il2cpp_object_get_virtual_method(obj, bm);
                string owner = vm == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(IL2CPP.il2cpp_class_get_name(IL2CPP.il2cpp_method_get_class(vm))) ?? "?";
                if (owner == "?" || Unsafe.Contains(owner)) { ok = false; by.Add(name + " -> " + owner); }
            }
            _safe[(cls, kind)] = ok;
            MpLog.I.Info(LogCat.STATE, $"damage visuals: {zc} {kind} " + (ok ? "shown with the game's calls" : "NOT shown (" + string.Join(", ", by) + ")"));
            return ok;
        }
    }
}

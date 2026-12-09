using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FusionMP
{
    /// <summary>
    /// The native code address behind a generated Il2Cpp method. IL2CPP folds identical method bodies into one piece of
    /// code (an empty Update on two classes is one function), and Harmony detours the code, not the method: patching two
    /// methods that share an address detours the same code twice, and the second detour's trampoline calls itself
    /// (stack overflow, seen in the 3a probe run when a friend joined). Patch each address once.
    /// </summary>
    public static class NativeCode
    {
        /// <summary>The code address, or IntPtr.Zero when it cannot be read (not a generated Il2Cpp method).</summary>
        public static IntPtr Address(MethodBase m)
        {
            try
            {
                var f = Il2CppInterop.Common.Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(m);
                if (f == null) return IntPtr.Zero;
                var info = f.GetValue(null) is IntPtr p ? p : IntPtr.Zero;
                // Il2CppMethodInfo starts with methodPointer in every metadata version Il2CppInterop supports.
                return info == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(info);
            }
            catch { return IntPtr.Zero; }
        }

        /// <summary>The first <paramref name="n"/> bytes at <paramref name="code"/> as hex, for the log.</summary>
        public static string Hex(IntPtr code, int n = 24)
        {
            try
            {
                if (code == IntPtr.Zero) return "?";
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < n; i++) sb.Append(Marshal.ReadByte(code, i).ToString("X2")).Append(i % 4 == 3 ? " " : "");
                return sb.ToString().TrimEnd();
            }
            catch (Exception ex) { return "unreadable: " + ex.Message; }
        }

        /// <summary>Where a forwarding stub goes (x64 `jmp rel32`, optionally after clearing a third argument with
        /// `xor r8d,r8d`), else zero. 4.2: SnowZombie.DieEvent is one, byte for byte a static method's body.</summary>
        public static IntPtr TailTarget(IntPtr code)
        {
            try
            {
                if (code == IntPtr.Zero) return IntPtr.Zero;
                int at = Marshal.ReadByte(code, 0) == 0x45 && Marshal.ReadByte(code, 1) == 0x33 && Marshal.ReadByte(code, 2) == 0xC0 ? 3 : 0;
                if (Marshal.ReadByte(code, at) != 0xE9) return IntPtr.Zero;
                return code + at + 5 + Marshal.ReadInt32(code, at + 1);
            }
            catch { return IntPtr.Zero; }
        }

        /// <summary>True when the native body is a bare return (x64 `ret` or `rep ret`): the method does nothing.</summary>
        public static bool IsEmpty(IntPtr code)
        {
            try
            {
                if (code == IntPtr.Zero) return false;
                byte b0 = Marshal.ReadByte(code);
                // C3 ret; F3 C3 rep ret; C2 xx xx ret imm16 (GridItem.DieEvent and 191 more share `C2 00 00`, run 3).
                return b0 == 0xC3 || b0 == 0xC2 || (b0 == 0xF3 && Marshal.ReadByte(code, 1) == 0xC3);
            }
            catch { return false; }
        }

        static readonly System.Collections.Generic.Dictionary<Assembly, System.Collections.Generic.Dictionary<IntPtr, System.Collections.Generic.List<string>>> _byAddress
            = new System.Collections.Generic.Dictionary<Assembly, System.Collections.Generic.Dictionary<IntPtr, System.Collections.Generic.List<string>>>();

        /// <summary>
        /// Other methods in the same assembly whose native code is the same as <paramref name="m"/>'s (identical code folding).
        /// A hook on shared code runs for all of them with their own arguments: on 2026-12-03 a Plant.OnMix probe hook ran
        /// at frame 30 on the main menu and crashed both copies. The address map is built once per assembly (main thread).
        /// </summary>
        public static System.Collections.Generic.List<string> SharedWith(MethodBase m)
        {
            var none = new System.Collections.Generic.List<string>();
            IntPtr a = Address(m);
            if (a == IntPtr.Zero || m.DeclaringType == null) return none;
            var asm = m.DeclaringType.Assembly;
            if (!_byAddress.TryGetValue(asm, out var map))
            {
                Builder(asm).Advance(int.MaxValue);   // finishes a map started a slice at a time (MapSteps)
                map = _byAddress[asm];
            }
            string self = m.DeclaringType.Name + "." + m.Name;
            return map.TryGetValue(a, out var all) ? all.Where(n => n != self).ToList() : none;
        }

        /// <summary>Builds the address map of <paramref name="asm"/> a few types per step (start-up work 2026-12-08: the game
        /// assembly's map took ~0.47 s in one go, before the main menu). <see cref="SharedWith"/> finishes it when it is
        /// asked first. Main thread only: reading a method's address runs its class's Il2Cpp set-up.</summary>
        public static System.Collections.Generic.IEnumerable<bool> MapSteps(Assembly asm, int typesPerStep)
        {
            while (!_byAddress.ContainsKey(asm))
            {
                if (Builder(asm).Advance(typesPerStep)) yield break;
                yield return true;
            }
        }

        static readonly System.Collections.Generic.Dictionary<Assembly, MapBuilder> _builders = new System.Collections.Generic.Dictionary<Assembly, MapBuilder>();

        static MapBuilder Builder(Assembly asm)
        {
            if (!_builders.TryGetValue(asm, out var b)) _builders[asm] = b = new MapBuilder(asm);
            return b;
        }

        sealed class MapBuilder
        {
            readonly Assembly _asm;
            readonly System.Collections.Generic.Dictionary<IntPtr, System.Collections.Generic.List<string>> _map = new System.Collections.Generic.Dictionary<IntPtr, System.Collections.Generic.List<string>>();
            Type[]? _types;
            int _next;

            public MapBuilder(Assembly asm) { _asm = asm; }

            /// <summary>Scans up to <paramref name="count"/> more types. True when the map is complete (it is then stored).</summary>
            public bool Advance(int count)
            {
                if (_types == null)
                {
                    try { _types = _asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { _types = ex.Types.Where(t => t != null).ToArray()!; }
                }
                for (int k = 0; k < count && _next < _types.Length; k++)
                {
                    var t = _types[_next++];
                    if (t == null) continue;
                    MethodInfo[] ms;
                    try { ms = t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                    foreach (var x in ms)
                    {
                        if (x.IsAbstract || x.ContainsGenericParameters) continue;
                        IntPtr xa = Address(x);
                        if (xa == IntPtr.Zero) continue;
                        if (!_map.TryGetValue(xa, out var l)) _map[xa] = l = new System.Collections.Generic.List<string>();
                        l.Add(t.Name + "." + x.Name);
                    }
                }
                if (_next < _types.Length) return false;
                _byAddress[_asm] = _map;
                _builders.Remove(_asm);
                return true;
            }
        }

        /// <summary>
        /// The method to hand Harmony for <paramref name="m"/>: an already patched method with the same code address when
        /// there is one (Harmony then adds to that detour), else <paramref name="m"/> itself.
        /// </summary>
        public static MethodBase Canonical(MethodBase m, out bool shared)
        {
            shared = false;
            IntPtr a = Address(m);
            if (a == IntPtr.Zero) return m;
            var all = HarmonyLib.Harmony.GetAllPatchedMethods().ToList();
            if (all.Contains(m)) return m;   // the same method hooked again: Harmony adds to its own detour
            foreach (var p in all)
                if (Address(p) == a) { shared = true; return p; }
            return m;
        }
    }
}

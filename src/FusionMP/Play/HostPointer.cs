using System;
using FusionMP.Core.Logging;
using HarmonyLib;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// For one host call only, the game's Input reports another pointer position (stage 3f, owner approved 2026-12-03): the
    /// hammer's damage reads Input.mousePosition, not an argument. The hook goes in on first use (in a running frame:
    /// hooking Unity Input during startup crashed the runtime) and does nothing except inside <see cref="At"/>.
    /// </summary>
    public static class HostPointer
    {
        static Vector3? _at;
        static bool _hooked, _ok;

        static bool Ensure()
        {
            if (_hooked) return _ok;
            _hooked = true;
            MainThread.Assert("HostPointer");
            var post = new HarmonyMethod(typeof(HostPointer).GetMethod(nameof(Post), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            _ok = Patches.TryPatch(_harmony!, AccessTools.Method(typeof(Input), "get_mousePosition"), "Input.get_mousePosition (host hammer)", null, post, exclusive: true);
            return _ok;
        }

        static HarmonyLib.Harmony? _harmony;
        public static void Init(HarmonyLib.Harmony h) => _harmony = h;

        /// <summary>Runs <paramref name="call"/> while the pointer is at this world point. False when that is not possible.</summary>
        public static bool At(float wx, float wy, Action call)
        {
            var cam = Camera.main;
            if (cam == null || _harmony == null || !Ensure()) return false;
            var s = cam.WorldToScreenPoint(new Vector3(wx, wy, 0));
            _at = new Vector3(s.x, s.y, 0);
            try { call(); }
            finally { _at = null; }
            return true;
        }

        static void Post(ref Vector3 __result)
        {
            if (_at != null) __result = _at.Value;
        }
    }
}

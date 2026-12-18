using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using FusionMP.Core.Logging;
using FusionMP.Core.Mirror;
using HarmonyLib;
using Il2Cpp;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Whose sound it is (effect sync 2026-12-09, SoundRule): a sound played while the game's UI code runs (mouse events on
    /// buttons and cards, UGUI, the lawn mouse, the in-level keys) is that player's own; the lawn actions such a click makes
    /// (planting, the glove, the hammer, the shovel, a vase, a sun, the next wave: SoundScopeTable) count as lawn. Each scope
    /// is a prefix that counts in and a finalizer that counts out, so a throwing method cannot leave it open. On every copy
    /// (the host sends by it, friends play by it). Main thread only.
    /// </summary>
    public static class SoundScope
    {
        static int _ui, _lawn;

        public static int UiDepth => _ui;
        public static int LawnDepth => _lawn;

        /// <summary>Every scope hook attached. Without them nothing can be told apart: the host sends all, friends play all.</summary>
        public static bool Ready { get; private set; }

        /// <summary>Set while the friend mirror plays a host sound (LogicBlocks lets it through).</summary>
        public static bool Replay;

        /// <summary>A host sound (or one the mirror shows with a host event, like a wave text) on this copy.</summary>
        public static void Play(int sound, float volume = 0.5f, float pitch = 1f)
        {
            Replay = true;
            try { GameAPP.PlaySound(sound, volume, pitch); }
            finally { Replay = false; }
        }

        // The classes SoundScopeTable names.
        static Type? TypeOf(string name) => name switch
        {
            "SendMouseEvents" => typeof(UnityEngine.Input).Assembly.GetType("UnityEngine.SendMouseEvents"),
            "EventSystem" => typeof(UnityEngine.EventSystems.EventSystem),
            "Mouse" => typeof(Mouse), "InGameUI" => typeof(InGameUI), "Board" => typeof(Board),
            "Shovel" => typeof(Shovel), "Hammer" => typeof(Hammer), "Wheel" => typeof(Wheel), "ScaryPot" => typeof(ScaryPot),
            _ => null,
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static IEnumerable<bool> Steps(HarmonyLib.Harmony h, Action<string> fail)
        {
            bool ok = true;
            foreach (var (tn, m, role) in SoundScopeTable.Hooks)
            {
                var t = TypeOf(tn);
                string name = tn + "." + m + " (sound scope)";
                MethodBase? target = null;
                try { if (t != null) target = AccessTools.Method(t, m); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "lookup " + name + ": " + ex.Message); }
                string pre = role switch { ScopeRole.Ui => nameof(UiIn), ScopeRole.Lawn => nameof(LawnIn), _ => nameof(HostLawnIn) };
                string fin = role switch { ScopeRole.Ui => nameof(UiOut), ScopeRole.Lawn => nameof(LawnOut), _ => nameof(HostLawnOut) };
                var hp = new HarmonyMethod(typeof(SoundScope).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic));
                var hf = new HarmonyMethod(typeof(SoundScope).GetMethod(fin, BindingFlags.Static | BindingFlags.NonPublic));
                // A missing host-only lawn scope loses only that action's sound on friends (as before it existed); the others
                // decide whether sounds can be told apart at all.
                if (!Patches.TryPatch(h, target, name, hp, null, finalizer: hf)) { if (role != ScopeRole.HostLawn) ok = false; fail(name); }
                yield return true;
            }
            Ready = ok;
            MpLog.I.Info(LogCat.PATCH, ok ? "sound scopes applied" : "sound scopes incomplete: the host sends all level sounds and friends play their own too");
        }

        static void UiIn() => _ui++;
        static Exception? UiOut(Exception? __exception) { if (_ui > 0) _ui--; return __exception; }
        static void LawnIn() => _lawn++;
        static Exception? LawnOut(Exception? __exception) { if (_lawn > 0) _lawn--; return __exception; }
        // Lawn on the host only; whether it counted is kept for the way out (hosting can start or stop inside the call).
        static void HostLawnIn(out bool __state) { __state = SoundScopeTable.CountsAsLawn(ScopeRole.HostLawn, HostCapture.On); if (__state) _lawn++; }
        static Exception? HostLawnOut(Exception? __exception, bool __state) { if (__state && _lawn > 0) _lawn--; return __exception; }

        static int _leaks;

        /// <summary>Once a frame, outside every scope: anything still open is a bug (logged) and is closed.</summary>
        public static void Frame()
        {
            if (_ui == 0 && _lawn == 0 && !Replay) return;
            if (_leaks++ < 5) MpLog.I.Error(LogCat.STATE, $"sound scope left open between frames (ui {_ui}, lawn {_lawn}, replay {Replay}); closed");
            _ui = 0; _lawn = 0; Replay = false;
        }
    }
}

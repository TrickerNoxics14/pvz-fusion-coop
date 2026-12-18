using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Mirror;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// The hammer for friends (owner 2026-12-09: "make each player have their own cooldown"). 4.2's Hammer.Use only starts
    /// the swing; the blow lands in the animation's AnimCrush, where the hammer stands, and resets the recharge only on a hit
    /// (ISIL Hammer.txt AnimCrush 052-057, 243-245). So the host never swings its own hammer for a friend: it swings a copy
    /// of it at the friend's spot, with the game's own Use and AnimCrush, and the copy goes when its blow has landed. The
    /// host's hammer (its place, its recharge, its pick-up) is not touched, and two friends' swings never meet.
    /// Each friend's copy shows its own swing with its own hammer (the game's Use; AnimCrush is blocked there, it would
    /// hit the mirrored lawn); every other friend's copy shows a copy of its hammer swinging at that spot (ToolSwing).
    /// Main thread.
    /// </summary>
    public static class HammerSwings
    {
        const float LifeSeconds = 5f;   // game time: a copy whose blow never came (the level closed under it) goes

        sealed class Swing
        {
            public byte Owner; public float X, Y, At; public Hammer Copy = null!;
        }

        static readonly Dictionary<IntPtr, Swing> _host = new Dictionary<IntPtr, Swing>();
        static readonly Dictionary<IntPtr, (Hammer Copy, float At)> _shown = new Dictionary<IntPtr, (Hammer, float)>();

        /// <summary>Swings this copy showed: its player's own and other players' (bot "tools" Hammer.swings).</summary>
        public static int Shown { get; private set; }
        /// <summary>Friends' swings the host made with a copy of its hammer, and the blows that hit.</summary>
        public static int HostSwings { get; private set; }
        public static int HostHits { get; private set; }

        /// <summary>A copy of this hammer that does nothing by itself: the copy's Awake made it the game's Hammer.Instance (put
        /// back), its own Update (recharge, hotkey) never runs, no click reaches it, its slot picture is not the original's.</summary>
        static Hammer? CopyOf(Hammer h)
        {
            var was = Hammer.Instance;
            var go = UnityEngine.Object.Instantiate(h.gameObject);
            Hammer.Instance = was;
            var copy = go.GetComponent<Hammer>();
            if (copy == null) { UnityEngine.Object.Destroy(go); return null; }
            copy.enabled = false;   // no Start, no Update: no recharge, no hotkey pick-up; animation events still reach it
            copy.cdMask = null;     // the slot's recharge picture stays the original's
            copy.board = h.board; copy.mouse = h.mouse; copy.defaultParent = h.defaultParent;
            copy.anim = go.GetComponent<Animator>();
            copy.col = go.GetComponent<Collider2D>();
            foreach (var c in go.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
            go.name = h.gameObject.name + " (swing)";
            return copy;
        }

        static void Place(Hammer copy, float x, float y)
        {
            copy.PickUp();   // as a player's pick-up: onto the lawn (InGameTool.PickUp), collider off
            if (copy.col != null) copy.col.enabled = false;
            var p = copy.transform.position;
            copy.transform.position = new Vector3(x, y, p.z);
        }

        /// <summary>True while this player's last swing has not landed (a second one waits, as the player's own hammer is
        /// still in the air).</summary>
        public static bool Swinging(byte owner) => _host.Values.Any(s => s.Owner == owner);

        /// <summary>Host: the game's swing for a friend at a world point, with a copy of the host's hammer. False when it could
        /// not be made.</summary>
        public static bool HostSwing(Hammer hammer, Mouse m, byte owner, float x, float y)
        {
            var copy = CopyOf(hammer);
            if (copy == null) { MpLog.I.Warn(LogCat.INPUT, "play: hammer copy has no Hammer"); return false; }
            copy.fullCD = hammer.fullCD;
            copy.CD = copy.fullCD;   // AnimCrush lands a blow only from a full hammer (ISIL AnimCrush 054-057)
            copy.avaliable = true;
            copy.theHammerEffect = hammer.theHammerEffect;
            Place(copy, x, y);
            var hand = MouseHand.Save(m);
            bool ran;
            try { ran = HostPointer.At(x, y, () => copy.Use(m)); }   // hammer levels: the blow reads the pointer in Use
            finally { hand.Restore(m); }   // Use empties the mouse (Hammer.Use 352): the host's hand comes back
            if (!ran) { UnityEngine.Object.Destroy(copy.gameObject); return false; }
            _host[copy.Pointer] = new Swing { Owner = owner, X = x, Y = y, At = Time.time, Copy = copy };
            HostSwings++;
            HostCapture.Visual(VisualEvent.ToolSwing(owner, x, y));
            return true;
        }

        /// <summary>Friend: another player swung at (x, y); a copy of this player's hammer swings there.</summary>
        public static bool Show(VisualEvent v)
        {
            var j = Net.Join;
            if (j != null && v.A == j.MyId) return true;   // this player's own swing: its own hammer shows it
            var h = ToolProbeFind<Hammer>();
            if (h == null || h.anim == null) return false;
            var copy = CopyOf(h);
            if (copy == null || copy.anim == null) { if (copy != null) UnityEngine.Object.Destroy(copy.gameObject); return false; }
            Place(copy, v.X, v.Y);
            copy.anim.SetTrigger("crush");
            _shown[copy.Pointer] = (copy, Time.time);
            Shown++;
            return true;
        }

        /// <summary>Friend: its own hammer starts the game's swing (Hammer.Use runs here; the blow does not).</summary>
        public static void OwnSwing() => Shown++;

        static T? ToolProbeFind<T>() where T : InGameTool
        {
            T? any = null;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<T>())
            {
                if (t == null || !t.enabled) continue;   // a swing copy is never the player's hammer
                if (t.gameObject.activeInHierarchy) return t;
                any ??= t;
            }
            return any;
        }

        /// <summary>The player's own hammer (not a swing copy).</summary>
        public static Hammer? Own() => ToolProbeFind<Hammer>();

        /// <summary>Hammer.AnimCrush prefix (the blow). A friend's lawn is mirrored: no blow lands here; its own hammer goes
        /// back to its slot as the game's AnimCrush would put it, a copy goes. The host's copies strike (postfix).</summary>
        internal static bool CrushPre(Hammer __instance)
        {
            try
            {
                if (__instance == null) return true;
                if (_shown.Remove(__instance.Pointer)) { UnityEngine.Object.Destroy(__instance.gameObject); return false; }
                if (Net.Join != null && LogicBlocks.Blocking) { __instance.PutDown(); return false; }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "hammer blow (before): " + ex); }
            return true;
        }

        /// <summary>Hammer.AnimCrush postfix on the host: a friend's blow landed. A hit started the copy's recharge (the game
        /// sets CD 0 on a hit): that is the friend's own hammer recharge.</summary>
        internal static void CrushPost(Hammer __instance)
        {
            try
            {
                if (__instance == null || !_host.Remove(__instance.Pointer, out var s)) return;
                bool hit = __instance.CD < __instance.fullCD;
                if (hit) { HostHits++; HostTools.StartTool(s.Owner, ToolKind.Hammer, __instance.fullCD, __instance.CD); }
                MpLog.I.Info(LogCat.INPUT, $"play: player {s.Owner}'s hammer blow at ({s.X:0.00},{s.Y:0.00}): {(hit ? "hit" : "missed")}");
                UnityEngine.Object.Destroy(__instance.gameObject);
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "hammer blow (after): " + ex); }
        }

        /// <summary>Every frame: copies whose blow never came go.</summary>
        public static void Frame()
        {
            if (_host.Count == 0 && _shown.Count == 0) return;
            float now = Time.time;
            foreach (var (k, s) in _host.Where(kv => now - kv.Value.At > LifeSeconds || kv.Value.Copy == null).ToList())
            {
                _host.Remove(k);
                MpLog.I.Warn(LogCat.INPUT, $"play: player {s.Owner}'s hammer swing at ({s.X:0.00},{s.Y:0.00}) never landed; its copy goes");
                if (s.Copy != null) UnityEngine.Object.Destroy(s.Copy.gameObject);
            }
            foreach (var (k, s) in _shown.Where(kv => now - kv.Value.At > LifeSeconds || kv.Value.Copy == null).ToList())
            {
                _shown.Remove(k);
                if (s.Copy != null) UnityEngine.Object.Destroy(s.Copy.gameObject);
            }
        }

        /// <summary>The level is over: every copy goes.</summary>
        public static void Reset()
        {
            foreach (var s in _host.Values) if (s.Copy != null) UnityEngine.Object.Destroy(s.Copy.gameObject);
            foreach (var s in _shown.Values) if (s.Copy != null) UnityEngine.Object.Destroy(s.Copy.gameObject);
            _host.Clear(); _shown.Clear();
        }
    }
}

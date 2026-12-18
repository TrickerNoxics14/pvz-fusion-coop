using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Test copies (bot "tools" and "tool-trace"): read-only view of 4.2's in-level tools (Shovel, Glove, Hammer,
    /// Wheel) on this copy, what the mouse holds, the speed, and a per-frame trace of the tools (a hammer swing is a few
    /// frames of animation). Nothing here changes the game.</summary>
    public static class ToolProbe
    {
        static T? First<T>() where T : InGameTool
        {
            var all = UnityEngine.Object.FindObjectsOfType<T>();
            T? any = null;
            foreach (var t in all)
            {
                if (t == null || !t.enabled) continue;   // a friend's hammer-swing copy (HammerSwings) is not the player's tool
                if (t.gameObject.activeInHierarchy) return t;
                any ??= t;
            }
            return any;
        }

        static Dictionary<string, object?> Tool(InGameTool? t)
        {
            var d = new Dictionary<string, object?> { ["present"] = t != null };
            if (t == null) return d;
            var p = t.transform.position;
            d["active"] = t.gameObject.activeInHierarchy;
            d["x"] = Math.Round(p.x, 3); d["y"] = Math.Round(p.y, 3);
            var slot = t.defaultParent;
            if (slot != null) { var s = slot.transform.position; d["slotX"] = Math.Round(s.x, 3); d["slotY"] = Math.Round(s.y, 3); }
            d["inSlot"] = slot != null && t.transform.parent != null && t.transform.parent.Pointer == slot.transform.Pointer;
            d["cd"] = Math.Round(t.CD, 3); d["fullCd"] = Math.Round(t.fullCD, 3);
            d["available"] = t.avaliable; d["pickedUp"] = t.isPickUp;
            d["coolSpeed"] = Math.Round(t.coolSpeed, 3); d["eventCooldown"] = Math.Round(t.eventCooldown, 3);
            return d;
        }

        static void HammerAnim(Hammer h, Dictionary<string, object?> d)
        {
            try
            {
                d["effect"] = (int)h.theHammerEffect;
                var a = h.anim;
                if (a == null || !a.isActiveAndEnabled) { d["animOn"] = false; return; }
                d["animOn"] = true;
                var s = a.GetCurrentAnimatorStateInfo(0);
                d["animHash"] = s.shortNameHash; d["animTime"] = Math.Round(s.normalizedTime, 3);
                d["animTransition"] = a.IsInTransition(0);
            }
            catch (Exception ex) { d["animError"] = ex.Message; }
        }

        /// <summary>Bot "tools": each tool's slot, recharge and pick-up state, the hand, the speed.</summary>
        public static Dictionary<string, object?> Read()
        {
            var tools = new Dictionary<string, object?>();
            var d0 = new Dictionary<string, object?>();
            tools["Shovel"] = Tool(First<Shovel>());
            var gl = First<Glove>();
            var g = Tool(gl);
            if (gl != null) g["zombieMode"] = gl.isZombie;
            tools["Glove"] = g;
            var hm = First<Hammer>();
            var h = Tool(hm);
            if (hm != null) HammerAnim(hm, h);
            h["swings"] = FusionMP.Play.HammerSwings.Shown;            // swings this copy showed (its own and other players')
            h["hostSwings"] = FusionMP.Play.HammerSwings.HostSwings;   // host: friends' swings made with a copy of its hammer
            h["hostHits"] = FusionMP.Play.HammerSwings.HostHits;
            tools["Hammer"] = h;
            var wh = First<Wheel>();
            var w = Tool(wh);
            if (wh != null)
            {
                w["carried"] = (int)wh.thePlantType;            // -1 (Nothing) when empty
                w["picture"] = wh.plant != null;                 // the plant's picture on the barrow
                w["axisChildren"] = wh.plantAxis != null ? wh.plantAxis.childCount : -1;
            }
            tools["Wheel"] = w;
            d0["friendLoads"] = FusionMP.Play.HostTools.WheelLoads;     // host: friends' barrows carrying a plant
            d0["friendTimers"] = FusionMP.Play.HostTools.Timers.Count;  // host: friends' tools still recharging
            d0["slowBlocked"] = FusionMP.Play.FriendPlay.SlowBlocked;   // friend: slow-mode frames and presses refused

            var d = new Dictionary<string, object?> { ["tools"] = tools };
            foreach (var kv in d0) d[kv.Key] = kv.Value;
            var mo = Mouse.Instance;
            if (mo != null)
            {
                var item = mo.theItemOnMouse;
                InGameTool? held = item != null ? item.GetComponent<InGameTool>() : null;
                var pg = mo.thePlantOnGlove;
                d["mouse"] = new Dictionary<string, object?>
                {
                    ["item"] = item != null ? item.name : null,
                    ["tool"] = held != null ? held.GetIl2CppType().Name : null,
                    ["itemType"] = mo.mouseItemType.ToString(),
                    ["plantOnGlove"] = pg != null ? (int)pg.thePlantType : -1,
                    ["plantOnGloveCell"] = pg != null ? $"{pg.thePlantRow},{pg.thePlantColumn}" : null,
                    ["card"] = mo.theCardOnMouse != null ? (int)mo.theCardOnMouse.theSeedType : -1,
                    ["row"] = mo.theMouseRow, ["col"] = mo.theMouseColumn,
                };
            }
            d["timeScale"] = Math.Round(Time.timeScale, 3);
            d["gameSpeed"] = GameAPP.config != null ? Math.Round(GameAPP.config.gameSpeed, 3) : (double?)null;
            d["gameStatus"] = GameAPP.theGameStatus.ToString();
            var ui = InGameUI.Instance;
            var slow = ui != null ? ui.SlowTrigger : null;
            d["slow"] = slow == null ? null : new Dictionary<string, object?> { ["active"] = slow.activeInHierarchy, ["x"] = Math.Round(slow.transform.position.x, 3), ["y"] = Math.Round(slow.transform.position.y, 3) };
            d["slowHandlers"] = SlowHandlers();
            d["keys"] = Keys();
            d["frame"] = Time.frameCount;
            return d;
        }

        /// <summary>The hotkeys this copy's game reads (KeyCodeManager; a player's saved keybinds can change them), as
        /// KeyCode numbers, so a bot presses the key the game really checks.</summary>
        static Dictionary<string, object?> Keys()
        {
            var k = new Dictionary<string, object?>();
            try
            {
                k["Shovel"] = (int)KeyCodeManager.Shovel; k["Glove"] = (int)KeyCodeManager.Glove; k["Slow"] = (int)KeyCodeManager.SlowTrigger;
                k["Hammer"] = (int)KeyCodeManager.Hammer; k["Wheel"] = (int)KeyCodeManager.Wheel;
            }
            catch (Exception ex) { k["error"] = ex.Message; }
            return k;
        }

        /// <summary>What can react to the Slow Mode key this frame: active SlowTrigger components and active InGameBtn with
        /// buttonNumber 3. More than one would toggle the speed twice for one press.</summary>
        static Dictionary<string, object?> SlowHandlers()
        {
            var d = new Dictionary<string, object?>();
            try
            {
                int st = 0, btn = 0;
                foreach (var s in UnityEngine.Object.FindObjectsOfType<SlowTrigger>()) if (s != null && s.isActiveAndEnabled) st++;
                foreach (var b in UnityEngine.Object.FindObjectsOfType<InGameBtn>()) if (b != null && b.isActiveAndEnabled && b.buttonNumber == 3) btn++;
                d["slowTrigger"] = st; d["inGameBtn3"] = btn; d["total"] = st + btn;
            }
            catch (Exception ex) { d["error"] = ex.Message; }
            return d;
        }

        // ---------------------------------------------------------------- per-frame trace

        static int _left;
        static readonly List<object?> _trace = new List<object?>();
        static Hammer? _hammer;
        static Wheel? _wheel;
        static Shovel? _shovel;
        static Glove? _glove;

        /// <summary>Bot "tool-trace": frames &gt; 0 starts recording that many frames (cleared first); 0 or absent reads and
        /// clears what was recorded.</summary>
        public static Dictionary<string, object?> Trace(int? frames)
        {
            if (frames is int n && n > 0)
            {
                _trace.Clear();
                _hammer = First<Hammer>(); _wheel = First<Wheel>(); _shovel = First<Shovel>(); _glove = First<Glove>();
                _left = Math.Min(n, 1800);
                return new Dictionary<string, object?> { ["started"] = _left, ["frame"] = Time.frameCount };
            }
            var got = new List<object?>(_trace);
            _trace.Clear();
            return new Dictionary<string, object?> { ["samples"] = got, ["left"] = _left };
        }

        /// <summary>Every frame (BotCommands.Frame): nothing unless a trace is running.</summary>
        public static void Frame()
        {
            if (_left <= 0) return;
            _left--;
            try
            {
                var s = new Dictionary<string, object?> { ["f"] = Time.frameCount, ["t"] = Math.Round(Time.unscaledTime, 3), ["ts"] = Math.Round(Time.timeScale, 3) };
                // Each tool's recharge per frame (a short timer can end between two bot reads): cd, and whether it can be used.
                if (_shovel != null) { s["sCd"] = Math.Round(_shovel.CD, 2); s["sAv"] = _shovel.avaliable; }
                if (_glove != null) { s["gCd"] = Math.Round(_glove.CD, 2); s["gAv"] = _glove.avaliable; }
                if (_wheel != null) { s["wCd"] = Math.Round(_wheel.CD, 2); s["wAv"] = _wheel.avaliable; }
                if (_hammer != null) s["hAv"] = _hammer.avaliable;
                if (_hammer != null)
                {
                    var p = _hammer.transform.position;
                    s["hx"] = Math.Round(p.x, 2); s["hy"] = Math.Round(p.y, 2); s["hPicked"] = _hammer.isPickUp; s["hCd"] = Math.Round(_hammer.CD, 2);
                    var a = _hammer.anim;
                    if (a != null && a.isActiveAndEnabled) { var st = a.GetCurrentAnimatorStateInfo(0); s["hAnim"] = st.shortNameHash; s["hAnimTime"] = Math.Round(st.normalizedTime, 2); }
                }
                if (_wheel != null) { s["wCarried"] = (int)_wheel.thePlantType; s["wPicture"] = _wheel.plant != null; }
                var mo = Mouse.Instance;
                if (mo != null) s["item"] = mo.theItemOnMouse != null ? mo.theItemOnMouse.name : null;
                _trace.Add(s);
            }
            catch (Exception ex) { _trace.Add(new Dictionary<string, object?> { ["error"] = ex.Message }); _left = 0; }
        }
    }
}

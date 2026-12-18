using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Test copies: when each copy's end screens and level intro happened, on the shared wall clock (UTC ms), so a scenario can
    /// hold the host's moments against a friend's (endings 2026-12-10). Marks: lets_rock (the start press on this copy), then
    /// per frame cam_move (the camera left its place), rsp (the Ready Set Plant animation exists) and in_game (the status
    /// reached InGame); lose_screen and award_screen (this copy's screens opened). Nothing is recorded outside test copies.
    /// </summary>
    public static class IntroProbe
    {
        static readonly Dictionary<string, long> _marks = new Dictionary<string, long>();
        static bool _watching;
        static float _camX;

        static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public static void Mark(string name, bool overwrite = true)
        {
            if (!TestCopy.Active) return;
            if (!overwrite && _marks.ContainsKey(name)) return;
            _marks[name] = Now();
            if (name == "lets_rock")
            {
                foreach (var k in _marks.Keys.Where(k => k is "cam_move" or "rsp" or "in_game").ToList()) _marks.Remove(k);
                _watching = true;
                _camX = Camera.main != null ? Camera.main.transform.position.x : 0f;
            }
        }

        // The opening camera pan (2026-12-10). pan_hold: this copy's time was held right after EnterGame; pan_release: it was let go;
        // pan_move_hold / pan_move_release: the camera's own first move (RightMoveCamera) stood still for the second sync point, and was
        // let go (only with friends); pan_move: the camera first left its start place after that (after pan_move_release when there
        // is one); pan_end: it stood still again for 0.25 s (stamped when it stopped).
        // pan_trace: (wall ms, camera x) every frame from the hold on, for comparing the two copies' camera at the same moments.
        static bool _panWatch, _panMoved, _panMoveGate;
        static float _panX0, _panLastX;
        static long _panStable, _panSince;
        static readonly List<double[]> _trace = new List<double[]>();

        /// <summary>Test copies only: the pan runs at this fraction of the game's speed, so a scenario can screenshot it mid-way (the
        /// scenario puts the speed back afterwards). 1 = the game's own.</summary>
        public static float Slow { get; set; } = 1f;
        public static float Scale(float own) => TestCopy.Active && Slow > 0.01f && Slow < 1f ? own * Slow : own;

        public static void PanHold()
        {
            if (!TestCopy.Active) return;
            foreach (var k in new[] { "pan_hold", "pan_release", "pan_move_hold", "pan_move_release", "pan_move", "pan_end" }) _marks.Remove(k);
            _trace.Clear();
            _marks["pan_hold"] = _panSince = Now();
            var cam = Camera.main;
            _panX0 = _panLastX = cam != null ? cam.transform.position.x : 0f;
            _panMoved = false; _panStable = 0; _panWatch = true; _panMoveGate = false;
        }

        /// <summary>The camera's own first move is held for the second sync point: a move seen before this does not count.</summary>
        public static void PanMoveHold()
        {
            if (!TestCopy.Active) return;
            _marks["pan_move_hold"] = Now();
            _marks.Remove("pan_move"); _marks.Remove("pan_end");
            var cam = Camera.main;
            _panX0 = _panLastX = cam != null ? cam.transform.position.x : _panX0;
            _panMoved = false; _panStable = 0; _panMoveGate = true; _panWatch = true; _panSince = Now();
        }

        public static void PanMoveRelease()
        {
            if (!TestCopy.Active) return;
            _marks["pan_move_release"] = Now();
            _panMoveGate = false;
        }

        static void PanFrame()
        {
            long now = Now();
            var cam = Camera.main;
            if (cam == null) return;
            float x = cam.transform.position.x;
            // At most every 10 ms: at 700+ frames a second a long hold would fill the list before the camera moves.
            if (_trace.Count < 2400 && (_trace.Count == 0 || now - (long)_trace[_trace.Count - 1][0] >= 10)) _trace.Add(new[] { (double)now, Math.Round(x, 4) });
            if (!_panMoved && !_panMoveGate && _marks.ContainsKey("pan_release") && Math.Abs(x - _panX0) > 0.01f) { _panMoved = true; _marks["pan_move"] = now; }
            if (_panMoved)
            {
                if (Math.Abs(x - _panLastX) < 0.0005f)
                {
                    if (_panStable == 0) _panStable = now;
                    else if (now - _panStable >= 250) { _marks["pan_end"] = _panStable; _panWatch = false; }
                }
                else _panStable = 0;
            }
            _panLastX = x;
            if (now - _panSince > 40000) _panWatch = false;
        }

        public static void Clear() { _marks.Clear(); _watching = false; _panWatch = false; _panMoveGate = false; _trace.Clear(); }

        /// <summary>Every frame (BotCommands.Frame).</summary>
        public static void Frame()
        {
            if (_panWatch) { try { PanFrame(); } catch { _panWatch = false; } }
            if (!_watching) return;
            try
            {
                var cam = Camera.main;
                if (cam != null && Math.Abs(cam.transform.position.x - _camX) > 0.01f) Mark("cam_move", overwrite: false);
                if (!_marks.ContainsKey("rsp") && UnityEngine.Object.FindObjectOfType<AnimUIOver>() != null) Mark("rsp", overwrite: false);
                if (GameAPP.theGameStatus == GameStatus.InGame && GameAPP.board != null && _marks.ContainsKey("rsp")) { Mark("in_game", overwrite: false); _watching = false; }
            }
            catch { _watching = false; }
        }

        public static Dictionary<string, object?> Read()
        {
            var d = new Dictionary<string, object?>();
            foreach (var kv in _marks) d[kv.Key] = kv.Value;
            d["now"] = Now();
            if (_trace.Count > 0) d["pan_trace"] = _trace.ToArray();
            return d;
        }
    }
}

using System;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// The co-op cursor of Plants vs. Zombies: Replanted (owner 2026-12-09: "I prefer that"), timed from that game's
    /// clips: the box bobs 0.05 to -0.03 over 2 s and back; the arrow bobs -0.1 to 0 over 0.5 s and back; its shadow
    /// grows 1.3 to 1.5 and fades 0.3 to 0.25 with it. All eased (zero slope at each key).
    /// </summary>
    public static class ReplantedCursorTests
    {
        static bool Near(float a, float b, float eps = 0.0005f) => Math.Abs(a - b) < eps;

        [Test]
        public static void ReplantedCursor_BoxBob_FollowsTheClip()
        {
            Check.True(Near(ReplantedCursor.BoxBob(0f), 0.05f), "start 0.05");
            Check.True(Near(ReplantedCursor.BoxBob(1f), -0.03f), "1 s: -0.03");
            Check.True(Near(ReplantedCursor.BoxBob(2f), 0.05f), "2 s: back");
            float x = 0.3f;
            Check.True(Near(ReplantedCursor.BoxBob(x), 0.16f * x * x * x - 0.24f * x * x + 0.05f), "first second is the clip's cubic");
            Check.True(Near(ReplantedCursor.BoxBob(1f + x), -0.16f * x * x * x + 0.24f * x * x - 0.03f), "second second is the clip's cubic");
            Check.True(Near(ReplantedCursor.BoxBob(5.3f), ReplantedCursor.BoxBob(1.3f)), "loops every 2 s");
            Check.True(Near(ReplantedCursor.BoxBob(-0.7f), ReplantedCursor.BoxBob(1.3f)), "negative time loops too");
        }

        [Test]
        public static void ReplantedCursor_Arrow_FollowsTheClip()
        {
            Check.True(Near(ReplantedCursor.ArrowBob(0f), -0.1f) && Near(ReplantedCursor.ArrowBob(0.5f), 0f) && Near(ReplantedCursor.ArrowBob(1f), -0.1f), "arrow -0.1, 0, -0.1");
            Check.True(Near(ReplantedCursor.ShadowScale(0f), 1.3f) && Near(ReplantedCursor.ShadowScale(0.5f), 1.5f), "shadow 1.3 to 1.5");
            Check.True(Near(ReplantedCursor.ShadowAlpha(0f), 0.3f) && Near(ReplantedCursor.ShadowAlpha(0.5f), 0.25f), "shadow alpha 0.3 to 0.25");
            float x = 0.2f;
            Check.True(Near(ReplantedCursor.ArrowBob(x), -1.6f * x * x * x + 1.2f * x * x - 0.1f), "arrow's first half");
            Check.True(Near(ReplantedCursor.ArrowBob(0.5f + x), 1.6f * x * x * x - 1.2f * x * x), "arrow's second half");
            Check.True(Near(ReplantedCursor.ShadowScale(0.5f + x), 3.2f * x * x * x - 2.4f * x * x + 1.5f), "shadow's second half");
            Check.True(Near(ReplantedCursor.ArrowBob(3.2f), ReplantedCursor.ArrowBob(0.2f)), "loops every second");
        }

        [Test]
        public static void ReplantedCursor_Layout_OnTheCell()
        {
            // A 2 x 2.8 box in Replanted; here a cell of 1.36 x 1.63 (the front lawn): sizes follow the width, heights the cell.
            var l = ReplantedCursor.Layout(1.36f, 1.63f, 0.5f);
            Check.True(Near(l.scale, 0.68f), "sprites scaled by width/2: " + l.scale);
            Check.True(Near(l.boxY, ReplantedCursor.BoxBob(0.5f) / 2.8f * 1.63f), "box bob as a share of the height: " + l.boxY);
            // Arrow centre at 1.5 of 2.8 up the box (its top edge is 1.4), plus its bob (0 at 0.5 s), as a share of the height.
            Check.True(Near(l.arrowY, 1.5f / 2.8f * 1.63f), "arrow above the top edge: " + l.arrowY);
            // The shadow stays put at -0.8 of 2.8, 0.123 right, whatever the arrow does.
            Check.True(Near(l.shadowY, -0.8f / 2.8f * 1.63f) && Near(ReplantedCursor.Layout(1.36f, 1.63f, 0f).shadowY, l.shadowY), "shadow fixed: " + l.shadowY);
            Check.True(Near(l.shadowX, 0.123f / 2f * 1.36f), "shadow a little right: " + l.shadowX);
            var a = ReplantedCursor.Layout(1.36f, 1.63f, 0f);
            Check.True(Near(a.arrowY, (1.5f - 0.1f) / 2.8f * 1.63f), "arrow at its low point at 0 s: " + a.arrowY);
            Check.True(Near(a.boxY, 0.05f / 2.8f * 1.63f), "box at its high point at 0 s: " + a.boxY);
        }
    
        [Test]
        public static void ReplantedCursor_ArrowReturn_GlidesBackOverTwoSeconds()
        {
            // Replanted (GamepadCursorController.Update): once the stick is let go the arrow is pulled to its place over the
            // box, harder as the timer runs (the share timer / m_cursorResetTime per 60 fps frame), exactly there at 2 s.
            var r = ReplantedCursor.ArrowReturn(0f, 0f, 10f, 4f, 0f, 0.1f);
            float k = 1f - (float)Math.Exp(-60f * 0.01f / 4f);   // after 0.1 s: ~14% of the way
            Check.True(Near(r.timer, 0.1f) && Near(r.x, 10f * k, 0.001f) && Near(r.y, 4f * k, 0.001f), "slow start: " + r);
            var r2 = ReplantedCursor.ArrowReturn(r.x, r.y, 10f, 4f, r.timer, 0.1f);
            Check.True(r2.x - r.x > r.x, "the pull grows with the timer: " + r2);
            r = ReplantedCursor.ArrowReturn(3f, 3f, 10f, 4f, 1.9f, 0.5f);
            Check.True(Near(r.x, 10f) && Near(r.y, 4f), "past 2 s: on its place exactly: " + r);
            var after = ReplantedCursor.ArrowReturn(3f, 3f, 10f, 4f, 2f, 0.5f);
            Check.True(Near(after.x, 3f) && Near(after.timer, 2f), "timer used up: no more moving: " + after);
            Check.True(Near(ReplantedCursor.ResetTime, 2f), "m_cursorResetTime");
        }

        [Test]
        public static void ReplantedCursor_Rest_IsTheArrowsPlace()
        {
            // The arrow's resting place (its prefab offset from the box): 0.01 right, 1.5 up in Replanted units.
            var rest = ReplantedCursor.Rest(1.36f, 1.63f);
            Check.True(Near(rest.x, 0.01f / 2f * 1.36f) && Near(rest.y, 1.5f / 2.8f * 1.63f), "rest offset: " + rest);
        }
    
        /// <summary>A friend's pointer moving down at 1 unit a second for 1.5 s, then still; sent 15 times a second and
        /// smoothed as CursorView does; the arrow stepped at <paramref name="fps"/>. Returns the arrow's largest move
        /// upward while the pointer only went down, and where it ends against its place over the box.</summary>
        static (float worstUp, float endErr) Run(float fps)
        {
            var m = new ArrowMotion();
            float dt = 1f / fps, t = 0f, netY = 1f, posY = 1f, nextSend = 0f, prevY = float.NaN, worst = 0f;
            float restY = 0.87f, home = 0f;
            for (int i = 0; t < 4f; i++, t += dt)
            {
                float trueY = 1f - Math.Min(t, 1.5f);
                if (t >= nextSend) { netY = trueY; nextSend += 1f / 15f; }
                posY += (netY - posY) * (1f - (float)Math.Exp(-ArrowMotion.FollowRate * dt));   // as CursorView smooths
                float cell = (float)Math.Round(posY / 1.67f) * 1.67f;   // the box's cell under the aim
                home = cell + restY;
                m.Step(0f, netY, 0f, posY, 0f, home, 0f, restY, dt);
                if (!float.IsNaN(prevY) && m.Y - prevY > worst && t < 1.6f) worst = m.Y - prevY;
                prevY = m.Y;
            }
            return (worst, Math.Abs(m.Y - home));
        }

        [Test]
        public static void ReplantedCursor_ArrowMotion_NoTwitchAtAnyFrameRate()
        {
            // Owner 2026-12-09: at ~1500 frames a second the arrow and name twitched: a moving pointer looked "stopped"
            // between its tiny per-frame steps, so the arrow was pulled toward the box, then snapped back, many times.
            foreach (var fps in new[] { 60f, 144f, 1500f })
            {
                var (worstUp, endErr) = Run(fps);
                Check.True(worstUp < 0.002f, $"at {fps} fps the arrow never jumps back up while the pointer goes down: {worstUp}");
                Check.True(endErr < 0.001f, $"at {fps} fps it settles on its place over the box: {endErr}");
            }
        }

        [Test]
        public static void ReplantedCursor_ArrowReturn_SameAtAnyFrameRate()
        {
            // Replanted moves a share timer/2 of the way each frame: at its usual 60 frames a second the arrow is ~2% from
            // its place after 0.5 s. Here the same curve, whatever the frame rate.
            foreach (var fps in new[] { 60f, 1500f })
            {
                float x = 0f, timer = 0f, dt = 1f / fps;
                for (float t = 0; t < 0.5f - dt / 2; t += dt) { var r = ReplantedCursor.ArrowReturn(x, 0f, 1f, 0f, timer, dt); x = r.x; timer = r.timer; }
                Check.True(x > 0.95f && x < 0.99f, $"at {fps} fps after 0.5 s: {x} of the way (60 fps Replanted: ~0.98)");
            }
        }
    
        [Test]
        public static void ReplantedCursor_ArrowMotion_NoJumpWhenMovingAgain()
        {
            // Owner 2026-12-09 (second cause of the twitch): settled over the box's centre, the arrow jumped to the pointer
            // the moment the friend moved again whenever the pointer rested off the cell's centre. It glides there instead.
            foreach (var fps in new[] { 60f, 1500f })
            {
                var m = new ArrowMotion();
                float dt = 1f / fps, restY = 0.87f, homeX = -2.09f, homeY = 2.09f;   // box centre (-2.09, 1.22) + rest
                float px = -2f, py = 1f;                                               // pointer resting off the centre
                for (float t = 0; t < 3f; t += dt) m.Step(px, py, px, py, homeX, homeY, 0f, restY, dt);
                Check.True(Math.Abs(m.X - homeX) < 0.001f && Math.Abs(m.Y - homeY) < 0.001f, "settled over the box");
                float worst = 0f, lastX = m.X, lastY = m.Y;
                for (float t = 0; t < 0.3f; t += dt)
                {
                    py -= 0.3f * dt;   // starts moving down slowly
                    m.Step(px, py, px, py, homeX, homeY, 0f, restY, dt);
                    worst = Math.Max(worst, Math.Max(Math.Abs(m.X - lastX), Math.Abs(m.Y - lastY)));
                    lastX = m.X; lastY = m.Y;
                }
                // The gap is ~0.22: one frame may close at most 30% of it at 60 fps, and only a sliver at 1500.
                Check.True(worst < (fps < 100f ? 0.07f : 0.01f), $"at {fps} fps no jump when moving again (largest step {worst})");
                Check.True(Math.Abs(m.X - px) < 0.01f && Math.Abs(m.Y - (py + restY)) < 0.02f, $"at {fps} fps then follows the pointer: ({m.X},{m.Y})");
            }
        }
    }
}

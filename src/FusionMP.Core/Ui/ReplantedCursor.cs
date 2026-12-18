using System;
namespace FusionMP.Core.Ui
{
    /// <summary>
    /// The co-op cursor of Plants vs. Zombies: Replanted (owner 2026-12-09: "I prefer that"), measured from that game's
    /// prefab "GamepadCursor" and clips. A box of corner brackets covers the cell (Replanted: 2 x 2.8, one cell), bobbing
    /// 0.05 to -0.03 over 2 s and back (A_GameplayCursorLoop); a down arrow 1.5 up from the centre, just over the top edge,
    /// bobbing -0.1 to 0 over 0.5 s and back, with a shadow fixed at (0.123, -0.8) that grows 1.3 to 1.5 and fades 0.3 to
    /// 0.25 meanwhile (A_GameplayCursorArrowLoop). Every key is eased (zero slope): these are the clips' own cubics.
    /// The pictures are drawn for this mod in the same style, not taken from Replanted.
    /// </summary>
    public static class ReplantedCursor
    {
        /// <summary>Replanted's box, in its units: the sprites' sizes are given against this.</summary>
        public const float BoxW = 2f, BoxH = 2.8f;
        public const float ArrowUp = 1.5f, ShadowX = 0.123f, ShadowY = -0.8f;

        static float Loop(float t, float length)
        {
            float x = t % length;
            return x < 0 ? x + length : x;
        }

        /// <summary>Eased step from a to b over one segment (x from 0 to 1): the clips' cubic (b-a)(3x² - 2x³) + a.</summary>
        static float Ease(float a, float b, float x) => (a - b) * 2f * x * x * x - (a - b) * 3f * x * x + a;

        /// <summary>The box's height above the cell's centre at time t (Replanted units), 2 s loop.</summary>
        public static float BoxBob(float t)
        {
            float x = Loop(t, 2f);
            return x <= 1f ? Ease(0.05f, -0.03f, x) : Ease(-0.03f, 0.05f, x - 1f);
        }

        /// <summary>The arrow's offset from its place, 1 s loop: -0.1 at 0, 0 at 0.5.</summary>
        public static float ArrowBob(float t) => Half(t, -0.1f, 0f);

        /// <summary>The shadow's size, with the arrow: 1.3 low, 1.5 high.</summary>
        public static float ShadowScale(float t) => Half(t, 1.3f, 1.5f);

        /// <summary>The shadow's strength, with the arrow: 0.3 low, 0.25 high.</summary>
        public static float ShadowAlpha(float t) => Half(t, 0.3f, 0.25f);

        static float Half(float t, float a, float b)
        {
            float x = Loop(t, 1f);
            return x <= 0.5f ? Ease(a, b, x / 0.5f) : Ease(b, a, (x - 0.5f) / 0.5f);
        }

        /// <summary>Where the pieces go on a cell of w x h at time t, from the cell's centre: sprites are scaled by the
        /// width (one Replanted unit = w/2), heights follow the cell (one unit = h/2.8) so the arrow stays on the top edge.</summary>
        public static (float scale, float boxY, float arrowY, float shadowX, float shadowY) Layout(float w, float h, float t)
        {
            float sx = w / BoxW, sy = h / BoxH;
            return (sx, BoxBob(t) * sy, (ArrowUp + ArrowBob(t)) * sy, ShadowX * sx, ShadowY * sy);
        }
    
        /// <summary>m_cursorResetTime of Replanted's GamepadCursorDefinition: how long the arrow takes to settle back.</summary>
        public const float ResetTime = 2f;
        /// <summary>The arrow's place against the box when it rests (prefab: the indicator 0.01 right, 1.5 up of the box).</summary>
        public const float RestX = 0.01f;

        /// <summary>The arrow's resting offset from the cell's centre on a cell of w x h (bob not included).</summary>
        public static (float x, float y) Rest(float w, float h) => (RestX * w / BoxW, ArrowUp * h / BoxH);

        /// <summary>Replanted's frame rate for its curve: it moves a share per frame, tuned at 60 frames a second.</summary>
        public const float RefFps = 60f;

        /// <summary>
        /// One frame of the arrow settling back over the box after the player stops moving (GamepadCursorController.Update).
        /// Replanted moves the share timer / ResetTime of the way each frame, so the speed depends on the frame rate
        /// (owner 2026-12-09: at ~1500 frames a second it twitched). Here the same curve as at its 60 frames a second,
        /// at any frame rate: what is left shrinks by exp(-RefFps (t1² - t0²) / (2 ResetTime)) over a step from t0 to t1
        /// (about 2% left after 0.5 s); at ResetTime the arrow is on its place, then stays.
        /// </summary>
        public static (float x, float y, float timer) ArrowReturn(float x, float y, float toX, float toY, float timer, float dt)
        {
            if (!(timer < ResetTime)) return (x, y, timer);
            float t0 = timer, t1 = timer + (dt > 0f ? dt : 0f);
            float k = t1 >= ResetTime ? 1f : 1f - (float)Math.Exp(-RefFps * (t1 * t1 - t0 * t0) / (2f * ResetTime));
            return (x + (toX - x) * k, y + (toY - y) * k, t1);
        }
    }

    /// <summary>
    /// Replanted's arrow for one friend: follows their aim (plus the rest offset) while they move, settles back over the
    /// box (<see cref="ReplantedCursor.ArrowReturn"/>) once they stop. <paramref name="aim"/> is the smoothed pointer.
    /// </summary>
    public sealed class ArrowMotion
    {
        public float X, Y, Timer = ReplantedCursor.ResetTime;
        public bool Set;
        float _lastNetX, _lastNetY, _sinceNet = float.MaxValue;

        /// <summary>The friend counts as moving while their sent position changed within this long (2 of their 15 a
        /// second sends, and a little), or the smoothed pointer is still catching up with it.</summary>
        public const float HoldMoving = 0.2f, CatchUp = 0.01f;
        /// <summary>How fast the moving arrow closes on the pointer (per second, as the pointer's own smoothing).</summary>
        public const float FollowRate = 18f;

        public void Reset() => Set = false;

        public void Step(float netX, float netY, float aimX, float aimY, float homeX, float homeY, float restX, float restY, float dt)
        {
            // Moving or not by the sent position and time, never by how far the pointer went in one frame: at high frame
            // rates a moving pointer goes so little per frame that it looked still every few frames (the twitch).
            if (netX != _lastNetX || netY != _lastNetY) { _sinceNet = 0f; _lastNetX = netX; _lastNetY = netY; }
            else if (_sinceNet < float.MaxValue) _sinceNet += dt > 0f ? dt : 0f;
            bool moving = _sinceNet < HoldMoving || Math.Abs(netX - aimX) > CatchUp || Math.Abs(netY - aimY) > CatchUp;
            if (!Set) { X = homeX; Y = homeY; Timer = ReplantedCursor.ResetTime; Set = true; _sinceNet = float.MaxValue; }
            else if (moving)
            {
                // Glide to the pointer, never jump: settled over the box's centre, the arrow is off the pointer by however
                // far it rests from that centre (Replanted's arrow moves from where it is, so it never jumps either).
                float k = 1f - (float)Math.Exp(-FollowRate * (dt > 0f ? dt : 0f));
                X += (aimX + restX - X) * k; Y += (aimY + restY - Y) * k; Timer = 0f;
            }
            else
            {
                var r = ReplantedCursor.ArrowReturn(X, Y, homeX, homeY, Timer, dt);
                X = r.x; Y = r.y; Timer = r.timer;
            }
        }
    }
}

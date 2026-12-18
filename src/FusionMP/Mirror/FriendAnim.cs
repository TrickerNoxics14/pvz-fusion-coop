using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>One mirrored object's animation clock on a friend: the host's samples, and what has been done about them.</summary>
    internal sealed class FriendAnimState
    {
        public readonly PhaseTrack Track;
        /// <summary>The mirrored object's animator, looked up once (a component search per frame per entity is too dear); re-checked
        /// with a Unity null test, as the object may be destroyed or its animator replaced.</summary>
        public Animator? An;
        /// <summary>An object with no animator is looked at again only after this unscaled time.</summary>
        public float NextLookS;
        /// <summary>The sample last looked at and the host state it named.</summary>
        public int SerialSeen = -1, StateSeen;
        /// <summary>How long the friend's animator has been in another state than the host's.</summary>
        public double MismatchMs;
        public FriendAnimState(Dictionary<int, double> shared) { Track = new PhaseTrack(shared); }
    }

    /// <summary>
    /// Real sync M2, the friend's side: an animator is shown where the host's was on the same delayed clock as positions. A state
    /// change is Played once, when the delayed clock reaches it; between changes the animator is never replayed: its speed is
    /// nudged in proportion to its phase error (within +-20%) so it eases into step. Only a state change, or an error past
    /// <see cref="PhaseSteer"/>'s limit, jumps. Main thread only.
    /// </summary>
    internal static class FriendAnim
    {
        /// <summary>How long a friend's animator may stay in a state the host's has left (its own transitions follow replayed events
        /// that arrive on the same clock) before it is set to the host's.</summary>
        public const double MismatchMaxMs = 300;


        static int _errors;
        public static int Plays { get; private set; }
        public static int Steered { get; private set; }

        /// <summary>Time argument of Animator.Play for a host time: a looping clip needs only the fraction.</summary>
        static float PlayTime(double u, bool loop) => (float)(loop || u > 64 ? u - Math.Floor(u) : u);

        /// <summary>The animator at spawn and for a late joiner: the host's speed, parameters, layers and weights, as the host has
        /// them (an eating zombie stays eating; the random start speed and phase the host rolled are the host's).</summary>
        public static void ApplyFull(uint id, Animator a, AnimFullEntry f)
        {
            try
            {
                a.speed = AnimSpeed.Clean(f.Speed);
                foreach (var p in f.Params)
                {
                    switch (p.Type)
                    {
                        case AnimParamType.Float: a.SetFloat(p.NameHash, p.AsFloat); break;
                        case AnimParamType.Int: a.SetInteger(p.NameHash, p.Value); break;
                        case AnimParamType.Bool: a.SetBool(p.NameHash, p.AsBool); break;
                    }
                }
                int lc = a.layerCount;
                for (int l = 0; l < f.Layers.Length && l < lc; l++)
                {
                    var L = f.Layers[l];
                    if (L.Hash != 0) a.Play(L.Hash, l, PlayTime(L.Time, false));
                    if (l > 0) a.SetLayerWeight(l, L.Weight);
                }
                if (AnimTrace.On) AnimTrace.Event(id, $"full speed {f.Speed:0.###} layers {f.Layers.Length} params {f.Params.Length}");
            }
            catch (Exception ex) { if (_errors++ < 10) MpLog.I.Warn(LogCat.STATE, $"mirror anim: full on {id}: {ex.Message}"); }
        }

        /// <summary>One frame of one animator at the delayed host time <paramref name="displayMs"/>.</summary>
        public static void Steer(uint id, FriendAnimState st, Animator a, double displayMs)
        {
            try
            {
                if (a == null || !a.isActiveAndEnabled || !st.Track.TryExpect(displayMs, out var x)) return;
                var cur = a.GetCurrentAnimatorStateInfo(0);
                int hash = cur.fullPathHash;
                bool fresh = x.Serial != st.SerialSeen;
                st.SerialSeen = x.Serial;
                if (fresh && x.Hash != st.StateSeen)
                {
                    // The host's animator changed state: the delayed clock has reached it.
                    st.StateSeen = x.Hash; st.MismatchMs = 0;
                    if (hash != x.Hash) { Jump(id, st, a, x, "state"); return; }   // else its own replayed events got it there first
                }
                if (hash != x.Hash)
                {
                    st.MismatchMs += Time.unscaledDeltaTime * 1000.0;
                    if (st.MismatchMs > MismatchMaxMs) { st.MismatchMs = 0; Jump(id, st, a, x, "stuck"); return; }
                    SetSpeed(a, x.Speed);
                    return;
                }
                st.MismatchMs = 0;
                var step = PhaseSteer.Decide(x.U, cur.normalizedTime, x.Loop, x.Cps, x.Rate);
                if (step.Jump)
                {
                    a.Play(x.Hash, 0, (float)step.JumpTo); Plays++;
                    if (AnimTrace.On) AnimTrace.Event(id, $"jump {x.Hash} {step.JumpTo:0.000} err {step.Error:0.000}");
                    SetSpeed(a, x.Speed);
                    return;
                }
                if (step.SpeedScale != 1.0) Steered++;
                SetSpeed(a, x.Speed * step.SpeedScale);
            }
            catch (Exception ex) { if (_errors++ < 10) MpLog.I.Warn(LogCat.STATE, $"mirror anim: steer {id}: {ex.Message}"); }
        }

        static void Jump(uint id, FriendAnimState st, Animator a, PhaseExpect x, string why)
        {
            a.Play(x.Hash, 0, PlayTime(x.U, x.Loop)); Plays++;
            SetSpeed(a, x.Speed);
            if (AnimTrace.On) AnimTrace.Event(id, $"play {x.Hash} {x.U:0.000} ({why})");
        }

        static void SetSpeed(Animator a, double v)
        {
            float f = AnimSpeed.Clean((float)v);   // never backwards or beyond the wire's limit, whatever the caller computed
            if (Math.Abs(a.speed - f) > 0.0005f) a.speed = f;
        }
    }
}

using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Real sync M2, the host's side: reads an animator the way friends need it. <see cref="Sample"/> is layer 0 (the clock sent on
    /// every state change and every 250 ms); <see cref="Full"/> is the whole animator (every layer, every non-trigger parameter,
    /// the speed), sent once for a new entity and for a late joiner's lawn. Works on any animator, not only an Entity's: suns,
    /// coins, mowers, graves and bullets have one too. Main thread only.
    /// </summary>
    internal static class HostAnim
    {
        static int _errors;

        /// <summary>The animator of a tracked object: an Entity's own, else the first one under it.</summary>
        public static Animator? Find(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase obj)
        {
            try
            {
                if (obj is Entity e && e.anim != null) return e.anim;
                return (obj as Component)?.GetComponentInChildren<Animator>();
            }
            catch (Exception ex) { Warn("find", ex); return null; }
        }

        /// <summary>Layer 0 now. False when the animator is off or has no state yet (the next tick looks again).</summary>
        public static bool Sample(uint id, Animator a, out AnimSample s)
        {
            s = default;
            try
            {
                if (a == null || !a.isActiveAndEnabled) return false;
                var st = a.GetCurrentAnimatorStateInfo(0);
                int hash = st.fullPathHash;
                double u = st.normalizedTime;
                if (hash == 0 || double.IsNaN(u) || double.IsInfinity(u)) return false;
                float speed = a.speed;
                // The state's own speed and its speed multiplier (a parameter such as "Speed"): the clip's rate is their product.
                // A real 0 is sent as 0 (a frozen clip: the friend holds the phase); only NaN reads as 1, the rest is held to 0..Max.
                s = new AnimSample(id, hash, Math.Max(0.0, u), st.loop, AnimSpeed.Clean(speed), AnimSpeed.Clean(st.speed * st.speedMultiplier));
                return true;
            }
            catch (Exception ex) { Warn("sample", ex); return false; }
        }

        /// <summary>The whole animator; null when it is off or cannot be read.</summary>
        public static AnimFullEntry? Full(uint id, Animator a)
        {
            try
            {
                if (a == null || !a.isActiveAndEnabled) return null;
                var layers = new List<AnimLayer>();
                int lc = Math.Min(a.layerCount, AnimFull.MaxLayers);
                for (int l = 0; l < lc; l++)
                {
                    var st = a.GetCurrentAnimatorStateInfo(l);
                    double u = st.normalizedTime;
                    layers.Add(new AnimLayer(st.fullPathHash, double.IsNaN(u) || double.IsInfinity(u) ? 0.0 : Math.Max(0.0, u), l == 0 ? 1f : a.GetLayerWeight(l)));
                }
                var pars = new List<AnimParam>();
                int pc = a.parameterCount;
                for (int i = 0; i < pc && pars.Count < AnimFull.MaxParams; i++)
                {
                    var p = a.GetParameter(i);
                    switch (p.type)   // a trigger is an event, not a state: friends get those as events
                    {
                        case AnimatorControllerParameterType.Float: { float v = a.GetFloat(p.nameHash); if (float.IsFinite(v)) pars.Add(AnimParam.OfFloat(p.nameHash, v)); break; }
                        case AnimatorControllerParameterType.Int: pars.Add(AnimParam.OfInt(p.nameHash, a.GetInteger(p.nameHash))); break;
                        case AnimatorControllerParameterType.Bool: pars.Add(AnimParam.OfBool(p.nameHash, a.GetBool(p.nameHash))); break;
                    }
                }
                if (pc > AnimFull.MaxParams && _errors++ < 5) MpLog.I.Warn(LogCat.STATE, $"mirror anim: an animator has {pc} parameters; the first {AnimFull.MaxParams} are sent");
                float sp = a.speed;
                return new AnimFullEntry(id, AnimSpeed.Clean(sp), layers.ToArray(), pars.ToArray());
            }
            catch (Exception ex) { Warn("full", ex); return null; }
        }

        static void Warn(string what, Exception ex) { if (_errors++ < 10) MpLog.I.Warn(LogCat.STATE, $"mirror anim ({what}): {ex.Message}"); }
    }
}

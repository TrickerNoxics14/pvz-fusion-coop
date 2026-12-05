using System;
using FusionMP.Core.Logging;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// The win animation on a friend (owner 2026-12-05): when the host picks up the trophy, this copy's mirrored trophy
    /// does what the game's own click does to be seen (its light, the win sound, flying to the middle and growing). None
    /// of the click's other work runs here: no progress, no save, no menu. Main thread.
    /// </summary>
    public static class TrophyShow
    {
        const int WinSound = 84;   // PrizeMgr.Clicked
        static float _until;

        /// <summary>While it plays, the mirror neither moves nor removes the trophy.</summary>
        public static bool Playing => Time.unscaledTime < _until;

        public static void Play()
        {
            try
            {
                PrizeMgr? prize = null;
                foreach (var p in UnityEngine.Object.FindObjectsOfType<PrizeMgr>())
                    if (p != null && !p.fake) { prize = p; break; }
                if (prize == null) { MpLog.I.Info(LogCat.LEVEL, "trophy: none on this lawn; no win animation"); return; }
                _until = Time.unscaledTime + 12f;
                GameAPP.PlaySound(WinSound, 0.5f, 1f);
                if (prize.transform.childCount > 0) prize.transform.GetChild(0).gameObject.SetActive(true);
                prize.StartCoroutine(prize.MoveAndScaleObject());
                MpLog.I.Info(LogCat.LEVEL, "trophy: win animation playing");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "trophy: " + ex.Message); }
        }

        public static void Reset() => _until = 0f;
    }
}

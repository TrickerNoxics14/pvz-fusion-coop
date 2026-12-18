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

        static bool _pending;
        static uint _tick;
        static float _askedAt;

        /// <summary>The host picked the trophy up at this host tick: this copy shows the win when its delayed host clock gets there
        /// (the mirrored trophy moves on that clock too), not when the message happened to arrive.</summary>
        public static void Schedule(uint hostTick)
        {
            _pending = true; _tick = hostTick; _askedAt = Time.unscaledTime;
        }

        /// <summary>Every frame while the mirror runs (FriendMirror.Frame).</summary>
        public static void Frame(bool hasClock, double hostNowMs)
        {
            if (!_pending) return;
            if (hasClock && !FusionMP.Core.Play.EndingTiming.StartNow(hostNowMs, _tick, (Time.unscaledTime - _askedAt) * 1000.0)) return;
            _pending = false;
            Play();
        }

        public static void Play()
        {
            try
            {
                PrizeMgr? prize = null;
                foreach (var p in UnityEngine.Object.FindObjectsOfType<PrizeMgr>())
                    if (p != null && !p.fake) { prize = p; break; }
                if (prize == null) { MpLog.I.Info(LogCat.LEVEL, "trophy: none on this lawn; no win animation"); return; }
                _until = Time.unscaledTime + 12f;
                SoundScope.Play(WinSound, 0.5f, 1f);
                if (prize.transform.childCount > 0) prize.transform.GetChild(0).gameObject.SetActive(true);
                prize.StartCoroutine(prize.MoveAndScaleObject());
                MpLog.I.Info(LogCat.LEVEL, "trophy: win animation playing");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "trophy: " + ex.Message); }
        }

        public static void Reset() { _until = 0f; _pending = false; }
    }
}

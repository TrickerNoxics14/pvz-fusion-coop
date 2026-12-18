using System;
using MelonLoader;
using UnityEngine;

namespace FloatingPot
{
    /// <summary>Plays the owner's idle animation on a Floating Pot (plant, preview and any copy the game makes): the frame
    /// for the game's clock, 30 a second, looping every 2 s; stops with the game when it is paused. Drawing only.</summary>
    [RegisterTypeInIl2Cpp]
    public class PotFlipbook : MonoBehaviour
    {
        public PotFlipbook(IntPtr ptr) : base(ptr) { }

        SpriteRenderer? _r;

        void Update()
        {
            var frames = Build.Frames;
            if (frames == null || frames.Length == 0) return;
            if (_r == null) _r = GetComponent<SpriteRenderer>();
            if (_r == null) return;
            int i = (int)(Time.time * Build.FramesPerSecond) % frames.Length;
            if (i < 0) i += frames.Length;
            var s = frames[i];
            if (_r.sprite != s) _r.sprite = s;
        }
    }
}

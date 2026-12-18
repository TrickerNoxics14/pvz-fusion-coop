using System;
using FusionMP.Core.Logging;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>On the Star Upgrades menu the keyboard's minus and plus change the star count shown (the circled number)
    /// (owner 2026-12-13, in every copy). The change is an offset on the count the game computes: it is never saved, and
    /// it ends when the game closes.</summary>
    public static class StarKeys
    {
        /// <summary>Stars added (or taken away) by the keys, on top of the game's own count.</summary>
        public static int Offset { get; private set; }
        static int _game;

        public static void Install(HarmonyLib.Harmony h)
        {
            var getter = AccessTools.PropertyGetter(typeof(AdvantureData), "RestStar");
            Patches.TryPatch(h, getter, "star keys (count)", null, new HarmonyMethod(typeof(StarKeys).GetMethod(nameof(Post))));
        }

        /// <summary>Postfix on AdvantureData.get_RestStar: the game's count, plus the keys' offset, never below zero.</summary>
        public static void Post(ref int __result)
        {
            _game = __result;
            __result = Math.Max(0, __result + Offset);
        }

        public static void Frame()
        {
            int delta = 0;
            if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus)) delta = -1;
            else if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.Plus) || Input.GetKeyDown(KeyCode.KeypadPlus)) delta = 1;
            if (delta == 0) return;
            var menu = UnityEngine.Object.FindObjectOfType<AdvantureStarMenu>();
            if (menu == null || !menu.gameObject.activeInHierarchy) return;
            menu.UpdateStarText();            // reads the game's count first, so the offset can be kept above zero
            Offset = Math.Max(-_game, Offset + delta);
            menu.UpdateStarText();
            MpLog.I.Info(LogCat.STATE, $"star keys: {(delta > 0 ? "plus" : "minus")}; the count shows {_game + Offset}");
        }
    }
}

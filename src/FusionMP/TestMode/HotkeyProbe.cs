using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Mirror;
using FusionMP.Play;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Test copies only (bot server): reads for the friend hotkey and damage-number scenario. Memory only; never saves.</summary>
    public static class HotkeyProbe
    {
        static GameConfig Config() => GameAPP.config ?? throw new InvalidOperationException("no GameAPP.config yet");

        /// <summary>The in-memory damage-number toggle: set it when <paramref name="value"/> is given, return it either way.</summary>
        public static Dictionary<string, object?> ConfigOp(string key, bool? value)
        {
            if (key != "damagePop") throw new ArgumentException("config: only key=damagePop is supported");
            var c = Config();
            if (value is bool v) c.damagePop = v;
            return new Dictionary<string, object?> { ["key"] = key, ["value"] = c.damagePop };
        }

        public static Dictionary<string, object?> Hotkeys()
        {
            var b = Board.Instance;
            bool has = b != null && (UnityEngine.Object)b != null;
            float? Alpha(Transform? t) { var g = FriendPlay.GroupOf(t); return g == null ? (float?)null : g.alpha; }
            int huds = 0;
            foreach (var h in UnityEngine.Object.FindObjectsOfType<DamageHUD>())
                if (h != null && h.enabled && h.gameObject.activeInHierarchy) huds++;
            return new Dictionary<string, object?>
            {
                ["active"] = FriendPlay.Active,
                ["plantHealth"] = has ? b!.showPlantHealth : -1,
                ["zombieHealth"] = has && b!.showZombieHealth,
                ["bulletDamage"] = has && b!.showBulletDamage,
                ["uiAlpha"] = Alpha(GameAPP.canvas),
                ["uiAlphaUp"] = Alpha(GameAPP.canvasUp),
                ["uiHidden"] = FriendPlay.UiHidden,
                ["damageHuds"] = huds,
            };
        }

        public static Dictionary<string, object?> Pops()
        {
            long Row(Dictionary<string, long> d, string k) => d.TryGetValue(k, out var n) ? n : 0;
            var host = HostVisuals.Counts();
            var friend = FriendMirror.VisualCounts();
            return new Dictionary<string, object?>
            {
                ["skipped"] = FriendMirror.PopsSkipped,
                ["shown"] = Row(friend, "shown Pop"),
                ["sent"] = Row(host, "sent Pop"),
                ["swallowed"] = HostVisuals.PopsSwallowed,
            };
        }
    }
}

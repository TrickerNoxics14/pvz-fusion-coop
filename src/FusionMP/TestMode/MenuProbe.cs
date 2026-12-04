using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Challenge and Puzzle probe (test copies, bot only): every level button in the game's menu prefabs and
    /// loaded menus, with the level it enters.</summary>
    public static class MenuProbe
    {
        /// <summary>Every level the game has data for, of one level type.</summary>
        public static Dictionary<string, object?> Levels(int type)
        {
            var list = new List<object?>();
            for (int i = 0; i <= 400; i++)
            {
                try
                {
                    if (!Il2CppGameLevel.LevelManager.TryGetLevelData((LevelType)type, i, out var d) || d == null) continue;
                    var o = new Dictionary<string, object?> { ["n"] = i };
                    void Put(string k, Func<object?> f) { try { o[k] = f(); } catch (Exception ex) { o[k] = "?" + ex.GetType().Name; } }
                    Put("class", () => System.Runtime.InteropServices.Marshal.PtrToStringAnsi(Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_name(Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(d.Pointer))));
                    Put("name", () => d.Name);
                    Put("cards", () => d.CardCount);
                    Put("pre", () => d.PreselectCards?.Count ?? 0);
                    Put("preZ", () => d.PreselectCards_zombie?.Count ?? 0);
                    Put("pots", () => d.ScaryPotDatas?.Count ?? 0);
                    Put("win", () => d.VictoryType.ToString());
                    list.Add(o);
                }
                catch (Exception) { }
            }
            return new Dictionary<string, object?> { ["type"] = type, ["count"] = list.Count, ["levels"] = list };
        }

        public static Dictionary<string, object?> Buttons()
        {
            var all = Resources.FindObjectsOfTypeAll<Advanture_Btn>();
            var list = new List<object?>();
            var prefabs = new List<string>();
            var seen = new HashSet<string>();
            void Add(Advanture_Btn b, string menu)
            {
                if (b == null) return;
                var path = b.gameObject.name;
                for (var t = b.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                var label = b.GetComponentInChildren<TMP_Text>(true);
                string text = label != null ? label.text : "";
                string key = $"{(int)b.levelType}:{b.buttonNumber}:{path}";
                if (!seen.Add(key)) return;
                list.Add(new Dictionary<string, object?> { ["menu"] = menu, ["type"] = (int)b.levelType, ["number"] = b.buttonNumber, ["path"] = path, ["text"] = text });
            }
            var ui = GameAPP.UIManager?.UIPrefabs;
            if (ui != null)
                foreach (var kv in ui)
                {
                    if (kv.Value == null) continue;
                    var found = kv.Value.GetComponentsInChildren<Advanture_Btn>(true);
                    if (found.Length > 0) prefabs.Add($"{kv.Key}:{found.Length}");
                    for (int i = 0; i < found.Length; i++) Add(found[i], kv.Key.ToString());
                }
            for (int i = 0; i < all.Length; i++) Add(all[i], "loaded");
            return new Dictionary<string, object?> { ["menus"] = prefabs, ["count"] = list.Count, ["buttons"] = list };
        }
    }
}

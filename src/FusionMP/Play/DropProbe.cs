using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cpp;
using Il2CppZenGarden;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>Drop-rewards probe (test copies, bot only): put a Zen Garden gift or a coin into a level, and report the
    /// money and garden values the game holds. Reached only from the bot pipe.</summary>
    public static class DropProbe
    {
        public static Dictionary<string, object?> Run(string kind, int type, int row, int col)
        {
            var d = new Dictionary<string, object?>();
            if (kind == "gift")
            {
                var all = Resources.FindObjectsOfTypeAll<GardenPrize>();
                var names = new List<string>();
                for (int i = 0; i < all.Length; i++) names.Add(all[i].gameObject.name + (all[i].gameObject.scene.IsValid() ? " (in scene)" : " (prefab)"));
                d["found"] = names;
                GardenPrize? prefab = null;
                for (int i = 0; i < all.Length && prefab == null; i++) if (!all[i].gameObject.scene.IsValid()) prefab = all[i];
                if (prefab != null && type >= 0)
                {
                    var go = UnityEngine.Object.Instantiate(prefab.gameObject, new Vector3(type == 1 ? -2f : 0f, 0f, 0f), Quaternion.identity);
                    d["made"] = go.name;
                }
            }
            else if (kind == "coin")
            {
                var go = CreateItem.Instance.SetCoin(col, row, type, 0, default, false);
                d["made"] = go == null ? null : go.name;
            }
            var gifts = UnityEngine.Object.FindObjectsOfType<GardenPrize>();
            d["gifts"] = gifts.Select(g => (object?)new Dictionary<string, object?> { ["name"] = g.gameObject.name, ["x"] = Math.Round(g.transform.position.x, 2), ["y"] = Math.Round(g.transform.position.y, 2) }).ToList();
            d["coins"] = UnityEngine.Object.FindObjectsOfType<CoinMoney>().Select(c => (object?)new Dictionary<string, object?> { ["name"] = c.gameObject.name, ["x"] = Math.Round(c.transform.position.x, 2), ["y"] = Math.Round(c.transform.position.y, 2) }).ToList();
            d["savedMoney"] = GameAPP.theMoneyCount;
            d["levelMoney"] = Board.Instance != null ? Board.Instance.theMoney : -1;
            try
            {
                var garden = GardenUI.Data;
                d["gardenPlants"] = garden?.allPlants == null ? null : (object)garden.allPlants.Count;
            }
            catch (Exception ex) { d["gardenPlants"] = "error: " + ex.Message; }
            return d;
        }
    }
}

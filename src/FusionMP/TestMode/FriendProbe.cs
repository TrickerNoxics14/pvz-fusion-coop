using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FusionMP.Level;
using Il2Cpp;

namespace FusionMP.TestMode
{
    /// <summary>Test copies only: change a friend's settings or loadouts the way the game's menus do, and read the save file back.</summary>
    static class FriendProbe
    {
        public static object Setting(string key, double value)
        {
            var cfg = GameAPP.config ?? throw new BotError("no config");
            switch (key)
            {
                case "music": cfg.gameMusicVolume = (float)value; break;
                case "sound": cfg.gameSoundVolume = (float)value; break;
                case "damagepop": cfg.damagePop = value != 0; break;
                case "gamespeed": cfg.gameSpeed = (float)value; break;
                default: throw new BotError("friend-setting: key is music|sound|damagepop|gamespeed");
            }
            SaveInfo.Instance.SavePlayerData();   // what OptionMenu.OnExit does
            return State();
        }

        public static object Loadout(string op, string name)
        {
            var cfg = GameAPP.config ?? throw new BotError("no config");
            var list = cfg.savedCardGroups ?? throw new BotError("no loadout list");
            if (op == "save")
            {
                var g = new SavedCardGroup { name = name, savedCards = new Il2CppSystem.Collections.Generic.List<SavedCard>() };
                g.savedCards.Add(new SavedCard { plantType = (PlantType)0, extra = false });
                g.savedCards.Add(new SavedCard { plantType = (PlantType)1, extra = true });
                list.Add(g);
            }
            else if (op == "delete")
            {
                for (int i = list.Count - 1; i >= 0; i--) if (list[i] != null && list[i].name == name) list.RemoveAt(i);
            }
            else throw new BotError("friend-loadout: op is save|delete");
            SaveInfo.Instance.SavePlayerData();
            return State();
        }

        static Dictionary<string, object?> State() => new Dictionary<string, object?> { ["blocked"] = GameHooks.SaveBlocks, ["dirty"] = FusionMP.Core.Progress.FriendLedger.Dirty };

        public static object Saved()
        {
            string file = Path.Combine(SaveInfo.GetDataPath(), "playerData.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(file).TrimStart('\uFEFF'));
            var root = doc.RootElement; var cfg = root.GetProperty("config");
            double D(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            var names = new List<string>();
            if (cfg.TryGetProperty("savedCardGroups", out var g) && g.ValueKind == JsonValueKind.Array)
                foreach (var x in g.EnumerateArray()) names.Add(x.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "");
            return new Dictionary<string, object?>
            {
                ["music"] = D(cfg, "gameMusicVolume"), ["sound"] = D(cfg, "gameSoundVolume"),
                ["damagePop"] = cfg.TryGetProperty("damagePop", out var dp) && dp.ValueKind == JsonValueKind.True,
                ["gameSpeed"] = D(cfg, "gameSpeed"), ["difficulty"] = D(cfg, "difficulty"),
                ["advLevel"] = D(root, "advLevel"), ["theMoneyCount"] = D(root, "theMoneyCount"),
                ["loadouts"] = names, ["dirty"] = FusionMP.Core.Progress.FriendLedger.Dirty, ["saveBlocks"] = GameHooks.SaveBlocks,
            };
        }
    }
}

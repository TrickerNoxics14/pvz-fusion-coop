using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FusionMP.Core.Progress
{
    /// <summary>One saved loadout of a friend's game.</summary>
    public sealed record LoadoutGroup(string Name, int[] PlantTypes, bool[] Extra);

    /// <summary>
    /// What a friend changed in their own settings and loadouts while a session blocked their saves. Holds only allow-listed
    /// config keys (display, audio, loadouts): never progress, money, gameSpeed or difficulty. Main thread only.
    /// </summary>
    public static class FriendLedger
    {
        public static readonly string[] Allowed =
        {
            "gameMusicVolume", "gameSoundVolume", "damagePop", "showBulletDamage", "distablexplodeFlash", "disableSolarStarEffect",
            "disableScreenShake", "enableBossHealthSlider", "disableBoardStatistics", "disableHealthToData", "disableMenuAnim",
            "disablelevelTutor", "savedCardGroups",
        };

        const string Loadout = "savedCardGroups";
        static readonly Dictionary<string, string> _settings = new Dictionary<string, string>();
        static List<LoadoutGroup>? _loadouts;

        public static bool Dirty => _settings.Count > 0 || _loadouts != null;
        public static IReadOnlyDictionary<string, string> Settings => _settings;
        public static IReadOnlyList<LoadoutGroup>? Loadouts => _loadouts;

        /// <returns>false, and nothing stored, when the key is not an allowed setting (loadouts only through NoteLoadouts).</returns>
        public static bool Note(string key, string jsonValue)
        {
            if (key == Loadout || !Allowed.Contains(key)) return false;
            _settings[key] = jsonValue;
            return true;
        }

        public static void NoteLoadouts(IReadOnlyList<LoadoutGroup> all) => _loadouts = all.ToList();

        public static void Clear() { _settings.Clear(); _loadouts = null; }

        /// <returns>null when the file's config holds every noted setting and the noted loadouts; else the first key missing or different.</returns>
        public static string? Missing(string fileJson)
        {
            JsonObject config;
            try { config = JsonNode.Parse(fileJson.TrimStart('﻿'))!.AsObject()["config"]!.AsObject(); }
            catch (Exception) { return "config"; }
            try
            {
                foreach (var kv in _settings)
                {
                    if (!config.ContainsKey(kv.Key) || config[kv.Key] == null) return "config." + kv.Key;
                    if (!SaveCheck.SameValue(config[kv.Key], JsonNode.Parse(kv.Value))) return "config." + kv.Key;
                }
                if (_loadouts != null)
                {
                    var groups = config[Loadout] as JsonArray;
                    if (groups == null || groups.Count != _loadouts.Count) return "config." + Loadout;
                    for (int i = 0; i < groups.Count; i++)
                    {
                        var g = groups[i]!.AsObject(); var want = _loadouts[i];
                        var cards = g["savedCards"] as JsonArray;
                        if ((string?)g["name"] != want.Name || cards == null || cards.Count != want.PlantTypes.Length) return "config." + Loadout;
                        for (int c = 0; c < cards.Count; c++)
                            if ((int)cards[c]!["plantType"]! != want.PlantTypes[c] || (bool)cards[c]!["extra"]! != want.Extra[c]) return "config." + Loadout;
                    }
                }
                return null;
            }
            catch (Exception) { return "config"; }
        }
    }

    /// <summary>Only a friend back at their own menu, with no session and no board, may have the ledger written.</summary>
    public static class FlushGate
    {
        public static bool Ok(bool blockJoinerSaves, bool atMenu, bool boardAlive, bool allSavesBlocked, bool dirty)
            => !blockJoinerSaves && atMenu && !boardAlive && !allSavesBlocked && dirty;
    }
}

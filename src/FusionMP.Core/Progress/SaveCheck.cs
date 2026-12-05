using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FusionMP.Core.Progress
{
    /// <summary>Is a written save exactly the old one with the wanted progress? Compared as data, key by key.</summary>
    public static class SaveCheck
    {
        const string Current = "advLevel", Round = "advZhouMu", Done = "advLevelCompleted";

        /// <returns>null when exactly right, else the first wrong key ("unreadable" when a file does not parse).</returns>
        public static string? Compare(string beforeJson, string afterJson, AdvProgress want)
        {
            JsonObject before, after;
            try { before = JsonNode.Parse(beforeJson.TrimStart('\uFEFF'))!.AsObject(); after = JsonNode.Parse(afterJson.TrimStart('\uFEFF'))!.AsObject(); }
            catch (Exception) { return "unreadable"; }
            try
            {
                foreach (var key in before.Select(k => k.Key).Union(after.Select(k => k.Key)).ToList())
                {
                    if (!before.ContainsKey(key) || !after.ContainsKey(key)) return key;
                    if (key == Current) { if (after[key]!.GetValue<int>() != want.Current) return key; }
                    else if (key == Round) { if (after[key]!.GetValue<int>() != want.Round) return key; }
                    else if (key == Done)
                    {
                        var a = after[key]!.AsArray(); var b = before[key]!.AsArray();
                        if (a.Count != b.Count || a.Count < CatchUp.Length) return key;
                        for (int i = 0; i < a.Count; i++)
                        {
                            bool expected = i >= 1 && i < CatchUp.Length ? want.Done[i] : b[i]!.GetValue<bool>();
                            if (a[i]!.GetValue<bool>() != expected) return key;
                        }
                    }
                    else if (before[key]?.ToJsonString() != after[key]?.ToJsonString()) return key;
                }
                foreach (var key in new[] { Current, Round, Done }) if (!after.ContainsKey(key)) return key;
                return null;
            }
            catch (Exception) { return "unreadable"; }
        }

        /// <summary>The save file as the backup again; written only when it differs.</summary>
        public static bool PutBack(string backup, string save)
        {
            try
            {
                if (!File.Exists(save) || !File.ReadAllBytes(save).SequenceEqual(File.ReadAllBytes(backup))) File.Copy(backup, save, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        public static bool Parses(string path)
        {
            try { return JsonNode.Parse(File.ReadAllText(path).TrimStart('\uFEFF')) is JsonObject o && o.ContainsKey(Done); }
            catch (Exception) { return false; }
        }
    }
}

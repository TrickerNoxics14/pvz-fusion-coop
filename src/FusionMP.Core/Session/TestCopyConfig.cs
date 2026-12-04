using System;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FusionMP.Core.Session
{
    public enum TestCopyKind { Absent, Valid, Invalid }

    /// <summary>Parsed UserData/FusionMP/testcopy.json. Pure; the mod decides what to do with Invalid (fail closed).</summary>
    public sealed record TestCopyConfig(TestCopyKind Kind, string Id, int[] Window, bool Mute, string Reason)
    {
        static readonly Regex IdRx = new Regex(@"^P[1-4]\z", RegexOptions.CultureInvariant);
        public static readonly int[] DefaultWindow = { 0, 0, 960, 540 };

        public static TestCopyConfig Absent() => new TestCopyConfig(TestCopyKind.Absent, "", DefaultWindow, false, "");
        static TestCopyConfig Bad(string why) => new TestCopyConfig(TestCopyKind.Invalid, "", DefaultWindow, false, why);

        /// <summary>json == null means the file does not exist. Never throws.</summary>
        public static TestCopyConfig Parse(string? json)
        {
            if (json == null) return Absent();
            if (string.IsNullOrWhiteSpace(json)) return Bad("file is empty");
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) return Bad("top level is not an object");
                if (!r.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String) return Bad("missing or non-string id");
                string id = idEl.GetString() ?? "";
                if (!IdRx.IsMatch(id)) return Bad(@"id must match ^P[1-4]\z");
                int[] win = DefaultWindow;
                if (r.TryGetProperty("window", out var w))
                {
                    if (w.ValueKind != JsonValueKind.Array) return Bad("window is not an array");
                    if (w.GetArrayLength() != 4) return Bad("window must have 4 items");
                    var a = new int[4]; int i = 0;
                    foreach (var e in w.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out a[i])) return Bad("window item " + i + " is not an integer");
                        i++;
                    }
                    if (a[2] <= 0 || a[3] <= 0) return Bad("window width/height must be positive");
                    win = a;
                }
                bool mute = false;
                if (r.TryGetProperty("mute", out var m))
                {
                    if (m.ValueKind != JsonValueKind.True && m.ValueKind != JsonValueKind.False) return Bad("mute is not a boolean");
                    mute = m.GetBoolean();
                }
                return new TestCopyConfig(TestCopyKind.Valid, id, win, mute, "");
            }
            catch (JsonException ex) { return Bad("invalid JSON: " + ex.Message); }
        }
    }
}

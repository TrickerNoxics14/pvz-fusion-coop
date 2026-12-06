using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using UnityEngine;
using Pvz = Il2CppNewPVZ;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Parallel Spacetime (the game's NewPVZ mode), stage 1 of co-op (owner 2026-12-06): only watches and logs what a
    /// friend would have to be shown. Changes nothing. Test copies, with FUSIONMP_NEWPVZ=1. Main thread.
    /// </summary>
    public static class NewPvzWatch
    {
        static readonly bool On = TestMode.TestCopy.Active && Environment.GetEnvironmentVariable("FUSIONMP_NEWPVZ") == "1";
        static float _next;
        static string _last = "";
        static readonly Dictionary<IntPtr, string> _seen = new Dictionary<IntPtr, string>();   // entity -> what it was
        static int _reused;

        public static string Last => _last;

        public static void Frame()
        {
            if (!On || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            try
            {
                var b = Pvz.Board.Instance;
                if (b == null) { if (_last.Length > 0) { _last = ""; _seen.Clear(); MpLog.I.Info(LogCat.STATE, "newpvz: no board"); } return; }
                var lines = new List<string> { $"status {b.theStatus} sun {b.theSun} wave max {b.MaxWave} columns {b.ColumNum} round {b.currentSurvivalRound} level {b.levelData?.GetIl2CppType().Name}" };
                Describe(lines, "plants", b.plants);
                Describe(lines, "zombies", b.zombies);
                Describe(lines, "bullets", b.bullets);
                var particles = new List<string>();
                for (int i = 0; b.particles != null && i < b.particles.Count; i++)
                    if (b.particles[i] != null) particles.Add(b.particles[i].GetIl2CppType().Name);
                lines.Add("particles " + string.Join(",", particles.GroupBy(x => x).Select(g => g.Key + "x" + g.Count())));
                var mowers = UnityEngine.Object.FindObjectsOfType<Pvz.LawnMower>();
                lines.Add($"mowers {mowers.Length}: " + string.Join(",", mowers.Select(m => $"{m.row}{(m.started ? "!" : "")}")));
                lines.Add($"pooled objects reused for another kind: {_reused}");
                _last = string.Join(" | ", lines);
                MpLog.I.Info(LogCat.STATE, "newpvz: " + _last);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "newpvz watch: " + ex.Message); }
        }

        static void Describe(List<string> lines, string label, Il2CppSystem.Collections.Generic.List<Pvz.GameEntity> list)
        {
            var parts = new List<string>();
            int n = list?.Count ?? 0;
            for (int i = 0; i < n; i++)
            {
                var e = list![i];
                if (e == null) continue;
                string kind = e.GetIl2CppType().Name + ":" + e.name;
                if (_seen.TryGetValue(e.Pointer, out var was) && was != kind) _reused++;
                _seen[e.Pointer] = kind;
                var at = e.transform.position;
                if (parts.Count < 12) parts.Add($"{kind} r{e.theRow}c{e.theColumn} ({at.x:0.0},{at.y:0.0}){(e.dying ? " dying" : "")}");
            }
            lines.Add($"{label} {n}: " + string.Join("; ", parts));
        }
    }
}

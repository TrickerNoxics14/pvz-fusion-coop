using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Test copies only (missing effects, 2026-12-10): every visible world renderer by its object's cleaned name, counted. The host's
    /// census against a friend's over the same moments shows what one copy draws and the other never does. UI canvases are left out.</summary>
    internal static class SceneCensus
    {
        static readonly Regex Clean = new Regex(@"\s*\(Clone\)|\s*\(\d+\)|\d+$", RegexOptions.Compiled);

        public static Dictionary<string, object?> Take()
        {
            var counts = new Dictionary<string, int>();
            int particles = 0;
            foreach (var r in Object.FindObjectsOfType<Renderer>())
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.GetComponentInParent<Canvas>() != null) continue;
                string kind = r is ParticleSystemRenderer ? "P:" : r is LineRenderer || r is TrailRenderer ? "L:" : r is SpriteRenderer ? "S:" : "R:";
                if (kind == "P:")
                {
                    var ps = r.GetComponent<ParticleSystem>();
                    if (ps == null || ps.particleCount == 0) continue;
                    particles += ps.particleCount;
                }
                else if (r is SpriteRenderer sr && (sr.sprite == null || sr.color.a < 0.02f)) continue;
                // name by the nearest named root under the scene: the effect's own prefab, not each bone of a zombie
                var t = r.transform;
                while (t.parent != null && t.parent.parent != null) t = t.parent;
                string key = kind + Clean.Replace(t.name, "").Trim();
                if (t != r.transform && kind != "S:") key += "/" + Clean.Replace(r.name, "").Trim();
                counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            var pm = Il2Cpp.ParticleManager.Instance;
            var pmState = pm == null ? null : new Dictionary<string, object?>
            {
                ["paused"] = pm.paused, ["closing"] = pm.closing, ["unscaledTime"] = pm.unscaledTime, ["board"] = pm.board != null,
                ["active"] = pm.active?.Count, ["ticking"] = pm.ticking?.Count, ["fixedTicking"] = pm.fixedTicking?.Count,
                ["enabled"] = pm.isActiveAndEnabled, ["managers"] = Object.FindObjectsOfType<Il2Cpp.ParticleManager>().Length,
            };
            return new Dictionary<string, object?> { ["counts"] = counts, ["particles"] = particles, ["pm"] = pmState,
                ["status"] = Il2Cpp.GameAPP.theGameStatus.ToString(), ["timeScale"] = Time.timeScale };
        }

        /// <summary>Every transform under each ZombieBoss (path from the boss, shown or not, world x and y), for comparing a
        /// host's boss with a friend's (level 77).</summary>
        public static List<Dictionary<string, object?>> BossTree()
        {
            var list = new List<Dictionary<string, object?>>();
            foreach (var b in Object.FindObjectsOfType<Il2Cpp.ZombieBoss>())
            {
                var parts = new Dictionary<string, object?>();
                void Walk(Transform t, string path, int depth)
                {
                    if (depth > 8 || parts.Count > 600) return;
                    for (int i = 0; i < t.childCount; i++)
                    {
                        var c = t.GetChild(i);
                        string p = path + "/" + c.name;
                        var w = c.position;
                        parts[p] = $"{(c.gameObject.activeSelf ? 1 : 0)} {w.x:0.00} {w.y:0.00}";
                        Walk(c, p, depth + 1);
                    }
                }
                Walk(b.transform, "", 0);
                list.Add(new Dictionary<string, object?> { ["type"] = b.theZombieType.ToString(), ["pos"] = b.transform.position.ToString(), ["parts"] = parts });
            }
            return list;
        }

        /// <summary>Up to 12 visible objects whose census root name starts with <paramref name="prefix"/>: their path, components (root and
        /// renderer), animator clip and time, and a Particle's own state.</summary>
        public static List<Dictionary<string, object?>> Detail(string prefix)
        {
            var list = new List<Dictionary<string, object?>>();
            var seen = new HashSet<System.IntPtr>();
            foreach (var r in Object.FindObjectsOfType<Renderer>())
            {
                if (list.Count >= 12) break;
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || r.GetComponentInParent<Canvas>() != null) continue;
                var t = r.transform;
                while (t.parent != null && t.parent.parent != null) t = t.parent;
                if (!Clean.Replace(t.name, "").Trim().StartsWith(prefix) || !seen.Add(t.gameObject.Pointer)) continue;
                static string Comps(GameObject g) { var s = new List<string>(); foreach (var c in g.GetComponents<Component>()) if (c != null) s.Add(c.GetIl2CppType().Name); return string.Join(",", s); }
                var d = new Dictionary<string, object?>
                {
                    ["name"] = t.name, ["parent"] = t.parent != null ? t.parent.name : null, ["pos"] = t.position.ToString(),
                    ["rootComps"] = Comps(t.gameObject), ["rendererObj"] = r.name, ["rendererComps"] = Comps(r.gameObject),
                };
                var an = t.GetComponentInChildren<Animator>();
                if (an != null)
                {
                    d["animEnabled"] = an.enabled; d["animSpeed"] = an.speed;
                    var st = an.GetCurrentAnimatorStateInfo(0);
                    d["animTime"] = st.normalizedTime; d["animLoop"] = st.loop;
                    var clips = an.GetCurrentAnimatorClipInfo(0);
                    d["clip"] = clips.Length > 0 && clips[0].clip != null ? clips[0].clip.name : null;
                }
                var p = t.GetComponentInChildren<Il2Cpp.Particle>();
                if (p != null)
                {
                    d["particle"] = p.GetIl2CppType().Name + " enabled=" + p.enabled;
                    d["pTimer"] = $"exist {p.existTimer:0.00} max {p.maxTimer:0.00} authored {p.authoredParticle} authoredMax {p.authoredMaxTimer:0.00} scriptedEnd {p.scriptedEnd} paused {p.paused}";
                    d["owner"] = p.Owner == null ? "none" : (p.Owner.Pointer == (Il2Cpp.ParticleManager.Instance?.Pointer ?? System.IntPtr.Zero) ? "Instance" : "other") + $" enabled={p.Owner?.isActiveAndEnabled}";
                    d["pLease"] = $"borrowed {p.IsBorrowed} auto {p.AutoRelease} gen {p.Generation} index {p.ActiveIndex} spawnFrame {p.spawnFrame} now {Time.frameCount} type {p.theParticleType}";
                    var ps = p.GetComponent<ParticleSystem>();
                    if (ps != null) d["ps"] = $"alive {ps.IsAlive(true)} playing {ps.isPlaying} count {ps.particleCount} loop {ps.main.loop} stopAction {ps.main.stopAction}";
                }
                list.Add(d);
            }
            return list;
        }
    }
}

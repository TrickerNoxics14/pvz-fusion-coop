using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Test-only: writes a plant's art as PNG files (the whole picture on a see-through background, and every
    /// sprite it is made of), so an artist can draw a fused version. Reads the game's own sprites; changes nothing. Main thread.</summary>
    static class ArtExport
    {
        public static object Run(int type, string folder)
        {
            var rm = GameAPP.resourcesManager ?? throw new BotError("no resources manager");
            var kind = (PlantType)type;
            Directory.CreateDirectory(folder);
            var parts = new List<object?>();
            if (rm.plantPrefabs == null || !rm.plantPrefabs.ContainsKey(kind)) throw new BotError("no prefab for " + kind);
            var prefab = rm.plantPrefabs[kind];
            int n = 0;
            foreach (var sr in prefab.GetComponentsInChildren<SpriteRenderer>(true))
            {
                var sp = sr.sprite;
                if (sp == null || sp.texture == null) continue;
                string file = $"{kind}_part{n++:00}_{Safe(sr.gameObject.name)}_{Safe(sp.name)}.png";
                try { Save(Slice(sp), Path.Combine(folder, file)); }
                catch (Exception ex) { parts.Add(new Dictionary<string, object?> { ["part"] = sr.gameObject.name, ["error"] = ex.Message }); continue; }
                var t = sr.transform;
                parts.Add(new Dictionary<string, object?>
                {
                    ["file"] = file, ["object"] = sr.gameObject.name, ["sprite"] = sp.name,
                    ["order"] = sr.sortingOrder, ["layer"] = SortingLayer.IDToName(sr.sortingLayerID),
                    ["localX"] = Math.Round(t.localPosition.x, 3), ["localY"] = Math.Round(t.localPosition.y, 3), ["scaleX"] = Math.Round(t.lossyScale.x, 3), ["scaleY"] = Math.Round(t.lossyScale.y, 3),
                    ["pixelsW"] = (int)sp.rect.width, ["pixelsH"] = (int)sp.rect.height, ["pixelsPerUnit"] = sp.pixelsPerUnit,
                });
            }
            string whole = "";
            try
            {
                var src = rm.plantPreviews != null && rm.plantPreviews.ContainsKey(kind) ? rm.plantPreviews[kind] : prefab;
                whole = $"{kind}_whole.png";
                RenderWhole(src, Path.Combine(folder, whole));
            }
            catch (Exception ex) { whole = "error: " + ex.Message; }
            File.WriteAllText(Path.Combine(folder, kind + "_parts.json"), System.Text.Json.JsonSerializer.Serialize(parts, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return new Dictionary<string, object?> { ["type"] = type, ["name"] = kind.ToString(), ["folder"] = folder, ["parts"] = n, ["whole"] = whole };
        }

        /// <summary>Every animation of a plant, frame by frame, as PNG files (folder/clip/frame_000.png), all drawn by one camera
        /// fitted to every frame so they line up. A copy of the plant with its scripts removed is posed by each clip at each
        /// moment (AnimationClip.SampleAnimation); the game's own plant is not touched.</summary>
        public static object Frames(int type, string folder, float fps)
        {
            var rm = GameAPP.resourcesManager ?? throw new BotError("no resources manager");
            var kind = (PlantType)type;
            if (rm.plantPrefabs == null || !rm.plantPrefabs.ContainsKey(kind)) throw new BotError("no prefab for " + kind);
            var hold = new GameObject("FusionMP_FrameHold"); hold.SetActive(false);
            var go = UnityEngine.Object.Instantiate(rm.plantPrefabs[kind], hold.transform);
            var clipsOut = new List<object?>();
            try
            {
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) UnityEngine.Object.DestroyImmediate(mb);
                foreach (var col in go.GetComponentsInChildren<Collider2D>(true)) col.enabled = false;
                var anim = go.GetComponentInChildren<Animator>(true);
                var clips = anim != null && anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.animationClips : null;
                if (clips == null || clips.Length == 0) throw new BotError("no animations on " + kind);
                var target = anim!.gameObject;
                anim.enabled = false;   // poses come from SampleAnimation only
                go.transform.SetParent(null, false);
                go.transform.position = new Vector3(5000f, 5000f, 0f);
                // One frame size for all: the bounds over every sampled pose of every clip.
                Bounds? all = null;
                var seen = new HashSet<string>();
                var plan = new List<(AnimationClip clip, int n)>();
                foreach (var clip in clips)
                {
                    if (clip == null || !seen.Add(clip.name)) continue;
                    int n = Math.Max(1, Math.Min(240, (int)Math.Round(clip.length * fps)));
                    plan.Add((clip, n));
                    for (int i = 0; i < n; i++)
                    {
                        clip.SampleAnimation(target, clip.length * i / n);
                        foreach (var r in go.GetComponentsInChildren<SpriteRenderer>(true))
                            if (r.sprite != null && r.enabled && r.gameObject.activeInHierarchy) { if (all == null) all = r.bounds; else { var b = all.Value; b.Encapsulate(r.bounds); all = b; } }
                    }
                }
                if (all == null) throw new BotError("nothing to draw");
                _box = all.Value;
                foreach (var (clip, n) in plan)
                {
                    string dir = Path.Combine(folder, Safe(clip.name));
                    Directory.CreateDirectory(dir);
                    for (int i = 0; i < n; i++)
                    {
                        clip.SampleAnimation(target, clip.length * i / n);
                        Shoot(all.Value, Path.Combine(dir, $"frame_{i:000}.png"), 512);
                    }
                    clipsOut.Add(new Dictionary<string, object?> { ["clip"] = clip.name, ["frames"] = n, ["seconds"] = Math.Round(clip.length, 3), ["loop"] = clip.isLooping });
                }
            }
            finally { UnityEngine.Object.Destroy(go); UnityEngine.Object.Destroy(hold); }
            // The picture's box in the plant's own units (its root's local space), so drawn art can be put back in place.
            var rs = rm.plantPrefabs[kind].transform.localScale;
            clipsOut.Add(new Dictionary<string, object?> { ["boxCentreX"] = Math.Round((_box.center.x - 5000f) / rs.x, 4), ["boxCentreY"] = Math.Round((_box.center.y - 5000f) / rs.y, 4), ["boxSide"] = Math.Round(2 * Math.Max(_box.extents.x, _box.extents.y) * 1.08f / rs.x, 4), ["rootScale"] = rs.x });
            return new Dictionary<string, object?> { ["type"] = type, ["name"] = kind.ToString(), ["fps"] = fps, ["clips"] = clipsOut };
        }

        static Bounds _box;

        /// <summary>One picture of whatever is inside the box, on a see-through background.</summary>
        static void Shoot(Bounds b, string path, int size)
        {
            var camGo = new GameObject("FusionMP_ArtCam");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.orthographicSize = Math.Max(b.extents.x, b.extents.y) * 1.08f;
            cam.transform.position = new Vector3(b.center.x, b.center.y, -50f);
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 200f;
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                t.Apply();
                Save(t, path);
            }
            finally { RenderTexture.active = prev; cam.targetTexture = null; RenderTexture.ReleaseTemporary(rt); UnityEngine.Object.Destroy(camGo); }
        }

        /// <summary>Every loaded sprite whose name contains one of the words (comma separated, any case): listed, and written as PNG when a folder is given.</summary>
        public static object Find(string words, string? folder, int max)
        {
            var ws = words.Split(',').Select(w => w.Trim().ToLowerInvariant()).Where(w => w.Length > 0).ToArray();
            var found = new List<object?>();
            var seen = new HashSet<string>();
            int saved = 0;
            foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (sp == null || sp.texture == null) continue;
                string lower = sp.name.ToLowerInvariant();
                if (!ws.Any(lower.Contains)) continue;
                string key = sp.name + "|" + (int)sp.rect.width + "x" + (int)sp.rect.height;
                if (!seen.Add(key)) continue;
                var row = new Dictionary<string, object?> { ["sprite"] = sp.name, ["w"] = (int)sp.rect.width, ["h"] = (int)sp.rect.height, ["texture"] = sp.texture.name };
                if (folder != null && saved < max)
                {
                    Directory.CreateDirectory(folder);
                    string file = Safe(sp.name) + "_" + (int)sp.rect.width + "x" + (int)sp.rect.height + ".png";
                    try { Save(Slice(sp), Path.Combine(folder, file)); row["file"] = file; saved++; }
                    catch (Exception ex) { row["error"] = ex.Message; }
                }
                found.Add(row);
            }
            return new Dictionary<string, object?> { ["found"] = found.Count, ["saved"] = saved, ["sprites"] = found.Take(300).ToList() };
        }

        static string Safe(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());

        /// <summary>The sprite's pixels, read back through a render texture (the game's textures are not readable).</summary>
        static Texture2D Slice(Sprite sp)
        {
            var tex = sp.texture;
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var r = sp.textureRect;
                var outTex = new Texture2D((int)r.width, (int)r.height, TextureFormat.RGBA32, false);
                outTex.ReadPixels(new Rect(r.x, r.y, r.width, r.height), 0, 0);
                outTex.Apply();
                return outTex;
            }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }

        static void Save(Texture2D t, string path)
        {
            var bytes = ImageConversion.EncodeToPNG(t);
            File.WriteAllBytes(path, bytes);
            UnityEngine.Object.Destroy(t);
        }

        /// <summary>The finished picture: a copy of the plant drawn by a camera of its own onto a see-through background.</summary>
        static void RenderWhole(GameObject source, string path)
        {
            var far = new Vector3(5000f, 5000f, 0f);
            var go = UnityEngine.Object.Instantiate(source);
            go.SetActive(true);
            go.transform.position = far;
            foreach (var col in go.GetComponentsInChildren<Collider2D>(true)) col.enabled = false;
            var rs = go.GetComponentsInChildren<SpriteRenderer>(true).Where(r => r.sprite != null).ToArray();
            if (rs.Length == 0) { UnityEngine.Object.Destroy(go); throw new BotError("nothing to draw"); }
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            var camGo = new GameObject("FusionMP_ArtCam");
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            float half = Math.Max(b.extents.x, b.extents.y) * 1.08f;
            cam.orthographicSize = half;
            cam.transform.position = new Vector3(b.center.x, b.center.y, -50f);
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 200f;
            const int size = 1024;
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var t = new Texture2D(size, size, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                t.Apply();
                Save(t, path);
            }
            finally
            {
                RenderTexture.active = prev;
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(camGo);
                UnityEngine.Object.Destroy(go);
            }
        }
    }
}

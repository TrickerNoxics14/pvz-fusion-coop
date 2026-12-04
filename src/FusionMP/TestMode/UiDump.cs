using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FusionMP.TestMode
{
    /// <summary>Dumps every GameObject of every loaded scene (plus DontDestroyOnLoad) to JSON. Main thread only.</summary>
    public static class UiDump
    {
        public static Dictionary<string, object?> Run(string path)
        {
            if (!Path.IsPathRooted(path)) throw new BotError("dump-ui path must be absolute");
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            _errors = 0;
            var nodes = new List<Dictionary<string, object?>>();
            var sceneNames = new List<string>();
            foreach (var (name, roots) in EnumerateScenes())
            {
                sceneNames.Add(name);
                foreach (var r in roots) Walk(r, null, name, nodes);
            }

            var doc = new Dictionary<string, object?> { ["scenes"] = sceneNames, ["nodeCount"] = nodes.Count, ["errors"] = _errors, ["nodes"] = nodes };
            File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return new Dictionary<string, object?> { ["path"] = path, ["nodes"] = nodes.Count, ["scenes"] = sceneNames, ["errors"] = _errors };
        }

        /// <summary>Loaded scenes plus the DontDestroyOnLoad pseudo-scene.</summary>
        internal static List<(string name, List<GameObject> roots)> EnumerateScenes()
        {
            var result = new List<(string, List<GameObject>)>();
            int n = SceneManager.sceneCount;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    var sc = SceneManager.GetSceneAt(i);
                    if (!sc.isLoaded) continue;
                    result.Add((sc.name, ToList(sc.GetRootGameObjects())));
                }
                catch (Exception ex) { Fail("scene " + i, "scene", ex); result.Add(("ERROR scene " + i + ": " + ex.Message, new List<GameObject>())); }
            }
            try
            {
                GameObject? tmp = null;
                try {
                tmp = new GameObject("FusionMP_ddol_probe");
                UnityEngine.Object.DontDestroyOnLoad(tmp);
                var roots = ToList(tmp.scene.GetRootGameObjects());
                roots.RemoveAll(g => g.Pointer == tmp.Pointer);
                result.Add(("DontDestroyOnLoad", roots));
                } finally { if (tmp != null) UnityEngine.Object.Destroy(tmp); }
            }
            catch (Exception ex) { Fail("DontDestroyOnLoad", "scene", ex); result.Add(("ERROR DontDestroyOnLoad: " + ex.Message, new List<GameObject>())); }
            return result;
        }

        static List<GameObject> ToList(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GameObject> arr)
        {
            var l = new List<GameObject>();
            if (arr == null) return l;
            for (int i = 0; i < arr.Length; i++) if (arr[i] != null) l.Add(arr[i]);
            return l;
        }

        static void Walk(GameObject go, string? parentPath, string scene, List<Dictionary<string, object?>> outNodes)
        {
            string path = HierarchyPath.Join(parentPath, go.name);
            outNodes.Add(Describe(go, path, scene));
            int count = 0;
            try { count = go.transform.childCount; } catch (Exception ex) { Fail(path, "childCount (subtree dropped)", ex); outNodes[outNodes.Count - 1]["error"] = "childCount (subtree dropped): " + ex.Message; }
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var c = go.transform.GetChild(i);
                    if (c != null) Walk(c.gameObject, path, scene, outNodes);
                }
                catch (Exception ex)
                {
                    Fail(path, "child " + i, ex);
                    outNodes.Add(new Dictionary<string, object?> { ["path"] = path + "/<child " + i + ">", ["scene"] = scene, ["error"] = ex.GetType().Name + ": " + ex.Message });
                }
            }
        }

        static Dictionary<string, object?> Describe(GameObject go, string path, string scene)
        {
            var d = new Dictionary<string, object?> { ["path"] = path, ["scene"] = scene };
            try
            {
                d["active"] = go.activeInHierarchy;
                d["layer"] = go.layer;
                var p = go.transform.position;
                d["pos"] = new[] { HierarchyPath.Round(p.x), HierarchyPath.Round(p.y), HierarchyPath.Round(p.z) };
            }
            catch (Exception ex) { Fail(path, "basic fields", ex); d["error"] = ex.GetType().Name + ": " + ex.Message; return d; }

            var comps = new List<string>();
            try
            {
                var arr = go.GetComponents<Component>();
                for (int i = 0; i < arr.Length; i++)
                {
                    try { var c = arr[i]; comps.Add(c == null ? "<missing>" : c.GetIl2CppType().Name); }
                    catch (Exception ex) { comps.Add("<?>"); Fail(path, "component name", ex); }
                }
            }
            catch (Exception ex) { Fail(path, "components", ex); d["error"] = "components: " + ex.Message; }
            d["components"] = comps;

            // Each probe is isolated so one failing component does not hide the others.
            double[]? size = null;
            string? sprite = null, text = null, font = null, sortingLayer = null; int? order = null;
            try
            {
                var rt = go.GetComponent<RectTransform>();
                if (rt != null) { var s = rt.rect; size = new[] { HierarchyPath.Round(s.width), HierarchyPath.Round(s.height) }; }
            }
            catch (Exception ex) { Err(d, "rect", ex); }
            try
            {
                var sr = go.GetComponent<SpriteRenderer>();
                if (sr != null)
                {
                    if (sr.sprite != null)
                    {
                        string tex = ""; try { tex = sr.sprite.texture != null ? sr.sprite.texture.name : ""; } catch (Exception ex) { Fail(path, "sprite texture", ex); }
                        sprite = sr.sprite.name + " | " + tex;
                    }
                    if (size == null) { var b = sr.bounds.size; size = new[] { HierarchyPath.Round(b.x), HierarchyPath.Round(b.y) }; }
                }
            }
            catch (Exception ex) { Err(d, "spriteRenderer", ex); }
            try
            {
                var img = go.GetComponent<UnityEngine.UI.Image>();
                if (img != null && img.sprite != null)
                {
                    string tex = ""; try { tex = img.sprite.texture != null ? img.sprite.texture.name : ""; } catch (Exception ex) { Fail(path, "image texture", ex); }
                    sprite = img.sprite.name + " | " + tex;
                }
            }
            catch (Exception ex) { Err(d, "image", ex); }
            try
            {
                var t = go.GetComponent<UnityEngine.UI.Text>();
                if (t != null) { text = t.text; if (t.font != null) font = t.font.name; }
            }
            catch (Exception ex) { Err(d, "text", ex); }
            try
            {
                var tmp = go.GetComponent<Il2CppTMPro.TMP_Text>();
                if (tmp != null) { text = tmp.text; if (tmp.font != null) font = tmp.font.name; }
            }
            catch (Exception ex) { Err(d, "tmp", ex); }
            try
            {
                var r = go.GetComponent<Renderer>();
                if (r != null) { sortingLayer = r.sortingLayerName; order = r.sortingOrder; }
                else
                {
                    var cv = go.GetComponent<Canvas>();
                    if (cv != null) { sortingLayer = cv.sortingLayerName; order = cv.sortingOrder; }
                }
            }
            catch (Exception ex) { Err(d, "sorting", ex); }

            d["size"] = size; d["sprite"] = sprite; d["text"] = text; d["font"] = font;
            d["sortingLayer"] = sortingLayer; d["order"] = order;
            return d;
        }

        static int _errors;
        static void Fail(string path, string what, Exception ex)
        {
            _errors++;
            if (_errors <= 20) MpLog.I.Warn(LogCat.ERROR, "dump-ui: " + what + " failed at " + path + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        static void Err(Dictionary<string, object?> d, string what, Exception ex)
        {
            string msg = what + ": " + ex.GetType().Name + ": " + ex.Message;
            Fail(d.TryGetValue("path", out var pp) ? pp as string ?? "?" : "?", what, ex);
            d["error"] = d.TryGetValue("error", out var o) && o is string s ? s + "; " + msg : msg;
        }
    }
}

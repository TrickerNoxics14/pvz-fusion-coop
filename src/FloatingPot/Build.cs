using CustomizeLib.MelonLoader;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FloatingPot
{
    /// <summary>
    /// The Floating Pot's prefab and preview, made from the game's own Flower Pot with the Lily Pad's body under it.
    /// Templates live under an inactive, never-destroyed root, so they never run; copies the game makes are active.
    /// </summary>
    static class Build
    {
        static GameObject? _root;
        static bool _filled;

        static Transform Root()
        {
            if (_root == null)
            {
                _root = new GameObject("FloatingPotTemplates");
                Object.DontDestroyOnLoad(_root);
                _root.SetActive(false);
            }
            return _root.transform;
        }

        /// <summary>Empty stand-ins CustomizeLib registers before the game's plants exist; replaced in <see cref="Fill"/>.</summary>
        public static (GameObject Prefab, GameObject Preview) Placeholders()
        {
            var prefab = new GameObject("FloatingPot_placeholder");
            prefab.transform.SetParent(Root(), false);
            var preview = new GameObject("FloatingPot_preview_placeholder");
            preview.transform.SetParent(Root(), false);
            preview.AddComponent<SpriteRenderer>();
            return (prefab, preview);
        }

        /// <summary>After GameAPP.LoadResources: the real prefab and preview, and the Flower Pot's health and recharge.</summary>
        public static void Fill()
        {
            if (_filled) return;
            var rm = GameAPP.resourcesManager;
            var type = FloatingPotMod.Type;
            var potPrefab = rm.plantPrefabs[PlantType.Pot];
            var lilyPrefab = rm.plantPrefabs[PlantType.LilyPad];

            var prefab = Object.Instantiate(potPrefab, Root());
            prefab.name = "FloatingPot";
            prefab.GetComponent<Plant>().thePlantType = type;
            if (!ApplyArt(prefab.transform))
                AddLily(prefab.transform, lilyPrefab.transform.Find("LilyBody"), lilyPrefab.transform.localScale.x);
            prefab.tag = "Plant";

            var preview = Object.Instantiate(rm.plantPreviews[PlantType.Pot], Root());
            preview.name = "FloatingPot_preview";
            var lilyPreview = rm.plantPreviews[PlantType.LilyPad];
            if (!ApplyArt(preview.transform))
                AddLily(preview.transform, lilyPreview.transform.Find("LilyBody") ?? lilyPreview.transform, lilyPreview.transform.localScale.x);
            preview.tag = "Preview";

            rm.plantPrefabs[type] = prefab;
            rm.plantPreviews[type] = preview;
            if (CustomCore.CustomPlants.TryGetValue(type, out var data))
            {
                data.Prefab = prefab; data.Preview = preview;
                CustomCore.CustomPlants[type] = data;
            }
            if (PlantDataManager.PlantData_Default.TryGetValue(type, out var mine) && PlantDataManager.PlantData_Default.TryGetValue(PlantType.Pot, out var pot))
            {
                mine.maxHealth = pot.maxHealth;
                mine.cd = pot.cd;
                mine.cost = FloatingPotMod.Cost;
            }
            _filled = true;
            FloatingPotMod.Log.Msg("Floating Pot look built (the owner's picture on the Flower Pot)");
        }

        /// <summary>The owner's animation (2026-12-09): the Flower Pot's own 2 s "idle" loop redrawn with water, 60 frames at
        /// 30 a second, packed 10 x 6 at 256 px in one embedded picture. Each frame is the square the frames were exported in.</summary>
        public static Sprite[]? Frames;
        const int FrameCount = 60, FrameCols = 10, FramePx = 256;
        public const float FramesPerSecond = 30f;

        /// <summary>That square in the Flower Pot plant's own units (export of 2026-12-09: the box around every idle pose,
        /// shadow included): centred at (0, 4.9923), 3.9375 wide, under a root of scale 0.33.</summary>
        const float BoxX = 0f, BoxY = 4.9923f, BoxSide = 3.9375f;

        static Sprite[]? LoadFrames()
        {
            if (Frames != null) return Frames;
            using var stream = typeof(Build).Assembly.GetManifestResourceStream("FloatingPot.Idle.png");
            if (stream == null) return null;
            var ms = new System.IO.MemoryStream(); stream.CopyTo(ms);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            if (!ImageConversion.LoadImage(tex, ms.ToArray()) || tex.width < FrameCols * FramePx) return null;
            int rows = (FrameCount + FrameCols - 1) / FrameCols;
            var list = new Sprite[FrameCount];
            for (int i = 0; i < FrameCount; i++)
            {
                // Rows run down the picture; a texture counts from the bottom.
                var r = new Rect((i % FrameCols) * FramePx, tex.height - (i / FrameCols + 1) * FramePx, FramePx, FramePx);
                list[i] = Sprite.Create(tex, r, new Vector2(0.5f, 0.5f), FramePx / BoxSide);   // one frame = the box, in the plant's units
                list[i].hideFlags = HideFlags.HideAndDontSave;
            }
            return Frames = list;
        }

        /// <summary>Where the box sits against the pot's pieces (centre and side, in pot widths from their bottom middle),
        /// measured on the plant; the preview, built differently, is placed by the same measure.</summary>
        static (float x, float y, float side)? _fit;

        /// <summary>The owner's animation in place of the Flower Pot's own pieces and shadow (the frames include the shadow),
        /// in the pieces' top drawing order, played by <see cref="PotFlipbook"/>. False when the frames or pieces are missing.</summary>
        static bool ApplyArt(Transform target)
        {
            var frames = LoadFrames();
            if (frames == null) { FloatingPotMod.Log.Warning("Floating Pot frames missing; Lily Pad look used"); return false; }
            var toTarget = target.worldToLocalMatrix;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            int order = int.MinValue, layer = 0;
            var hidden = new System.Collections.Generic.List<SpriteRenderer>();
            var all = target.GetComponentsInChildren<SpriteRenderer>(true);
            // The plant names its pieces Pot_top/Pot_bottom/Pot_leaf1/2; the preview does not: then every picture but the shadow.
            bool named = System.Linq.Enumerable.Any(all, r => r.sprite != null && r.gameObject.name.StartsWith("Pot_", System.StringComparison.Ordinal));
            foreach (var sr in all)
            {
                string n = sr.gameObject.name;
                if (sr.sprite == null) continue;
                if (named ? !n.StartsWith("Pot_", System.StringComparison.Ordinal) : n.IndexOf("shadow", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;   // the shadow stays
                var b = sr.sprite.bounds;
                var m = toTarget * sr.transform.localToWorldMatrix;
                foreach (var c in new[] { new Vector3(b.min.x, b.min.y), new Vector3(b.max.x, b.min.y), new Vector3(b.min.x, b.max.y), new Vector3(b.max.x, b.max.y) })
                {
                    var p = m.MultiplyPoint3x4(c);
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                }
                if (sr.sortingOrder > order) { order = sr.sortingOrder; layer = sr.sortingLayerID; }
                hidden.Add(sr);
            }
            if (hidden.Count == 0) { FloatingPotMod.Log.Warning("Floating Pot: no pot pieces under " + target.name + "; Lily Pad look used"); return false; }
            float w = maxX - minX, midX = (minX + maxX) / 2f;
            Vector3 pos; float scale;
            if (named)
            {
                // The plant: exactly where the frames were exported; remember how that sits against its pieces.
                pos = new Vector3(BoxX, BoxY, 0f); scale = 1f;
                if (w > 0.001f) _fit = ((BoxX - midX) / w, (BoxY - minY) / w, BoxSide / w);
            }
            else if (_fit is { } f && w > 0.001f)
            {
                pos = new Vector3(midX + f.x * w, minY + f.y * w, 0f); scale = f.side * w / BoxSide;
            }
            else { FloatingPotMod.Log.Warning("Floating Pot: " + target.name + " placed before the plant; Lily Pad look used"); return false; }
            foreach (var sr in all) if (sr.sprite != null) sr.enabled = false;   // the frames carry the shadow too
            var go = new GameObject("FloatingPot_art");
            go.transform.SetParent(target, false);
            go.transform.localPosition = pos;
            go.transform.localScale = new Vector3(scale, scale, 1f);
            var own = go.AddComponent<SpriteRenderer>();
            own.sprite = frames[0];
            own.sortingLayerID = layer;
            own.sortingOrder = order;
            go.AddComponent<PotFlipbook>();
            return true;
        }

        /// <summary>How far below the pot's base the lily's centre sits, in the pot's units (pot drawn at scale 0.33).</summary>
        const float LilyBelowBase = 0.6f;

        /// <summary>The lily pad body under the pot: a copy of the Lily Pad's own sprite at the Lily Pad's real size,
        /// centred under the pot's base, drawn below every pot layer.</summary>
        static void AddLily(Transform target, Transform? lilyBody, float lilyRootScale)
        {
            if (lilyBody == null) return;
            var lily = Object.Instantiate(lilyBody.gameObject, target);
            lily.name = "FloatingPot_lily";
            float rel = target.localScale.x != 0 ? lilyRootScale / target.localScale.x : 1f;
            lily.transform.localScale = new Vector3(rel, rel, 1f);
            var bottom = target.Find("Pot_bottom");
            lily.transform.localPosition = bottom != null
                ? new Vector3(bottom.localPosition.x, bottom.localPosition.y - LilyBelowBase, 0f)
                : lilyBody.localPosition;
            int lowest = int.MaxValue;
            foreach (var sr in target.GetComponentsInChildren<SpriteRenderer>(true))
                if (sr.gameObject != lily && sr.sortingOrder < lowest) lowest = sr.sortingOrder;
            var own = lily.GetComponent<SpriteRenderer>();
            if (own != null && lowest != int.MaxValue) own.sortingOrder = lowest - 1;
        }
    }
}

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
            AddLily(prefab.transform, lilyPrefab.transform.Find("LilyBody"), lilyPrefab.transform.localScale.x);
            prefab.tag = "Plant";

            var preview = Object.Instantiate(rm.plantPreviews[PlantType.Pot], Root());
            preview.name = "FloatingPot_preview";
            var lilyPreview = rm.plantPreviews[PlantType.LilyPad];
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
            FloatingPotMod.Log.Msg("Floating Pot look built from the Flower Pot and the Lily Pad");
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

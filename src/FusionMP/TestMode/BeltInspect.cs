using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.TestMode
{
    /// <summary>Test copies: how each belt card is drawn (graphics, alpha, culling, stencil material), to compare host and friend.</summary>
    internal static class BeltInspect
    {
        public static Dictionary<string, object?> Run()
        {
            var cm = UnityEngine.Object.FindObjectOfType<ConveyManager>();
            if (cm == null) throw new BotError("no belt");
            var cards = new List<object?>();
            for (int i = 0; i < cm.cardsOnBelt.Count; i++)
            {
                var c = cm.cardsOnBelt[i];
                if (c == null) continue;
                var rt = c.GetComponent<RectTransform>();
                var gs = new List<object?>();
                foreach (var g in c.GetComponentsInChildren<Graphic>(true))
                {
                    if (g == null) continue;
                    var mr = g.materialForRendering;
                    var cr = g.canvasRenderer;
                    var m = g as MaskableGraphic;
                    gs.Add(new Dictionary<string, object?>
                    {
                        ["name"] = g.gameObject.name,
                        ["type"] = g.GetIl2CppType().Name,
                        ["active"] = g.isActiveAndEnabled,
                        ["enabled"] = g.enabled,
                        ["colorA"] = Math.Round(g.color.a, 3),
                        ["crAlpha"] = cr != null ? Math.Round(cr.GetAlpha(), 3) : (double?)null,
                        ["cull"] = cr != null && cr.cull,
                        ["maskable"] = m != null && m.maskable,
                        ["mat"] = g.material != null ? g.material.name : null,
                        ["matRender"] = mr != null ? mr.name : null,
                        ["stencil"] = mr != null && mr.HasProperty("_Stencil") ? mr.GetFloat("_Stencil") : (float?)null,
                        ["stencilComp"] = mr != null && mr.HasProperty("_StencilComp") ? mr.GetFloat("_StencilComp") : (float?)null,
                        ["text"] = (g as Il2CppTMPro.TextMeshProUGUI)?.text,
                    });
                }
                var cg = c.GetComponentInParent<CanvasGroup>();
                cards.Add(new Dictionary<string, object?>
                {
                    ["i"] = i,
                    ["name"] = c.gameObject.name,
                    ["active"] = c.gameObject.activeInHierarchy,
                    ["x"] = rt != null ? Math.Round(rt.anchoredPosition.x, 3) : (double?)null,
                    ["scale"] = Math.Round(c.transform.localScale.x, 3),
                    ["sibling"] = c.transform.GetSiblingIndex(),
                    ["parent"] = c.transform.parent != null ? c.transform.parent.name : null,
                    ["plant"] = (int)c.thePlantType,
                    ["isPickUp"] = c.isPickUp,
                    ["usedTimes"] = c.usedTimes,
                    ["maxUsedTimes"] = c.maxUsedTimes,
                    ["groupAlpha"] = cg != null ? Math.Round(cg.alpha, 3) : (double?)null,
                    ["graphics"] = gs,
                });
            }
            var content = cm.transform.Find("Content");
            var mask = content != null ? content.GetComponent<Mask>() : null;
            return new Dictionary<string, object?>
            {
                ["cards"] = cards,
                ["maskEnabled"] = mask != null && mask.isActiveAndEnabled,
                ["maskShowsGraphic"] = mask != null && mask.showMaskGraphic,
            };
        }
    }
}

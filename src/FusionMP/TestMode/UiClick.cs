using System.Collections.Generic;
using FusionMP.Core.Ui;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Finds a GameObject by dump-ui path and clicks it. Main thread only.</summary>
    public static class UiClick
    {
        public static GameObject? Find(string path)
        {
            var parts = HierarchyPath.Split(path);
            if (parts.Count == 0) return null;
            foreach (var (_, roots) in UiDump.EnumerateScenes())
                foreach (var r in roots)
                {
                    var hit = Descend(r.transform, parts, 0);
                    if (hit != null) return hit.gameObject;
                }
            return null;
        }

        static Transform? Descend(Transform t, List<string> parts, int i)
        {
            if (t.gameObject.name != parts[i]) return null;
            if (i == parts.Count - 1) return t;
            for (int k = 0; k < t.childCount; k++)
            {
                var hit = Descend(t.GetChild(k), parts, i + 1);
                if (hit != null) return hit;
            }
            return null;
        }

        public static Dictionary<string, object?> Run(string path)
        {
            var go = Find(path) ?? throw new BotError("no object at " + path);
            var btn = go.GetComponent<UnityEngine.UI.Button>();
            var es = UnityEngine.EventSystems.EventSystem.current;
            bool hasCollider = go.GetComponent<Collider2D>() != null || go.GetComponent<Collider>() != null;
            var route = ClickRouting.Decide(btn != null, hasCollider, es != null);
            switch (route)
            {
                case ClickRoute.Button:
                    btn!.onClick.Invoke();
                    break;
                case ClickRoute.Mouse:
                    foreach (var m in new[] { "OnMouseEnter", "OnMouseDown", "OnMouseUp", "OnMouseUpAsButton", "OnMouseExit" })
                        go.SendMessage(m, SendMessageOptions.DontRequireReceiver);
                    break;
                case ClickRoute.EventSystem:
                {
                    var ev = new UnityEngine.EventSystems.PointerEventData(es);
                    bool handled = UnityEngine.EventSystems.ExecuteEvents.Execute(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                    if (!handled) throw new BotError("nothing handles a click on " + path);
                    break;
                }
                default:
                    throw new BotError("nothing handles a click on " + path);
            }
            return new Dictionary<string, object?> { ["path"] = path, ["method"] = ClickRouting.Name(route) };
        }
    }
}

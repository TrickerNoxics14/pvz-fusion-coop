using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Ui;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Bot reads of the card screen (owner 2026-12-09: cards overlapping in the library, the waiting line over the buttons):
    /// shown cards per library page, and the screen rects of FusionMP's waiting line, its teammate rows and the right-side
    /// buttons, with any overlap between them. Also shows a library tab or turns its page through the game's own buttons.
    /// Main thread only.
    /// </summary>
    internal static class ChooserProbe
    {
        const string Ui = "CanvasUp/InGameUI(Clone)/";

        /// <summary>Screen pixels (x, y from the bottom-left, w, h) of a RectTransform, through its canvas's camera.</summary>
        static Box? Screen(RectTransform rt)
        {
            var r = rt.rect;
            if (r.width <= 0f || r.height <= 0f) return null;
            var canvas = rt.GetComponentInParent<Canvas>();
            var root = canvas != null ? canvas.rootCanvas : null;
            Camera? cam = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : (root.worldCamera != null ? root.worldCamera : Camera.main);
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var c in new[] { new Vector3(r.xMin, r.yMin), new Vector3(r.xMin, r.yMax), new Vector3(r.xMax, r.yMin), new Vector3(r.xMax, r.yMax) })
            {
                var w = rt.TransformPoint(c);
                var s = cam != null ? cam.WorldToScreenPoint(w) : w;
                x0 = Math.Min(x0, s.x); y0 = Math.Min(y0, s.y); x1 = Math.Max(x1, s.x); y1 = Math.Max(y1, s.y);
            }
            return new Box((x0 + x1) / 2, (y0 + y1) / 2, x1 - x0, y1 - y0);
        }

        static object? Rect(Box? b) => b == null ? null : new Dictionary<string, object?>
        {
            ["x"] = Math.Round(b.Value.Left, 1), ["y"] = Math.Round(b.Value.Bottom, 1), ["w"] = Math.Round(b.Value.W, 1), ["h"] = Math.Round(b.Value.H, 1),
        };

        public static Dictionary<string, object?> Read()
        {
            var d = new Dictionary<string, object?> { ["perPage"] = LibraryPages.PerPage, ["gameStatus"] = Il2Cpp.GameAPP.theGameStatus.ToString() };

            // Library pages.
            var lib = Il2Cpp.SeedLibrary.Instance;
            Transform? root = lib != null ? lib.cardPagesContainer : null;
            var containers = new List<object?>();
            int most = 0;
            if (root != null)
                foreach (var (name, container, pages) in FusionMP.Compat.CardPages.Read(root))
                {
                    if (container == null) { containers.Add(new Dictionary<string, object?> { ["name"] = name, ["present"] = false }); continue; }
                    var list = new List<object?>();
                    for (int p = 0; p < pages.Count; p++)
                    {
                        int shown = LibraryPages.Shown(pages[p]);
                        most = Math.Max(most, shown);
                        var page = container.GetChild(p);
                        // Shown cards of a plant the game defines: on the 二创植物 tab these are stray Unique Plants copies.
                        int gamePlants = 0;
                        for (int k = 0; k < page.childCount; k++)
                        {
                            var slot = page.GetChild(k);
                            var cu = slot.gameObject.activeSelf ? slot.GetComponentInChildren<Il2Cpp.CardUI>(true) : null;
                            if (cu != null && Enum.IsDefined(typeof(Il2Cpp.PlantType), cu.thePlantType)) gamePlants++;
                            else if (slot.gameObject.activeSelf && name == "CustomCards" && !LibraryPages.IsCustomSlotName(slot.name)) gamePlants++;
                        }
                        list.Add(new Dictionary<string, object?>
                        {
                            ["index"] = p, ["name"] = page.name, ["active"] = page.gameObject.activeSelf, ["children"] = pages[p].Count,
                            ["shown"] = shown, ["cards"] = pages[p].Count(c => c == PageCell.Card), ["gamePlants"] = gamePlants,
                        });
                    }
                    containers.Add(new Dictionary<string, object?> { ["name"] = name, ["present"] = true, ["active"] = container.gameObject.activeInHierarchy, ["pages"] = list });
                }
            d["libraryFound"] = root != null;
            d["containers"] = containers;
            d["mostOnAPage"] = most;
            d["pagesReport"] = FusionMP.Compat.CardPages.Report.ToList();

            // FusionMP's waiting line and teammate rows, the game's (and CustomizeLib's) buttons.
            var wr = FusionMP.Level.LevelUi.WaitingRect;
            Box? wait = wr != null && wr.gameObject.activeInHierarchy ? Screen(wr) : null;
            d["waiting"] = new Dictionary<string, object?> { ["text"] = FusionMP.Level.LevelUi.WaitingText, ["rect"] = Rect(wait) };
            var rowParts = new List<(string, Box)>();
            var rows = FusionMP.Level.LevelUi.RowsRect;
            if (rows != null)
                for (int i = 0; i < rows.childCount; i++)
                {
                    var c = rows.GetChild(i).GetComponent<RectTransform>();
                    var b = c != null && c.gameObject.activeInHierarchy ? Screen(c) : null;
                    if (b != null) rowParts.Add((c!.name, b.Value));
                }
            d["rows"] = rowParts.Select(r => (object?)new Dictionary<string, object?> { ["name"] = r.Item1, ["rect"] = Rect(r.Item2) }).ToList();
            var buttons = new List<(string Path, string? Text, Box Rect)>();
            foreach (var (path, rt) in FusionMP.Level.LevelUi.Buttons())
            {
                var b = Screen(rt);
                if (b == null) continue;
                string? text = rt.GetComponentInChildren<Il2CppTMPro.TMP_Text>(false)?.text;
                buttons.Add((path, text, b.Value));
            }
            d["buttons"] = buttons.Select(b => (object?)new Dictionary<string, object?> { ["path"] = b.Path, ["text"] = b.Text, ["rect"] = Rect(b.Rect) }).ToList();
            var overlaps = new List<string>();
            foreach (var b in buttons)
            {
                if (wait != null && wait.Value.Overlaps(b.Rect)) overlaps.Add("waiting line x " + b.Path);
                foreach (var (name, r) in rowParts) if (r.Overlaps(b.Rect)) overlaps.Add(name + " x " + b.Path);
            }
            d["overlaps"] = overlaps;
            return d;
        }

        public static Dictionary<string, object?> Tab(string? tab, string? page)
        {
            var ui = Il2Cpp.InGameUI.Instance ?? throw new BotError("no level UI");
            switch (tab)
            {
                case null: break;
                case "normal": UiClick.Run(Ui + "Bottom/SeedLibrary/ShowCardLayout/NormalCards"); break;
                case "color": UiClick.Run(Ui + "Bottom/SeedLibrary/ShowCardLayout/ColorCards"); break;
                case "custom":
                {
                    // CustomizeLib's button reads the raw mouse in its own Update; its handler is OpenPlantsCard.
                    var b = ui.transform.Find("Bottom/SeedLibrary/ShowCardLayout/SelectCustom") ?? throw new BotError("no 二创植物 button (CustomizeLib not loaded)");
                    b.gameObject.SendMessage("OpenPlantsCard", SendMessageOptions.RequireReceiver);
                    break;
                }
                default: throw new BotError("tab is normal, color or custom");
            }
            switch (page)
            {
                case null: break;
                case "next": UiClick.Run(Ui + "Bottom/SeedLibrary/Grid/NextPage"); break;
                case "last": UiClick.Run(Ui + "Bottom/SeedLibrary/Grid/LastPage"); break;
                default: throw new BotError("page is next or last");
            }
            // What shows now: the active container and its active page.
            var lib = Il2Cpp.SeedLibrary.Instance;
            Transform? root = lib != null ? lib.cardPagesContainer : null;
            string? shown = null; int shownPage = -1;
            if (root != null)
                for (int i = 0; i < root.childCount && shown == null; i++)
                {
                    var c = root.GetChild(i);
                    if (!c.gameObject.activeSelf) continue;
                    shown = c.name;
                    for (int p = 0; p < c.childCount; p++) if (c.GetChild(p).gameObject.activeSelf) { shownPage = p; break; }
                }
            return new Dictionary<string, object?> { ["tab"] = tab, ["page"] = page, ["shown"] = shown, ["shownPage"] = shownPage };
        }
    }
}

using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;

namespace FusionMP.Compat
{
    /// <summary>
    /// Owner 2026-12-09 (asked for this workaround): on CustomizeLib's 二创植物 page two prices show on top of each other when
    /// the game prices a plant differently from its default and greys the card (Adventure 1: "150" under "225"). Twice a
    /// second on the card screen, each slot's background price (PacketBg/Cost) is given the price of the card drawn on top
    /// (its last shown CardUI child, whose Cost the game sets). Only that page, found by name: nothing on the game's own pages,
    /// no price the game charges and no card state is touched. Without CustomizeLib the page is not there and nothing runs.
    /// Solo and multiplayer alike. Any failure only stops this pass. Review 2026-12-09: cards in sibling order, not the
    /// order the game lists them; the page walked directly instead of every card in the scene.
    /// </summary>
    internal static class CustomCardPrices
    {
        const float Every = 0.5f;
        const string PagePath = "Bottom/SeedLibrary/Grid/CardPagesContainer/" + CustomCardPrice.CustomPage;
        static float _next;
        static int _fixed;
        static bool _failed;

        public static void Frame()
        {
            if (_failed || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Every;
            if (GameAPP.theGameStatus != GameStatus.Selecting) { _fixed = 0; return; }
            var ui = InGameUI.Instance;
            var page = ui != null ? ui.transform.Find(PagePath) : null;
            if (page == null || !page.gameObject.activeInHierarchy) return;
            try { Pass(page); }
            catch (Exception ex) { _failed = true; MpLog.I.Warn(LogCat.STATE, "custom card prices: stopped: " + ex.Message); }
        }

        static void Pass(Transform page)
        {
            var cards = new List<(string? Text, bool Shown)>(4);
            for (int g = 0; g < page.childCount; g++)
            {
                var grid = page.GetChild(g);
                for (int s = 0; s < grid.childCount; s++)
                {
                    var slot = grid.GetChild(s);
                    var bgCost = slot.Find("PacketBg")?.Find("Cost")?.GetComponent<TextMeshProUGUI>();
                    if (bgCost == null) continue;
                    cards.Clear();
                    for (int c = 0; c < slot.childCount; c++)
                    {
                        var child = slot.GetChild(c);
                        if (child.GetComponent<CardUI>() == null) continue;
                        cards.Add((child.Find("Cost")?.GetComponent<TextMeshProUGUI>()?.text, child.gameObject.activeSelf));
                    }
                    string? want = CustomCardPrice.NewBackground(bgCost.text, cards);
                    if (want == null) continue;
                    bgCost.text = want;
                    if (_fixed++ == 0) MpLog.I.Debug(LogCat.STATE, $"custom card prices: background of {slot.name} set to {want} (CustomizeLib card)");
                }
            }
        }
    }
}

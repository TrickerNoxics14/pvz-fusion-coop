using System;
using System.Collections.Generic;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Events;

namespace FusionMP.Compat
{
    /// <summary>
    /// Owner 2026-12-09: on the card screen the 二创植物 (custom plants) cards lie on top of each other.
    /// CustomizeLib (SelectCustomPlants.OpenPlantsCard) builds that tab as CardPagesContainer/CustomCards and makes its
    /// pages 2, 3 ... by copying page 1, so every page is switched on at once and they draw over each other. The tab has no
    /// paging of its own either: the game's Previous / Next stay bound to the tab shown before, and CustomizeLib hides the
    /// whole tab on any button click (HideCustomPlantCards), so the later pages cannot be reached.
    /// Here, on every card screen (solo too, owner 2026-12-09 "Yes, solo too"), after CustomizeLib opens the tab: one page stays shown (Core LibraryPages), and
    /// Previous / Next are bound to the game's own Page component on the tab, the same way the game's SeedLibrary.ShowCards
    /// binds them for its own tabs; a Previous / Next click on this tab keeps the tab shown. Choosing another tab goes
    /// through the game's ShowCards, which binds the buttons to that tab again. Without CustomizeLib nothing is hooked.
    /// The same page copy also carries along CustomizeLib's copied Unique Plants cards, which it destroys only at the end of
    /// that frame: page 2 starts with 19 of them (live dump 2026-12-09). Shown slots whose plant the game itself defines are
    /// switched off (not destroyed) on this tab, by CustomizeLib's own test for a custom plant (SelectCustomPlants.GetPlants).
    /// </summary>
    internal static class CustomTabPages
    {
        static bool _pagingClick;      // a Previous / Next click on the custom tab is running
        static bool _loggedOpen;
        static System.Reflection.FieldInfo? _customPage;   // CustomizeLib's SelectCustomPlants.CustomPage: the tab it shows

        public static void Apply(HarmonyLib.Harmony h)
        {
            try
            {
                var type = CustomizeLibTypes.Find("CustomizeLib.MelonLoader.SelectCustomPlants");
                var open = type != null ? AccessTools.Method(type, "OpenPlantsCard") : null;
                if (open == null) return;   // no CustomizeLib here
                _customPage = AccessTools.Field(type, "CustomPage");
                h.Patch(open, postfix: new HarmonyMethod(typeof(CustomTabPages), nameof(Opened)));
                var click = AccessTools.Method(typeof(UIButton), "OnMouseUpAsButton");
                // Last: after CustomizeLib's own postfix that hides the tab on every click.
                h.Patch(click, prefix: new HarmonyMethod(typeof(CustomTabPages), nameof(ClickPre)),
                    postfix: new HarmonyMethod(typeof(CustomTabPages), nameof(ClickPost)) { priority = Priority.Last });
                MpLog.I.Info(LogCat.PATCH, "custom plants tab paging applied");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "custom plants tab paging not applied: " + ex.Message); }
        }

        static bool CardScreen() => GameAPP.theGameStatus == GameStatus.Selecting;

        /// <summary>The custom plants tab while it is the one shown, else null.</summary>
        static Transform? ShownTab(SeedLibrary lib)
        {
            var tab = Tab(lib);
            return tab != null && tab.gameObject.activeSelf ? tab : null;
        }

        /// <summary>The tab CustomizeLib made (its own CustomPage field), else the first one by name.</summary>
        static Transform? Tab(SeedLibrary lib)
        {
            if (_customPage?.GetValue(null) is GameObject go && go != null) return go.transform;
            var root = (Transform?)lib.cardPagesContainer;
            return root != null ? root.Find(CustomCardPrice.CustomPage) : null;
        }

        static void Opened()
        {
            try
            {
                if (!CardScreen()) return;
                var lib = SeedLibrary.Instance;
                var tab = lib != null ? ShownTab(lib) : null;
                if (lib == null || tab == null) return;
                int strays = 0;
                for (int p = 0; p < tab.childCount; p++)
                {
                    var pg = tab.GetChild(p);
                    var custom = new List<bool>(pg.childCount);
                    for (int k = 0; k < pg.childCount; k++)
                    {
                        var slot = pg.GetChild(k);
                        var cu = slot.gameObject.activeSelf ? slot.GetComponentInChildren<CardUI>(true) : null;
                        // A stray: not named by a custom plant number (CustomizeLib's naming), or a plant the game defines.
                        custom.Add(!slot.gameObject.activeSelf
                            || (LibraryPages.IsCustomSlotName(slot.name) && (cu == null || !Enum.IsDefined(typeof(PlantType), cu.thePlantType))));
                    }
                    foreach (int k in LibraryPages.StraySlots(custom)) { pg.GetChild(k).gameObject.SetActive(false); strays++; }
                }
                var on = new List<bool>();
                for (int i = 0; i < tab.childCount; i++) on.Add(tab.GetChild(i).gameObject.activeSelf);
                var hide = LibraryPages.PagesToHide(on);
                foreach (int i in hide) tab.GetChild(i).gameObject.SetActive(false);
                int keep = LibraryPages.OnePageShown(on);
                if (keep >= 0 && !on[keep]) tab.GetChild(keep).gameObject.SetActive(true);

                // The game's own paging, bound as SeedLibrary.ShowCards binds it for the game's tabs.
                var page = tab.GetComponent<Page>() ?? tab.gameObject.AddComponent<Page>();
                lib.page = page;
                Bind(lib.lastPage, () => { if (page != null) page.LastPage(); });
                Bind(lib.nextPage, () => { if (page != null) page.NextPage(); });
                if (!_loggedOpen || hide.Count > 0 || strays > 0)
                {
                    _loggedOpen = true;
                    MpLog.I.Info(LogCat.LEVEL, $"custom plants tab: {tab.childCount} pages, showing page {keep + 1}, hid {hide.Count} pages and {strays} stray Unique Plants copies; Previous / Next page through it");
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "custom plants tab paging failed: " + ex); }
        }

        static void Bind(UIButton? button, Action act)
        {
            var ev = button != null ? button.clickEvent : null;
            if (ev == null) return;
            ev.RemoveAllListeners();
            ev.AddListener((UnityAction)act);
        }

        static void ClickPre(UIButton __instance)
        {
            _pagingClick = false;
            try
            {
                if (!CardScreen()) return;
                var lib = SeedLibrary.Instance;
                if (lib == null || ShownTab(lib) == null) return;
                _pagingClick = __instance == lib.lastPage || __instance == lib.nextPage;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "custom plants tab click check failed: " + ex.Message); }
        }

        static void ClickPost()
        {
            if (!_pagingClick) return;
            _pagingClick = false;
            try
            {
                // CustomizeLib hid the tab after the page change; a page change keeps it shown.
                var lib = SeedLibrary.Instance;
                var tab = lib != null ? Tab(lib) : null;
                if (tab != null && !tab.gameObject.activeSelf) tab.gameObject.SetActive(true);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "custom plants tab could not stay shown: " + ex.Message); }
        }
    }
}

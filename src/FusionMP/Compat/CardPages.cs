using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Ui;
using Il2Cpp;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Compat
{
    /// <summary>
    /// Owner 2026-12-09: on the co-op card screen plant cards overlap in the library. A page is the game's 9x6 grid of 54,
    /// and the game starts a new page every 54 cards; CustomizeLib adds the other mods' normal cards to the first Basic page
    /// without that check, and PvZ_Fusion+ moves them back only in some levels (not in its limited-challenge selections, nor
    /// when it does not recognise the Snowfield row). The cards past 54 then spill out of the grid over the others.
    /// Twice a second on the card screen, once the pages have stopped changing (the game builds them over several frames and
    /// Fusion+ repairs them in its ShowCards postfix), each page of CardPagesContainer/{NormalCards, ColorCards, CustomCards}
    /// with more than 54 shown slots has its last slots moved to the next pages with room, or to new pages made by the game's
    /// own SeedLibrary.LateCreateCardPage, so the game's Previous / Next show them (Core LibraryPages decides which go where).
    /// A page of 54 or fewer is never rearranged. Co-op card screens only (host and guest): solo play is left as the game and
    /// the other mods make it. Anything unexpected (a page whose extra places are not cards, the game making no new page) is
    /// logged once and the page is left as it is. Any failure only stops this pass.
    /// </summary>
    internal static class CardPages
    {
        const float Every = 0.5f;
        static float _next;
        static string _lastSig = "";
        static bool _failed, _counted;
        static readonly HashSet<string> _warned = new HashSet<string>();

        /// <summary>What the pass did on this card screen, for the bot (moves made, or why not).</summary>
        public static readonly List<string> Report = new List<string>();

        internal static bool CoopCardScreen() =>
            (Net.Host?.Level != null && !Net.Host.LevelStarted) || FusionMP.Level.JoinDriver.InCardPick;

        public static void Frame()
        {
            if (_failed || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Every;
            if (GameAPP.theGameStatus != GameStatus.Selecting || !CoopCardScreen()) { Reset(); return; }
            var lib = SeedLibrary.Instance;
            var root = lib != null ? (Transform?)lib.cardPagesContainer : null;
            if (lib == null || root == null) { WarnOnce("no-container", "card pages: the seed library or its CardPagesContainer is not there; pages left as they are"); return; }
            try { Pass(lib, root); }
            catch (Exception ex) { _failed = true; MpLog.I.Warn(LogCat.LEVEL, "card pages: stopped: " + ex); }
        }

        static void Reset()
        {
            if (_lastSig.Length == 0 && !_counted && _warned.Count == 0 && Report.Count == 0) return;
            _lastSig = ""; _counted = false; _warned.Clear(); Report.Clear();
        }

        static void WarnOnce(string key, string text)
        {
            if (_warned.Add(key)) MpLog.I.Warn(LogCat.LEVEL, text);
        }

        /// <summary>Each container's pages, each page's direct children as cells. Null containers are not there.</summary>
        public static List<(string Name, Transform? Container, List<List<PageCell>> Pages)> Read(Transform root)
        {
            var all = new List<(string, Transform?, List<List<PageCell>>)>();
            foreach (var name in LibraryPages.Containers)
            {
                var container = root.Find(name);
                var pages = new List<List<PageCell>>();
                if (container != null)
                    for (int p = 0; p < container.childCount; p++)
                    {
                        var page = container.GetChild(p);
                        var cells = new List<PageCell>(page.childCount);
                        for (int c = 0; c < page.childCount; c++)
                        {
                            var slot = page.GetChild(c);
                            cells.Add(!slot.gameObject.activeSelf ? PageCell.Hidden
                                : slot.GetComponentInChildren<CardUI>(true) != null ? PageCell.Card : PageCell.Other);
                        }
                        pages.Add(cells);
                    }
                all.Add((name, container, pages));
            }
            return all;
        }

        static string Counts(IEnumerable<int> counts) => string.Join(",", counts);

        static void Pass(SeedLibrary lib, Transform root)
        {
            var all = Read(root);
            if (all[0].Container == null) { WarnOnce("no-normal", "card pages: CardPagesContainer has no NormalCards; pages left as they are"); return; }
            string sig = string.Join(" ", all.Select(a => a.Name + ":" + string.Join(",", a.Pages.Select(p => p.Count + "/" + LibraryPages.Shown(p)))));
            if (sig != _lastSig) { _lastSig = sig; return; }   // still changing: wait until it holds for one more pass

            if (!_counted)
            {
                _counted = true;
                MpLog.I.Info(LogCat.LEVEL, "card pages: shown cards per page: " + string.Join("; ", all.Where(a => a.Container != null)
                    .Select(a => a.Name + " " + Counts(a.Pages.Select(LibraryPages.Shown)))));
            }

            bool moved = false;
            foreach (var (name, container, pages) in all)
            {
                if (container == null || pages.Count == 0) continue;
                var plan = LibraryPages.Spread(pages);
                if (plan.Problem != null) { WarnOnce("problem-" + name + plan.Problem, $"card pages: {name}: {plan.Problem}; left as it is"); continue; }
                if (plan.Moves.Count == 0) continue;
                moved |= Apply(lib, name, container, plan);
            }
            if (moved) _lastSig = string.Join(" ", Read(root).Select(a => a.Name + ":" + string.Join(",", a.Pages.Select(p => p.Count + "/" + LibraryPages.Shown(p)))));
        }

        static bool Apply(SeedLibrary lib, string name, Transform container, PagePlan plan)
        {
            var pages = new List<Transform>();
            for (int p = 0; p < container.childCount; p++) pages.Add(container.GetChild(p));
            // The slots to move, taken before anything moves (the plan's sibling indices are the pages as read).
            var slots = plan.Moves.Select(m => pages[m.FromPage].GetChild(m.Child)).ToList();
            var touched = new HashSet<int>();
            int done = 0;
            for (int i = 0; i < plan.Moves.Count; i++)
            {
                var m = plan.Moves[i];
                while (pages.Count <= m.ToPage)
                {
                    // The game's own call: a new page (hidden, at the first page's place) once the last page holds 54.
                    var made = lib.LateCreateCardPage(name);
                    if (made == null || made.parent != container || pages.Any(p => p.Pointer == made.Pointer))
                    {
                        string why = made == null ? "made no page" : made.parent != container ? "made a page elsewhere" : "gave back a page that is there";
                        MpLog.I.Warn(LogCat.LEVEL, $"card pages: {name}: the game's LateCreateCardPage {why}; stopped after {done} of {plan.Moves.Count} cards");
                        Report.Add($"{name}: stopped after {done} of {plan.Moves.Count} ({why})");
                        Rebuild(pages, touched);
                        return done > 0;
                    }
                    if (made.childCount != 0) MpLog.I.Warn(LogCat.LEVEL, $"card pages: {name}: the new page came with {made.childCount} children");
                    pages.Add(made);
                }
                slots[i].SetParent(pages[m.ToPage], false);
                slots[i].SetAsLastSibling();
                touched.Add(m.FromPage); touched.Add(m.ToPage);
                done++;
            }
            Rebuild(pages, touched);
            string line = $"{name}: moved {done} cards past {LibraryPages.PerPage} on to later pages ({plan.NewPages} new); shown per page {Counts(plan.Before)} -> {Counts(plan.After)}";
            MpLog.I.Info(LogCat.LEVEL, "card pages: " + line);
            Report.Add(line);
            return true;
        }

        static void Rebuild(List<Transform> pages, HashSet<int> touched)
        {
            foreach (int p in touched)
            {
                var rt = p < pages.Count ? pages[p].GetComponent<RectTransform>() : null;
                if (rt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
            }
        }
    }
}

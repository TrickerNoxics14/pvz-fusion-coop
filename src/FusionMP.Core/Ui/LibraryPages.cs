using System.Collections.Generic;

namespace FusionMP.Core.Ui
{
    /// <summary>One direct child of a library page: a card slot, something else, or hidden (a hidden child takes no grid cell).</summary>
    public enum PageCell { Card, Other, Hidden }

    /// <summary>Move the page's child at sibling index <see cref="Child"/> to the end of page <see cref="ToPage"/>.
    /// A page index at or past the page count is a new page, made by the game's own SeedLibrary.LateCreateCardPage.</summary>
    public readonly record struct PageMove(int FromPage, int Child, int ToPage);

    public sealed class PagePlan
    {
        public List<PageMove> Moves { get; } = new List<PageMove>();
        public int NewPages { get; set; }
        /// <summary>Why nothing is moved, when the page does not look like the game's (then <see cref="Moves"/> is empty).</summary>
        public string? Problem { get; set; }
        /// <summary>Shown cells per page before and after, new pages included in <see cref="After"/>.</summary>
        public List<int> Before { get; } = new List<int>();
        public List<int> After { get; } = new List<int>();
    }

    /// <summary>
    /// Owner 2026-12-09: plant cards overlap on the card screen's library pages. A page is the game's 9x6 grid of 54 places,
    /// and the game itself starts a new page every 54 cards (SeedLibrary.CreateNewTypeofCards, LateCreateCardPage).
    /// CustomizeLib adds the other mods' normal cards to the first Basic page with no such check, and PvZ_Fusion+ moves them
    /// back under 54 only in some levels; the cards past 54 spill out of the grid over the others. This decides which
    /// cards go where so every page again holds at most 54: a full page's extra cards (its last ones, in order) go to the
    /// end of the following pages that have room, then to new pages, which the game's Previous / Next show in turn.
    /// A page with 54 or fewer is never rearranged; it can only be given cards at its end.
    /// </summary>
    public static class LibraryPages
    {
        /// <summary>The game's page size (9 columns, 6 rows; the 54 in its native page builder).</summary>
        public const int PerPage = 54;

        /// <summary>The page containers under the library's CardPagesContainer: the game's two, then CustomizeLib's 二创植物.</summary>
        public static readonly string[] Containers = { "NormalCards", "ColorCards", CustomCardPrice.CustomPage };

        /// <summary>A library tab shows one page at a time (the game's Page component switches between them). Which page
        /// to keep shown: the first one that is on, or the first page when none is; -1 with no pages. CustomizeLib's
        /// 二创植物 tab copies its first page for the others, so they are all on at once and draw over each other.</summary>
        public static int OnePageShown(IReadOnlyList<bool> on)
        {
            if (on.Count == 0) return -1;
            for (int i = 0; i < on.Count; i++) if (on[i]) return i;
            return 0;
        }

        /// <summary>On CustomizeLib's 二创植物 tab: the slots that are not custom plants (<paramref name="customPlant"/> false:
        /// the game defines that PlantType). They are copies of the Unique Plants cards its page copy carries along.</summary>
        public static List<int> StraySlots(IReadOnlyList<bool> customPlant)
        {
            var hide = new List<int>();
            for (int i = 0; i < customPlant.Count; i++) if (!customPlant[i]) hide.Add(i);
            return hide;
        }

        /// <summary>CustomizeLib names each 二创植物 card slot by its plant: the PlantType written out, which for a custom plant
        /// (a number the game does not define) is the number itself. Anything else on that tab is a stray.</summary>
        public static bool IsCustomSlotName(string name) => int.TryParse(name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _);

        /// <summary>The pages that are on but must not be: every one but <see cref="OnePageShown"/>.</summary>
        public static List<int> PagesToHide(IReadOnlyList<bool> on)
        {
            var hide = new List<int>();
            int keep = OnePageShown(on);
            for (int i = 0; i < on.Count; i++) if (on[i] && i != keep) hide.Add(i);
            return hide;
        }

        public static int Shown(IReadOnlyList<PageCell> page)
        {
            int n = 0;
            foreach (var c in page) if (c != PageCell.Hidden) n++;
            return n;
        }

        public static PagePlan Spread(IReadOnlyList<IReadOnlyList<PageCell>> pages)
        {
            var plan = new PagePlan();
            var counts = new List<int>();
            foreach (var page in pages) counts.Add(Shown(page));
            plan.Before.AddRange(counts);

            // Each full page's extra: its last shown children, in order. All must be cards, or nothing at all is moved.
            var extra = new List<(int Page, int Child)>();
            for (int p = 0; p < pages.Count; p++)
            {
                int over = counts[p] - PerPage;
                if (over <= 0) continue;
                var tail = new List<int>();
                for (int c = pages[p].Count - 1; c >= 0 && tail.Count < over; c--)
                    if (pages[p][c] != PageCell.Hidden) tail.Add(c);
                tail.Reverse();
                foreach (int c in tail)
                    if (pages[p][c] != PageCell.Card)
                    {
                        plan.Problem = $"page {p + 1} of {counts[p]}: place {c + 1} past the {PerPage} is not a card";
                        plan.After.AddRange(counts);
                        return plan;
                    }
                foreach (int c in tail) extra.Add((p, c));
            }

            // To the first later page with room, else a new page at the end. A card never moves to an earlier page.
            foreach (var (from, child) in extra)
            {
                int to = from + 1;
                while (to < counts.Count && counts[to] >= PerPage) to++;
                if (to == counts.Count) { counts.Add(0); plan.NewPages++; }
                counts[to]++;
                counts[from]--;
                plan.Moves.Add(new PageMove(from, child, to));
            }
            plan.After.AddRange(counts);
            return plan;
        }
    }
}

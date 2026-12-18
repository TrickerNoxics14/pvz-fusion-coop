using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Owner 2026-12-09: plant cards overlap in the card screen's library pages. Every page holds at most the game's 54;
    /// the rest go on to further pages (the game's own paging shows them).
    /// </summary>
    public static class LibraryPagesTests
    {
        static List<PageCell> Cards(int n) => Enumerable.Repeat(PageCell.Card, n).ToList();

        static PagePlan Spread(params List<PageCell>[] pages) => LibraryPages.Spread(pages);

        static string Moves(PagePlan p) => string.Join(" ", p.Moves.Select(m => $"{m.FromPage}.{m.Child}>{m.ToPage}"));

        [Test]
        public static void LibraryPages_NoPageOverFull_NothingMoves()
        {
            var p = Spread(Cards(54), Cards(54), Cards(3));
            Check.Equal(0, p.Moves.Count, "moves");
            Check.Equal(0, p.NewPages, "new pages");
            Check.True(p.Problem == null, "no problem");
            Check.Equal("54,54,3", string.Join(",", p.After));
        }

        [Test]
        public static void LibraryPages_FirstPageOverFull_ItsLastCardsGoToTheNextPage()
        {
            // CustomizeLib's five extra normal cards at the end of Basic page 1, the game's page 2 with room.
            var p = Spread(Cards(59), Cards(30));
            Check.Equal("0.54>1 0.55>1 0.56>1 0.57>1 0.58>1", Moves(p));
            Check.Equal(0, p.NewPages, "new pages");
            Check.Equal("59,30", string.Join(",", p.Before));
            Check.Equal("54,35", string.Join(",", p.After));
        }

        [Test]
        public static void LibraryPages_NextPageAlmostFull_TheRestGoToANewPage()
        {
            var p = Spread(Cards(59), Cards(52));
            Check.Equal("0.54>1 0.55>1 0.56>2 0.57>2 0.58>2", Moves(p));
            Check.Equal(1, p.NewPages, "new pages");
            Check.Equal("54,54,3", string.Join(",", p.After));
        }

        [Test]
        public static void LibraryPages_OnlyPage_GetsNewPagesOf54()
        {
            var p = Spread(Cards(120));
            Check.Equal(2, p.NewPages, "new pages");
            Check.Equal("54,54,12", string.Join(",", p.After));
            Check.True(p.Moves.Take(54).All(m => m.ToPage == 1) && p.Moves.Skip(54).All(m => m.ToPage == 2), "first 54 to page 2, the rest to page 3");
            Check.Equal(54, p.Moves[0].Child, "the first card past 54 moves first");
        }

        [Test]
        public static void LibraryPages_FullPagesInBetween_AreSkipped()
        {
            var p = Spread(Cards(58), Cards(57), Cards(10));
            // Page 2 is full itself: page 1's extra go past it; page 2's own extra follow them.
            Check.Equal("0.54>2 0.55>2 0.56>2 0.57>2 1.54>2 1.55>2 1.56>2", Moves(p));
            Check.Equal("54,54,17", string.Join(",", p.After));
        }

        [Test]
        public static void LibraryPages_HiddenChildren_TakeNoPlace()
        {
            // A hidden slot is not laid out by the grid: 56 children with 3 hidden is 53 shown, nothing to do.
            var page = Cards(56);
            page[10] = page[40] = page[55] = PageCell.Hidden;
            var p = Spread(page);
            Check.Equal(0, p.Moves.Count, "moves");
            Check.Equal("53", string.Join(",", p.After));
            // 57 children, one hidden near the end: the two shown past 54 move, the hidden one stays.
            var q = Cards(57);
            q[55] = PageCell.Hidden;
            Check.Equal("0.54>1 0.56>1", Moves(Spread(q)));
        }

        [Test]
        public static void LibraryPages_NotACardAtTheEnd_NothingMoves()
        {
            // Something that is not a card among the extra places: not the game's layout, so the page is left as it is.
            var page = Cards(57);
            page[55] = PageCell.Other;
            var p = Spread(page, Cards(3));
            Check.Equal(0, p.Moves.Count, "moves");
            Check.Equal(0, p.NewPages, "new pages");
            Check.True(p.Problem != null && p.Problem.Contains("page 1"), "the problem names the page: " + p.Problem);
            Check.Equal("57,3", string.Join(",", p.After));
        }

        [Test]
        public static void LibraryPages_OtherCellsBeforeTheExtra_AreLeft()
        {
            // A spacer inside the first 54 places (PvZ_Fusion+ adds gaps) stays; only the cards past 54 move.
            var page = Cards(56);
            page[3] = PageCell.Other;
            Check.Equal("0.54>1 0.55>1", Moves(Spread(page)));
        }

        [Test]
        public static void LibraryPages_NoPages_NothingToDo()
        {
            var p = Spread();
            Check.Equal(0, p.Moves.Count, "moves");
            Check.True(p.Problem == null, "no problem");
        }
    
        // Owner 2026-12-09 (second look): on the 二创植物 tab plants still lay on top of each other. CustomizeLib makes that
        // tab's pages by copying its first page, so every page is switched on at once and they draw over each other.

        [Test]
        public static void LibraryPages_OnePageShown_KeepsTheFirstShownPage()
        {
            Check.Equal(0, LibraryPages.OnePageShown(new[] { true, true }), "both on (CustomizeLib's two pages): the first stays");
            Check.Equal(1, LibraryPages.OnePageShown(new[] { false, true, true }), "already paged to 2: page 2 stays");
            Check.Equal(0, LibraryPages.OnePageShown(new[] { false, false }), "none on: the first is shown");
            Check.Equal(-1, LibraryPages.OnePageShown(new bool[0]), "no pages: nothing to show");
        }

        [Test]
        public static void LibraryPages_PagesToHide_AllShownButTheKeptOne()
        {
            Check.Equal("1 2", string.Join(" ", LibraryPages.PagesToHide(new[] { true, true, true })), "three on");
            Check.Equal("", string.Join(" ", LibraryPages.PagesToHide(new[] { true, false })), "one on: nothing to hide");
            Check.Equal("", string.Join(" ", LibraryPages.PagesToHide(new[] { false, false })), "none on: nothing to hide");
        }
    
        // Same copy step: CustomizeLib's Destroy of the Unique Plants cards it copied only happens at the end of the frame, and
        // page 2 is copied from page 1 before that, so page 2 starts with 19 stray Unique Plants cards (live dump 2026-12-09).

        [Test]
        public static void LibraryPages_StraySlots_OnlyTheNonCustomCards()
        {
            // true = a custom plant (a PlantType number the game does not define), false = one of the game's plants
            var page2 = Enumerable.Repeat(false, 19).Concat(Enumerable.Repeat(true, 22)).ToArray();
            var hide = LibraryPages.StraySlots(page2);
            Check.Equal(19, hide.Count, "the 19 Unique Plants copies");
            Check.Equal("0 18", hide[0] + " " + hide[18], "the first 19 slots");
            Check.Equal(0, LibraryPages.StraySlots(Enumerable.Repeat(true, 54).ToArray()).Count, "page 1, all custom: nothing hidden");
        }
    
        [Test]
        public static void LibraryPages_CustomSlotName_IsThePlantNumber()
        {
            // CustomizeLib names each 二创植物 card by its PlantType, a number the game does not define ("6054"); the strays
            // are the game's library cards ("LibraryCard(Clone)"), some of them with no CardUI left.
            Check.True(LibraryPages.IsCustomSlotName("6054"), "a custom plant's slot");
            Check.True(LibraryPages.IsCustomSlotName("9126"), "a custom plant's slot");
            Check.True(!LibraryPages.IsCustomSlotName("LibraryCard(Clone)"), "a stray library card");
            Check.True(!LibraryPages.IsCustomSlotName("Peashooter"), "a game plant's name");
            Check.True(!LibraryPages.IsCustomSlotName(""), "no name");
        }
    }
}

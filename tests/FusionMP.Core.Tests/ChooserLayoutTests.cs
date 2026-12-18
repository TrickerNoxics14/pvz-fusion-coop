using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Owner 2026-12-09: "Waiting for X to be ready." covered the card screen's right-side buttons. Pixels of the level UI
    /// (2035x1080, y up from the bottom). The buttons as the game lays them out (docs/research/ui-dump-cardscreen.json,
    /// about 107 px per world unit): Basic Plants and Unique Plants stack upward 65 px apart at x≈969, CustomizeLib's
    /// 二创植物 lands above them, Save Loadout (and saved loadouts above it) at x≈1204.
    /// </summary>
    public static class ChooserLayoutTests
    {
        const float W = 2035f, H = 1080f;
        static Box Button(float x, int row) => new Box(x, 124.6f + 65f * row, 230f, 54f);
        static readonly Box Basic = Button(969f, 0), Unique = Button(969f, 1), Custom = Button(969f, 2), Save = Button(1204f, 0);
        static List<Box> GameButtons => new List<Box> { Basic, Unique, Save };
        static List<Box> WithCustom => new List<Box> { Basic, Unique, Custom, Save };

        static List<int> Mates(int n, int slots = 10) => Enumerable.Repeat(slots, n).ToList();

        static void NoButtonCovered(WaitPlan w, IEnumerable<Box> buttons)
        {
            foreach (var b in buttons) Check.True(!w.Box.Overlaps(b), $"the line {w.Box} covers the button {b}");
        }

        /// <summary>The rows' area: from their bottom to the top name, left edge to right edge.</summary>
        static Box RowsArea(RowsPlan r)
        {
            float left = ChooserLayout.RowsLeft * W, top = (ChooserLayout.FirstTop + ChooserLayout.NameAbove) * H;
            return new Box((left + r.Right) / 2, (r.Bottom + top) / 2, r.Right - left, top - r.Bottom);
        }

        [Test]
        public static void Chooser_GameButtonsOnly_OneMate_LineKeepsItsOldPlace()
        {
            var rows = ChooserLayout.Rows(Mates(1), W, H, GameButtons);
            var w = ChooserLayout.Waiting(W, H, GameButtons, rows);
            Check.Equal(WaitSpot.Below, w.Spot, "spot");
            Check.Within(0.44 * W, w.Left, 0.01);
            Check.Within(0.27 * H, w.Middle, 0.01);
            Check.Within(900, w.Width, 0.01);
            NoButtonCovered(w, GameButtons);
        }

        [Test]
        public static void Chooser_CustomizeLibButton_LineMovesAboveIt()
        {
            // The third button (二创植物) reaches into the old line's band (0.27 of 1080 = 247..337).
            var rows = ChooserLayout.Rows(Mates(1), W, H, WithCustom);
            var w = ChooserLayout.Waiting(W, H, WithCustom, rows);
            Check.Equal(WaitSpot.Below, w.Spot, "spot");
            NoButtonCovered(w, WithCustom);
            Check.True(w.Box.Top <= rows.Bottom, "below the teammate row");
            Check.True(!w.Box.Overlaps(RowsArea(rows)), "clear of the teammate row");
        }

        [Test]
        public static void Chooser_SavedLoadoutsStackUp_LineStaysAboveThem()
        {
            var buttons = new List<Box> { Basic, Unique, Save, Button(1204f, 1), Button(1204f, 2), Button(1204f, 3) };
            var rows = ChooserLayout.Rows(Mates(1), W, H, buttons);
            var w = ChooserLayout.Waiting(W, H, buttons, rows);
            NoButtonCovered(w, buttons);
            Check.True(!w.Box.Overlaps(RowsArea(rows)), "clear of the teammate row");
        }

        [Test]
        public static void Chooser_ThreeMatesAndThirdButton_LineGoesBesideTheRows()
        {
            var rows = ChooserLayout.Rows(Mates(3), W, H, WithCustom);
            Check.True(!rows.Compact && rows.Fits, "three normal rows still fit above the buttons");
            var w = ChooserLayout.Waiting(W, H, WithCustom, rows);
            Check.Equal(WaitSpot.Beside, w.Spot, "spot");
            Check.True(w.Left >= rows.Right, "right of the rows");
            Check.True(w.Box.Right <= W, "inside the screen");
            NoButtonCovered(w, WithCustom);
        }

        [Test]
        public static void Chooser_ButtonsReachTheRows_RowsGetSmaller()
        {
            // Many saved loadouts: the Save column climbs to y≈410; three normal rows end at y≈358.
            var buttons = new List<Box> { Basic, Unique, Save, Button(1204f, 1), Button(1204f, 2), Button(1204f, 3), Button(1204f, 4) };
            var rows = ChooserLayout.Rows(Mates(3), W, H, buttons);
            Check.True(rows.Compact, "small rows");
            Check.True(rows.Fits, "the small rows fit above the buttons");
            Check.True(rows.Bottom >= ChooserLayout.TopOf(buttons, 0, W) + ChooserLayout.Margin, "rows above every button");
            var w = ChooserLayout.Waiting(W, H, buttons, rows);
            NoButtonCovered(w, buttons);
            Check.True(!w.Box.Overlaps(RowsArea(rows)), "clear of the rows");
        }

        [Test]
        public static void Chooser_FourOrMoreMates_SmallRowsAsBefore()
        {
            var rows = ChooserLayout.Rows(Mates(4, 6), W, H, GameButtons);
            Check.True(rows.Compact, "four teammates use the small rows");
            var w = ChooserLayout.Waiting(W, H, GameButtons, rows);
            NoButtonCovered(w, GameButtons);
            Check.True(!w.Box.Overlaps(RowsArea(rows)), "clear of the rows");
        }

        [Test]
        public static void Chooser_NoRoomAnywhere_LineStillAboveTheButtons()
        {
            // A wall of buttons up to y=710 across the right side, and rows so long (25 slots) that nothing fits beside them.
            var buttons = Enumerable.Range(0, 10).Select(i => new Box(1500f, 124.6f + 65f * i, 1100f, 54f)).ToList();
            var rows = ChooserLayout.Rows(Mates(2, 25), W, H, buttons);
            var w = ChooserLayout.Waiting(W, H, buttons, rows);
            Check.Equal(WaitSpot.Crowded, w.Spot, "spot");
            NoButtonCovered(w, buttons);
        }

        [Test]
        public static void Chooser_AnyMix_NeverOnAButton()
        {
            for (int mates = 1; mates <= 5; mates++)
                for (int custom = 0; custom <= 1; custom++)
                    for (int saved = 0; saved <= 5; saved++)
                        foreach (int slots in new[] { 1, 6, 10, 14 })
                        {
                            var buttons = new List<Box> { Basic, Unique };
                            if (custom == 1) buttons.Add(Custom);
                            for (int s = 0; s <= saved; s++) buttons.Add(Button(1204f, s));
                            var rows = ChooserLayout.Rows(Mates(mates, slots), W, H, buttons);
                            var w = ChooserLayout.Waiting(W, H, buttons, rows);
                            NoButtonCovered(w, buttons);
                            if (w.Spot != WaitSpot.Crowded) Check.True(!w.Box.Overlaps(RowsArea(rows)), $"clear of the rows ({mates} mates, {saved} saved, {slots} slots)");
                            Check.True(w.Box.Left >= 0 && w.Box.Right <= W && w.Box.Bottom >= 0 && w.Box.Top <= H, "inside the screen");
                        }
        }


        [Test]
        public static void Chooser_MeasuredButtons_IncludePreviousAndNext()
        {
            // The game's library paging buttons (Previous / Next) sit with the right-side buttons; the layout must see them.
            Check.True(ChooserLayout.ButtonColumns.Contains("Bottom/SeedLibrary/ShowCardLayout"), "Basic / Unique / 二创植物 column");
            Check.True(ChooserLayout.ButtonColumns.Contains("Bottom/SeedLibrary/CustomCards"), "Save Loadout column");
            Check.True(ChooserLayout.SingleButtons.Contains("Bottom/SeedLibrary/Grid/LastPage"), "Previous");
            Check.True(ChooserLayout.SingleButtons.Contains("Bottom/SeedLibrary/Grid/NextPage"), "Next");
        }

        [Test]
        public static void Chooser_PreviousNextUnderTheOldPlace_LineMovesAboveThem()
        {
            // Previous / Next boxes in the band the line used to fill (0.27 of 1080 = 247..337).
            var prev = new Box(1100f, 292f, 230f, 54f);
            var next = new Box(1340f, 292f, 230f, 54f);
            var buttons = new List<Box> { Basic, Unique, Save, prev, next };
            var rows = ChooserLayout.Rows(Mates(1), W, H, buttons);
            var w = ChooserLayout.Waiting(W, H, buttons, rows);
            NoButtonCovered(w, buttons);
            Check.True(!w.Box.Overlaps(RowsArea(rows)), "clear of the teammate row");
            Check.True(rows.Bottom >= next.Top + ChooserLayout.Margin, "rows above Previous / Next");
        }
        [Test]
        public static void Chooser_TopOf_OnlyButtonsInTheSpan()
        {
            var buttons = new List<Box> { Basic, Custom, Save };
            Check.Within(Custom.Top, ChooserLayout.TopOf(buttons, 0, W), 0.001);
            Check.Within(Save.Top, ChooserLayout.TopOf(buttons, 1150, 1300), 0.001);
            Check.Within(0, ChooserLayout.TopOf(buttons, 1400, 2000), 0.001);
        }
    }
}

using System;
using System.Collections.Generic;

namespace FusionMP.Core.Ui
{
    /// <summary>How the teammate rows are drawn: the normal size or the closer, smaller one, and where they end.</summary>
    /// <param name="Fits">The lowest row stays above the measured buttons.</param>
    /// <param name="Bottom">The lowest row's bottom edge (pixels from the bottom of the level UI).</param>
    /// <param name="Right">The rows' right edge (pixels from the left).</param>
    public readonly record struct RowsPlan(bool Compact, bool Fits, float Bottom, float Right);

    /// <summary>Where the waiting line goes: below the rows, beside them, or (no free place) just above the buttons.</summary>
    public enum WaitSpot { Below, Beside, Crowded }

    /// <summary>The waiting line's box, its left edge <see cref="Left"/> and vertical centre <see cref="Middle"/> in pixels
    /// from the level UI's bottom-left corner (its pivot is the left middle).</summary>
    public readonly record struct WaitPlan(WaitSpot Spot, float Left, float Middle, float Width, float Height)
    {
        public Box Box => new Box(Left + Width / 2, Middle, Width, Height);
    }

    /// <summary>
    /// Owner 2026-12-09: on the card screen FusionMP's "Waiting for X to be ready." line covered the right-side buttons
    /// (the game's Basic Plants / Unique Plants, CustomizeLib's 二创植物, Save Loadout and saved loadouts, which stack upward
    /// in two grids). It sat at a fixed place (0.44, 0.27 of the level UI). Now the buttons are measured and the line goes in
    /// the free space above the highest of them and below the teammate rows, at its old height when that is free; with no
    /// room there it goes beside the rows. The rows keep above the buttons too, closer and smaller when they would reach them.
    /// All in pixels of the level UI (the game's InGameUI, about 2035x1080), y up from its bottom edge.
    /// </summary>
    public static class ChooserLayout
    {
        /// <summary>The right-side button columns, under the level UI: the game's Basic / Unique Plants (with CustomizeLib's
        /// 二创植物 added to the same grid) and Save Loadout with the saved loadouts. Each shown child is a button.</summary>
        public static readonly string[] ButtonColumns = { "Bottom/SeedLibrary/ShowCardLayout", "Bottom/SeedLibrary/CustomCards" };
        /// <summary>Single buttons measured with the columns: the game's library paging, Previous and Next.</summary>
        public static readonly string[] SingleButtons = { "Bottom/SeedLibrary/Grid/LastPage", "Bottom/SeedLibrary/Grid/NextPage" };

        // The teammate rows (LevelUi.Rows): a name, then a small seed-bank strip with a ready box right of it.
        public const float RowsLeft = 0.44f, FirstTop = 0.80f;
        public const float NameAbove = 0.02f, NameWidth = 640f;
        public const float BoxGap = 12f, BoxSize = 40f, CardGap = 4f, StripPad = 18f, StripExtraH = 14f;

        public static float Step(bool compact) => compact ? 0.115f : 0.17f;
        public static float StripBelow(bool compact) => compact ? 0.026f : 0.045f;
        public static float CardW(bool compact) => compact ? 38f : 54f;
        public static float CardH(bool compact) => compact ? 52f : 76f;
        public static float NameHeight(bool compact) => compact ? 44f : 70f;
        public static float NameFont(bool compact) => compact ? 40f : 56f;
        public static float StripWidth(int slots, bool compact) => Math.Max(1, slots) * (CardW(compact) + CardGap) + StripPad;
        public static float StripHeight(bool compact) => CardH(compact) + StripExtraH;
        /// <summary>Row <paramref name="i"/>'s top, as a fraction of the height.</summary>
        public static float RowTop(int i, bool compact) => FirstTop - i * Step(compact);

        // The waiting line.
        public const float LineWidth = 900f, LineHeight = 90f, LineAt = 0.27f, BesideAt = 0.55f;
        public const float Margin = 10f, MinBesideWidth = 300f;

        /// <summary>The highest top edge of the buttons that reach into [left, right] across, or 0 with none there.</summary>
        public static float TopOf(IEnumerable<Box> buttons, float left, float right)
        {
            float top = 0f;
            foreach (var b in buttons)
                if (b.Left < right && left < b.Right && b.Top > top) top = b.Top;
            return top;
        }

        /// <summary>The rows for these teammates' bank sizes: four or more always use the small rows (as before); fewer use the
        /// normal rows unless those reach the buttons under them.</summary>
        public static RowsPlan Rows(IReadOnlyList<int> slots, float width, float height, IEnumerable<Box> buttons)
        {
            var list = new List<Box>(buttons);
            RowsPlan Plan(bool compact)
            {
                float left = RowsLeft * width, right = left + NameWidth;
                foreach (int s in slots) right = Math.Max(right, left + StripWidth(s, compact) + BoxGap + BoxSize);
                int last = Math.Max(0, slots.Count - 1);
                float bottom = slots.Count == 0 ? (FirstTop + NameAbove) * height
                    : (RowTop(last, compact) - StripBelow(compact)) * height - StripHeight(compact);
                float floor = TopOf(list, left, right) + Margin;
                return new RowsPlan(compact, bottom >= floor, bottom, right);
            }
            if (slots.Count <= 3)
            {
                var normal = Plan(false);
                if (normal.Fits) return normal;
            }
            return Plan(true);
        }

        /// <summary>The waiting line's place: at its old height between the buttons and the rows when there is room, else as
        /// close to it as the room allows; else beside the rows (right of them, above any button there); else just above
        /// the buttons (<see cref="WaitSpot.Crowded"/>, it may then cover the lowest row).</summary>
        public static WaitPlan Waiting(float width, float height, IEnumerable<Box> buttons, RowsPlan rows)
        {
            var list = new List<Box>(buttons);
            float left = RowsLeft * width;
            float w = Math.Min(LineWidth, width - Margin - left);
            float floor = TopOf(list, left, left + w) + Margin;
            float ceiling = rows.Bottom - Margin;
            if (ceiling - floor >= LineHeight)
            {
                float mid = Math.Min(Math.Max(LineAt * height, floor + LineHeight / 2), ceiling - LineHeight / 2);
                return new WaitPlan(WaitSpot.Below, left, mid, w, LineHeight);
            }

            float bLeft = rows.Right + Margin;
            float bw = Math.Min(LineWidth, width - Margin - bLeft);
            if (bw >= MinBesideWidth)
            {
                float mid = Math.Max(BesideAt * height, TopOf(list, bLeft, bLeft + bw) + Margin + LineHeight / 2);
                if (mid + LineHeight / 2 <= height - Margin) return new WaitPlan(WaitSpot.Beside, bLeft, mid, bw, LineHeight);
            }
            return new WaitPlan(WaitSpot.Crowded, left, Math.Min(floor + LineHeight / 2, height - Margin - LineHeight / 2), w, LineHeight);
        }
    }
}

using System;

namespace FusionMP.Core.Ui
{
    /// <summary>New plank size and pivot, plus where the label's centre goes (fractions of the rect, from bottom-left).</summary>
    public sealed record PlankFit(float Scale, float Width, float Height, float PivotX, float PivotY, float LabelAnchorX, float LabelAnchorY);

    /// <summary>
    /// Sizing for the Multiplayer plank (sprite SelectorScreen_WoodSign3). The rect is not the usable wood: solid wood spans
    /// x 0.04..0.77 of the rect (the rest is a thin spike) and the rope joins at x 0.41, top. Measured from an in-game screenshot.
    /// </summary>
    public static class PlankLayout
    {
        public const float LabelShare = 0.55f;      // label width as a share of the plank rect width
        public const float MinScale = 1f, MaxScale = 2f;
        public const float RopeX = 0.41f, RopeY = 1f;
        public const float LabelX = 0.42f, LabelY = 0.55f;

        /// <summary>
        /// All inputs are the ORIGINAL plank's values. The scale is uniform. The main-menu Animator owns anchoredPosition, so the
        /// rope point is held still by moving the pivot: p = r - (r - p0) * oldSize / newSize.
        /// </summary>
        public static PlankFit Compute(float labelWidth, float origWidth, float origHeight, float pivotX, float pivotY)
        {
            float scale = origWidth > 0 ? labelWidth / LabelShare / origWidth : MinScale;
            if (float.IsNaN(scale)) scale = MinScale;
            scale = Math.Max(MinScale, Math.Min(MaxScale, scale));
            return new PlankFit(scale, origWidth * scale, origHeight * scale,
                RopeX - (RopeX - pivotX) / scale, RopeY - (RopeY - pivotY) / scale, LabelX, LabelY);
        }
    }
}

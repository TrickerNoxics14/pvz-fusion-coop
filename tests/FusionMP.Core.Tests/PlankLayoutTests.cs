using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    public static class PlankLayoutTests
    {
        [Test] public static void Plank_CurrentLabel_Expected()
        {
            var f = PlankLayout.Compute(73.3f, 92f, 40f, 0.5f, 0.5f);
            Check.Within(1.4486, f.Scale, 0.001);
            Check.Within(133.27, f.Width, 0.05);
            Check.Within(57.94, f.Height, 0.05);
            Check.Within(0.4721, f.PivotX, 0.001);
            Check.Within(0.6548, f.PivotY, 0.001);
            Check.Within(0.42, f.LabelAnchorX, 0.0001);
            Check.Within(0.55, f.LabelAnchorY, 0.0001);
        }

        [Test] public static void Plank_RopePointStaysPut()
        {
            var f = PlankLayout.Compute(90f, 92f, 40f, 0.5f, 0.5f);
            Check.Within((PlankLayout.RopeX - 0.5) * 92, (PlankLayout.RopeX - f.PivotX) * f.Width, 0.001);
            Check.Within((PlankLayout.RopeY - 0.5) * 40, (PlankLayout.RopeY - f.PivotY) * f.Height, 0.001);
        }

        [Test] public static void Plank_ShortLabel_Unchanged()
        {
            var f = PlankLayout.Compute(20f, 92f, 40f, 0.3f, 0.7f);
            Check.Within(1, f.Scale, 0.0001);
            Check.Within(0.3, f.PivotX, 0.0001);
            Check.Within(0.7, f.PivotY, 0.0001);
        }

        [Test] public static void Plank_LongLabel_ClampedToTwo()
        {
            var f = PlankLayout.Compute(500f, 92f, 40f, 0.5f, 0.5f);
            Check.Within(2, f.Scale, 0.0001);
            Check.Within(184, f.Width, 0.001);
        }
    }
}

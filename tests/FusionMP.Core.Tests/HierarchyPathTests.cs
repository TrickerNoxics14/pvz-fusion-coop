using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    public static class HierarchyPathTests
    {
        [Test]
        public static void Join_Escapes_AndSplit_RoundTrips()
        {
            string p = HierarchyPath.Join(HierarchyPath.Join(null, "Root"), "a/b%c");
            Check.Equal("Root/a%2Fb%25c", p);
            var parts = HierarchyPath.Split(p);
            Check.Equal(2, parts.Count);
            Check.Equal("Root", parts[0]);
            Check.Equal("a/b%c", parts[1]);
        }

        [Test]
        public static void Split_EmptyOrBadPath_IsEmpty()
        {
            Check.Equal(0, HierarchyPath.Split("").Count);
            Check.Equal(0, HierarchyPath.Split("A//B").Count);
            Check.Equal(0, HierarchyPath.Split("/A").Count);
        }

        [Test]
        public static void Round_NoNegativeZero_ThreeDecimals()
        {
            Check.Equal(0.0, HierarchyPath.Round(-0.0001f));
            Check.Equal(1.235, HierarchyPath.Round(1.23456f));
            Check.Equal(0.0, HierarchyPath.Round(float.NaN));
        }
    }
}

namespace FusionMP.Core.Tests
{
    public static class ClickRoutingTests
    {
        [Test]
        public static void Decide_Order_ButtonThenColliderThenEventSystemThenNone()
        {
            Check.Equal(ClickRoute.Button, ClickRouting.Decide(true, true, true));
            Check.Equal(ClickRoute.Mouse, ClickRouting.Decide(false, true, true));
            Check.Equal(ClickRoute.EventSystem, ClickRouting.Decide(false, false, true));
            Check.Equal(ClickRoute.None, ClickRouting.Decide(false, false, false));
            Check.Equal("mouse", ClickRouting.Name(ClickRoute.Mouse));
        }
    }
}

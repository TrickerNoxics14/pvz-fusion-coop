using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class TestCopyConfigTests
    {
        static void Bad(string? json, string what)
            => Check.Equal(TestCopyKind.Invalid, TestCopyConfig.Parse(json).Kind, what);

        [Test]
        public static void Config_Absent_WhenNull()
            => Check.Equal(TestCopyKind.Absent, TestCopyConfig.Parse(null).Kind);

        [Test]
        public static void Config_Valid()
        {
            var c = TestCopyConfig.Parse("{\"id\":\"P2\",\"window\":[960,0,960,540],\"mute\":true}");
            Check.Equal(TestCopyKind.Valid, c.Kind, c.Reason);
            Check.Equal("P2", c.Id);
            Check.Equal(960, c.Window[0]); Check.Equal(540, c.Window[3]);
            Check.True(c.Mute, "mute");
        }

        [Test]
        public static void Config_MuteMissing_DefaultsFalse_WindowMissing_DefaultsRect()
        {
            var c = TestCopyConfig.Parse("{\"id\":\"P1\"}");
            Check.Equal(TestCopyKind.Valid, c.Kind, c.Reason);
            Check.True(!c.Mute, "mute default");
            Check.Equal(960, c.Window[2]);
        }

        [Test]
        public static void Config_SixCopies_P5AndP6AreValid()
        {
            Check.Equal(TestCopyKind.Valid, TestCopyConfig.Parse("{\"id\":\"P5\"}").Kind);
            Check.Equal(TestCopyKind.Valid, TestCopyConfig.Parse("{\"id\":\"P6\"}").Kind);
        }

        [Test]
        public static void Config_NegativePosition_IsFine()
            => Check.Equal(TestCopyKind.Valid, TestCopyConfig.Parse("{\"id\":\"P3\",\"window\":[-1920,0,960,540]}").Kind);

        [Test]
        public static void Config_Invalid_Cases()
        {
            Bad("{\"window\":[0,0,960,540]}", "missing id");
            Bad("{\"id\":\"\"}", "empty id");
            Bad("{\"id\":5}", "numeric id");
            Bad("{\"id\":\"P7\"}", "P7");
            Bad("{\"id\":\"P0\"}", "P0");
            Bad("{\"id\":\"..\\x\"}", "path chars");
            Bad("{\"id\":\"P1\\n\"}", "P1 + LF (JSON escape)");
            Bad("{\"id\":\"P1\\u000a\"}", "P1 + LF (unicode escape)");
            Bad("{\"id\":\"P1x\"}", "suffix");
            Bad("{\"id\":\"P1\",\"window\":5}", "window not array");
            Bad("{\"id\":\"P1\",\"window\":{\"x\":1}}", "window object");
            Bad("{\"id\":\"P1\",\"window\":[0,0,960]}", "3 items");
            Bad("{\"id\":\"P1\",\"window\":[0,0,960,540,1]}", "5 items");
            Bad("{\"id\":\"P1\",\"window\":[0,0,960.5,540]}", "non-integer");
            Bad("{\"id\":\"P1\",\"window\":[0,0,\"a\",540]}", "string item");
            Bad("{\"id\":\"P1\",\"window\":[0,0,-960,540]}", "negative width");
            Bad("{\"id\":\"P1\",\"window\":[0,0,960,0]}", "zero height");
            Bad("{\"id\":\"P1\",\"mute\":\"yes\"}", "mute not bool");
            Bad("{not json", "garbage");
            Bad("[1,2]", "array top level");
            Bad("", "empty file");
            Bad("   \n", "whitespace file");
        }

        [Test]
        public static void Config_Invalid_HasReason()
            => Check.True(TestCopyConfig.Parse("garbage").Reason.Length > 0, "reason");
    }
}

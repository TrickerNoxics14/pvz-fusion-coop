using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Missing effects, part 2 (owner 2026-12-10): what a plant sends onto the lawn as its own object (flies, a wingman,
    /// little squashes, the doom star, items) is a Helper entity, named by a stable code of its prefab's name.</summary>
    public static class HelperTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        [Test]
        public static void Helper_SpawnRoundTrip()
        {
            var s = new EntitySpawn(2, 31, EntityKind.Helper, HelperNames.Code("LittleFly"), 3, -1, 1.5f, -2f, 17, 0);
            var back = (EntitySpawn)RoundTrip(s);
            Check.Equal(s, back);
            Check.Throws<FrameException>(() => RoundTrip(s with { Kind = (EntityKind)9 }));
        }

        [Test]
        public static void HelperNames_CleanDropsTheCloneMarks()
        {
            Check.Equal("LittleFly", HelperNames.Clean("LittleFly(Clone)"));
            Check.Equal("LittleSquash_butter", HelperNames.Clean("LittleSquash_butter(Clone)(Clone)"));
            Check.Equal("IFVWingman", HelperNames.Clean("  IFVWingman (Clone) "));
            Check.Equal("theLight", HelperNames.Clean("theLight"));
        }

        [Test]
        public static void HelperNames_CodeIsStableAndIgnoresCloneMarks()
        {
            // FNV-1a of the clean name: the same on every copy and every run (string.GetHashCode is not)
            Check.Equal(HelperNames.Code("LittleFly"), HelperNames.Code("LittleFly(Clone)"));
            Check.Equal(unchecked((int)0xE40C292Cu), HelperNames.Code("a"));
            Check.True(HelperNames.Code("LittleFly") != HelperNames.Code("UltimateLittleFly"), "different names, different codes");
        }

        [Test]
        public static void HelperNames_KnownPathsByCode()
        {
            Check.Equal("Plants/Pumpkin/SuperPumpkin/LittleFly", HelperNames.PathOf(HelperNames.Code("LittleFly")));
            Check.Equal("Items/DoomStar", HelperNames.PathOf(HelperNames.Code("DoomStar")));
            Check.Equal("Items/LittleSquash/LittleSquash_melon", HelperNames.PathOf(HelperNames.Code("LittleSquash_melon")));
            Check.True(HelperNames.PathOf(HelperNames.Code("IFVWingman")) == null, "a wingman's prefab is its plant's field: no path");
        }
    }
}

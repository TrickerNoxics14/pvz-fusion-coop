using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void ProvenLevels_ByNumber()
        {
            foreach (int n in new[] { 93, 95, 112, 167, 169 }) Check.True(LevelEligibility.Proven(1, n, out bool noPick) && noPick, "own cards: " + n);
            foreach (int n in new[] { 183, 184 }) Check.True(LevelEligibility.Proven(1, n, out bool noPick) && !noPick, "card pick: " + n);
            foreach (int n in new[] { 151, 179, 180, 186, 77 }) Check.True(!LevelEligibility.Proven(1, n, out _), "differed or unproven: " + n);
            Check.True(!LevelEligibility.Proven(3, 93, out _), "challenges only");
        }
    }
}

using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void PlantChoice_ByStanding()
        {
            int[] mine = { 0, 1, 900 }, host = { 0, 1, 2, 3 };
            Check.Equal("", string.Join(",", PlantChoice.Pool(FriendStanding.NotBehind, mine, host)));
            Check.Equal("0,1,2,3", string.Join(",", PlantChoice.Pool(FriendStanding.Borrowing, mine, host)));
            Check.Equal("0,1,2,3,900", string.Join(",", PlantChoice.Pool(FriendStanding.CaughtUp, mine, host)));
            Check.Equal("", string.Join(",", PlantChoice.Pool(FriendStanding.Borrowing, mine, new int[0])));
        }
    }
}

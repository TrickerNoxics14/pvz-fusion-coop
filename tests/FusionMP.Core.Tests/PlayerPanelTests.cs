using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static readonly PlayerEntry[] PanelRoster = { new PlayerEntry(0, "Alice", true), new PlayerEntry(1, "Bob", true), new PlayerEntry(2, "Cam", false) };

        [Test]
        public static void PlayerPanel_OneRowPerPlayer_WithPicksAndWhoIsHere()
        {
            var state = new PickState(4, new[]
            {
                new PlayerPicks(0, 2, true, true, new[] { new Pick(3, false), new Pick(5, true) }, new int[0]),
                new PlayerPicks(1, 2, false, false, new Pick[0], new[] { 7 }),
            }, "");
            var rows = PlayerPanel.Rows(PanelRoster, state);
            Check.Equal(3, rows.Count);
            Check.True(rows[0].IsHost && rows[0].Here && rows[0].Name == "Alice", "host, here");
            Check.Equal("3,5x", string.Join(",", System.Linq.Enumerable.Select(rows[0].Plants, p => p.Plant + (p.IsExtra ? "x" : ""))));
            Check.True(!rows[1].IsHost && !rows[1].Here, "still loading");
            Check.Equal(7, rows[1].Plants[0].Plant);   // a forced plant is shown too
            Check.True(!rows[2].Here && rows[2].Plants.Count == 0, "not in this level");
        }

        [Test]
        public static void PlayerPanel_EmptyWhenAloneOrNoLevel()
        {
            Check.Equal(0, PlayerPanel.Rows(new[] { PanelRoster[0] }, new PickState(1, new PlayerPicks[0], "")).Count);
            Check.Equal(0, PlayerPanel.Rows(PanelRoster, null).Count);
        }
    }
}

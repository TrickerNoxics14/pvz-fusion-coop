using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    public static class LobbyLayoutTests
    {
        [Test] public static void Layout_Status_IsRightOfTheNameField()
        {
            Check.True(!LobbyLayout.Status.Overlaps(LobbyLayout.NameInput), "overlaps the Name field");
            Check.True(LobbyLayout.Status.Left > LobbyLayout.NameInput.Right, "right of the Name field");
            Check.True(LobbyLayout.Status.Overlaps(new Box(LobbyLayout.Status.X, LobbyLayout.NameInput.Y, 1, 1)), "same row as the Name field");
        }

        [Test] public static void Layout_Status_IsInsideThePanel()
        {
            Check.True(LobbyLayout.Status.Top <= LobbyLayout.PanelTop, "crosses the panel's top border or the header");
            Check.True(LobbyLayout.Status.Right <= LobbyLayout.PanelRight, "crosses the panel's right border");
        }

        [Test] public static void Layout_Status_StaysAboveTheJoinColumn()
        {
            Check.True(!LobbyLayout.Status.Overlaps(LobbyLayout.JoinHeader), "overlaps the Join header");
            Check.True(LobbyLayout.Status.Bottom >= LobbyLayout.JoinHeader.Top, "above the Join header, which tops the column");
        }

        [Test] public static void Layout_Status_HasRoomForItsLines()
            => Check.True(LobbyLayout.Status.H >= LobbyLayout.StatusMaxLines * LobbyLayout.StatusMinFont * 1.35f,
                "three lines fit at the smallest font");

        [Test] public static void Layout_Box_Overlap()
        {
            var a = new Box(0, 0, 10, 10);
            Check.True(a.Overlaps(new Box(9, 9, 10, 10)), "corners cross");
            Check.True(!a.Overlaps(new Box(10, 0, 10, 10)), "touching edges do not overlap");
            Check.True(!a.Overlaps(new Box(0, 20, 10, 10)), "apart");
        }
    }
}

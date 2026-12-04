namespace FusionMP.Core.Ui
{
    /// <summary>A rectangle in the lobby's 1600x900 design space (origin at the centre, y up), given by centre and size.</summary>
    public readonly record struct Box(float X, float Y, float W, float H)
    {
        public float Left => X - W / 2;
        public float Right => X + W / 2;
        public float Bottom => Y - H / 2;
        public float Top => Y + H / 2;
        public bool Overlaps(Box o) => Left < o.Right && o.Left < Right && Bottom < o.Top && o.Bottom < Top;
    }

    /// <summary>
    /// The status line and what it has to fit between. The status line takes the empty space right of the Name field:
    /// under the parchment's header and top border, above the Join column. The panel edges are part of the parchment art,
    /// measured from an in-game screenshot.
    /// </summary>
    public static class LobbyLayout
    {
        public const float PanelTop = 315f;   // the panel's inner top border; the stone header is above it
        public const float PanelRight = 770f; // the inner right border at 16:9 (wider screens put it further out)

        public static readonly Box NameInput = new Box(-340, 310, 360, 56);
        public static readonly Box JoinHeader = new Box(390, 235, 600, 60);
        public static readonly Box Status = new Box(325, 289, 870, 46); // x -110..760, y 266..312

        public const int StatusMaxLines = 3;
        public const float StatusMinFont = 10f, StatusMaxFont = 30f;
    }
}

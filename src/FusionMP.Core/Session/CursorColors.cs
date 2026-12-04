namespace FusionMP.Core.Session
{
    /// <summary>The cursor colours a player can choose. 0 is the default: the colour of the player's number.</summary>
    public static class CursorColors
    {
        static readonly (string Name, byte R, byte G, byte B)[] All =
        {
            ("Player color", 0, 0, 0),
            ("Green", 106, 190, 48), ("Blue", 91, 110, 225), ("Orange", 223, 113, 38), ("Purple", 153, 69, 170),
            ("Yellow", 232, 196, 40), ("Teal", 44, 182, 190), ("Red", 220, 45, 45), ("Pink", 240, 110, 180), ("White", 240, 240, 240),
        };

        public static int Count => All.Length;
        public static int Next(int choice) => (Valid(choice) + 1) % All.Length;
        public static int Valid(int choice) => choice >= 0 && choice < All.Length ? choice : 0;
        public static string Name(int choice) => All[Valid(choice)].Name;

        public static (byte r, byte g, byte b) Get(int choice, byte player)
        {
            int c = Valid(choice);
            return c == 0 ? PlayerColors.Get(player) : (All[c].R, All[c].G, All[c].B);
        }
    }
}

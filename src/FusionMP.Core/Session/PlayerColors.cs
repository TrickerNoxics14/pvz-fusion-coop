namespace FusionMP.Core.Session
{
    public static class PlayerColors
    {
        public static (byte r, byte g, byte b) Get(byte id)
        {
            switch (id % JoinRules.MaxPlayers)
            {
                case 0: return (106, 190, 48);
                case 1: return (91, 110, 225);
                case 2: return (223, 113, 38);
                case 3: return (153, 69, 170);
                case 4: return (232, 196, 40);    // yellow
                default: return (44, 182, 190);   // teal
            }
        }
    }
}

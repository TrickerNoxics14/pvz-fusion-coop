namespace FusionMP.Core.Session
{
    public enum MenuSoloKind { Zuma, Spacetime }

    /// <summary>Tracks the host being in Zuma or Parallel Spacetime (no board), so friends get the "playing alone"
    /// notice and the host session is freed again when the host is back.</summary>
    public sealed class MenuSolo
    {
        int _quiet;
        public bool Active { get; private set; }
        public MenuSoloKind Kind { get; private set; }

        /// <summary>True (caller then runs BeginSolo) only when not already active and the host is neither in nor loading a level.</summary>
        public bool Enter(MenuSoloKind kind, bool hostInLevel, bool levelPending)
        {
            if (Active || hostInLevel || levelPending) return false;
            Active = true; Kind = kind; _quiet = 0;
            return true;
        }

        /// <summary>True exactly once: the second consecutive frame in which the screen is gone.</summary>
        public bool Frame(bool stillThere)
        {
            if (!Active) return false;
            if (stillThere) { _quiet = 0; return false; }
            if (++_quiet < 2) return false;
            Active = false; _quiet = 0;
            return true;
        }

        public void Reset() { Active = false; _quiet = 0; }
    }
}

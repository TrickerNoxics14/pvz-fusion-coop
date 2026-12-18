using System.Collections.Generic;

namespace FusionMP.Core.Level
{
    public enum StartHold { None, NotOnCardScreen, Almanac }
    public enum MainMenuVerdict { PassThrough, Ask, Swallow }

    /// <summary>Pure rules for the friend's card screen: the Almanac holds the start, Main Menu asks first.</summary>
    public static class CardScreenMenus
    {
        // AlmanacMenu, AlmanacPlantMenu, AlmanacZombieMenu, AlmanacSelectMenu, AlmanacBuffMenu, AlmanacShootingMenu
        static readonly HashSet<int> AlmanacTypes = new HashSet<int> { 55, 56, 57, 79, 82, 92 };

        public static bool IsAlmanac(int uiType) => AlmanacTypes.Contains(uiType);

        /// <summary>Any layer of the menu stack holds an Almanac screen.</summary>
        public static bool AlmanacUp(IEnumerable<int>? uiTypesInStack)
        {
            if (uiTypesInStack == null) return false;
            foreach (int t in uiTypesInStack) if (IsAlmanac(t)) return true;
            return false;
        }

        public static StartHold HoldFor(bool onCardScreen, bool almanacUp)
        {
            if (!onCardScreen) return StartHold.NotOnCardScreen;
            if (almanacUp) return StartHold.Almanac;
            return StartHold.None;
        }

        public static MainMenuVerdict MainMenu(bool inSession, bool cardPick, bool teardown, bool ownCall, bool askUp)
        {
            if (!inSession || !cardPick || teardown || ownCall) return MainMenuVerdict.PassThrough;
            return askUp ? MainMenuVerdict.Swallow : MainMenuVerdict.Ask;
        }

        public static bool KeepAsk(bool inSession, bool cardPick) => inSession && cardPick;
    }
}

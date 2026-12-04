using System;

namespace FusionMP.Core.Ui
{
    /// <summary>Which components of a cloned piece of Fusion's menu are the game's own logic and must be removed.</summary>
    public static class GameScripts
    {
        /// <summary>
        /// True for a class from the game's own assemblies. Unity UI, TextMeshPro, other mods and our own injected
        /// components come from other images and stay: they are what draws the piece and takes its input.
        /// The interop wrapper's .NET type cannot be used for this: arrays hand every element back as MonoBehaviour.
        /// </summary>
        public static bool IsGameImage(string? image)
        {
            if (string.IsNullOrEmpty(image)) return false;
            string name = image.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? image.Substring(0, image.Length - 4) : image;
            return name.Equals("Assembly-CSharp", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Assembly-CSharp-firstpass", StringComparison.OrdinalIgnoreCase);
        }
    }

    public enum MenuEntryAction { Install, Installed, Wait, Fallback }

    public static class MenuEntryRules
    {
        /// <summary>What to do with the plank on one poll of the main menu.</summary>
        /// <param name="canClick">Our click component is registered; without it nothing we add can be clicked.</param>
        public static MenuEntryAction Decide(bool canClick, bool plankHasClickable, bool installFailedOnThisPlank)
        {
            if (!canClick) return MenuEntryAction.Fallback;   // installing would add a dead label on every poll
            if (plankHasClickable) return MenuEntryAction.Installed;
            return installFailedOnThisPlank ? MenuEntryAction.Wait : MenuEntryAction.Install;
        }
    }
}

using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Ui
{
    /// <summary>
    /// Owner 2026-12-09 (asked for this workaround): CustomizeLib (Fusion+'s plant library) draws each seed packet on its
    /// 二创植物 page as a background layer (PacketBg, the plant's default price) under the real card (Packet, the price the game
    /// charges). When the game prices the plant differently and greys the card for the level, both numbers show through.
    /// The background is given the price of the card drawn on top. Only that page (<see cref="CustomPage"/>): the game's own
    /// pages, and CustomizeLib's cards placed on them (a normal and an extra card per slot, as the game's own), stay as they are.
    /// </summary>
    public static class CustomCardPrice
    {
        /// <summary>The page CustomizeLib builds for its plants (its 二创植物 button), under the seed library's CardPagesContainer.</summary>
        public const string CustomPage = "CustomCards";

        /// <summary>The background's new price text, or null to leave it.</summary>
        /// <param name="cards">The slot's cards in drawing order (sibling order; the last is on top), with whether each is shown.
        /// The top shown card's price wins. With no card shown (every copy taken into the bank) the background is left as it is:
        /// a hidden copy's text may still be the template card's (review 2026-12-09).</param>
        public static string? NewBackground(string? background, IEnumerable<(string? Text, bool Shown)> cards)
        {
            if (background == null) return null;
            var top = cards.LastOrDefault(c => c.Shown && !string.IsNullOrWhiteSpace(c.Text));
            if (top.Text == null) return null;
            return top.Text == background ? null : top.Text;
        }
    }
}

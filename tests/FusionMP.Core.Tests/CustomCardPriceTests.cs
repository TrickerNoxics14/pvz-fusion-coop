using FusionMP.Core.Ui;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Owner 2026-12-09, Adventure 1, CustomizeLib's 二创植物 page: each custom card is a background layer (PacketBg) with
    /// the plant's default price under the real card (Packet) with the price the game charges. When the game changes the
    /// price and greys the card for the level, both numbers show through ("150" under "225"). The background takes the
    /// price of the card drawn on top. Cards are passed in the slot's drawing order (sibling order, last is on top).
    /// </summary>
    public static class CustomCardPriceTests
    {
        [Test]
        public static void CustomCardPrice_Differs_BackgroundTakesTheCardsPrice()
        {
            Check.Equal("225", CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("225", true) }));
        }

        [Test]
        public static void CustomCardPrice_Same_NothingToDo()
        {
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("150", true) }) == null, "already the same");
        }

        [Test]
        public static void CustomCardPrice_ShownCardWins_OverAHiddenCopy()
        {
            // CustomizeLib stacks one card per allowed copy; a copy taken into the bank is hidden.
            Check.Equal("190", CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("999", false), ("190", true) }));
            Check.Equal("190", CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("190", true), ("999", false) }));
        }

        [Test]
        public static void CustomCardPrice_SeveralShown_TheTopOneWins()
        {
            // Review 2026-12-09: the price shown is the one drawn last (on top), not whichever the game lists first.
            Check.Equal("300", CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("225", true), ("300", true) }));
            Check.True(CustomCardPrice.NewBackground("300", new (string?, bool)[] { ("225", true), ("300", true) }) == null, "top one already matches");
        }

        [Test]
        public static void CustomCardPrice_AllHidden_LeftAsItWas()
        {
            // Review 2026-12-09: a hidden copy's text may be the template card's; the last price set while shown stays.
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("190", false) }) == null, "one hidden copy");
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("190", false), ("75", false) }) == null, "several hidden copies");
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[0]) == null, "every copy moved to the bank");
        }

        [Test]
        public static void CustomCardPrice_NoText_LeftAlone()
        {
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[] { (null, true) }) == null, "card without a price");
            Check.True(CustomCardPrice.NewBackground("150", new (string?, bool)[] { ("  ", true) }) == null, "blank price");
            Check.True(CustomCardPrice.NewBackground(null, new (string?, bool)[] { ("225", true) }) == null, "no background text");
        }
    }
}

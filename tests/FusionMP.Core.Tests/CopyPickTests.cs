using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Owner 2026-12-03: when one player has a plant, a teammate may still take its expensive copy.</summary>
    public static partial class SessionTests
    {
        static string CopyPlants(PlayerPicks p) => string.Join(",", p.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : "")));

        [Test]
        public static void Copy_TeammateTakesOnlyTheExpensiveOne()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            rig.Host.SetHostPicks(new[] { new Pick(7, false) });
            a.SendLoaded(true, "", All50);
            a.SendPicks(new[] { new Pick(7, false), new Pick(7, true) }, false);
            rig.Pump(() => CopyPlants(Entry(rig, 1)) == "7x", "Ann has the copy only");
            // And the host cannot take the copy Ann now holds.
            rig.Host.SetHostPicks(new[] { new Pick(7, false), new Pick(7, true) });
            Check.Equal("7", CopyPlants(Entry(rig, 0)));
        }

        [Test]
        public static void Copy_CostsTwiceTheNormalCard()
        {
            // SeedLibrary <SetNormalCards>b__15_0: the duplicate's cost is the card's cost added to itself.
            Check.Equal(100, FusionMP.Core.Play.PacketBank.CardCost(50, true));
            Check.Equal(50, FusionMP.Core.Play.PacketBank.CardCost(50, false));
            Check.Equal(-1, FusionMP.Core.Play.PacketBank.CardCost(-1, true));   // no data stays no data
        }

        [Test]
        public static void Copy_OnlyTheVariantChanged_IsANewState()
        {
            PickState S(bool extra) => new PickState(1, new[] { new PlayerPicks(0, 5, true, false, new[] { new Pick(7, extra) }, Array.Empty<int>()) }, "");
            Check.True(PickSync.StateKey(S(false), 1) != PickSync.StateKey(S(true), 1), "normal and expensive differ");
        }
    }
}

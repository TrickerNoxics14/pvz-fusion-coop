using System.Linq;
using System;
using System.Collections.Generic;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void BlessingsAndCurses_VotesOnItsDifficultyMenu()
        {
            Check.True(LevelEligibility.ChoiceVotes(1, 119) && LevelEligibility.ChoiceVotes(1, 120), "both levels");
            Check.True(LevelEligibility.Proven(1, 119, out bool noPick119) && !noPick119 && LevelEligibility.Proven(1, 120, out _), "shared, with the usual card pick");
            Check.True(!LevelEligibility.ChoiceVotes(1, 118) && !LevelEligibility.ChoiceVotes(3, 119), "no others");
        }

        [Test]
        public static void ScratchOff_IsShared_WithoutACardPick()
        {
            Check.True(LevelEligibility.Proven(1, 195, out bool noPick) && noPick, "shared, no pick");
            Check.True(LevelEligibility.ScratchCards(1, 195) && !LevelEligibility.SharedCards(1, 195), "its own card, packets from the lawn");
        }

        [Test]
        public static void Upgrade_FriendClickReachesTheLawn()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var pending = new FriendPending();
            var q = pending.Upgrade(7, 0, 100)!;
            Check.True(q.Kind == ActionKind.Upgrade && q.Col == 0, "names the card");
            Check.True(pending.Upgrade(7, 0, 101) == null, "one open request per card");
            var read = (ActionRequest)RoundTrip(q);
            Check.True(read.Kind == ActionKind.Upgrade && read.Col == 0, "over the wire");
            Check.True(PlayRules.Handle(bank, lawn, read, 2).Reason == Reason.Ok && lawn.Commands.Contains("upgrade 0:2"), "the host presses the card");
            var poor = new ActionRequest(7, 9, ActionKind.Upgrade, 0, false, 0, 1, 0);
            Check.True(PlayRules.Handle(bank, lawn, poor, 2).Reason == Reason.NoSun, "the lawn's answer is the reply");
        }

        [Test]
        public static void Upgrade_CardStateOverTheWire()
        {
            var m = (UpgradeState)RoundTrip(new UpgradeState(3, new[] { new UpgradeCard(1030, 200), new UpgradeCard(5, 150) }));
            Check.True(m.LevelSeq == 3 && m.Cards.Length == 2 && m.Cards[0] == new UpgradeCard(1030, 200) && m.Cards[1].Cost == 150, "same cards");
        }

        [Test]
        public static void HostPicking_IsSaidToFriends()
        {
            string picking = FusionMP.Core.Session.UserText.SoloNotice("Dana", FusionMP.Core.Session.UserText.PickingWhy);
            Check.True(picking.Contains("Dana") && picking.Contains("choosing the plants"), "waiting for the host's pick");
            Check.True(FusionMP.Core.Session.UserText.SoloNotice("Dana", "isShooting") == FusionMP.Core.Session.UserText.HostPlayingSolo("Dana"), "a level played alone");
        }

        [Test]
        public static void Wheelbarrow_FriendMoveReachesTheLawn()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var q = new FriendPending().Wheel(7, 12, 3, 4, 100)!;
            var read = (ActionRequest)RoundTrip(q);
            Check.True(read.Kind == ActionKind.Wheel && read.EntityId == 12 && read.Row == 3 && read.Col == 4, "over the wire");
            Check.True(PlayRules.Handle(bank, lawn, read, 2).Reason == Reason.Ok && lawn.Commands.Contains("wheel 12>3,4:2"), "the host wheels it");
        }

        [Test]
        public static void SharedCard_FriendPlantsFromTheHostsBank()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var q = new FriendPending().Card(7, 3, 256, 2, 4, 100)!;
            var read = (ActionRequest)RoundTrip(q);
            Check.True(read.Kind == ActionKind.Card && read.EntityId == 3 && read.PlantType == 256 && read.Row == 2 && read.Col == 4, "over the wire");
            Check.True(PlayRules.Handle(bank, lawn, read, 2).Reason == Reason.Ok && lawn.Commands.Contains("card 3:256@2,4:2"), "the host uses its card");
            Check.True(LevelEligibility.SharedCards(1, 179) && LevelEligibility.Proven(1, 179, out bool own) && own, "gacha shares the host's cards");
            Check.True(LevelEligibility.SharedCards(1, 196) && LevelEligibility.HostPicks(1, 196) && !LevelEligibility.SharedCards(1, 1), "tower defense: the host picks");
        }

        [Test]
        public static void RandomConveyorLevels_ShareTheBelt()
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "enableAllTravelPlant", "isElementRandom" }).Distinct()
                .ToDictionary(t => t, t => t is "isConvey" or "disableSelectCard" or "isSuperRandom" or "isElementRandom" or "enableAllTravelPlant");
            var f = new LevelFlags(1, false, false, false, tags);
            Check.True(LevelEligibility.IsConveyor(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.WhyNot(f) == null, "challenges 80 and 168");
        }

        [Test]
        public static void PurgatoryGacha_VotesOnItsCards()
        {
            Check.True(LevelEligibility.CardVotes(1, 181) && !LevelEligibility.CardVotes(1, 179), "only the level with the menu");
            Check.True(LevelEligibility.SharedCards(1, 181) && LevelEligibility.Proven(1, 181, out bool own) && own, "and the host's cards");
        }

        static IMessage RoundTrip(IMessage m)
        {
            var ms = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, true)) m.Write(w);
            ms.Position = 0;
            var r = new System.IO.BinaryReader(ms);
            return m.Type == MsgType.ActionRequest ? ActionRequest.Read(r) : UpgradeState.Read(r);
        }

        [Test]
        public static void ProvenLevels_Gods()
        {
            // Every Gods level has a card screen; the host picks and everyone gets those cards (owner 2026-12-05).
            foreach (int n in new[] { 40, 41, 72, 73, 84, 85, 88, 113, 121, 130, 159, 170 })
                Check.True(LevelEligibility.HostPicks(1, n) && LevelEligibility.Proven(1, n, out bool noPick) && noPick, "host picks: " + n);
            Check.True(!LevelEligibility.HostPicks(3, 40) && !LevelEligibility.HostPicks(1, 145), "only The Gods challenges");
        }
    }
}

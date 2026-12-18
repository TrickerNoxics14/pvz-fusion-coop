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
            Check.True(!LevelEligibility.ChoiceVotes(1, 118) && !LevelEligibility.ChoiceVotes(3, 119), "no others (Survival 37, 38, 40 are TravelTests')");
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
        public static void Wheelbarrow_FriendLiftThenSetDownReachTheLawn()
        {
            // Owner 2026-12-09: the barrow is two uses for a friend too: the first lifts the plant (it leaves the lawn), the
            // second sets it down where it should go.
            var lawn = new PlayRulesTests.FakeBoard();
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var pending = new FriendPending();
            var load = (ActionRequest)RoundTrip(pending.WheelLoad(7, 12, 3, 4, 100)!);
            Check.True(load.Kind == ActionKind.WheelLoad && load.EntityId == 12 && load.Row == 3 && load.Col == 4, "the lift over the wire");
            Check.True(PlayRules.Handle(bank, lawn, load, 2).Reason == Reason.Ok && lawn.Commands.Contains("load 12:2"), "the host lifts it for player 2");
            pending.OnReply(new ActionReply(7, load.ReqId, Reason.Ok, 12));
            var unload = (ActionRequest)RoundTrip(pending.WheelUnload(7, 1, 5, 200)!);
            Check.True(unload.Kind == ActionKind.WheelUnload && unload.Row == 1 && unload.Col == 5, "the set-down over the wire");
            Check.True(PlayRules.Handle(bank, lawn, unload, 2).Reason == Reason.Ok && lawn.Commands.Contains("unload 1,5:2"), "the host sets it down for player 2");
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
        public static void TowerDefenseMode_HostPicksAndEveryoneSharesTheCards()
        {
            foreach (int n in new[] { 1, 2, 3, 27 })
            {
                Check.True(LevelEligibility.HostPicks(9, n) && LevelEligibility.SharedCards(9, n), "tower defense mode: host picks, cards shared");
                Check.True(LevelEligibility.Proven(9, n, out bool own) && own, "shared, with the host's cards");
                Check.True(!LevelEligibility.PanSync(9, n), "the pan is not held for friends on a host-picks level");
            }
        }

        [Test]
        public static void TowerUpgradeAndFacing_GoToTheHost()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var q = new FriendPending().TowerUpgrade(7, 12, 2, 100)!;
            var read = (ActionRequest)RoundTrip(q);
            Check.True(read.Kind == ActionKind.TowerUpgrade && read.EntityId == 12 && read.Col == 2, "over the wire");
            Check.True(PlayRules.Handle(bank, lawn, read, 1).Reason == Reason.Ok && lawn.Commands.Contains("tower 12:2@1"), "the host upgrades it");
            Check.True(PlayRules.Handle(bank, lawn, read with { Col = 4 }, 1).Reason == Reason.Refused, "no such choice");
            var faced = (ActionRequest)RoundTrip(new FriendPending().Card(7, 0, 256, 2, 4, 100)! with { Facing = 3 });
            Check.True(faced.Facing == 3, "the friend's facing travels with the request");
            PlayRules.Handle(bank, lawn, faced, 1);
            Check.True(lawn.Facing == 3, "the host is told the facing before planting");
            var v = (VisualBatch)RoundTrip(new VisualBatch(7, 1, new[] { VisualEvent.Tower(12, 2, 1) }));
            Check.True(v.Events[0].Kind == VisualKind.Tower && v.Events[0].Id == 12 && v.Events[0].A == 2 && v.Events[0].B == 1, "a tower's level and facing reach friends");
        }

        [Test]
        public static void TowerWin_AdvancesOnlyTheCurrentLevel()
        {
            Check.True(Reward.TowerAdvances(22, 22), "winning the current tower level advances the counter");
            Check.True(!Reward.TowerAdvances(1, 22), "a level below the counter changes nothing");
            Check.True(!Reward.TowerAdvances(23, 22), "a level above it is not reachable this way");
            Check.True(!Reward.TowerAdvances(-1, -1), "no level");
        }

        [Test]
        public static void FriendCanLeaveEveryBoardTypeItCanBeBroughtInto()
        {
            foreach (int type in new[] { 0, 1, 2, 3, 9 }) Check.True(LevelEligibility.CanTearDown(type), "type " + type);
            foreach (int type in new[] { -1, 4, 10, 66 }) Check.True(!LevelEligibility.CanTearDown(type), "type " + type);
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
            return m.Type == MsgType.ActionRequest ? ActionRequest.Read(r) : m.Type == MsgType.VisualBatch ? VisualBatch.Read(r) : UpgradeState.Read(r);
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

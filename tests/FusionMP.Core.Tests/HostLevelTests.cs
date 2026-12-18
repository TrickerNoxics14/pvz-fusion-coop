using System.Collections.Generic;
using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class HostLevelTests
    {
        static string Name(byte id) => new[] { "Host", "Ann", "Bob", "Cy" }[id];

        // 10 slots split over the order; forced cards given as (id, plant) in deal order.
        static HostLevel Make(byte[] order, int total = 10, (byte, int)[]? forced = null, long now = 0)
        {
            var shares = SlotSplit.Shares(total, order);
            var enter = LevelMessageTests.SampleEnter() with
            {
                LevelSeq = 1, TotalSlots = (byte)total,
                Shares = order.Select(id => (id, (byte)shares[id])).ToArray(),
                Forced = forced ?? Array.Empty<(byte, int)>(),
            };
            return new HostLevel(1, enter, order, now, Name);
        }

        static Pick P(int plant, bool extra = false) => new Pick(plant, extra);
        static void Load(HostLevel l, byte id, params int[] unlocked) => l.OnLoaded(id, new LevelLoaded(1, true, "", unlocked.Length > 0 ? unlocked : Enumerable.Range(1, 50).ToArray()));
        static PlayerPicks Of(HostLevel l, byte id) => l.State().Players.Single(p => p.Id == id);
        static string Plants(PlayerPicks p) => string.Join(",", p.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : "")));

        [Test]
        public static void HostLevel_ChallengeCards_AreUsableWithoutBeingUnlocked()
        {
            // A challenge hands out its own cards: the friend dealt one gets a packet even when it is not unlocked (162).
            var forced = new (byte, int)[] { (1, 244) };
            var l = Make(new byte[] { 0, 1 }, forced: forced);
            var enter = l.Enter with { LevelType = 1 };
            var c = new HostLevel(1, enter, new byte[] { 0, 1 }, 0, Name);
            Load(c, 1, 1, 2);
            Check.True(c.Cards(1)!.Value.Unlocked.Contains(244), "a challenge's card");
            var a = new HostLevel(1, enter with { LevelType = 0 }, new byte[] { 0, 1 }, 0, Name);
            Load(a, 1, 1, 2);
            Check.True(!a.Cards(1)!.Value.Unlocked.Contains(244), "an Adventure dealt card still needs unlocking");
        }

        [Test]
        public static void HostLevel_Gacha_EveryoneKeepsExactlyOneGiftCard()
        {
            var order = new byte[] { 0, 1, 2 };
            HostLevel Gacha()
            {
                var made = Make(order, forced: LevelEligibility.GachaCards(order));
                return new HostLevel(1, made.Enter with { LevelType = 1 }, order, 0, Name);
            }
            string Dealt(HostLevel l, byte id) => string.Join(",", Of(l, id).Forced);

            var left = Gacha(); left.RemovePlayer(2);
            Check.Equal(("256", "256"), (Dealt(left, 0), Dealt(left, 1)));   // not stacked on anyone

            var late = Gacha(); late.AddLate(3);
            Check.Equal("256", Dealt(late, 3));
            Check.True(late.EnterNow().Forced.Contains(((byte)3, 256)), "its card screen is told");

            var back = Gacha();
            var saved = back.Drop(1)!;
            back.Restore(1, saved);
            Check.Equal("256", Dealt(back, 1));
        }

        [Test]
        public static void Eligibility_HammerChallenge()
        {
            var tags = LevelEligibility.BlockingTags.ToDictionary(t => t, t => t == "disableInInterlude");
            tags["isHammerZombie"] = true;
            var f = new LevelFlags(1, true, false, false, tags);
            Check.True(LevelEligibility.IsHammer(f) && LevelEligibility.WhyNot(f) == null, "hammer level is shared");
            Check.True(LevelEligibility.WhyNot(f with { LevelType = 0 }) != null || !LevelEligibility.IsHammer(f with { LevelType = 0 }), "not as an adventure");
            var conveyor = new Dictionary<string, bool>(tags) { ["isConvey"] = true };
            Check.True(!LevelEligibility.IsHammer(f with { BoardTags = conveyor }), "another blocking tag still blocks");
        }

        [Test]
        public static void Eligibility_IZombieChallenge()
        {
            var tags = LevelEligibility.BlockingTags.ToDictionary(t => t, t => t == "disableInInterlude");
            tags["Iz_ai"] = true;
            var f = new LevelFlags(1, true, false, false, tags);
            Check.True(LevelEligibility.IsIZombie(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(LevelEligibility.NoCardPick(f), "no card pick");
            Check.True(!LevelEligibility.IsIZombie(f with { LevelType = 2 }), "the sandbox type is not this");
        }

        [Test]
        public static void Eligibility_AdventureConveyor()
        {
            // Probe m2: levels 27, 36, 45 are tagged isConvey + disableSelectCard, and start by themselves.
            var tags = LevelEligibility.BlockingTags.ToDictionary(t => t, t => t == "isConvey" || t == "disableSelectCard");
            var f = new LevelFlags(0, false, false, false, tags);
            Check.True(LevelEligibility.IsConveyor(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.WhyNot(f) == null, "shared");
            tags["disableInInterlude"] = true;
            Check.True(LevelEligibility.IsConveyor(f), "with or without the interlude");
            tags["isBoss"] = true;
            Check.True(!LevelEligibility.IsConveyor(f), "a boss belt is not this");
            tags["isBoss"] = false;
            Check.True(LevelEligibility.IsConveyor(f with { LevelType = 1 }), "a conveyor minigame too");
            Check.True(!LevelEligibility.IsConveyor(f with { LevelType = 2 }), "not a puzzle");
            var mini = new Dictionary<string, bool>(tags) { ["bungiBattle"] = true, ["isSquash"] = true, ["isNight"] = true, ["isRoof"] = true };
            Check.True(LevelEligibility.IsConveyor(f with { LevelType = 1, BoardTags = mini }), "minigame rules on a belt");
            Check.True(!LevelEligibility.IsConveyor(f with { BoardTags = new Dictionary<string, bool>(mini) { ["isBoss"] = true } }), "but an adventure boss belt is not this");
            // Dr. Zomboss on a belt (challenge 77, owner 2026-12-10 "level 77 first"): played together, the boss's own
            // choices are the host's (LogicBlocks) and its parts come over.
            Check.True(LevelEligibility.IsConveyor(f with { LevelType = 1, BoardTags = new Dictionary<string, bool>(mini) { ["isBoss"] = true } }), "a boss fight on a belt is shared");
            Check.True(LevelEligibility.IsConveyor(f with { LevelType = 1, BoardTags = new Dictionary<string, bool>(mini) { ["isBoss2"] = true } }), "the second boss too");
            mini["isChess"] = true;
            Check.True(!LevelEligibility.IsConveyor(f with { LevelType = 1, BoardTags = mini }), "another game stays solo");
            Check.True(!LevelEligibility.IsConveyor(f with { HasLevelData = true }), "a preset level is not this");
            tags.Remove("isSeedRain");
            Check.True(!LevelEligibility.IsConveyor(f), "an unknown tag counts as blocking");
        }

        [Test]
        public static void HostLevel_Cards_GiveAcceptedPicksForcedAndUnlocked()
        {
            // Plan 3b Task 4: the host builds a friend's seed packets from these at Let's Rock.
            var l = Make(new byte[] { 0, 1 }, forced: new (byte, int)[] { (1, 7), (1, 40) });
            Load(l, 1, 1, 2, 7);
            l.OnPicks(1, new MyPicks(1, new[] { P(1), P(2, true), P(3) }, true));   // 3 is locked: not accepted
            var c = l.Cards(1);
            Check.True(c != null, "Ann has cards");
            Check.Equal("1,2x", string.Join(",", c!.Value.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : ""))));
            Check.Equal("7,40", string.Join(",", c.Value.Forced));
            Check.True(c.Value.Unlocked.SetEquals(new[] { 1, 2, 7 }), "unlocked as the friend's game sent them");
            Check.True(l.Cards(0) == null, "the host plays its own cards");
            Check.True(l.Cards(9) == null, "nobody");
        }

        [Test]
        public static void HostLevel_DuplicatePlant_RejectedForSecond()
        {
            var l = Make(new byte[] { 0, 1 });
            Load(l, 1);
            l.SetHostPicks(new[] { P(5) }, true);
            // The host's own card is refused; the expensive copy of it is another card (owner 2026-12-03).
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(5), P(5, true), P(6) }, false)), "rejected");
            Check.Equal("5x,6", Plants(Of(l, 1)));
            Check.Equal("5", Plants(Of(l, 0)));
        }

        [Test]
        public static void HostLevel_LockedPlant_Rejected()
        {
            var l = Make(new byte[] { 0, 1 });
            Load(l, 1, 1, 2, 3);
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(2), P(9) }, false)), "rejected");
            Check.Equal("2", Plants(Of(l, 1)));
        }

        [Test]
        public static void HostLevel_OverShare_Rejected()
        {
            var l = Make(new byte[] { 0, 1, 2 });   // 4/3/3
            Load(l, 1);
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(1), P(2), P(3), P(4) }, false)), "rejected");
            Check.Equal("1,2,3", Plants(Of(l, 1)));
        }

        [Test]
        public static void HostLevel_ForcedCountsAgainstShare()
        {
            var l = Make(new byte[] { 0, 1 }, 6, new (byte, int)[] { (0, 40), (1, 41) });   // 3/3, one forced each
            Load(l, 1);
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(1), P(2), P(3) }, false)), "third free card does not fit");
            Check.Equal("1,2", Plants(Of(l, 1)));
            Check.Equal("41", string.Join(",", Of(l, 1).Forced));
        }

        [Test]
        public static void HostLevel_ReadyLocksPicks()
        {
            var l = Make(new byte[] { 0, 1 });
            Load(l, 1);
            Check.True(l.OnPicks(1, new MyPicks(1, new[] { P(1) }, true)), "ready with one");
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(1), P(2) }, true)), "change while ready refused");
            Check.Equal("1", Plants(Of(l, 1)));
            Check.True(l.OnPicks(1, new MyPicks(1, new[] { P(1), P(2) }, false)), "unready and change");
            Check.Equal("1,2", Plants(Of(l, 1)));
            Check.True(!Of(l, 1).Ready, "not ready");
        }

        [Test]
        public static void HostLevel_ReadyWithEmptySlots_Allowed()
        {
            var l = Make(new byte[] { 0, 1 });
            Load(l, 1, 7);
            Check.True(l.OnPicks(1, new MyPicks(1, Array.Empty<Pick>(), true)), "ready with nothing");
            Check.True(l.TryStart(1000).Start, "can start");
        }

        [Test]
        public static void HostLevel_PicksBeforeLoaded_Rejected()
        {
            var l = Make(new byte[] { 0, 1 });
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { P(1) }, true)), "not loaded yet");
            Check.Equal(0, Of(l, 1).Picks.Length);
        }

        [Test]
        public static void HostLevel_StartWaitsForReady()
        {
            var l = Make(new byte[] { 0, 1, 2 });
            Load(l, 1); Load(l, 2);
            l.OnPicks(1, new MyPicks(1, Array.Empty<Pick>(), true));
            var v = l.TryStart(1000);
            Check.True(!v.Start, "not started");
            Check.Equal(UserText.WaitingReady("Bob"), v.Refusal);
            Check.Equal("Waiting for Bob to be ready.", UserText.WaitingReady("Bob"));
            Check.Equal(UserText.WaitingReady("Bob"), l.State().Waiting);
        }

        [Test]
        public static void HostLevel_NotLoaded30s_SecondPressStartsWithout()
        {
            var l = Make(new byte[] { 0, 1, 2 }, now: 0);
            Load(l, 1);
            l.OnPicks(1, new MyPicks(1, Array.Empty<Pick>(), true));
            var a = l.TryStart(29_999);
            Check.Equal("Waiting for Bob to load.", a.Refusal);
            var b = l.TryStart(30_000);
            Check.True(!b.Start, "first press after 30 s only warns");
            Check.Equal("Bob still hasn't loaded. Press Let's Rock again to start without them.", b.Refusal);
            var c = l.TryStart(35_000);
            Check.True(c.Start, "second press starts");
            Check.Equal("2", string.Join(",", c.Without));
            Check.Equal("0,1", string.Join(",", l.InLevel));
            Check.Equal(5, (int)Of(l, 1).Share);
        }

        [Test]
        public static void HostLevel_StartWithoutArm_Expires()
        {
            var l = Make(new byte[] { 0, 1 }, now: 0);
            l.TryStart(30_000);
            Check.True(!l.TryStart(41_000).Start, "a press 11 s later only warns again");
        }

        [Test]
        public static void HostLevel_RemovePlayer_ResplitsAndClearsReady()
        {
            var l = Make(new byte[] { 0, 1, 2 });   // 4/3/3
            Load(l, 1); Load(l, 2);
            l.OnPicks(1, new MyPicks(1, new[] { P(1) }, true));
            l.OnPicks(2, new MyPicks(1, new[] { P(2) }, true));
            l.RemovePlayer(1);
            Check.Equal("0,2", string.Join(",", l.InLevel));
            Check.Equal(5, (int)Of(l, 0).Share); Check.Equal(5, (int)Of(l, 2).Share);
            Check.True(!Of(l, 2).Ready, "ready cleared");
            Check.Equal("2", Plants(Of(l, 2)));
        }

        [Test]
        public static void HostLevel_RemovePlayer_RedealsForcedAndTrims()
        {
            // 3 players, 6 slots (2/2/2), 3 forced: one each. Ann leaves: 3/3, host gets 2 forced, Bob 1.
            var l = Make(new byte[] { 0, 1, 2 }, 6, new (byte, int)[] { (0, 40), (1, 41), (2, 42) });
            Load(l, 2);
            l.SetHostPicks(new[] { P(1) }, true);
            l.RemovePlayer(1);
            Check.Equal("40,42", string.Join(",", Of(l, 0).Forced));
            Check.Equal("41", string.Join(",", Of(l, 2).Forced));
            Check.Equal("1", Plants(Of(l, 0)));
        }

        [Test]
        public static void HostLevel_FailedLoad_RemovesPlayer()
        {
            var l = Make(new byte[] { 0, 1, 2 });
            l.OnLoaded(1, new LevelLoaded(1, false, "board busy", Array.Empty<int>()));
            Check.Equal("0,2", string.Join(",", l.InLevel));
        }

        [Test]
        public static void HostLevel_NewEnter_ResetsState()
        {
            var a = Make(new byte[] { 0, 1 });
            Load(a, 1);
            a.OnPicks(1, new MyPicks(1, new[] { P(3) }, true));
            var b = Make(new byte[] { 0, 1 });
            Check.True(!Of(b, 1).Loaded && !Of(b, 1).Ready && Of(b, 1).Picks.Length == 0, "fresh level starts empty");
        }

        [Test]
        public static void UserText_Names_Joined()
        {
            Check.Equal("Ann", UserText.Names(new[] { "Ann" }));
            Check.Equal("Ann and Bob", UserText.Names(new[] { "Ann", "Bob" }));
            Check.Equal("Ann, Bob and Cy", UserText.Names(new[] { "Ann", "Bob", "Cy" }));
        }
    }
}

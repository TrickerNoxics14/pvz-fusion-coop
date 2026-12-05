using System;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static ModifierVote Vote(long now = 1000) => new ModifierVote(5, now);
        static readonly byte[] Three = { 0, 1, 2 };

        [Test]
        public static void Vote_MostVotesWins_WhenEveryoneHasVoted()
        {
            var v = Vote();
            v.Cast(1, 2); v.Cast(2, 2);
            Check.True(v.Result(Three, 1100, new Random(1)) == null, "the host has not voted");
            v.Cast(0, 4);
            Check.Equal(2, v.Result(Three, 1100, new Random(1))!.Value);
            Check.Equal("0,0,2,0,1", string.Join(",", v.Counts(Three)));
        }

        [Test]
        public static void Vote_TieGoesToTheHost_ElseOneOfTheTied()
        {
            var v = Vote();
            v.Cast(0, 3); v.Cast(1, 1);
            Check.Equal(3, v.Result(new byte[] { 0, 1 }, 1100, new Random(1))!.Value);
            var w = Vote();
            w.Cast(0, 0); w.Cast(1, 1); w.Cast(2, 1); w.Cast(3, 2); w.Cast(4, 2);
            int got = w.Result(new byte[] { 0, 1, 2, 3, 4 }, 1100, new Random(1))!.Value;
            Check.True(got == 1 || got == 2, "one of the tied, not the host's: " + got);
        }

        [Test]
        public static void Vote_AfterThirtySecondsTheVotesInCount_NoVotesStaysOpen()
        {
            var v = Vote();
            Check.True(v.Result(Three, 1000 + ModifierVote.WaitMs + 1, new Random(1)) == null, "nobody voted");
            v.Cast(1, 3);
            Check.True(v.Result(Three, 1000 + ModifierVote.WaitMs - 1, new Random(1)) == null, "still waiting");
            Check.Equal(3, v.Result(Three, 1000 + ModifierVote.WaitMs, new Random(1))!.Value);
            Check.Equal(2, v.Waiting(Three));
        }

        [Test]
        public static void Vote_LeaversAndNonsenseDoNotCount()
        {
            var v = Vote();
            v.Cast(0, 1); v.Cast(2, 4); v.Cast(1, 9); v.Cast(1, -1);
            Check.Equal(1, v.Result(new byte[] { 0 }, 1100, new Random(1))!.Value);   // players 1 and 2 left
            v.Cast(0, 2);
            Check.Equal(2, v.Result(new byte[] { 0 }, 1100, new Random(1))!.Value);   // a vote can be changed
        }

        [Test]
        public static void Vote_ListsWhoPickedWhat()
        {
            var v = Vote();
            v.Cast(2, 1); v.Cast(0, 3); v.Cast(9, 0);
            Check.Equal("0:3,2:1", string.Join(",", System.Linq.Enumerable.Select(v.Picks(Three), p => p.Player + ":" + p.Option)));
        }

        [Test]
        public static void Ballot_AndCast_RoundTrip()
        {
            var b = (ModifierBallot)Decoded(new ModifierBallot(4, 7, new[] { "[A] one", "Skip" }, new byte[] { 2, 0 }, 1, 25)
                { Cards = new[] { ("AdvBuff", 12) }, Votes = new (byte, byte)[] { (0, 0), (3, 0) } });
            Check.Equal("[A] one|Skip|2,0|1|25|7", string.Join("|", b.Options) + "|" + string.Join(",", b.Counts) + "|" + b.Waiting + "|" + b.Seconds + "|" + b.VoteId);
            Check.Equal("AdvBuff=12|0:0,3:0", string.Join(",", System.Linq.Enumerable.Select(b.Cards, x => x.Kind + "=" + x.Value)) + "|" + string.Join(",", System.Linq.Enumerable.Select(b.Votes, v => v.Player + ":" + v.Option)));
            var c = (ModifierCast)Decoded(new ModifierCast(4, 7, 1));
            Check.True(c.LevelSeq == 4 && c.VoteId == 7 && c.Option == 1, "cast");
        }

        [Test]
        public static void Ballot_ReachesFriends_AndTheirVotesReachTheHost()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            rig.Host.SendMirror(new ModifierBallot(seq, 1, new[] { "x", "Skip" }, new byte[] { 0, 0 }, 2, 30));
            rig.Pump(() => a.Ballot?.VoteId == 1, "ballot");
            a.SendCast(new ModifierCast(seq, 1, 1));
            (byte Player, ModifierCast Cast) got = default;
            rig.Pump(() => rig.Host.Casts.TryDequeue(out got), "cast");
            Check.True(got.Cast.Option == 1 && got.Player == a.MyId, "from that friend");
            rig.Host.EndLevel(FusionMP.Core.Level.LevelEndReason.Left);
            rig.Pump(() => a.Ballot == null, "no vote box left after the level");
        }
    }
}

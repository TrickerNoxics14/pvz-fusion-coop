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
        public static void Scratch_RoundTrip()
        {
            var s = (ScratchState)Decoded(new ScratchState(4, 2, 3, 62, 750, new[] { ((byte)1, 17), ((byte)3, 5) }));
            Check.Equal("4|2|3|62|750|1:17,3:5", $"{s.LevelSeq}|{s.MenuId}|{s.Card}|{s.Cost}|{s.FirstCost}|" + string.Join(",", System.Linq.Enumerable.Select(s.Cells, c => c.Flags + ":" + c.Type)));
            var i = (ScratchInput)Decoded(new ScratchInput(4, 2, 1, ScratchKind.Stroke, 7, new ushort[] { 100, 65535 }));
            Check.Equal("4|2|1|Stroke|7|100,65535", $"{i.LevelSeq}|{i.MenuId}|{i.Player}|{i.Kind}|{i.Index}|" + string.Join(",", i.Points));
        }

        [Test]
        public static void Scratch_TooMuch_Refused()
        {
            Check.True(Throws(() => Decoded(new ScratchState(1, 1, 1, 0, 0, new (byte, int)[ScratchState.MaxCells + 1]))), "cells");
            Check.True(Throws(() => Decoded(new ScratchInput(1, 1, 0, ScratchKind.Stroke, 0, new ushort[ScratchInput.MaxValues + 2]))), "points");
            Check.True(Throws(() => Decoded(new ScratchInput(1, 1, 0, ScratchKind.Stroke, 0, new ushort[1]))), "half a point");
        }

        static bool Throws(System.Action a) { try { a(); return false; } catch (System.Exception) { return true; } }

        [Test]
        public static void Scratch_GoesBothWays_AndEndsWithTheLevel()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            uint seq = rig.Host.LevelSeq;
            rig.Host.SendMirror(new ScratchState(seq, 1, 2, 62, 250, new[] { ((byte)1, 3) }));
            rig.Host.SendMirror(new ScratchInput(seq, 1, 0, ScratchKind.Stroke, 0, new ushort[] { 1, 2 }));
            rig.Pump(() => a.Scratch?.MenuId == 1 && a.Strokes.Count == 1, "state and stroke");
            // The host's player id is ignored from a friend: the connection says who it is.
            a.SendScratch(new ScratchInput(seq, 1, 9, ScratchKind.Finish, 0, System.Array.Empty<ushort>()));
            (byte Player, ScratchInput Input) got = default;
            rig.Pump(() => rig.Host.Scratches.TryDequeue(out got), "input");
            Check.True(got.Input.Kind == ScratchKind.Finish && got.Player == a.MyId, "from that friend");
            rig.Host.EndLevel(FusionMP.Core.Level.LevelEndReason.Left);
            rig.Pump(() => a.Scratch == null && a.Strokes.Count == 0, "gone with the level");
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

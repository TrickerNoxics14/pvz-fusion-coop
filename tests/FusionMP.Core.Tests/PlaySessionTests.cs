using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static ActionRequest Req(uint seq, ushort id) => new ActionRequest(seq, id, ActionKind.Plant, 0, false, 1, 1, 0);

        static List<ActionReply> Replies(JoinSession j)
        {
            var l = new List<ActionReply>();
            while (j.Replies.Count > 0) l.Add(j.Replies.Dequeue());
            return l;
        }

        [Test]
        public static void Play_Request_ReachesHostQueue_ReplyReachesFriend()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            Check.True(a.Request(Req(a.Level.Seq, 1)), "sent");
            rig.Pump(() => rig.Host.Actions.Count == 1, "host has the request");
            var (who, q) = rig.Host.Actions.Dequeue();
            Check.Equal((byte)1, who); Check.Equal((ushort)1, q.ReqId);
            rig.Host.Reply(who, new ActionReply(q.LevelSeq, q.ReqId, Reason.Ok, 0));
            rig.Host.SendPackets(who, new PacketState(q.LevelSeq, new[] { new Packet(0, false, 100, 7.5f, 0f, 1, 0, 0) }));
            var got = new List<ActionReply>();
            rig.Pump(() => { got.AddRange(Replies(a)); return got.Count == 1 && a.Packets.Count == 1; }, "reply and packets");
            Check.Equal(Reason.Ok, got[0].Reason);
            Check.Equal(1, a.Packets.Dequeue().Packets.Length);
        }

        [Test]
        public static void Play_BeltState_ReachesItsFriend()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.SendBelt(1, new BeltState(a.Level.Seq, new[] { new BeltCard(1, 13) }));
            rig.Pump(() => a.Belt.Count == 1, "belt");
            Check.Equal(13, a.Belt.Dequeue().Cards[0].Type);
        }

        /// <summary>Goes out as a BeltPose but its bytes are the reader's worst case (a NaN card x): what a buggy or old host could send.</summary>
        sealed record BadBeltPoseBytes : IMessage
        {
            public MsgType Type => MsgType.BeltPose;
            public void Write(System.IO.BinaryWriter w)
            {
                w.Write(0u); w.Write(1u); w.Write(0f); w.Write(0f); w.Write((ushort)1);
                w.Write(1u); w.Write(float.NaN); w.Write((byte)0); w.Write((byte)0);
            }
        }

        [Test]
        public static void Play_BadBeltPose_IsDroppedAndLogged_ConnectionStays()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.SendMirrorTo(1, new BadBeltPoseBytes());
            rig.Host.SendBeltPose(1, new BeltPose(a.Level.Seq, 5, 1f, 0f, new[] { new BeltPoseCard(1, 2f, 0) }));
            rig.Pump(() => a.BeltPoses.Count == 1, "the good pose after the bad one");
            Check.True(a.State == JoinState.InLobby, "still connected to the host");
            Check.Equal(5u, a.BeltPoses.Dequeue().HostTick);
            Check.True(Has(rig.JoinLog, "bad belt pose"), "the drop was logged");
        }

        [Test]
        public static void Play_ToolState_ReachesItsFriendOnly_InItsLevel()
        {
            // Owner 2026-12-09: each player's own tool recharge; the host tells only that player.
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.SendTools(1, new ToolState(a.Level.Seq + 7, ToolKind.Glove, 10f, 0f, -1));   // an old or wrong level: dropped
            rig.Host.SendTools(1, new ToolState(a.Level.Seq, ToolKind.Glove, 10f, 2.5f, -1));
            rig.Pump(() => a.Tools.Count == 1, "tool state");
            var t = a.Tools.Dequeue();
            Check.True(t.Tool == ToolKind.Glove && t.Cd == 2.5f && t.FullCd == 10f, $"the glove's own recharge ({t})");
            Check.Equal(0, a.Tools.Count);
        }

        [Test]
        public static void Play_StaleOrUnstarted_RepliesStale()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            Check.True(!a.Request(Req(0, 1)), "no level: not sent");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            Check.True(!a.Request(Req(a.Level.Seq, 2)), "before Let's Rock: not sent");
            a.SendLoaded(true, "", All50);
            a.SendPicks(Array.Empty<Pick>(), true);
            rig.Pump(() => rig.Host.Level!.State().Players.Single(p => p.Id == 1).Ready, "Ann ready");
            Check.True(rig.Host.TryStart().Start, "started");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann started");
            // A request for an older level reaches the host (a friend lagging behind) and is answered Stale.
            Check.True(a.Request(Req(a.Level.Seq - 1, 3)), "sent (the friend only checks it is in a started level)");
            var got = new List<ActionReply>();
            rig.Pump(() => { got.AddRange(Replies(a)); return got.Count == 1; }, "stale reply");
            Check.Equal(Reason.Stale, got[0].Reason); Check.Equal((ushort)3, got[0].ReqId);
            Check.Equal(0, rig.Host.Actions.Count);
            // Requests still queued when the level ends are answered Stale before LevelEnd.
            Check.True(a.Request(Req(a.Level.Seq, 4)), "sent");
            rig.Pump(() => rig.Host.Actions.Count == 1, "queued");
            rig.Host.EndLevel(LevelEndReason.Finished);
            rig.Pump(() => { got.AddRange(Replies(a)); return got.Count == 2; }, "stale at end");
            Check.Equal(Reason.Stale, got[1].Reason); Check.Equal((ushort)4, got[1].ReqId);
            Check.Equal(0, rig.Host.Actions.Count);
        }

        [Test]
        public static void Play_TwoFriends_OwnRepliesAndOwnRateCap()
        {
            // 3-4 players (design): each friend's requests are queued with its own id, each gets only its own replies,
            // and one friend's flood does not make another friend Busy.
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null && b.Level.Enter != null, "enter");
            foreach (var j in new[] { a, b }) { j.SendLoaded(true, "", All50); j.SendPicks(Array.Empty<Pick>(), true); }
            rig.Pump(() => rig.Host.Level!.State().Players.Where(p => p.Id != 0).All(p => p.Ready), "both ready");
            Check.True(rig.Host.TryStart().Start, "started");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started && b.Level.Phase == JoinPhase.Started, "both started");

            for (ushort i = 1; i <= 25; i++) a.Request(Req(a.Level.Seq, i));   // Ann floods
            for (ushort i = 1; i <= 3; i++) b.Request(Req(b.Level.Seq, (ushort)(100 + i)));
            var ra = new List<ActionReply>(); var rb = new List<ActionReply>();
            rig.Pump(() => { ra.AddRange(Replies(a)); rb.AddRange(Replies(b)); return ra.Count == 5 && rig.Host.Actions.Count == 23; }, "Ann's extra five Busy, 20 + 3 queued");
            Check.True(ra.All(x => x.Reason == Reason.Busy), "Ann's five are Busy");
            Check.Equal(0, rb.Count);   // Bob is not Busy
            var queued = rig.Host.Actions.ToList();
            Check.Equal(20, queued.Count(q => q.Player == 1));
            Check.True(queued.Where(q => q.Player == 2).Select(q => q.Request.ReqId).SequenceEqual(new ushort[] { 101, 102, 103 }), "Bob's three, in order");

            rig.Host.Actions.Clear();
            rig.Host.Reply(2, new ActionReply(b.Level.Seq, 101, Reason.Ok, 0));
            rig.Pump(() => { rb.AddRange(Replies(b)); return rb.Count == 1; }, "Bob's reply");
            Check.Equal((ushort)101, rb[0].ReqId);
            Check.Equal(0, Replies(a).Count);   // Ann does not get Bob's reply
        }

        [Test]
        public static void Play_Flood_RepliesBusy()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            for (ushort i = 1; i <= 25; i++) Check.True(a.Request(Req(a.Level.Seq, i)), "sent " + i);
            var got = new List<ActionReply>();
            rig.Pump(() => { got.AddRange(Replies(a)); return rig.Host.Actions.Count == HostSession.MaxActionsPerSecond && got.Count == 5; }, "20 queued, 5 busy");
            Check.True(got.All(x => x.Reason == Reason.Busy), "the extra five are Busy");
            Check.True(got.Select(x => x.ReqId).SequenceEqual(Enumerable.Range(21, 5).Select(x => (ushort)x)), "the last five");
            Check.True(Has(rig.HostLog, "busy"), "logged");
            // Final review: a flood must not write a log line per request (one per second per player, with a count).
            for (ushort i = 100; i < 160; i++) a.Request(Req(a.Level.Seq, i));
            rig.Pump(() => { got.AddRange(Replies(a)); return got.Count == 65; }, "every request still answered");
            int lines = rig.HostLog.SnapshotRing().Count(e => e.Message.Contains("busy"));
            Check.True(lines <= 2, $"busy logged {lines} times for 65 refused requests");
            // A second later the window is open again.
            rig.Host.Actions.Clear();
            rig.Advance(1001);
            Check.True(a.Request(Req(a.Level.Seq, 26)), "sent");
            rig.Pump(() => rig.Host.Actions.Count == 1, "accepted after a second");
        }
    }
}

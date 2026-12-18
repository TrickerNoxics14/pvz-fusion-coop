using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static ActionRequest Tool(ushort id, ActionKind kind = ActionKind.Hammer) => new ActionRequest(1, id, kind, 0, false, 0, 0, 0);

        [Test]
        public static void HostBusy_TravelsAndHasItsOwnText()
        {
            var r = (ActionReply)Decoded(new ActionReply(3, 9, Reason.HostBusy, 0));
            Check.True(r.Reason == Reason.HostBusy && r.ReqId == 9, "the reply arrives as it was sent");
            Check.True(UserText.PlayRefused(Reason.HostBusy).Contains("holding") && !UserText.PlayRefused(Reason.HostBusy).Contains("recharg") && !UserText.PlayRefused(Reason.HostBusy).Contains("clicks"),
                "the friend is told the host's hand is full, not that the tool recharges or that they clicked too much");
        }

        [Test]
        public static void HostBusy_RequestsWaitForTheHostsHandInsteadOfFailing()
        {
            // A human host holds a seed packet or a plant most of the time: a friend's hammer must not fail for that (session 2026-12-06).
            var retry = new PlayRetry();
            bool busy = true; var done = new List<(ushort Id, Reason Why)>();
            ActionReply Handle(byte who, ActionRequest q) => new ActionReply(q.LevelSeq, q.ReqId, busy ? Reason.HostBusy : Reason.Ok, 0);
            void Deliver(byte who, ActionRequest q, ActionReply r) => done.Add((q.ReqId, r.Reason));
            retry.Hold(1, Tool(1), 0); retry.Hold(2, Tool(2, ActionKind.WheelLoad), 10);
            retry.Pump(100, Handle, Deliver);
            Check.True(done.Count == 0 && retry.Count == 2, "still waiting while the host holds something");
            busy = false;
            retry.Pump(400, Handle, Deliver);
            Check.Equal("1:Ok,2:Ok", string.Join(",", done.Select(d => d.Id + ":" + d.Why)));
            Check.True(retry.Count == 0, "nothing left waiting");
        }

        [Test]
        public static void HostBusy_AFriendWhoLeftHasTheirWaitingRequestsDropped()
        {
            var retry = new PlayRetry();
            var done = new List<byte>();
            retry.Hold(1, Tool(1), 0); retry.Hold(2, Tool(2), 0);
            Check.Equal(1, retry.DropPlayers(who => who == 1));
            retry.Pump(1, (w, q) => new ActionReply(q.LevelSeq, q.ReqId, Reason.Ok, 0), (w, q, r) => done.Add(w));
            Check.Equal("2", string.Join(",", done));
        }

        [Test]
        public static void HostBusy_GivesUpAfterAFewSeconds_AndSaysSo()
        {
            var retry = new PlayRetry();
            var done = new List<(ushort Id, Reason Why)>();
            ActionReply Handle(byte who, ActionRequest q) => new ActionReply(q.LevelSeq, q.ReqId, Reason.HostBusy, 0);
            void Deliver(byte who, ActionRequest q, ActionReply r) => done.Add((q.ReqId, r.Reason));
            retry.Hold(1, Tool(7), 1000);
            retry.Pump(1000 + PlayRetry.MaxWaitMs - 1, Handle, Deliver);
            Check.True(done.Count == 0, "not yet");
            retry.Pump(1000 + PlayRetry.MaxWaitMs, Handle, Deliver);
            Check.True(done.Count == 1 && done[0].Why == Reason.HostBusy && retry.Count == 0, "told so after the wait");
            retry.Hold(1, Tool(8), 9000); retry.Clear();
            retry.Pump(99999, Handle, Deliver);
            Check.True(done.Count == 1, "a level change drops what was waiting");
        }
    }
}

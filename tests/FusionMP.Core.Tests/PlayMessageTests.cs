using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Plan 3b Task 3: a friend's plant, shovel and collect requests, the host's replies and packet states.</summary>
    public static class PlayMessageTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static string Hex(IMessage m) => Convert.ToHexString(MessageCodec.ToPayload(m)).ToLowerInvariant();
        static IMessage Raw(MsgType t, string hex) => MessageCodec.Decode(new Frame(t, 1, 2, Convert.FromHexString(hex)));

        const string GoldenRequest = "05000000" + "0700" + "01" + "02000000" + "01" + "0300" + "0400" + "09000000" + "00";
        const string GoldenReply = "05000000" + "0700" + "02" + "09000000";
        const string GoldenPackets = "05000000" + "0100" + "02000000" + "01" + "96000000" + "0000f040" + "00000000" + "01000000" + "00000000" + "00000000";

        [Test]
        public static void Play_GoldenBytes()
        {
            Check.Equal(GoldenRequest, Hex(new ActionRequest(5, 7, ActionKind.Plant, 2, true, 3, 4, 9)));
            Check.Equal(GoldenReply, Hex(new ActionReply(5, 7, Reason.Cooling, 9)));
            Check.Equal(GoldenPackets, Hex(new PacketState(5, new[] { new Packet(2, true, 150, 7.5f, 0f, 1, 0, 0) })));
            Check.Equal((ushort)24, (ushort)MsgType.ActionRequest);
            Check.Equal((ushort)25, (ushort)MsgType.ActionReply);
            Check.Equal((ushort)26, (ushort)MsgType.PacketState);
        }

        [Test]
        public static void Play_RoundTrip_EveryMessage()
        {
            foreach (var k in new[] { ActionKind.Plant, ActionKind.Shovel, ActionKind.Collect, ActionKind.Move, ActionKind.Hammer, ActionKind.Zombie })
            {
                var q = new ActionRequest(3, 65535, k, -1, false, -2, 8, uint.MaxValue);
                Check.Equal(q, (ActionRequest)RoundTrip(q));
            }
            foreach (Reason r in Enum.GetValues(typeof(Reason)))
            {
                var a = new ActionReply(3, 1, r, 42);
                Check.Equal(a, (ActionReply)RoundTrip(a));
            }
            var ps = new PacketState(3, new[] { new Packet(0, false, 100, 7.5f, 7.5f, 0, 0, 0), new Packet(8, false, 0, 7.5f, 2.25f, 2, 3, 1) });
            var back = (PacketState)RoundTrip(ps);
            Check.Equal(3u, back.LevelSeq);
            Check.True(ps.Packets.SequenceEqual(back.Packets), "packets survive the round trip");
        }

        [Test]
        public static void Play_Caps_ReaderAndWriterRefuse()
        {
            var many = Enumerable.Range(0, PlayCaps.MaxPackets + 1).Select(i => new Packet(i, false, 0, 1, 1, 0, 0, 0)).ToArray();
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new PacketState(1, many)));
            Check.Throws<FrameException>(() => Raw(MsgType.PacketState, "01000000" + "4100"));   // 65 packets announced
        }

        [Test]
        public static void Play_HostileValues_Refused()
        {
            Check.Throws<FrameException>(() => Raw(MsgType.ActionRequest, GoldenRequest.Substring(0, 12) + "11" + GoldenRequest.Substring(14)));  // kind 17 (TowerUpgrade, 16, is the last one)
            Check.Throws<FrameException>(() => Raw(MsgType.ActionRequest, GoldenRequest.Substring(0, GoldenRequest.Length - 2) + "05"));          // facing 5
            Check.Throws<FrameException>(() => Raw(MsgType.ActionRequest, GoldenRequest.Substring(0, 12) + "00" + GoldenRequest.Substring(14)));  // kind 0
            Check.Throws<FrameException>(() => Raw(MsgType.ActionRequest, GoldenRequest.Substring(0, 22) + "02" + GoldenRequest.Substring(24)));  // extra 2
            Check.Throws<FrameException>(() => Raw(MsgType.ActionReply, "05000000" + "0700" + "0c" + "09000000"));                              // reason 12 (HostBusy, 11, is the last one)
            Check.Throws<FrameException>(() => Raw(MsgType.PacketState, GoldenPackets.Replace("0000f040", "0000c07f")));                          // NaN cooldown
            Check.Throws<FrameException>(() => Raw(MsgType.PacketState, GoldenPackets.Replace("0000f040", "000080bf")));                          // -1 cooldown
            Check.Throws<FrameException>(() => Raw(MsgType.ActionRequest, GoldenRequest.Substring(0, 20)));                                       // truncated
        }

        [Test]
        public static void Play_Spawn_CarriesOwner()
        {
            var s = new EntitySpawn(4, 17, EntityKind.Plant, 0, 2, 3, 1f, 2f, 0, 0, 2);
            Check.Equal((byte)2, ((EntitySpawn)RoundTrip(s)).Owner);
            Check.Equal((byte)0, new EntitySpawn(4, 18, EntityKind.Zombie, 0, 2, 3, 1f, 2f, 0, 0).Owner);   // zombies, level objects: 0
            var snap = new Snapshot(4, 2000, new[] { s }, Array.Empty<EntityState>(), new BoardState(4, 2000, 50, 1, 10, 0, 0, 100));
            Check.Equal((byte)2, ((Snapshot)RoundTrip(snap)).Spawns[0].Owner);
        }
    }
}

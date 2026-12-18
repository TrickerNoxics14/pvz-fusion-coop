using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Visual events (owner 2026-12-02: animations, hits and damage on friends): animator triggers and
    /// parameters, hit flashes, particles and damage numbers the host's game shows, replayed by friends.</summary>
    public static class VisualMessageTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        [Test]
        public static void Visual_RoundTrip_EveryKind()
        {
            var all = new[]
            {
                VisualEvent.Trigger(7, -12345),
                VisualEvent.Bool(7, 99, true),
                VisualEvent.Float(7, 98, 1.25f),
                VisualEvent.Int(7, 97, -3),
                VisualEvent.AnimSpeed(8, 0f),
                VisualEvent.ZombieFlash(9),
                VisualEvent.PlantFlash(10),
                VisualEvent.Particle(33, 4.5f, -1.25f, 2, true, 0.75f),
                VisualEvent.Effect(57, -2.5f, 1.5f, -3f, 4, true, new VisualRot(0f, 0f, 0f, 1f)),
                VisualEvent.Pop(5.5f, 0.5f, "20", 0xFF8000FFu, 1),
                VisualEvent.Buff(11, 3, true, 4.5f, 0.5f),
                VisualEvent.Buff(11, 3, false, 0f, 0f),
                VisualEvent.Sound(34),
            };
            var r = (VisualBatch)RoundTrip(new VisualBatch(4, 1000, all));
            Check.True(r.LevelSeq == 4 && r.HostTick == 1000 && r.Events.Length == all.Length, "batch header");
            for (int i = 0; i < all.Length; i++) Check.True(r.Events[i] == all[i], $"event {i}: sent {all[i]}, got {r.Events[i]}");
        }

        [Test]
        public static void Visual_TooMany_RefusedBothWays()
        {
            var many = Enumerable.Range(0, MirrorCaps.MaxBatch + 1).Select(i => VisualEvent.ZombieFlash((uint)i)).ToArray();
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new VisualBatch(1, 1, many)));
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(1u); w.Write(1u); w.Write((ushort)(MirrorCaps.MaxBatch + 1));
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.VisualBatch, 1, 1, ms.ToArray())));
        }

        [Test]
        public static void Visual_LongText_Refused()
        {
            var e = VisualEvent.Pop(0, 0, new string('9', VisualEvent.MaxText + 1), 0, 0);
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new VisualBatch(1, 1, new[] { e })));
        }

        [Test]
        public static void Visual_BadKind_Refused()
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write((byte)200);
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.VisualBatch, 1, 1, ms.ToArray())));
        }

        [Test]
        public static void Visual_Split_StaysUnderTheCap()
        {
            var many = Enumerable.Range(0, MirrorCaps.MaxBatch * 2 + 5).Select(i => VisualEvent.Trigger((uint)i, i)).ToList();
            var parts = VisualBatch.Split(3, 9, many);
            Check.Equal(3, parts.Count);
            Check.True(parts.All(p => p.Events.Length <= MirrorCaps.MaxBatch) && parts.Sum(p => p.Events.Length) == many.Count, "all events, each batch under the cap");
            Check.True(parts.SelectMany(p => p.Events).SequenceEqual(many), "order kept");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FusionMP.Core.Mirror;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Real sync M2 (2026-12-09): the host's animation clock on the wire, and the guest's phase prediction, speed
    /// controller, delayed event queue, flash end and bullet clock. Pure logic only; the game side calls it.</summary>
    public static class AnimSyncTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static string Hex(IMessage m) => BitConverter.ToString(MessageCodec.ToPayload(m)).Replace("-", "");
        static void Near(double want, double got, double tol, string what) => Check.True(Math.Abs(want - got) <= tol, $"{what}: want {want}, got {got}");
        static byte[] Raw(Action<BinaryWriter> f) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) f(w); return ms.ToArray(); }
        static void Rejects(MsgType t, byte[] payload, string what)
        {
            try { MessageCodec.Decode(new Frame(t, 1, 2, payload)); }
            catch (FrameException) { return; }
            throw new CheckFailedException("accepted " + what);
        }

        // ---------------------------------------------------------------- the clock on the wire

        [Test]
        public static void Anim_Protocol_AndTypeNumbers()
        {
            Check.Equal((ushort)40, (ushort)MsgType.FlushMark);
            Check.Equal((ushort)41, (ushort)MsgType.AnimBatch);
            Check.Equal((ushort)42, (ushort)MsgType.AnimFull);
            Check.Equal((ushort)27, Protocol.Version, "protocol 21 (20 before the opening pan) (19 before the end screens): special belt cards came after the animation messages");
        }

        [Test]
        public static void AnimTime_WholeLoopsAndFraction()
        {
            var (l, f) = AnimTime.Encode(3.25);
            Check.Equal(3, l); Check.Equal((ushort)16384, f);
            Near(3.25, AnimTime.Decode(l, f), 2e-5, "decoded");
            Check.Equal((0, (ushort)0), AnimTime.Encode(-1.5), "negative clamps to 0");
            Check.Equal((0, (ushort)0), AnimTime.Encode(double.NaN), "NaN is 0");
            Check.Equal((AnimTime.MaxLoops, (ushort)0), AnimTime.Encode(double.PositiveInfinity), "infinity clamps");
            Check.Equal((AnimTime.MaxLoops, (ushort)0), AnimTime.Encode(1e12), "huge clamps");
            var top = AnimTime.Encode(0.999999);
            Near(1.0, AnimTime.Decode(top.Loops, top.Frac), 2e-5, "just under a loop");
            var rng = new Random(5);
            for (int i = 0; i < 500; i++) { double u = rng.NextDouble() * 900; var e = AnimTime.Encode(u); Near(u, AnimTime.Decode(e.Loops, e.Frac), 2e-5, "round trip " + u); }
        }

        static AnimSample S(uint id = 5, int hash = 0x01020304, double time = 3.25, bool loop = true, float speed = 1.5f, float state = 1f) => new AnimSample(id, hash, time, loop, speed, state);

        [Test]
        public static void AnimBatch_RoundTrip()
        {
            var m = new AnimBatch(4, 900, new[] { S(), S(6, -77, 0.125, false, 1f, 0.5f), S(7, 9, 120.5, true, 0f, 2.25f) });
            var b = (AnimBatch)RoundTrip(m);
            Check.True(b.LevelSeq == 4 && b.HostTick == 900 && b.Samples.Length == 3, "header");
            for (int i = 0; i < 3; i++)
            {
                var want = m.Samples[i].OnWire();
                Check.True(b.Samples[i].Id == want.Id && b.Samples[i].Hash == want.Hash && b.Samples[i].Loop == want.Loop, "sample " + i);
                Near(want.Time, b.Samples[i].Time, 1e-9, "time " + i); Near(want.Speed, b.Samples[i].Speed, 1e-9, "speed " + i); Near(want.StateSpeed, b.Samples[i].StateSpeed, 1e-9, "state speed " + i);
            }
            Near(1.5, b.Samples[0].Speed, 1e-6, "speed 1.5"); Near(0.5, b.Samples[1].StateSpeed, 1e-6, "state speed 0.5"); Near(0.0, b.Samples[2].Speed, 1e-6, "speed 0");
        }

        [Test]
        public static void AnimBatch_GoldenBytes()
        {
            var m = new AnimBatch(7, 1000, new[] { S() });
            // seq, tick, count 1, id 5, hash, loops 3, fraction 0x4000, flags loop|speed, speed 1.500 as 1500 (0x05DC); state speed 1 is not sent
            Check.Equal("07000000" + "E8030000" + "0100" + "05000000" + "04030201" + "03000000" + "0040" + "03" + "DC05", Hex(m));
            Check.Equal("07000000E8030000", Hex(new FlushMark(7, 1000)));
            // speed 1 and state speed 1: one flag byte, nothing else
            Check.Equal("07000000" + "E8030000" + "0100" + "05000000" + "04030201" + "03000000" + "0040" + "01", Hex(new AnimBatch(7, 1000, new[] { S(speed: 1f) })));
        }

        [Test]
        public static void FlushMark_RoundTrip()
        {
            var f = (FlushMark)RoundTrip(new FlushMark(9, 123456));
            Check.True(f.LevelSeq == 9 && f.HostTick == 123456, "mark");
        }

        [Test]
        public static void AnimBatch_Hostile()
        {
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)(MirrorCaps.MaxBatch + 1)); }), "too many samples");
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1); w.Write(0); w.Write((ushort)0); w.Write((byte)0x80); }), "unknown flag bit");
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1); w.Write(-1); w.Write((ushort)0); w.Write((byte)0); }), "negative loops");
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1); w.Write(AnimTime.MaxLoops + 1); w.Write((ushort)0); w.Write((byte)0); }), "too many loops");
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)2); w.Write(5u); }), "truncated");
            Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)0); w.Write((byte)9); }), "trailing byte");
            Rejects(MsgType.FlushMark, Raw(w => { w.Write(1u); w.Write(1u); w.Write((byte)0); }), "mark trailing byte");
            // writers refuse what readers refuse
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimBatch(1, 1, new AnimSample[MirrorCaps.MaxBatch + 1])));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimBatch(1, 1, new[] { S(speed: float.NaN) })));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimBatch(1, 1, new[] { S(state: float.PositiveInfinity) })));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimBatch(1, 1, null!)));
            // the writer keeps a speed inside what a reader accepts: clamped, never wrapped
            var big = (AnimBatch)RoundTrip(new AnimBatch(1, 1, new[] { S(speed: 1000f) }));
            Near(AnimSpeed.Max, big.Samples[0].Speed, 1e-5, "clamped speed");
            var neg = (AnimBatch)RoundTrip(new AnimBatch(1, 1, new[] { S(speed: -2f) }));
            Near(0.0, neg.Samples[0].Speed, 1e-6, "a negative speed is sent as 0");
            // hostile bytes: a negative or oversized speed or state speed is refused on read, not played backwards or at 30x
            foreach (short bad in new short[] { -2000, -1, (short)(AnimSpeed.Max * 1000 + 1), short.MaxValue, short.MinValue })
            {
                Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1); w.Write(0); w.Write((ushort)0); w.Write(AnimSample.SpeedFlag); w.Write(bad); }), "speed " + bad);
                Rejects(MsgType.AnimBatch, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1); w.Write(0); w.Write((ushort)0); w.Write(AnimSample.StateSpeedFlag); w.Write(bad); }), "state speed " + bad);
            }
            var edge = (AnimBatch)RoundTrip(new AnimBatch(1, 1, new[] { S(speed: AnimSpeed.Max, state: 0f) }));
            Near(AnimSpeed.Max, edge.Samples[0].Speed, 1e-5, "the limit itself is fine"); Near(0.0, edge.Samples[0].StateSpeed, 1e-9, "zero is a real rate");
        }

        [Test]
        public static void AnimFull_HostileSpeed()
        {
            foreach (float bad in new[] { -1f, AnimSpeed.Max + 0.5f, 1e9f })
                Rejects(MsgType.AnimFull, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(bad); w.Write((byte)0); w.Write((byte)0); }), "animator speed " + bad);
            var m = (AnimFull)RoundTrip(new AnimFull(1, 1, new[] { new AnimFullEntry(5, 99f, new AnimLayer[0], new AnimParam[0]) }));
            Near(AnimSpeed.Max, m.Entries[0].Speed, 1e-6, "writer clamps");
        }

        [Test]
        public static void AnimSpeed_Clean_KeepsZero_ClampsTheRest()
        {
            Near(0.0, AnimSpeed.Clean(0f), 1e-12, "a frozen state stays frozen (it used to become 1)");
            Near(0.5, AnimSpeed.Clean(0.5f), 1e-12, "normal");
            Near(0.0, AnimSpeed.Clean(-3f), 1e-12, "negative");
            Near(AnimSpeed.Max, AnimSpeed.Clean(1e6f), 1e-12, "huge");
            Near(1.0, AnimSpeed.Clean(float.NaN), 1e-12, "NaN reads as 1");
            Near(1.0, AnimSpeed.Clean(float.PositiveInfinity), 1e-12, "infinity reads as 1");
        }

        [Test]
        public static void AnimBatch_SplitKeepsEveryone()
        {
            var all = Enumerable.Range(0, MirrorCaps.MaxBatch * 2 + 5).Select(i => S((uint)i + 1)).ToList();
            var parts = AnimBatch.Split(3, 77, all);
            Check.Equal(3, parts.Count);
            Check.Equal(all.Count, parts.Sum(p => p.Samples.Length));
            Check.True(parts.All(p => p.Samples.Length <= MirrorCaps.MaxBatch && p.LevelSeq == 3 && p.HostTick == 77), "each fits");
            foreach (var p in parts) RoundTrip(p);
        }

        static AnimFullEntry Entry(uint id = 5) => new AnimFullEntry(id, 1.5f, new[] { new AnimLayer(1, 2.5, 1f) }, new[] { AnimParam.OfFloat(9, 0.5f) });

        [Test]
        public static void AnimFull_RoundTrip_AllParameterTypes()
        {
            var e = new AnimFullEntry(11, 0.75f,
                new[] { new AnimLayer(-5, 12.5, 1f), new AnimLayer(77, 0.0, 0.25f) },
                new[] { AnimParam.OfFloat(1, 78.382f), AnimParam.OfInt(2, -4), AnimParam.OfBool(3, true), AnimParam.OfBool(4, false) });
            var b = (AnimFull)RoundTrip(new AnimFull(4, 900, new[] { e }));
            var g = b.Entries.Single();
            Check.True(g.Id == 11 && g.Speed == 0.75f && g.Layers.Length == 2 && g.Params.Length == 4, "entry");
            Check.True(g.Layers[0].Hash == -5 && g.Layers[1].Hash == 77, "layer hashes");
            Near(12.5, g.Layers[0].Time, 2e-5, "layer 0 time"); Near(0.25, g.Layers[1].Weight, 1.0 / 255, "weight");
            Near(1.0, g.Layers[0].Weight, 1e-9, "full weight");
            Check.True(g.Params[0].Type == AnimParamType.Float && g.Params[0].NameHash == 1, "float param");
            Near(78.382, g.Params[0].AsFloat, 1e-4, "float value");
            Check.Equal(-4, g.Params[1].Value); Check.True(g.Params[1].Type == AnimParamType.Int, "int param");
            Check.True(g.Params[2].AsBool && !g.Params[3].AsBool && g.Params[2].Type == AnimParamType.Bool, "bool params");
        }

        [Test]
        public static void AnimFull_GoldenBytes()
        {
            // seq, tick, one entry: id 5, speed 1.5, one layer (hash 1, loops 2, fraction 0x8000, weight 255), one parameter (name 9, float, 0.5)
            Check.Equal("07000000" + "E8030000" + "0100" + "05000000" + "0000C03F" + "01" + "01000000" + "02000000" + "0080" + "FF" + "01" + "09000000" + "01" + "0000003F",
                Hex(new AnimFull(7, 1000, new[] { Entry() })));
        }

        static byte[] OneFull(Action<BinaryWriter> body, int layers = 0, int pars = 0) => Raw(w =>
        {
            w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1f); w.Write((byte)layers);
            for (int i = 0; i < layers; i++) { w.Write(1); w.Write(0); w.Write((ushort)0); w.Write((byte)255); }
            w.Write((byte)pars); body(w);
        });

        [Test]
        public static void AnimFull_Hostile()
        {
            Rejects(MsgType.AnimFull, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)(AnimFull.MaxEntries + 1)); }), "too many entries");
            Rejects(MsgType.AnimFull, OneFull(w => { }, layers: AnimFull.MaxLayers + 1), "too many layers");
            Rejects(MsgType.AnimFull, OneFull(w => { for (int i = 0; i < AnimFull.MaxParams + 1; i++) { w.Write(i); w.Write((byte)2); w.Write(0); } }, pars: AnimFull.MaxParams + 1), "too many parameters");
            Rejects(MsgType.AnimFull, OneFull(w => { w.Write(1); w.Write((byte)0); w.Write(0); }, pars: 1), "parameter type 0");
            Rejects(MsgType.AnimFull, OneFull(w => { w.Write(1); w.Write((byte)4); w.Write(0); }, pars: 1), "parameter type 4 (a trigger is never sent)");
            Rejects(MsgType.AnimFull, OneFull(w => { w.Write(1); w.Write((byte)3); w.Write(2); }, pars: 1), "bool value 2");
            Rejects(MsgType.AnimFull, OneFull(w => { w.Write(1); w.Write((byte)1); w.Write(BitConverter.SingleToInt32Bits(float.NaN)); }, pars: 1), "NaN float parameter");
            Rejects(MsgType.AnimFull, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(float.NaN); w.Write((byte)0); w.Write((byte)0); }), "NaN animator speed");
            Rejects(MsgType.AnimFull, Raw(w => { w.Write(1u); w.Write(1u); w.Write((ushort)1); w.Write(5u); w.Write(1f); w.Write((byte)1); w.Write(1); w.Write(-3); w.Write((ushort)0); w.Write((byte)0); w.Write((byte)0); }), "negative layer loops");
            Rejects(MsgType.AnimFull, OneFull(w => { }, 0, 0).Concat(new byte[] { 1 }).ToArray(), "trailing byte");
            Rejects(MsgType.AnimFull, OneFull(w => { w.Write(1); }, pars: 1), "truncated parameter");
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimFull(1, 1, Enumerable.Range(0, AnimFull.MaxEntries + 1).Select(i => Entry((uint)i + 1)).ToArray())));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimFull(1, 1, new[] { new AnimFullEntry(1, 1f, new AnimLayer[AnimFull.MaxLayers + 1], new AnimParam[0]) })));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimFull(1, 1, new[] { new AnimFullEntry(1, 1f, new AnimLayer[0], new AnimParam[AnimFull.MaxParams + 1]) })));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new AnimFull(1, 1, new[] { new AnimFullEntry(1, float.NaN, new AnimLayer[0], new AnimParam[0]) })));
            Check.Throws<ArgumentException>(() => AnimParam.OfFloat(1, float.PositiveInfinity));
        }

        [Test]
        public static void AnimFull_WorstCaseFitsOneFrame_AndSplits()
        {
            var worst = new AnimFullEntry(1, 1f, Enumerable.Repeat(new AnimLayer(1, 1, 1f), AnimFull.MaxLayers).ToArray(), Enumerable.Range(0, AnimFull.MaxParams).Select(i => AnimParam.OfInt(i, i)).ToArray());
            var many = Enumerable.Range(0, AnimFull.MaxEntries * 2 + 3).Select(i => worst with { Id = (uint)i + 1 }).ToList();
            var parts = AnimFull.Split(2, 5, many);
            Check.Equal(3, parts.Count); Check.Equal(many.Count, parts.Sum(p => p.Entries.Length));
            foreach (var p in parts) Check.True(MessageCodec.ToPayload(p).Length < MirrorCaps.MaxBatchBytes, "a full message stays under the batch byte limit");
        }

        // ---------------------------------------------------------------- phase prediction

        static PhaseTrack Learned(Dictionary<int, double>? shared = null, int hash = 100, double rate = 1.0)
        {
            var t = new PhaseTrack(shared);
            for (int i = 0; i < 4; i++) t.Add(1000 + 250 * i, hash, 0.25 * i, true, rate);   // a 1 cycle/s loop: 0, .25, .5, .75
            return t;
        }

        [Test]
        public static void Phase_FirstSample_HoldsUntilTheRateIsKnown()
        {
            var t = new PhaseTrack();
            t.Add(1000, 100, 0.4, true, 1.0);
            Check.True(t.TryExpect(1200, out var e), "has an expectation");
            Check.Equal(100, e.Hash); Near(0.4, e.U, 1e-9, "held, nothing to extrapolate with"); Near(0, e.Cps, 1e-9, "rate unknown");
            Check.True(!new PhaseTrack().TryExpect(1000, out _), "empty track has none");
        }

        [Test]
        public static void Phase_LearnsTheRate_AndPredictsForwardWithTheHostsSpeed()
        {
            var t = Learned();
            Near(1.0, t.Base, 1e-6, "cycles per second at rate 1");
            Check.True(t.TryExpect(1850, out var e), "ahead of the newest sample");
            Near(0.85, e.U, 1e-6, "extrapolated with the learned rate"); Near(1.0, e.Cps, 1e-6, "cps");
            // the host's animator then runs twice as fast: the same learned clip, doubled
            t.Add(2000, 100, 1.0, true, 2.0);
            Check.True(t.TryExpect(2100, out var f), "after a speed change");
            Near(1.0 + 2.0 * 0.1, f.U, 1e-6, "forward with the new speed (host time 2000 + 100)"); Near(2.0, f.Cps, 1e-6, "cps doubled");
            Near(1.0, t.Base, 1e-6, "the clip's own rate did not change");
        }

        [Test]
        public static void Phase_ExpectationCarriesTheAnimatorSpeedApartFromTheTimeScale()
        {
            // The friend writes Animator.speed itself: the host's animator speed, not speed x time scale (the game scales time).
            var t = new PhaseTrack();
            t.Add(1000, 100, 0.0, true, 1.5 * 0.5, 1.5);   // animator speed 1.5 at time scale 0.5
            t.TryExpect(1100, out var e);
            Near(0.75, e.Rate, 1e-9, "rate"); Near(1.5, e.Speed, 1e-9, "animator speed");
            var u = new PhaseTrack();
            u.Add(1000, 100, 0.0, true, 2.0);   // no speed given: the rate stands in for it
            u.TryExpect(1000, out var f);
            Near(2.0, f.Speed, 1e-9, "default speed");
        }

        [Test]
        public static void Phase_BetweenSamples_Interpolates()
        {
            var t = Learned();
            Check.True(t.TryExpect(1375, out var e), "inside");
            Near(0.375, e.U, 1e-9, "between .25 and .5");
        }

        [Test]
        public static void Phase_BeforeTheFirstSample_HoldsIt()
        {
            var t = Learned();
            Check.True(t.TryExpect(500, out var e), "before");
            Near(0.0, e.U, 1e-9, "the first sample");
        }

        [Test]
        public static void Phase_ExtrapolationIsCapped()
        {
            var t = Learned();
            t.TryExpect(1750 + 60000, out var e);
            Near(0.75 + 1.0, e.U, 1e-6, "no more than 1 s past the newest sample");
        }

        [Test]
        public static void Phase_StateChange_NewSerialAndHash_AndBaseFromTheSharedCache()
        {
            var shared = new Dictionary<int, double>();
            var a = Learned(shared, hash: 100);
            Check.True(a.TryExpect(1750, out var before), "before");
            Near(1.0, shared[100], 1e-6, "learned base shared by hash");
            a.Add(2000, 200, 0.0, false, 1.0);
            Check.True(a.TryExpect(2000, out var after), "after");
            Check.Equal(200, after.Hash); Check.True(after.Serial != before.Serial, "a new sample is a new serial");
            Near(0, after.Cps, 1e-9, "a state not seen yet: rate unknown");
            // a second entity of the same kind knows state 100's clip at once
            var b = new PhaseTrack(shared);
            b.Add(5000, 100, 0.1, true, 1.0);
            b.TryExpect(5100, out var known);
            Near(1.0, known.Cps, 1e-6, "cps from the cache"); Near(0.2, known.U, 1e-6, "forward at once");
        }

        [Test]
        public static void Phase_LateOrRepeatedSample_IsIgnored()
        {
            var t = Learned();
            t.Add(1500, 100, 0.9, true, 1.0);   // older than the newest (1750)
            t.Add(1750, 100, 0.9, true, 1.0);   // the same time
            Check.Equal(4, t.Count);
            t.TryExpect(1750, out var e);
            Near(0.75, e.U, 1e-9, "unchanged");
        }

        [Test]
        public static void Phase_FrozenAnimator_HasNoRate_AndImplausibleJumpsDoNotSpoilTheBase()
        {
            var t = Learned();
            t.Add(2000, 100, 1.0, true, 0.0);   // frozen: speed 0
            t.TryExpect(2100, out var e);
            Near(0, e.Cps, 1e-9, "frozen"); Near(1.0, e.U, 1e-9, "stays where it was");
            var s = Learned();
            s.Add(2000, 100, 40.0, true, 1.0);   // the host restarted the clip or jumped: not a rate
            Near(1.0, s.Base, 0.05, "base kept");
        }

        [Test]
        public static void Phase_TimeScaleIsPartOfTheRate()
        {
            var t = new PhaseTrack();
            // rate = animator speed x state speed x time scale; the host ran at 0.5x: 0.5 cycles/s of a 1 cycle/s clip
            for (int i = 0; i < 4; i++) t.Add(1000 + 250 * i, 100, 0.125 * i, true, 0.5);
            Near(1.0, t.Base, 1e-6, "the clip itself");
            t.Add(1750, 100, 0.375, true, 2.0);   // time scale back up to 2x
            t.Add(2000, 100, 0.375 + 0.5, true, 2.0);
            t.TryExpect(2100, out var e);
            Near(0.875 + 0.2, e.U, 1e-6, "forward with the new rate");
        }

        // ---------------------------------------------------------------- the speed controller

        [Test]
        public static void Steer_ErrorWrapsOnLoops_NotOnOneShots()
        {
            Near(0.04, PhaseSteer.Error(3.02, 2.98, true), 1e-9, "behind by .04");
            Near(0.04, PhaseSteer.Error(3.02, 7.98, true), 1e-9, "a different loop count is no error");
            Near(-0.04, PhaseSteer.Error(2.98, 3.02, true), 1e-9, "ahead");
            Near(0.2, PhaseSteer.Error(1.2, 1.0, false), 1e-9, "one-shot: no wrapping");
            Near(1.2, PhaseSteer.Error(1.2, 0.0, false), 1e-9, "one-shot far behind");
        }

        [Test]
        public static void Steer_ProportionalAndClamped()
        {
            var s = PhaseSteer.Decide(5.1, 5.0, true, 1.0, 1.0);
            Check.True(!s.Jump, "no jump"); Near(1.2, s.SpeedScale, 1e-9, "saturates at +20%");
            s = PhaseSteer.Decide(5.0, 5.1, true, 1.0, 1.0);
            Near(0.8, s.SpeedScale, 1e-9, "saturates at -20%");
            s = PhaseSteer.Decide(5.02, 5.0, true, 1.0, 1.0);
            Near(1.05, s.SpeedScale, 1e-9, "0.02 cycles at 1 cycle/s: 0.02 / 0.4");
            s = PhaseSteer.Decide(5.02, 5.0, true, 2.0, 2.0);
            Near(1.025, s.SpeedScale, 1e-9, "a faster clip needs less");
            s = PhaseSteer.Decide(5.004, 5.0, true, 1.0, 1.0);
            Near(1.0, s.SpeedScale, 1e-9, "inside the dead band");
        }

        [Test]
        public static void Steer_JumpsOnlyOnALargeError()
        {
            var s = PhaseSteer.Decide(5.3, 5.0, true, 1.0, 1.0);
            Check.True(s.Jump, "a loop 0.3 off jumps"); Near(0.3, s.JumpTo, 1e-9, "to the fraction"); Near(1.0, s.SpeedScale, 1e-9, "no steering on a jump");
            s = PhaseSteer.Decide(5.2, 5.0, true, 1.0, 1.0);
            Check.True(!s.Jump, "0.2 is steered, not jumped");
            s = PhaseSteer.Decide(1.7, 1.0, false, 1.0, 1.0);
            Check.True(s.Jump, "a one-shot over 0.5 off jumps"); Near(1.7, s.JumpTo, 1e-9, "to the time itself");
            s = PhaseSteer.Decide(1.4, 1.0, false, 1.0, 1.0);
            Check.True(!s.Jump, "0.4 on a one-shot is steered");
        }

        [Test]
        public static void Steer_UnknownRate_DoesNotSteer_FrozenAnimatorsJumpPast0_04()
        {
            var s = PhaseSteer.Decide(5.1, 5.0, true, 0.0, 1.0);
            Check.True(!s.Jump, "no jump below the limit"); Near(1.0, s.SpeedScale, 1e-9, "unknown clip rate: leave the speed alone");
            s = PhaseSteer.Decide(5.1, 5.0, true, 0.0, 0.0);
            Check.True(s.Jump, "frozen and 0.1 off: set the phase once");
            s = PhaseSteer.Decide(5.02, 5.0, true, 0.0, 0.0);
            Check.True(!s.Jump, "frozen and within the tolerance: leave it");
        }

        [Test]
        public static void Steer_ScaleAlwaysWithinTwentyPercent()
        {
            var rng = new Random(11);
            for (int i = 0; i < 2000; i++)
            {
                var s = PhaseSteer.Decide(rng.NextDouble() * 10, rng.NextDouble() * 10, rng.Next(2) == 0, rng.NextDouble() * 5, rng.NextDouble() * 4);
                Check.True(s.SpeedScale >= 0.8 - 1e-12 && s.SpeedScale <= 1.2 + 1e-12 && !double.IsNaN(s.SpeedScale), "scale " + s.SpeedScale);
            }
        }

        static double Simulate(double start, double cps, int frames, out double worstOvershoot)
        {
            // the host's phase moves at cps; the guest starts `start` cycles off and follows the controller at 60 fps
            double host = 10.0, guest = host - start, dt = 1.0 / 60;
            worstOvershoot = 0;
            for (int i = 0; i < frames; i++)
            {
                var s = PhaseSteer.Decide(host, guest, true, cps, cps);   // both clocks at the same instant
                if (s.Jump) guest = s.JumpTo + Math.Floor(host);
                else guest += cps * s.SpeedScale * dt;
                host += cps * dt;
                double err = host - guest;
                if (start > 0 && err < 0) worstOvershoot = Math.Max(worstOvershoot, -err);
                if (start < 0 && err > 0) worstOvershoot = Math.Max(worstOvershoot, err);
            }
            return host - guest;
        }

        [Test]
        public static void Steer_ConvergesFromEitherSide_WithoutOvershoot()
        {
            foreach (double cps in new[] { 0.5, 1.0, 2.0 })
                foreach (double start in new[] { 0.15, -0.15, 0.08, -0.08 })
                {
                    double err = Simulate(start, cps, 240, out double over);
                    Check.True(Math.Abs(err) < 0.01, $"cps {cps}, start {start}: final error {err}");
                    Check.True(over < 0.01, $"cps {cps}, start {start}: overshoot {over}");
                }
        }

        [Test]
        public static void Steer_RecoversWithinTheToleranceQuickly()
        {
            // 0.15 cycles off at 1 cycle/s is inside the 0.04 tolerance after about a second
            double err = Simulate(0.15, 1.0, 75, out _);
            Check.True(Math.Abs(err) < PhaseSteer.Tolerance, "error after 1.25 s: " + err);
        }

        [Test]
        public static void Phase_ZeroRate_HoldsThePhase_AndNeverJumpsTheFrozenClip()
        {
            var t = new PhaseTrack();
            for (int i = 0; i < 4; i++) t.Add(1000 + 250 * i, 100, 0.25 * i, true, 1.0);
            // the host's state freezes at u = 0.75: samples with a zero rate (a real 0, not 1)
            t.Add(2000, 100, 0.75, true, 0.0);
            t.Add(2250, 100, 0.75, true, 0.0);
            double u0 = 0;
            foreach (double at in new[] { 2300.0, 2800.0, 3250.0 })
            {
                Check.True(t.TryExpect(at, out var e), "expect");
                Near(0.75, e.U, 1e-9, "held at " + at); Near(0.0, e.Rate, 1e-12, "rate"); Near(0.0, e.Cps, 1e-12, "cps");
                u0 = e.U;
                // the guest animator holding the same phase: no jump, no speed change
                var s = PhaseSteer.Decide(e.U, 0.75, true, e.Cps, e.Rate);
                Check.True(!s.Jump && s.SpeedScale == 1.0, "no jump while it holds");
            }
            // one that ran on in spite of it (the old bug: rate 1 instead of 0) is set back once
            Check.True(PhaseSteer.Decide(u0, 0.9, true, 0, 0).Jump, "a drifted frozen clip is set back");
            Near(0.0, new AnimSample(1, 1, 0.75, true, 1f, 0f).Rate, 1e-12, "sample rate");
        }

        [Test]
        public static void Phase_AWrongLearnedBase_IsReplacedByARunOfAgreeingSpans()
        {
            var shared = new Dictionary<int, double> { [100] = 0.2 };   // a wrong first guess shared by the kind (true clip: 1 cycle/s)
            var t = new PhaseTrack(shared);
            for (int i = 0; i < 12; i++) t.Add(1000 + 250 * i, 100, 0.25 * i, true, 1.0);
            Near(1.0, t.Base, 0.05, "the base is corrected");
            Near(1.0, shared[100], 0.05, "and shared corrected");
            // one wild span still does not spoil a right base
            t.Add(1000 + 250 * 12, 100, 0.25 * 12 + 9.0, true, 1.0);
            Near(1.0, t.Base, 0.05, "a lone wild span is ignored");
            // two disagreeing spans that do not agree with each other do not replace it either
            var u = Learned();
            u.Add(2000, 100, 5.75, true, 1.0);   // a span of rate 5.75
            u.Add(2250, 100, 0.375, true, 1.0);   // then one of 0.3: they do not agree with each other
            Near(1.0, u.Base, 1e-6, "base kept");
        }

        [Test]
        public static void AnimBases_AreSharedPerKindAndType_AndClearedAtLevelStart()
        {
            var a = AnimBases.Shared(EntityKind.Zombie, 3);
            a[7] = 0.5;
            Check.True(ReferenceEquals(a, AnimBases.Shared(EntityKind.Zombie, 3)), "same table");
            Check.True(!ReferenceEquals(a, AnimBases.Shared(EntityKind.Plant, 3)), "kind apart");
            Check.True(!ReferenceEquals(a, AnimBases.Shared(EntityKind.Zombie, 4)), "type apart");
            AnimBases.Clear();
            Check.True(!AnimBases.Shared(EntityKind.Zombie, 3).ContainsKey(7), "nothing learned survives a new level");
        }

        [Test]
        public static void FullRetry_RetriesANullWhole_ThenGivesUp_AndStopsWhenSent()
        {
            var r = new FullRetry();
            Check.True(!r.Wants(), "not armed");
            r.Arm();
            Check.True(r.Wants(), "armed");
            r.Result(false);   // Full returned null: the animator was off that frame
            Check.True(r.Wants(), "still wanted after a null");
            r.Result(true);
            Check.True(!r.Wants(), "sent: done");
            r.Arm();
            for (int i = 0; i < FullRetry.MaxTries; i++) { Check.True(r.Wants(), "try " + i); r.Result(false); }
            Check.True(!r.Wants(), "a permanently inactive animator is not retried forever");
            r.Arm();
            Check.True(r.Wants(), "a new spawn starts again");
        }

        // ---------------------------------------------------------------- the delayed event queue

        [Test]
        public static void DelayQueue_ReleasesInArrivalOrder_WhenTheDelayedClockReachesThem()
        {
            var q = new DelayQueue<string>();
            q.Add(1000, "a"); q.Add(1050, "b"); q.Add(1050, "c");
            Check.True(!q.TryTakeDue(1099, 100, out _), "1099 shows host time 999: nothing yet");
            Check.True(q.TryTakeDue(1100, 100, out var x) && x == "a", "a at 1100");
            Check.True(!q.TryTakeDue(1100, 100, out _), "b not yet");
            Check.True(q.TryTakeDue(1150, 100, out x) && x == "b", "b");
            Check.True(q.TryTakeDue(1150, 100, out x) && x == "c", "c");
            Check.Equal(0, q.Count);
        }

        [Test]
        public static void DelayQueue_NeverReorders_AndClears()
        {
            var q = new DelayQueue<int>();
            q.Add(1100, 1); q.Add(1050, 2);   // a later arrival with an older tick still waits its turn
            Check.True(!q.TryTakeDue(1190, 100, out _), "the head is not due");
            Check.True(q.TryTakeDue(1200, 100, out var v) && v == 1, "first in");
            Check.True(q.TryTakeDue(1200, 100, out v) && v == 2, "then the second");
            q.Add(5, 3); Check.Equal(1, q.Count); q.Clear(); Check.Equal(0, q.Count);
            Check.True(!q.TryTakeDue(1e9, 100, out _), "empty");
        }

        [Test]
        public static void DelayQueue_RemoveWhere_DropsOnlyWhatMatches_KeepingOrder()
        {
            var q = new DelayQueue<string>();
            q.Add(1000, "spawn1"); q.Add(1010, "visual1"); q.Add(1020, "full1"); q.Add(1030, "visual2"); q.Add(1040, "despawn1");
            Check.Equal(3, q.RemoveWhere(x => !x.StartsWith("visual")));
            Check.Equal(2, q.Count);
            Check.True(q.TryTakeDue(2000, 100, out var v) && v == "visual1", "first kept, in order");
            Check.True(q.TryTakeDue(2000, 100, out v) && v == "visual2", "second kept");
        }

        // ---------------------------------------------------------------- the hit flash

        [Test]
        public static void Flash_NeverEndsBeforeTheOldQuarterSecond()
        {
            Check.True(!FlashRun.Done(0f, 0.1), "a countdown that reads 0 at once (a wrong field) still shows the flash for 0.25 s");
            Check.True(FlashRun.Done(0f, 0.25), "then it ends");
            Check.True(!FlashRun.Done(0.1f, 0.5), "slow motion goes on");
            Check.True(FlashRun.Done(0.1f, FlashRun.MaxSeconds), "capped");
        }

        [Test]
        public static void Flash_RunsToTheEnd_WhateverTheTimeScale_WithACap()
        {
            Check.True(!FlashRun.Finished(0.15f, 0.25), "slow motion: 0.25 s of real time did not finish a 0.2 s flash");
            Check.True(!FlashRun.Finished(0.01f, 1.9), "still running at 1.9 s");
            Check.True(FlashRun.Finished(0f, 0.1), "done when it reaches 0");
            Check.True(FlashRun.Finished(-0.3f, 0.1), "done below 0");
            Check.True(FlashRun.Finished(0.15f, FlashRun.MaxSeconds), "the cap");
            Check.True(FlashRun.Finished(float.NaN, 0.0), "a broken value ends it");
        }

        // ---------------------------------------------------------------- the bullet clock

        static InterpBuffer Path(params (uint t, float x)[] s) { var b = new InterpBuffer(); foreach (var (t, x) in s) b.Add(t, x, 0f); return b; }

        [Test]
        public static void BulletClock_IsTheSameDelayedClockAsEverythingElse()
        {
            var b = Path((0, 0f), (50, 1f), (100, 2f), (150, 3f), (200, 4f));
            for (double now = 100; now <= 300; now += 7)
            {
                var plant = FriendPath.At(b, false, now, 0f, 0f);
                var bullet = FriendPath.At(b, true, now, 20f, 0f);
                Near(plant.x, bullet.x, 1e-5, $"at {now}");
            }
            // the old bullet clock drew host-now minus the latency: host 150 would have shown 3 (or beyond)
            Near(0.5 * 2, FriendPath.At(path200(), true, 150, 20f, 0f).x, 1e-5, "100 ms behind: host time 50");
        }
        static InterpBuffer path200() => Path((0, 0f), (50, 1f), (100, 2f), (150, 3f), (200, 4f));

        [Test]
        public static void BulletClock_ExtrapolatesOnlyPastTheNewestSample()
        {
            var b = Path((0, 0f), (100, 2f));
            var held = FriendPath.At(b, false, 300, 0f, 0f);
            var flying = FriendPath.At(b, true, 300, 20f, 0f);
            Near(2.0, held.x, 1e-6, "a plant holds");
            Near(2.0 + 20f * 0.1, flying.x, 1e-5, "a bullet carries on at its speed from the delayed time");
        }
    }
}

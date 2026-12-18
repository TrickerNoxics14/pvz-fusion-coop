using System;
using System.Collections.Generic;
using FusionMP.Core.Net;

namespace FusionMP.Core.Mirror
{
    /// <summary>What the host's animation was at a host time: state, unwrapped normalized time, whether it loops, its rate
    /// (animator speed x state speed x time scale), the clip's cycles per second at that rate (0 until learned) and the
    /// number of the sample it comes from (a new number is a new sample to look at).</summary>
    public readonly record struct PhaseExpect(int Hash, double U, bool Loop, double Rate, double Cps, int Serial, double Speed);

    /// <summary>
    /// One entity's host animation clock on a friend (real sync M2). The host sends layer 0's state and unwrapped time on every
    /// state change and every 250 ms; the friend shows the host's time ~100 ms behind, so it asks "where was the host's animation
    /// at that time": between two samples by interpolation, past the newest by running on with the host's speed. The clip's own
    /// cycles per second (Base, at rate 1) is learned from the samples themselves, so no clip data is needed, and shared by state
    /// across entities of one kind (the first sample of a known state predicts at once). Pure logic; main thread only.
    /// </summary>
    public sealed class PhaseTrack
    {
        public const int Capacity = 8;
        /// <summary>The longest the host's animation is run on past its newest sample.</summary>
        public const double MaxExtrapolateMs = 1000;
        const double MinBase = 0.02, MaxBase = 30;

        struct Sample { public double T, U, Rate, Speed; public int Hash, Serial; public bool Loop; }

        readonly Sample[] _s = new Sample[Capacity];
        int _start, _count, _serial;
        double _base;
        /// <summary>A rate that several spans in a row agree on but that is not the base: it replaces a wrong one.</summary>
        double _cand; int _candRuns;
        /// <summary>This many agreeing spans in a row replace a learned base (one wild span never does).</summary>
        public const int ReplaceAfter = 3;
        readonly Dictionary<int, double>? _shared;

        public PhaseTrack(Dictionary<int, double>? shared = null) { _shared = shared; }

        public int Count => _count;
        /// <summary>Cycles per second of the current state's clip at rate 1; 0 while not known.</summary>
        public double Base => _base;

        Sample At(int i) => _s[(_start + i) % Capacity];

        /// <param name="speed">The host animator's own speed (default: the rate); a friend sets its animator to it, the game scales time itself.</param>
        public void Add(double hostMs, int hash, double u, bool loop, double rate, double speed = double.NaN)
        {
            if (double.IsNaN(hostMs) || double.IsNaN(u) || double.IsNaN(rate)) return;
            if (_count > 0 && hostMs <= At(_count - 1).T) return;   // late or duplicate
            bool newState = _count == 0 || At(_count - 1).Hash != hash;
            if (_count == Capacity) { _start = (_start + 1) % Capacity; _count--; }
            _s[(_start + _count) % Capacity] = new Sample { T = hostMs, U = u, Rate = rate, Speed = double.IsNaN(speed) ? rate : speed, Hash = hash, Serial = ++_serial, Loop = loop };
            _count++;
            if (newState) { _cand = 0; _candRuns = 0; _base = _shared != null && _shared.TryGetValue(hash, out var known) ? known : 0; return; }
            Learn();
        }

        /// <summary>The clip's rate from the oldest sample of the same state and rate: the longer the span, the less the host's
        /// 50 ms sampling jitter counts.</summary>
        void Learn()
        {
            var last = At(_count - 1);
            if (last.Rate <= 1e-6) return;
            int from = _count - 1;
            while (from > 0)
            {
                var p = At(from - 1);
                if (p.Hash != last.Hash || Math.Abs(p.Rate - last.Rate) > 1e-6) break;
                from--;
            }
            if (from == _count - 1) return;
            var first = At(from);
            double dt = (last.T - first.T) / 1000.0, du = last.U - first.U;
            if (dt <= 0 || du <= 0) return;
            double b = du / dt / last.Rate;
            if (b < MinBase || b > MaxBase) return;   // the host restarted or jumped the clip: not a rate
            if (_base > 0 && (b > _base * 1.5 || b < _base / 1.5))
            {
                // One wild span must not spoil what was learned, but a run of spans that agree with each other is the clip's real
                // rate: a wrong first guess (shared by the whole kind) would otherwise stay for the session.
                if (_candRuns > 0 && b <= _cand * 1.5 && b >= _cand / 1.5) _candRuns++; else { _cand = b; _candRuns = 1; }
                if (_candRuns < ReplaceAfter) return;
            }
            _cand = 0; _candRuns = 0;
            _base = b;
            if (_shared != null) _shared[last.Hash] = b;
        }

        public bool TryExpect(double displayMs, out PhaseExpect e)
        {
            e = default;
            if (_count == 0) return false;
            int i = 0;
            while (i + 1 < _count && At(i + 1).T <= displayMs) i++;
            var s = At(i);
            double u = s.U;
            if (displayMs > s.T)
            {
                if (i + 1 < _count && At(i + 1).Hash == s.Hash)
                {
                    var n = At(i + 1);
                    u = s.U + (n.U - s.U) * ((displayMs - s.T) / (n.T - s.T));
                }
                else if (_base > 0) u = s.U + _base * s.Rate * Math.Min(displayMs - s.T, MaxExtrapolateMs) / 1000.0;
            }
            e = new PhaseExpect(s.Hash, u, s.Loop, s.Rate, _base > 0 ? _base * s.Rate : 0, s.Serial, s.Speed);
            return true;
        }
    }

    /// <summary>The speed controller of a friend's animator (real sync M2): instead of replaying a state at a new time (a visible
    /// jump), the animator's speed is nudged in proportion to how far its phase is from the host's, within +-20%.</summary>
    public static class PhaseSteer
    {
        /// <summary>The phase error that counts as in step (cycles).</summary>
        public const double Tolerance = 0.04;
        /// <summary>Under this the speed is left alone.</summary>
        public const double Deadband = 0.005;
        public const double MaxScale = 0.2;
        /// <summary>Past this a looping clip is set to the host's phase at once, and a one-shot past <see cref="JumpOneShot"/>. A loop's
        /// error is the shortest way round, so it is never over 0.5: a limit of 0.5 would never fire. The lead accepted 0.25 (a
        /// quarter of a cycle off is a visible pose error that steering at +-20% would take over a second to close).</summary>
        public const double JumpLoop = 0.25, JumpOneShot = 0.5;
        /// <summary>The error is meant to close in this many seconds.</summary>
        public const double TauS = 0.4;

        public readonly record struct Step(bool Jump, double JumpTo, double SpeedScale, double Error);

        /// <summary>Cycles the friend's animation is behind the host's (positive: speed up). A loop's error is the shortest way round.</summary>
        public static double Error(double expected, double actual, bool loop)
        {
            double d = expected - actual;
            return loop ? d - Math.Round(d, MidpointRounding.AwayFromZero) : d;
        }

        public static Step Decide(double expected, double actual, bool loop, double cps, double rate)
        {
            double err = Error(expected, actual, loop);
            double limit = loop ? JumpLoop : JumpOneShot;
            double to = loop ? expected - Math.Floor(expected) : expected;
            if (Math.Abs(err) > limit) return new Step(true, to, 1.0, err);
            if (rate <= 1e-6) return Math.Abs(err) > Tolerance ? new Step(true, to, 1.0, err) : new Step(false, 0, 1.0, err);   // frozen: speed cannot close a gap
            if (cps <= 0 || Math.Abs(err) <= Deadband) return new Step(false, 0, 1.0, err);
            double adj = Math.Clamp(err / (TauS * cps), -MaxScale, MaxScale);
            return new Step(false, 0, 1.0 + adj, err);
        }
    }

    /// <summary>A friend shows spawns, removals, visuals and animation changes when its delayed host clock reaches the flush they
    /// came in (FlushMark): first in, first out; a later arrival with an older tick never jumps the queue.</summary>
    public sealed class DelayQueue<T>
    {
        readonly Queue<(uint Tick, T Item)> _q = new Queue<(uint, T)>();
        public int Count => _q.Count;
        public void Add(uint tick, T item) => _q.Enqueue((tick, item));
        public bool TryTakeDue(double hostNowMs, double delayMs, out T item)
        {
            if (_q.Count > 0 && _q.Peek().Tick <= hostNowMs - delayMs) { item = _q.Dequeue().Item; return true; }
            item = default!;
            return false;
        }
        public void Clear() => _q.Clear();
        /// <summary>Drops the queued items <paramref name="drop"/> picks, keeping the rest in order; returns how many went.</summary>
        public int RemoveWhere(Func<T, bool> drop)
        {
            int before = _q.Count;
            var keep = new List<(uint, T)>();
            foreach (var x in _q) if (!drop(x.Item)) keep.Add(x);
            _q.Clear();
            foreach (var x in keep) _q.Enqueue(x);
            return before - keep.Count;
        }
    }

    /// <summary>A friend's hit flash runs on game time (the host's does), so in slow motion it must run longer than a fixed 0.25 s.</summary>
    public static class FlashRun
    {
        public const double MaxSeconds = 2.0;
        /// <summary>A friend never ends a flash sooner than the old fixed time, whatever the countdown reads.</summary>
        public const double MinSeconds = 0.25;
        public static bool Finished(float flashLeft, double unscaledElapsedS) => !(flashLeft > 0f) || unscaledElapsedS >= MaxSeconds;
        public static bool Done(float flashLeft, double unscaledElapsedS) => unscaledElapsedS >= MinSeconds && Finished(flashLeft, unscaledElapsedS);
    }

    /// <summary>Where a friend draws a mirrored thing: everything on the same delayed host clock (a bullet too: it used to be drawn
    /// at host-now minus the latency, ~100 ms ahead of the rest, 0.6 units off in the measurements). Only a bullet that outruns
    /// its newest sample carries on at its velocity; a plant or zombie holds.</summary>
    public static class FriendPath
    {
        public static (float x, float y) At(InterpBuffer b, bool bullet, double hostNowMs, float vx, float vy)
            => bullet ? b.AtWithVelocity(hostNowMs, vx, vy, Play.BeltTimeline.DelayMs) : b.At(hostNowMs, Play.BeltTimeline.DelayMs);
    }
}

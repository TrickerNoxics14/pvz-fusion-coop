namespace FusionMP.Core.Play
{
    public enum PanMoveVerdict { Wait, Go, GoTimeout, GoBadTick, GoNoClock }

    /// <summary>When a friend shows what the host did at a host tick: after the mirror's delay, like every other visual.</summary>
    public static class EndingTiming
    {
        /// <summary>The longest a friend holds its start for the host's clock (a wrong clock estimate must not hang the level).</summary>
        public const double MaxWaitMs = 1000;

        /// <summary>A friend's own Let's Rock: when the delayed host clock reaches the host's, or once it has waited long enough.</summary>
        public static bool StartNow(double hostNowMs, uint tick, double waitedMs) => waitedMs >= MaxWaitMs || Due(hostNowMs, tick);

        /// <summary>The opening pan's release: the friend's clock has reached the host's tick. No mirror delay: the lawn is not mirrored yet.</summary>
        public static bool PanDue(double hostNowMs, uint tick)
        {
            if (tick == 0) return true;
            uint now = unchecked((uint)((long)hostNowMs & 0xFFFFFFFFL));
            return unchecked((int)(now - tick)) >= 0;
        }

        /// <summary>The longest a host's pan tick may lie ahead of the friend's estimate of the host clock; more is a bad clock or a bad host.</summary>
        public const int MaxPanAheadMs = 2000;

        /// <summary>A pan tick too far ahead to wait for (the friend would stand still): it is not trusted.</summary>
        public static bool PanTickBad(double hostNowMs, uint tick)
        {
            if (tick == 0) return false;
            uint now = unchecked((uint)((long)hostNowMs & 0xFFFFFFFFL));
            int ahead = unchecked((int)(tick - now));
            return ahead > MaxPanAheadMs;
        }

        /// <summary>From the host's camera reaching its first move to the moment every copy lets the camera go.</summary>
        public const int PanMoveLeadMs = 350;
        /// <summary>The longest a friend stands at its own camera move for the host's PanMove.</summary>
        public const double PanMoveMaxWaitMs = 1500;

        /// <summary>The moment (32-bit host ms) the cameras move, from the host reaching its move now.</summary>
        public static uint PanMoveTick(double hostNowMs) => unchecked((uint)((long)hostNowMs + PanMoveLeadMs));

        /// <summary>A friend standing at its camera move: wait, or go (and why). hostNowMs is meaningful only with a clock estimate.</summary>
        public static PanMoveVerdict PanMoveCheck(bool haveTick, bool haveClock, double hostNowMs, uint tick, double waitedMs)
        {
            if (waitedMs >= PanMoveMaxWaitMs) return PanMoveVerdict.GoTimeout;
            if (!haveTick) return PanMoveVerdict.Wait;
            if (tick == 0) return PanMoveVerdict.Go;
            if (!haveClock) return PanMoveVerdict.GoNoClock;
            if (PanTickBad(hostNowMs, tick)) return PanMoveVerdict.GoBadTick;
            return PanDue(hostNowMs, tick) ? PanMoveVerdict.Go : PanMoveVerdict.Wait;
        }

        public static bool Due(double hostNowMs, uint tick)
        {
            if (tick == 0) return true;
            // 32-bit milliseconds wrap about every 49 days: compare the difference, not the values.
            uint now = unchecked((uint)((long)hostNowMs & 0xFFFFFFFFL));
            return unchecked((int)(now - tick)) >= BeltTimeline.DelayMs;
        }
    }
}

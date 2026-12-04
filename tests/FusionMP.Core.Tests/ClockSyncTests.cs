using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static class ClockSyncTests
    {
        [Test]
        public static void Clock_SingleSample()
        {
            var c = new ClockSync();
            Check.True(!c.HasSample, "no sample yet");
            Check.Equal(0.0, c.RttMs); Check.Equal(0.0, c.OffsetMs);
            c.AddSample(1000, 51000, 1100);
            Check.True(c.HasSample, "has sample");
            Check.Equal(100.0, c.RttMs);
            Check.Equal(49950.0, c.OffsetMs);
            Check.Equal(51250.0, c.HostNowMs(1300));
        }

        [Test]
        public static void Clock_PicksLowestRtt()
        {
            var c = new ClockSync();
            c.AddSample(0, 1000, 300);    // rtt 300, offset 850
            c.AddSample(1000, 2520, 1040);// rtt 40, offset 1500
            c.AddSample(2000, 3000, 2200);// rtt 200, offset 900
            Check.Equal(40.0, c.RttMs);
            Check.Equal(1500.0, c.OffsetMs);
        }

        [Test]
        public static void Clock_KeepsLast8()
        {
            var c = new ClockSync();
            c.AddSample(0, 5000, 10);     // rtt 10 (best), offset 4995
            for (int i = 1; i <= 8; i++) c.AddSample(i * 1000, i * 1000 + 100, i * 1000 + 100); // rtt 100
            Check.Equal(100.0, c.RttMs);
            Check.Equal(50.0, c.OffsetMs);
        }

        [Test]
        public static void Clock_TieNewestWins_NegativeRttIgnored()
        {
            var c = new ClockSync();
            c.AddSample(0, 100, 50);      // rtt 50, offset 75
            c.AddSample(1000, 1200, 1050);// rtt 50, offset 175
            Check.Equal(175.0, c.OffsetMs);
            c.AddSample(2000, 0, 1990);   // negative rtt: ignored
            Check.Equal(175.0, c.OffsetMs);
            var d = new ClockSync();
            d.AddSample(100, 0, 50);
            Check.True(!d.HasSample, "negative-only gives no sample");
        }
    }
}

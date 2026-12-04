using System;
using FusionMP.Core.Logging;

namespace FusionMP.Core.Tests
{
    public static class ErrorThrottleTests
    {
        [Test]
        public static void Throttle_FirstFull_ThenSuppress_ThenSummaryPer10s()
        {
            long now = 0;
            var t = new ErrorThrottle(() => now);
            var ex = new InvalidOperationException("x");
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", ex, out _));
            for (int i = 0; i < 5; i++) { now += 100; Check.Equal(ErrorThrottle.Kind.Suppress, t.Report("A", ex, out _)); }
            now = 10_000;
            Check.Equal(ErrorThrottle.Kind.Summary, t.Report("A", ex, out int n));
            Check.Equal(6, n, "suppressed count");
            now = 10_500;
            Check.Equal(ErrorThrottle.Kind.Suppress, t.Report("A", ex, out _));
        }

        [Test]
        public static void Throttle_SeparatesSiteAndType()
        {
            var t = new ErrorThrottle(() => 0);
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", new InvalidOperationException(), out _));
            Check.Equal(ErrorThrottle.Kind.First, t.Report("B", new InvalidOperationException(), out _));
            Check.Equal(ErrorThrottle.Kind.First, t.Report("A", new ArgumentException(), out _));
            Check.Equal(ErrorThrottle.Kind.Suppress, t.Report("A", new InvalidOperationException(), out _));
        }
    }
}

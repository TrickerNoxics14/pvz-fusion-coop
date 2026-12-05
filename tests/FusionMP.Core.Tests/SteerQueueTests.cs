using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void SteerQueue_FastTapsGoOutOneByOne_InOrder()
        {
            var q = new SteerQueue();
            q.Press(-1, 0, 1000); q.Press(0, 1, 1010);
            Check.Equal((-1, 0), q.Next(1020)!.Value);
            Check.Equal((-1, 0), q.Next(1030)!.Value);   // kept until the host answers
            q.Done(true, 1100);
            Check.Equal((0, 1), q.Next(1100)!.Value);
            q.Done(true, 1200);
            Check.True(q.Next(1200) == null, "empty");
        }

        [Test]
        public static void SteerQueue_RefusedStepIsTriedAgain_ThenGivenUp()
        {
            var q = new SteerQueue();
            q.Press(1, 0, 1000);
            q.Done(false, 1100);   // the host's board was still sliding
            Check.True(q.Next(1150) == null, "waits a moment");
            Check.Equal((1, 0), q.Next(1100 + SteerQueue.RetryMs)!.Value);
            Check.True(q.Next(1000 + SteerQueue.KeepMs + 1) == null, "an old tap is dropped");
        }

        [Test]
        public static void SteerQueue_HoldsOnlyAFew_AndClears()
        {
            var q = new SteerQueue();
            for (int i = 0; i < 10; i++) q.Press(0, 1, 1000);
            int n = 0;
            while (q.Next(1000) != null) { q.Done(true, 1000); n++; }
            Check.Equal(SteerQueue.Max, n);
            q.Press(0, 1, 1000); q.Clear();
            Check.True(q.Next(1000) == null, "cleared");
        }
    }
}

using FusionMP.Core.Mirror;

namespace FusionMP.Core.Tests
{
    public static class InterpTests
    {
        static void Near(float want, float got, string what) => Check.True(System.Math.Abs(want - got) < 1e-4, $"{what}: want {want}, got {got}");

        [Test]
        public static void Interp_LinearBetweenSamples()
        {
            var b = new InterpBuffer();
            b.Add(0, 0f, 0f); b.Add(100, 10f, 2f);
            var (x, y) = b.At(150);           // shown 100 ms behind: host time 50
            Near(5f, x, "x"); Near(1f, y, "y");
        }

        [Test]
        public static void Interp_BeforeFirst_IsFirst()
        {
            var b = new InterpBuffer();
            b.Add(1000, 3f, 4f); b.Add(1050, 4f, 4f);
            var (x, _) = b.At(1000);          // host time 900, before any sample
            Near(3f, x, "x");
        }

        [Test]
        public static void Interp_LateBatch_HoldsLast()
        {
            var b = new InterpBuffer();
            b.Add(0, 0f, 0f); b.Add(100, 10f, 0f);
            var (x, _) = b.At(400);           // no new sample: hold, never guess ahead for zombies
            Near(10f, x, "x");
        }

        [Test]
        public static void Interp_OutOfOrderSample_Ignored()
        {
            var b = new InterpBuffer();
            b.Add(0, 0f, 0f); b.Add(100, 10f, 0f);
            b.Add(50, 99f, 99f);
            var (x, _) = b.At(150);
            Near(5f, x, "x");
            Check.Equal(2, b.Count);
        }

        [Test]
        public static void Interp_KeepsOnlyRecent_StillCorrect()
        {
            var b = new InterpBuffer();
            for (int i = 0; i < 20; i++) b.Add((uint)(i * 50), i, 0f);
            Check.True(b.Count <= InterpBuffer.Capacity, "bounded");
            var (x, _) = b.At(19 * 50 + 100 - 25);   // between the last two samples
            Near(18.5f, x, "x");
        }

        [Test]
        public static void Interp_Bullet_ExtrapolatesWithVelocity()
        {
            var b = new InterpBuffer();
            b.Add(0, 1f, 2f);
            var (x, y) = b.AtWithVelocity(600, 3f, 0f);    // host time 500: 0.5 s at 3 units/s
            Near(2.5f, x, "x"); Near(2f, y, "y");
        }

        [Test]
        public static void Interp_Empty_Throws()
            => Check.Throws<System.InvalidOperationException>(() => new InterpBuffer().At(0));
    }
}

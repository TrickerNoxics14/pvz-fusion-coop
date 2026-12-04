using System;

namespace FusionMP.Core.Tests
{
    public static class SmokeTests
    {
        [Test]
        public static void Smoke_RunnerWorks() => Check.Equal(2, 1 + 1);

        [Test]
        public static void Smoke_NoTestsMatching_FailsTheGate()
        {
            var shown = Console.Out;
            int code;
            try
            {
                Console.SetOut(System.IO.TextWriter.Null);
                code = TestRunner.Main(new[] { "no-test-has-this-name" });
            }
            finally { Console.SetOut(shown); }
            Check.Equal(1, code, "exit code when nothing ran");
        }

        [Test]
        public static void Smoke_ThrowsCaught() =>
            Check.Throws<InvalidOperationException>(() => throw new InvalidOperationException());
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Util;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Start-up work 2026-12-08: the mod's multiplayer hooks took ~1.6 s before the game could show its main menu. They now
    /// go in a slice per frame after the menu shows, and Host, Join and the lobby finish whatever is left first. These pin
    /// the queue that does it.
    /// </summary>
    public static class StepQueueTests
    {
        sealed class Clock { public long Now; public long Read() => Now; }

        /// <summary>A unit whose steps each take <paramref name="ms"/> on the clock and record their name.</summary>
        static IEnumerable<bool> Unit(Clock c, List<string> log, string name, int steps, long ms, Action? after = null)
        {
            for (int i = 0; i < steps; i++)
            {
                c.Now += ms;
                log.Add(name + i);
                yield return true;
            }
            after?.Invoke();
        }

        [Test]
        public static void StepQueue_RunsAtLeastOneStep_EvenWithNoBudget()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            q.Add("a", Unit(c, log, "a", 3, 10));
            Check.True(q.Step(0), "work remains");
            Check.Equal("a0", string.Join(",", log));
        }

        [Test]
        public static void StepQueue_StopsOnceTheBudgetIsUsed()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            q.Add("a", Unit(c, log, "a", 10, 6));
            q.Step(16);   // 6, 12, 18: the third step crosses the budget, then it stops
            Check.Equal("a0,a1,a2", string.Join(",", log));
            Check.Equal(1, q.Units);
        }

        [Test]
        public static void StepQueue_KeepsTheOrder_AcrossUnits_AndRunsEachUnitsTail()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            bool aDone = false;
            q.Add("a", Unit(c, log, "a", 2, 1, () => aDone = true));
            q.Add("b", Unit(c, log, "b", 2, 1));
            q.Step(100);
            Check.Equal("a0,a1,b0,b1", string.Join(",", log));
            Check.True(aDone, "the code after a unit's last step ran (a module's flags are set there)");
            Check.True(q.Done, "done");
            Check.Equal(4, q.StepsRun);
        }

        [Test]
        public static void StepQueue_FinishNow_RunsAllThatIsLeft_ThenNothing()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            q.Add("a", Unit(c, log, "a", 3, 50));
            q.Add("b", Unit(c, log, "b", 2, 50));
            q.Step(0);
            Check.Equal(4, q.FinishNow());
            Check.Equal("a0,a1,a2,b0,b1", string.Join(",", log));
            Check.True(q.Done && !q.Step(100), "nothing left");
            Check.Equal(0, q.FinishNow());
        }

        [Test]
        public static void StepQueue_AUnitThatThrows_IsReported_AndTheRestStillRuns()
        {
            var c = new Clock(); var log = new List<string>();
            var errors = new List<string>();
            var q = new StepQueue(c.Read, (name, ex) => errors.Add(name + ": " + ex.Message));
            IEnumerable<bool> Bad() { log.Add("bad0"); yield return true; throw new InvalidOperationException("boom"); }
            q.Add("bad", Bad());
            q.Add("b", Unit(c, log, "b", 1, 1));
            q.FinishNow();
            Check.Equal("bad0,b0", string.Join(",", log));
            Check.Equal("bad: boom", string.Join(";", errors));
            Check.True(q.Done, "done");
        }

        [Test]
        public static void StepQueue_FinishNow_FromInsideAStep_DoesNotRunAStepTwice()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            IEnumerable<bool> Calls() { log.Add("x0"); q.FinishNow(); yield return true; log.Add("x1"); yield return true; }
            q.Add("x", Calls());
            q.Add("b", Unit(c, log, "b", 1, 1));
            q.FinishNow();
            Check.Equal("x0,x1,b0", string.Join(",", log));
        }

        [Test]
        public static void StepQueue_CountsTimeAndSlices()
        {
            var c = new Clock(); var log = new List<string>();
            var q = new StepQueue(c.Read);
            q.Add("a", Unit(c, log, "a", 4, 10));
            q.Step(15); q.Step(15);   // 10, 20: two steps a slice
            Check.Equal(4, q.StepsRun);
            Check.Equal(40, q.BusyMs);
            Check.Equal(2, q.Slices);
            Check.Equal(20, q.LongestSliceMs);   // the worst frame, to see a hitch in the log
            // A unit's code after its last step runs on the next call (an iterator ends on the MoveNext after its last yield).
            Check.True(!q.Step(15), "the third call runs only the tail and reports nothing left");
            Check.True(q.Done, "done");
            Check.Equal(4, q.StepsRun);
        }
    }
}

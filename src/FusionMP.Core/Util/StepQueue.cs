using System;
using System.Collections.Generic;

namespace FusionMP.Core.Util
{
    /// <summary>
    /// Work done a slice at a time on the game's main thread (start-up work 2026-12-08: the multiplayer hooks, ~1.6 s, go in
    /// after the main menu shows instead of before it). Each unit is an iterator: a step is one MoveNext that yields, and
    /// the unit's code after its last yield runs on the MoveNext that ends it. Units run in the order they were added.
    /// Not thread safe: call it from one thread.
    /// </summary>
    public sealed class StepQueue
    {
        readonly Func<long> _nowMs;
        readonly Action<string, Exception>? _onError;
        readonly Queue<(string Name, IEnumerable<bool> Steps)> _units = new Queue<(string, IEnumerable<bool>)>();
        string? _name;
        IEnumerator<bool>? _current;
        bool _running;

        public StepQueue(Func<long> nowMs, Action<string, Exception>? onError = null)
        {
            _nowMs = nowMs;
            _onError = onError;
        }

        /// <summary>Units not finished, the one in progress included.</summary>
        public int Units => _units.Count + (_current != null ? 1 : 0);
        public bool Done => Units == 0;
        /// <summary>Steps run so far (yields), and the time spent in them and in the units' tails.</summary>
        public int StepsRun { get; private set; }
        public long BusyMs { get; private set; }
        /// <summary>Calls of <see cref="Step"/> that ran something.</summary>
        public int Slices { get; private set; }
        /// <summary>The longest single <see cref="Step"/> call (the worst frame).</summary>
        public long LongestSliceMs { get; private set; }

        public void Add(string name, IEnumerable<bool> steps) => _units.Enqueue((name, steps));

        /// <summary>Runs steps until <paramref name="budgetMs"/> is used, always at least one. True while work remains.</summary>
        public bool Step(long budgetMs)
        {
            if (_running || Done) return !Done;
            long before = BusyMs;
            Run(budgetMs);
            long ms = BusyMs - before;
            Slices++;
            if (ms > LongestSliceMs) LongestSliceMs = ms;
            return !Done;
        }

        /// <summary>Runs everything left (Host, Join and the lobby call this first). Returns the steps it ran. A call from
        /// inside a step returns 0: the outer run goes on.</summary>
        public int FinishNow()
        {
            if (_running || Done) return 0;
            int before = StepsRun;
            Run(long.MaxValue);
            return StepsRun - before;
        }

        void Run(long budgetMs)
        {
            _running = true;
            long start = _nowMs();
            try
            {
                while (true)
                {
                    if (_current == null)
                    {
                        if (_units.Count == 0) return;
                        var u = _units.Dequeue();
                        _name = u.Name;
                        _current = u.Steps.GetEnumerator();
                    }
                    bool more;
                    try { more = _current.MoveNext(); }
                    catch (Exception ex)
                    {
                        _current = null;
                        _onError?.Invoke(_name ?? "", ex);
                        continue;
                    }
                    if (!more) { _current.Dispose(); _current = null; continue; }
                    StepsRun++;
                    if (_nowMs() - start >= budgetMs) return;
                }
            }
            finally
            {
                BusyMs += _nowMs() - start;
                _running = false;
            }
        }
    }
}

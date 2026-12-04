using System;
using System.Collections.Generic;

namespace FusionMP.Core.Logging
{
    /// <summary>Keeps entries no older than <c>window</c> relative to the newest entry, and never more than
    /// <c>maxEntries</c> entries or <c>maxChars</c> characters (a flood must not grow memory). Thread-safe.</summary>
    public sealed class RingBuffer
    {
        readonly TimeSpan _window;
        readonly object _lock = new object();
        readonly Queue<LogEntry> _items = new Queue<LogEntry>();

        readonly int _maxEntries;
        readonly long _maxChars;
        long _chars;

        public RingBuffer(TimeSpan window, int maxEntries = 50_000, long maxChars = 4_000_000)
        {
            _window = window; _maxEntries = maxEntries; _maxChars = maxChars;
        }

        static long Size(LogEntry e) => 64 + e.Message.Length + (e.DataJson?.Length ?? 0);

        void Evict() => _chars -= Size(_items.Dequeue());

        /// <summary>Returns how many entries still inside the time window had to be dropped for the size caps.</summary>
        public int Add(LogEntry e)
        {
            lock (_lock)
            {
                _items.Enqueue(e);
                _chars += Size(e);
                while (_items.Count > 0 && e.LocalTime - _items.Peek().LocalTime > _window)
                    Evict();
                int capped = 0;
                while (_items.Count > _maxEntries || (_chars > _maxChars && _items.Count > 1)) { Evict(); capped++; }
                return capped;
            }
        }

        public IReadOnlyList<LogEntry> Snapshot()
        {
            lock (_lock) return _items.ToArray();
        }
    }
}

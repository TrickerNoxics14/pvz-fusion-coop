namespace FusionMP.Core.Play
{
    public enum ResumeClick { Resume, Armed }

    /// <summary>The resume rule: the one who paused resumes with one click; anyone else needs <see cref="Clicks"/> clicks, each
    /// within <see cref="WindowMs"/> of the one before (owner 2026-12-10: three, was two). A click under
    /// <see cref="DebounceMs"/> after the last counted one is the same key press reaching two game hooks: not counted.</summary>
    public sealed class ResumeGate
    {
        public const int Clicks = 3, WindowMs = 3000, DebounceMs = 250;
        int _count;
        long _lastAt;

        public ResumeClick Click(bool isPauser, long nowMs)
        {
            if (isPauser) { Reset(); return ResumeClick.Resume; }
            if (_count > 0 && nowMs - _lastAt < DebounceMs) return ResumeClick.Armed;
            if (_count > 0 && nowMs - _lastAt >= WindowMs) _count = 0;   // too slow: this is a new first click
            _count++;
            _lastAt = nowMs;
            if (_count >= Clicks) { Reset(); return ResumeClick.Resume; }
            return ResumeClick.Armed;
        }

        public bool Armed(long nowMs) => _count > 0 && nowMs - _lastAt < WindowMs;
        public void Reset() { _count = 0; _lastAt = 0; }
    }
}

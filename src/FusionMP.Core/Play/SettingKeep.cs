using System;

namespace FusionMP.Core.Play
{
    /// <summary>Remembers the first value of a setting a session must not change, and says what to put back.</summary>
    public sealed class SettingKeep
    {
        float? _v;
        public void Remember(float v) { _v ??= v; }
        public float? Restore(float current) => _v.HasValue && Math.Abs(current - _v.Value) > 0.001f ? _v : null;
        public void Clear() { _v = null; }
    }
}

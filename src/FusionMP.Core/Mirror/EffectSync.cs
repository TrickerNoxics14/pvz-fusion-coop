using System;
using System.Collections.Generic;
using FusionMP.Core.Net;

namespace FusionMP.Core.Mirror
{
    /// <summary>Where under an entity a particle's parent is: the child index at each level, root first (both copies make
    /// the entity from the same prefab). One byte per level, index + 1, up to 4 levels; 0 is the entity itself.</summary>
    public static class EffectPath
    {
        public const int MaxDepth = 4, MaxIndex = 254;

        public static bool Pack(IReadOnlyList<int> indices, out uint path)
        {
            path = 0;
            if (indices.Count > MaxDepth) return false;
            for (int i = 0; i < indices.Count; i++)
            {
                int x = indices[i];
                if (x < 0 || x > MaxIndex) { path = 0; return false; }
                path |= (uint)(x + 1) << (8 * i);
            }
            return true;
        }

        public static List<int> Unpack(uint path)
        {
            var r = new List<int>();
            for (int i = 0; i < MaxDepth; i++)
            {
                uint b = (path >> (8 * i)) & 0xFF;
                if (b == 0) break;
                r.Add((int)b - 1);
            }
            return r;
        }
    }

    /// <summary>
    /// The host's limit on effect traffic (owner 2026-12-09: "perfect" effects, but a DoomBlover makes one splat per zombie
    /// per second and many plants spawn particles all the time). Sounds, shakes and fog blows go out once per frame per id; particles,
    /// effects, sounds and shakes each have a per-kind budget (a burst, refilled per second) and all of them share one total.
    /// The first of each kind and key in a send window always goes, so a rare effect (a doom cloud) is never lost to a flood
    /// of common ones. Other visual kinds are not limited. Main thread only.
    /// </summary>
    public sealed class VisualRate
    {
        public const int TotalBurst = 256, TotalPerSecond = 500;

        public static bool Rated(VisualKind k)
            => k is VisualKind.Particle or VisualKind.Effect or VisualKind.EffectPrefab or VisualKind.Sound or VisualKind.Shake or VisualKind.FogBlown
               or VisualKind.FireRow or VisualKind.IceBurst or VisualKind.ElectricArc or VisualKind.Laser;

        /// <summary>Per kind and key (particle type, sound id, prefab).</summary>
        public static (int Burst, int PerSecond) LimitOf(VisualKind kind) => kind switch
        {
            VisualKind.Sound => (8, 20),
            VisualKind.Shake or VisualKind.FogBlown => (4, 8),
            _ => (64, 64),
        };

        sealed class Bucket { public double Tokens; public long At; }

        readonly Dictionary<(VisualKind, int), Bucket> _buckets = new Dictionary<(VisualKind, int), Bucket>();
        readonly HashSet<(VisualKind, int)> _inWindow = new HashSet<(VisualKind, int)>();
        readonly Dictionary<(VisualKind, int), int> _frameOf = new Dictionary<(VisualKind, int), int>();
        readonly Bucket _total = new Bucket { Tokens = TotalBurst, At = long.MinValue };

        /// <summary>Not sent: over the budget.</summary>
        public Dictionary<VisualKind, long> Dropped { get; } = new Dictionary<VisualKind, long>();
        /// <summary>Not sent: the same sound or shake again in one frame.</summary>
        public Dictionary<VisualKind, long> Repeats { get; } = new Dictionary<VisualKind, long>();

        static void Fill(Bucket b, long now, int burst, int perSecond)
        {
            if (b.At == long.MinValue) { b.At = now; return; }
            if (now > b.At) { b.Tokens = Math.Min(burst, b.Tokens + (now - b.At) * perSecond / 1000.0); b.At = now; }
        }

        public bool Admit(VisualKind kind, int key, int frame, long nowMs)
        {
            if (!Rated(kind)) return true;
            var k = (kind, key);
            if (kind is VisualKind.Sound or VisualKind.Shake or VisualKind.FogBlown)
            {
                if (_frameOf.TryGetValue(k, out int f) && f == frame) { Repeats[kind] = Repeats.GetValueOrDefault(kind) + 1; return false; }
                _frameOf[k] = frame;
            }
            var (burst, perSecond) = LimitOf(kind);
            if (!_buckets.TryGetValue(k, out var b)) _buckets[k] = b = new Bucket { Tokens = burst, At = long.MinValue };
            Fill(b, nowMs, burst, perSecond);
            Fill(_total, nowMs, TotalBurst, TotalPerSecond);
            bool first = _inWindow.Add(k);
            if (!first && (b.Tokens < 1 || _total.Tokens < 1)) { Dropped[kind] = Dropped.GetValueOrDefault(kind) + 1; return false; }
            if (b.Tokens >= 1) b.Tokens -= 1;
            if (_total.Tokens >= 1) _total.Tokens -= 1;
            return true;
        }

        /// <summary>The batch went out (HostMirror.Flush): the next one starts.</summary>
        public void NextWindow() => _inWindow.Clear();

        /// <summary>A new level.</summary>
        public void Reset()
        {
            _buckets.Clear(); _inWindow.Clear(); _frameOf.Clear();
            _total.Tokens = TotalBurst; _total.At = long.MinValue;
            Dropped.Clear(); Repeats.Clear();
        }
    }

    /// <summary>
    /// Whose sound is it (owner 2026-12-09: friends hear every lawn sound, their own clicks and menus still play). A sound
    /// played while UI code runs (a click, a menu, a key) is that player's own, unless the UI action made a lawn change
    /// (planting: <paramref name="lawnDepth"/>). Everything else in a level is lawn: the host sends it, a friend's own lawn
    /// code stays silent and the friend hears the host's.
    /// </summary>
    public static class SoundRule
    {
        /// <summary>The huge and final wave sounds go with their texts (FriendMirror.Announce).</summary>
        public static bool WithWaveText(int sound) => sound == 32 || sound == 33;

        static bool Own(int uiDepth, int lawnDepth) => uiDepth > 0 && lawnDepth == 0;

        /// <param name="scopesReady">False when the UI scope hooks are missing: nothing can be told apart, so the host sends
        /// all (a friend may hear the host's clicks) and friends play their own (they may hear a sound twice), never silence.</param>
        /// <param name="inWaveCode">The host's Board.NewZombieUpdate runs: lawn, even under a click (the next-wave button).</param>
        public static bool HostSends(bool streaming, int sound, int uiDepth, int lawnDepth, bool scopesReady, bool inWaveCode = false)
            => streaming && !WithWaveText(sound) && (!scopesReady || inWaveCode || !Own(uiDepth, lawnDepth));

        /// <param name="replay">The friend mirror plays a host sound.</param>
        /// <param name="localShow">A show the friend runs itself (the win trophy).</param>
        public static bool FriendPlays(bool blocking, bool replay, int uiDepth, int lawnDepth, bool localShow, bool scopesReady)
            => !blocking || replay || localShow || !scopesReady || Own(uiDepth, lawnDepth);
    }
}

namespace FusionMP.Core.Mirror
{
    /// <summary>What a friend's create guard (LogicBlocks) is on: a lawn object, or an effect the host sends (a particle,
    /// a damage number, a screen shake).</summary>
    /// <summary>Create: lawn objects (the mirror's own calls run them). Effect: particles and the like (a host effect's replay
    /// runs them). Drop: a zombie's drops (only the host's game: they come over as their own objects).</summary>
    public enum GuardKind : byte { Create, Effect, Drop }

    /// <summary>
    /// A friend's create guards (LogicBlocks): while its lawn is blocked, only the mirror makes lawn objects (mirrorCall).
    /// Effects are narrower (review 2026-12-09): the host sends every one it makes, so only the replay of a host effect
    /// (effectReplay) makes one here. A mirror create or upgrade runs game code that makes its own (Plant.Upgrade calls
    /// ParticleManager.Spawn), and the host's copy of that effect comes too: it showed twice.
    /// </summary>
    public static class FriendGuard
    {
        public static bool Runs(GuardKind kind, bool blocking, bool mirrorCall, bool effectReplay)
            => !blocking || (kind == GuardKind.Effect ? effectReplay : kind == GuardKind.Drop ? false : mirrorCall);
    }

    /// <summary>Whose sound a scope makes (SoundScope): Ui = that player's own; Lawn = lawn on every copy; HostLawn = lawn
    /// on the host only (a friend's same click becomes a request to the host or stays its own: unchanged there).</summary>
    public enum ScopeRole : byte { Ui, Lawn, HostLawn }

    /// <summary>
    /// The game methods SoundScope hooks, by class and method name (SoundScope finds the classes). Review 2026-12-09: the
    /// whole Mouse.Update counted as UI, so the host's shovel, hammer, wheelbarrow, vase, sun and upgrade clicks played
    /// only on the host; every lawn action a click reaches (the FriendPlay hooks) is a lawn scope inside it.
    /// </summary>
    public static class SoundScopeTable
    {
        public static readonly (string Type, string Method, ScopeRole Role)[] Hooks =
        {
            // OnMouseDown/Up/Enter of buttons, cards, tools and menus (CardUI, InGameBtn, PauseMenu_Btn ...) run from here.
            ("SendMouseEvents", "DoSendMouseEvents", ScopeRole.Ui), ("EventSystem", "Update", ScopeRole.Ui), ("Mouse", "Update", ScopeRole.Ui), ("InGameUI", "Update", ScopeRole.Ui),
            ("Mouse", "TryToSetPlantByCard", ScopeRole.Lawn), ("Mouse", "TryToSetPlantByGlove", ScopeRole.Lawn), ("Mouse", "TryToSetZombieByCard", ScopeRole.Lawn), ("Mouse", "HammerClick", ScopeRole.Lawn),
            // On a friend these are requests (FriendPlay skips the game's method) or its own pick-ups: left as they were.
            ("Shovel", "Use", ScopeRole.HostLawn), ("Hammer", "Use", ScopeRole.HostLawn), ("Wheel", "Use", ScopeRole.HostLawn), ("ScaryPot", "Hitted", ScopeRole.HostLawn),
            ("Mouse", "LeftClickWithSomeThing", ScopeRole.HostLawn), ("Mouse", "LeftClickWithNothing", ScopeRole.HostLawn), ("Mouse", "ClickCard", ScopeRole.HostLawn),
            ("Mouse", "TryToPickPlant", ScopeRole.HostLawn), ("Mouse", "DisassemblePlant", ScopeRole.HostLawn),
            // The next-wave button (EventSystem.Update): the wave starts here (and NewZombieUpdate is wave code, SoundRule).
            ("Board", "StartNextWave", ScopeRole.HostLawn),
        };

        public static bool CountsAsLawn(ScopeRole role, bool isHost) => role == ScopeRole.Lawn || (role == ScopeRole.HostLawn && isHost);
    }
}

namespace FusionMP.Core.Mirror
{
    /// <summary>UltimateFurnace.set_EssenceCount's look (ISIL ops 034-092): stage 0 none, 1 es1, 2 es1 and es2, 3 all three.</summary>
    public static class FurnaceStage
    {
        public static bool Shows(int stage, int obj) => obj >= 1 && obj <= 3 && stage >= obj;
    }
}

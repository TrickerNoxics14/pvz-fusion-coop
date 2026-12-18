using System;
using System.Collections.Generic;
using FusionMP.Mirror;
using FusionMP.Play;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>
    /// Test mode (real sync, M0): what each copy DRAWS, not what was sent. Per frame: every mirrored object (the host's stable
    /// id, so both copies' rows join) with its transform, flip and the animator's state, phase and speed, every belt card, and
    /// the clock. The host's rows are the truth; the same rows on a guest, taken at the same host time, show how far its screen
    /// is from the host's. The bot command "drawn" returns one frame; "drawn" with frames starts recording that many (read
    /// them with "drawn" and no frames once <c>left</c> is 0). Records nothing otherwise. Main thread.
    /// </summary>
    public static class DrawnProbe
    {
        public const int MaxFrames = 600, MaxEntities = 400;
        static readonly List<object?> _frames = new List<object?>();
        static int _left;
        /// <summary>Per object, looked up once (the component searches are the costly part of a frame): its renderer and animator.
        /// A cached component that has been destroyed is looked up again; "none found" stays cached until the next recording.</summary>
        sealed class Parts { public SpriteRenderer? Sr; public Animator? An; public bool SrFound, AnFound; }
        static readonly Dictionary<IntPtr, Parts> _parts = new Dictionary<IntPtr, Parts>();
        public const int ReadChunk = 60;   // frames per "drawn read=1" reply (a reply of hundreds of frames is megabytes)

        public static int Left => _left;

        /// <summary>LateUpdate (after the animators): records while a trace is running.</summary>
        public static void Frame()
        {
            if (_left <= 0) return;
            _left--;
            _frames.Add(Capture());
        }

        public static Dictionary<string, object?> Start(int frames)
        {
            _frames.Clear(); _parts.Clear();
            _left = Math.Clamp(frames, 1, MaxFrames);
            return new Dictionary<string, object?> { ["started"] = _left };
        }

        /// <summary>The next recorded frames (at most <see cref="ReadChunk"/>, taken out), how many are still to be recorded
        /// (<c>left</c>) and how many recorded ones wait for another read (<c>more</c>). Done when both are 0.</summary>
        public static Dictionary<string, object?> Read()
        {
            int n = Math.Min(ReadChunk, _frames.Count);
            var got = _frames.GetRange(0, n);
            _frames.RemoveRange(0, n);
            return new Dictionary<string, object?> { ["frames"] = got, ["left"] = _left, ["more"] = _frames.Count };
        }

        static Parts PartsOf(Component c, object obj)
        {
            if (_parts.Count > 4 * MaxEntities) _parts.Clear();   // objects come and go; never grows without bound
            if (!_parts.TryGetValue(c.Pointer, out var p)) _parts[c.Pointer] = p = new Parts();
            if (p.SrFound && (object?)p.Sr != null && p.Sr == null) p.SrFound = false;   // destroyed: look again
            if (p.AnFound && (object?)p.An != null && p.An == null) p.AnFound = false;
            if (!p.SrFound) { p.Sr = c.GetComponentInChildren<SpriteRenderer>(); p.SrFound = true; }
            if (!p.AnFound) { p.An = (obj as Plant)?.anim ?? c.GetComponentInChildren<Animator>(); p.AnFound = true; }
            return p;
        }

        /// <summary>One frame: the clock, every mirrored entity and the belt.</summary>
        public static Dictionary<string, object?> Capture()
        {
            var j = FusionMP.Net.Join;
            bool guest = j != null;
            double hostNow = AnimTrace.Now();
            var d = new Dictionary<string, object?>
            {
                ["role"] = guest ? "guest" : "host",
                ["frame"] = Time.frameCount,
                ["localMs"] = FusionMP.Net.NowMs(),
                ["hostMs"] = Math.Round(hostNow, 2),   // the host's clock: its own, or this guest's estimate of it
                ["displayMs"] = Math.Round(guest ? hostNow - FusionMP.Core.Play.BeltTimeline.DelayMs : hostNow, 2),   // the host time the guest's lawn shows
                ["timeScale"] = Time.timeScale,
                ["rttMs"] = guest && j!.Clock.HasSample ? Math.Round(j.Clock.RttMs, 1) : 0.0,
                ["clockSynced"] = !guest || j!.Clock.HasSample,   // false: hostMs is only the local clock, the frame cannot be joined
            };
            d["ents"] = Entities();
            d["belt"] = Belt();
            return d;
        }

        /// <summary>[id, kind, type, x, y, rotZ, scaleX, scaleY, flipX, animHash, normalizedTime, animSpeed] per entity.</summary>
        static List<object?> Entities()
        {
            var rows = new List<object?>();
            IEnumerable<(uint Id, FusionMP.Core.Mirror.EntityKind Kind, Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase Obj)> src =
                FusionMP.Net.Host != null ? HostCapture.Objects() : FriendMirror.Objects();
            foreach (var (id, kind, obj) in src)
            {
                if (rows.Count >= MaxEntities) break;
                try
                {
                    var c = (Component)(object)obj;
                    if (c == null || !c.gameObject.activeInHierarchy) continue;
                    var t = c.transform; var p = t.position; var s = t.lossyScale;
                    int type = obj switch { Plant pl => (int)pl.thePlantType, Zombie z => (int)z.theZombieType, Bullet b => (int)b.theBulletType, _ => 0 };
                    var parts = PartsOf(c, obj);
                    var sr = parts.Sr; var an = parts.An;
                    int hash = 0; double nt = 0, speed = 0;
                    if (an != null)
                    {
                        var st = an.GetCurrentAnimatorStateInfo(0);
                        hash = st.fullPathHash; nt = Math.Round(st.normalizedTime, 4); speed = Math.Round(an.speed, 3);
                    }
                    rows.Add(new object?[] { id, kind.ToString(), type, Math.Round(p.x, 3), Math.Round(p.y, 3), Math.Round(t.eulerAngles.z, 2),
                        Math.Round(s.x, 3), Math.Round(s.y, 3), sr != null && sr.flipX, hash, nt, speed });
                }
                catch (Exception ex) { rows.Add(new object?[] { id, "error", ex.Message }); }
            }
            return rows;
        }

        /// <summary>The belt: [id, anchoredPosition.x, index in cardsOnBelt, held] per card; the surface's leftmost x and period.</summary>
        static Dictionary<string, object?>? Belt()
        {
            var cm = ConveyManager.Instance;
            if (cm == null || cm.cardsOnBelt == null) return null;
            var cards = new List<object?>();
            var mine = Mouse.Instance?.theCardOnMouse;
            for (int i = 0; i < cm.cardsOnBelt.Count; i++)
            {
                var c = cm.cardsOnBelt[i];
                if (c == null) continue;
                uint id = FusionMP.Net.Join != null ? FriendBelt.IdOf(c.Pointer) : HostBelt.IdOf(c.Pointer);
                var r = c.GetComponent<RectTransform>();
                cards.Add(new object?[] { id, r != null ? Math.Round(r.anchoredPosition.x, 3) : double.NaN, i, c.isPickUp || (mine != null && mine.Pointer == c.Pointer) });
            }
            bool ok = HostBelt.Surface(cm, out float left, out float period);
            return new Dictionary<string, object?> { ["cards"] = cards, ["scroll"] = ok ? Math.Round(left, 3) : (double?)null, ["period"] = ok ? Math.Round(period, 3) : (double?)null, ["speed"] = Math.Round(cm.speed, 3) };
        }
    }
}

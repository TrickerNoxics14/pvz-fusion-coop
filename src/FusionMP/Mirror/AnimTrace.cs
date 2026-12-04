using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FusionMP.Core.Logging;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Mirror
{
    /// <summary>
    /// Test tool (owner 2026-12-03: plant shoot animations on friends are not proper): every frame, after the animators,
    /// each plant's host id, Animator state hash, normalized time and speed, in the host's clock, plus the mirror's own
    /// animator calls on it (a Play from the state stream, a replayed trigger or parameter). Host and friend files are
    /// compared offline frame by frame. Started by the bot command anim-trace; records nothing otherwise.
    /// </summary>
    public static class AnimTrace
    {
        static StringBuilder? _sb;
        static double _endMs;
        static string? _path;
        static int _rows;

        public static bool On => _sb != null;

        // Screenshots at given host times: both copies capture the same moment of the host's clock, so a side-by-side pair
        // compares what each shows at that moment (the bot's plain screenshots are taken one copy after the other).
        static readonly Queue<(double At, string Path)> _shots = new Queue<(double, string)>();

        public static int ScheduleShots(double startHostMs, int count, double gapMs, string dir)
        {
            if (!Path.IsPathRooted(dir)) throw new ArgumentException("dir must be absolute");
            Directory.CreateDirectory(dir);
            for (int i = 0; i < count; i++) _shots.Enqueue((startHostMs + i * gapMs, Path.Combine(dir, $"{i:00}.png")));
            return count;
        }

        /// <summary>The host's time in ms on either side (the friend's clock follows the host's).</summary>
        public static double Now()
        {
            var j = Net.Join;
            if (j != null && j.Clock.HasSample) return j.Clock.HostNowMs(Net.NowMs());
            return Net.NowMs();
        }

        public static string Start(double seconds, string path)
        {
            if (_sb != null) throw new InvalidOperationException("a trace is already running");
            if (!Path.IsPathRooted(path)) throw new ArgumentException("path must be absolute");
            _sb = new StringBuilder("t_ms\tframe\tid\tkind\thash\tnt\tspeed\tx\ty\tevent\tlayers\tparams\tshape\n");
            _endMs = Now() + seconds * 1000; _path = path; _rows = 0;
            MpLog.I.Info(LogCat.STATE, $"anim trace: {seconds} s to {path}");
            return path;
        }

        static uint IdOf(Component c)
        {
            if (HostCapture.On && HostCapture.TryId(c.Pointer, out var h)) return h;
            return FriendMirror.TryId(c.Pointer, out var f) ? f : 0;
        }

        /// <summary>The mirror's own call on an entity's animator (friend: Play from the state stream, a replayed trigger).</summary>
        public static void Event(uint id, string what)
        {
            if (_sb == null) return;
            _sb.Append(Now().ToString("0.0", CultureInfo.InvariantCulture)).Append('\t').Append(Time.frameCount).Append('\t').Append(id)
               .Append("\tevent\t\t\t\t\t\t").Append(what).Append('\n');
        }

        public static void Frame()
        {
            if (_shots.Count > 0 && Now() >= _shots.Peek().At)
            {
                var (at, path) = _shots.Dequeue();
                try { ScreenCapture.CaptureScreenshot(path); MpLog.I.Debug(LogCat.STATE, $"timed shot {path} at host {Now():0.0} (asked {at:0.0})"); }
                catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "timed shot: " + ex.Message); }
            }
            if (_sb == null) return;
            double now = Now();
            try
            {
                foreach (var p in UnityEngine.Object.FindObjectsOfType<Plant>())
                {
                    if (p == null || p.anim == null) continue;
                    uint id = IdOf(p);
                    if (id == 0) continue;
                    var s = p.anim.GetCurrentAnimatorStateInfo(0);
                    var pos = p.transform.position;
                    _sb.Append(now.ToString("0.0", CultureInfo.InvariantCulture)).Append('\t').Append(Time.frameCount).Append('\t').Append(id).Append("\tplant\t")
                       .Append(s.fullPathHash).Append('\t').Append(s.normalizedTime.ToString("0.0000", CultureInfo.InvariantCulture)).Append('\t')
                       .Append(p.anim.speed.ToString("0.00", CultureInfo.InvariantCulture)).Append('\t')
                       .Append(pos.x.ToString("0.00", CultureInfo.InvariantCulture)).Append('\t').Append(pos.y.ToString("0.00", CultureInfo.InvariantCulture))
                       .Append(p.anim.IsInTransition(0) ? "\ttransition" : "\t").Append('\t').Append(Layers(p.anim)).Append('\t').Append(Params(p.anim))
                       .Append('\t').Append(Shape(p)).Append('\n');
                    _rows++;
                }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "anim trace frame: " + ex.Message); }
            // Bullets and zombies: position only (the shot's pea leaving the mouth, how smoothly things move).
            try
            {
                void Pos(Component c, string kind)
                {
                    if (c == null || !c.gameObject.activeInHierarchy) return;
                    uint id = IdOf(c);
                    if (id == 0) return;
                    var pos = c.transform.position;
                    _sb!.Append(now.ToString("0.0", CultureInfo.InvariantCulture)).Append('\t').Append(Time.frameCount).Append('\t').Append(id).Append('\t').Append(kind)
                       .Append("\t\t\t\t").Append(pos.x.ToString("0.000", CultureInfo.InvariantCulture)).Append('\t').Append(pos.y.ToString("0.000", CultureInfo.InvariantCulture)).Append("\t\n");
                }
                foreach (var b in UnityEngine.Object.FindObjectsOfType<Bullet>()) Pos(b, "bullet");
                foreach (var z in UnityEngine.Object.FindObjectsOfType<Zombie>()) Pos(z, "zombie");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "anim trace positions: " + ex.Message); }
            if (now >= _endMs) Finish();
        }

        /// <summary>Every layer: index:stateHash:normalizedTime:weight (and a transition mark).</summary>
        static string Layers(Animator a)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < a.layerCount; i++)
            {
                var s = a.GetCurrentAnimatorStateInfo(i);
                sb.Append(i).Append(':').Append(s.fullPathHash).Append(':').Append(s.normalizedTime.ToString("0.000", CultureInfo.InvariantCulture))
                  .Append(':').Append(a.GetLayerWeight(i).ToString("0.00", CultureInfo.InvariantCulture)).Append(a.IsInTransition(i) ? ":T" : "").Append(';');
            }
            return sb.ToString();
        }

        /// <summary>Every parameter: name=value (triggers as 0/1 while set).</summary>
        static string Params(Animator a)
        {
            var sb = new StringBuilder();
            try
            {
                foreach (var p in a.parameters)
                {
                    sb.Append(p.name).Append('=');
                    switch (p.type)
                    {
                        case AnimatorControllerParameterType.Float: sb.Append(a.GetFloat(p.nameHash).ToString("0.###", CultureInfo.InvariantCulture)); break;
                        case AnimatorControllerParameterType.Int: sb.Append(a.GetInteger(p.nameHash)); break;
                        default: sb.Append(a.GetBool(p.nameHash) ? 1 : 0); break;
                    }
                    sb.Append(';');
                }
            }
            catch (Exception ex) { sb.Append("err ").Append(ex.Message); }
            return sb.ToString();
        }

        /// <summary>What the shot looks like: the local position, rotation and scale of the plant's direct children
        /// (the head and the body move there, not in layer states).</summary>
        static string Shape(Component c)
        {
            var sb = new StringBuilder();
            var tr = c.transform;
            for (int i = 0; i < tr.childCount && i < 6; i++)
            {
                var ch = tr.GetChild(i);
                var lp = ch.localPosition; var ls = ch.localScale;
                sb.Append(ch.name).Append(':').Append(lp.x.ToString("0.000", CultureInfo.InvariantCulture)).Append(',').Append(lp.y.ToString("0.000", CultureInfo.InvariantCulture))
                  .Append(',').Append(ch.localEulerAngles.z.ToString("0.0", CultureInfo.InvariantCulture)).Append(',').Append(ls.x.ToString("0.000", CultureInfo.InvariantCulture))
                  .Append(',').Append(ls.y.ToString("0.000", CultureInfo.InvariantCulture)).Append(';');
            }
            return sb.ToString();
        }

        static void Finish()
        {
            try { File.WriteAllText(_path!, _sb!.ToString()); MpLog.I.Info(LogCat.STATE, $"anim trace written: {_rows} rows to {_path}"); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "anim trace write: " + ex.Message); }
            _sb = null; _path = null;
        }
    }
}

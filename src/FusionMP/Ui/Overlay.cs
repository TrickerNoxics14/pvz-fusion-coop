using System;
using System.Collections.Generic;
using System.Text;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using UnityEngine;

namespace FusionMP.Ui
{
    /// <summary>Debug overlay (IMGUI). Not player art.</summary>
    public static class Overlay
    {
        const int KeepLines = 5;
        static readonly object Lock = new object();
        static readonly Queue<string> Recent = new Queue<string>();
        static bool _visible, _loggedFirstDraw;
        static KeyCode _key = KeyCode.F9;
        static long _lastSampleMs, _lastIn, _lastOut;
        static double _inPerSec, _outPerSec;

        public static bool Visible => _visible;

        public static void Init()
        {
            if (!Enum.TryParse<KeyCode>(Prefs.OverlayKey, true, out _key)) _key = KeyCode.F9;
            _visible = Prefs.OverlayStartVisible;
            MpLog.I.Written += OnLog;
        }

        static void OnLog(LogEntry e)
        {
            if (e.Level < LogLevel.Warn) return;
            string line = e.Level.ToString().ToUpperInvariant() + " " + e.Cat + " " + e.Message;
            if (line.Length > 110) line = line.Substring(0, 110) + "...";
            lock (Lock) { Recent.Enqueue(line); while (Recent.Count > KeepLines) Recent.Dequeue(); }
        }

        public static void Update()
        {
            if (Input.GetKeyDown(_key)) { _visible = !_visible; MpLog.I.Debug(LogCat.STATE, "overlay " + (_visible ? "shown" : "hidden")); }
            SampleBytes();
        }

        static void SampleBytes()
        {
            long now = Net.NowMs();
            if (now - _lastSampleMs < 1000) return;
            long bi = (Net.Host?.BytesIn ?? Net.Join?.BytesIn) ?? 0, bo = (Net.Host?.BytesOut ?? Net.Join?.BytesOut) ?? 0;
            double dt = (now - _lastSampleMs) / 1000.0;
            if (_lastSampleMs != 0 && dt > 0)
            {
                _inPerSec = Math.Max(0, (bi - _lastIn) / dt);
                _outPerSec = Math.Max(0, (bo - _lastOut) / dt);
            }
            _lastSampleMs = now; _lastIn = bi; _lastOut = bo;
        }

        public static void Draw()
        {
            if (!_visible) return;
            var sb = new StringBuilder();
            var h = Net.Host; var j = Net.Join;
            IReadOnlyList<PlayerEntry>? players = null;
            sb.Append("FusionMP 0.1.0  [").Append(_key).Append("] hides\n");
            if (!GameInfo.BuildOk) sb.Append("NO SESSIONS: ").Append(GameInfo.BuildError).Append('\n');
            if (h != null)
            {
                sb.Append("Role: HOST  State: hosting  Port: ").Append(h.Port).Append('\n');
                sb.Append("Session: ").Append(h.SessionId).Append('\n');
                players = h.Players;
                sb.Append("Ping/offset: n/a (host)\n");
            }
            else if (j != null)
            {
                sb.Append("Role: JOINER  State: ").Append(j.State).Append("  ").Append(j.StatusText).Append('\n');
                sb.Append("Session: ").Append(j.SessionId).Append("  MyId: ").Append(j.MyId == JoinSession.NoId ? "-" : j.MyId.ToString()).Append('\n');
                players = j.Players;
                if (j.Clock.HasSample)
                    sb.Append("Ping: ").Append(j.Clock.RttMs.ToString("0")).Append(" ms  Offset: ").Append(j.Clock.OffsetMs.ToString("0.0")).Append(" ms\n");
                else sb.Append("Ping/offset: no sample\n");
            }
            else sb.Append("Role: none  State: no session\n");
            if (players != null)
                foreach (var p in players)
                    sb.Append("  #").Append(p.Id).Append(' ').Append(p.Name).Append(p.Ready ? "  READY" : "  not ready").Append('\n');
            sb.Append("Bytes/s in ").Append(_inPerSec.ToString("0")).Append("  out ").Append(_outPerSec.ToString("0")).Append('\n');
            sb.Append("Failed patches: ").Append(Patches.FailedCount).Append('\n');
            if (!MpLog.I.FileLoggingHealthy) sb.Append("LOG FILE PROBLEM: ").Append(MpLog.I.LastIoError).Append('\n');
            sb.Append("Last warnings/errors:\n");
            lock (Lock) { if (Recent.Count == 0) sb.Append("  (none)\n"); foreach (var l in Recent) sb.Append("  ").Append(l).Append('\n'); }

            string text = sb.ToString();
            int lines = 1; foreach (char c in text) if (c == '\n') lines++;
            GUI.Box(new Rect(8, 8, 560, 16 + lines * 16), "");
            GUI.Label(new Rect(16, 12, 544, lines * 16 + 8), text);
            if (!_loggedFirstDraw) { _loggedFirstDraw = true; MpLog.I.Info(LogCat.STATE, "overlay drew first frame (" + lines + " lines)"); }
        }
    }
}

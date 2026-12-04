using System;
using System.Globalization;
using FusionMP.Core.Logging;
using UnityEngine;

namespace FusionMP
{
    /// <summary>A PERF line every 5 s while a session runs: round trip, frame rate, the longest frame (shows load stalls), bandwidth.</summary>
    public static class Perf
    {
        const long EveryMs = 5000;
        static long _lastAt = -1, _lastIn, _lastOut;
        static int _frames;
        static float _worst;
        static object? _session;   // a new session (host <-> join switch in one frame) restarts the counters

        /// <summary>Main thread, every frame.</summary>
        public static void Frame()
        {
            if (!Net.Active) { _lastAt = -1; return; }
            float dt = Time.unscaledDeltaTime;
            _frames++;
            if (dt > _worst) _worst = dt;
            long now = Net.NowMs();
            long bin = Net.Host?.BytesIn ?? Net.Join?.BytesIn ?? 0, bout = Net.Host?.BytesOut ?? Net.Join?.BytesOut ?? 0;
            object? s = (object?)Net.Host ?? Net.Join;
            if (!ReferenceEquals(s, _session)) { _session = s; _lastAt = -1; }
            if (_lastAt < 0) { _lastAt = now; _lastIn = bin; _lastOut = bout; _frames = 0; _worst = 0; return; }
            long span = now - _lastAt;
            if (span < EveryMs) return;
            double sec = span / 1000.0;
            var j = Net.Join;
            string rtt = j != null && j.Clock.HasSample ? j.Clock.RttMs.ToString("0", CultureInfo.InvariantCulture) : "-";
            MpLog.I.Info(LogCat.PERF, string.Format(CultureInfo.InvariantCulture,
                "rtt={0} fps={1:0.0} worstFrameMs={2:0} in={3:0}B/s out={4:0}B/s",
                rtt, _frames / sec, _worst * 1000f, (bin - _lastIn) / sec, (bout - _lastOut) / sec));
            _lastAt = now; _lastIn = bin; _lastOut = bout; _frames = 0; _worst = 0;
        }
    }
}

using System;
using System.Collections.Generic;

namespace FusionMP.Core.Play
{
    /// <summary>4.2's in-level tools (owner 2026-12-09: shovel key 1, glove 2, hammer 4, wheelbarrow 5).</summary>
    public enum ToolKind : byte { Shovel = 1, Glove = 2, Hammer = 3, Wheel = 4 }

    /// <summary>
    /// Each friend's own recharge of each tool, kept by the host (owner 2026-12-09: "make each player have their own
    /// cooldown"). A timer runs as the game's own InGameTool.CDUpdate runs the host's tool (ISIL InGameTool.txt CDUpdate):
    /// a board mode that switches recharging off fills it at once; a full timer is ready; otherwise it moves on by what
    /// the tool gains this frame and stops at full. A friend with no timer for a tool has that tool ready. Main thread.
    /// </summary>
    public sealed class ToolTimers
    {
        readonly Dictionary<(byte Player, ToolKind Tool), (float Cd, float Full)> _t = new Dictionary<(byte, ToolKind), (float, float)>();

        /// <summary>Timers still running.</summary>
        public int Count => _t.Count;

        /// <summary>The game started this player's recharge: <paramref name="cd"/> of <paramref name="fullCd"/> (a start at or
        /// above full is no recharge).</summary>
        public void Start(byte player, ToolKind tool, float fullCd, float cd)
        {
            if (!Enum.IsDefined(typeof(ToolKind), tool)) throw new ArgumentException("unknown tool " + (int)tool, nameof(tool));
            if (!float.IsFinite(fullCd) || fullCd < 0f) throw new ArgumentException("bad full recharge " + fullCd, nameof(fullCd));
            if (!float.IsFinite(cd) || cd < 0f) throw new ArgumentException("bad recharge " + cd, nameof(cd));
            if (cd >= fullCd) { _t.Remove((player, tool)); return; }
            _t[(player, tool)] = (cd, fullCd);
        }

        /// <summary>True when this player may use the tool (no timer, or a full one).</summary>
        public bool Ready(byte player, ToolKind tool) => !_t.ContainsKey((player, tool));

        /// <summary>This player's running timer for the tool; false when it is ready.</summary>
        public bool TryGet(byte player, ToolKind tool, out float cd, out float fullCd)
        {
            bool running = _t.TryGetValue((player, tool), out var v);
            cd = v.Cd; fullCd = v.Full;
            return running;
        }

        /// <summary>One frame of every running timer, as CDUpdate: <paramref name="instant"/>(tool) = the board mode with no
        /// recharge (fills it); else <paramref name="advance"/>(tool, cd) = cd after this frame's gain.</summary>
        public void Tick(Func<ToolKind, float, float> advance, Func<ToolKind, bool>? instant = null)
        {
            if (_t.Count == 0) return;
            foreach (var key in new List<(byte, ToolKind)>(_t.Keys))
            {
                var (cd, full) = _t[key];
                if (instant != null && instant(key.Item2)) cd = full;
                else
                {
                    float next = advance(key.Item2, cd);
                    if (!float.IsFinite(next)) throw new InvalidOperationException($"the recharge of {key.Item2} became {next}");
                    cd = next;
                }
                if (cd >= full) _t.Remove(key);
                else _t[key] = (cd, full);
            }
        }

        /// <summary>A player who left: its timers go.</summary>
        public void Forget(byte player)
        {
            foreach (var key in new List<(byte Player, ToolKind)>(_t.Keys)) if (key.Player == player) _t.Remove(key);
        }

        public void Clear() => _t.Clear();
    }
}

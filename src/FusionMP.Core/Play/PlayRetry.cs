using System;
using System.Collections.Generic;
using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    /// <summary>
    /// A friend's tool use (hammer, wheelbarrow, ...) needs the host's hand: the host's mouse. A person hosting holds a seed
    /// packet or a plant most of the time they play, so refusing at once made those tools fail nearly every time (session
    /// 2026-12-06: 11 of 12 hammer swings). Such requests wait here and are tried again every frame; if the host's hand is still
    /// full after <see cref="MaxWaitMs"/> the friend is told so (Reason.HostBusy).
    /// </summary>
    public sealed class PlayRetry
    {
        public const long MaxWaitMs = 3000;
        readonly List<(byte Who, ActionRequest Q, long Since)> _held = new List<(byte, ActionRequest, long)>();

        public int Count => _held.Count;

        public void Hold(byte who, ActionRequest q, long nowMs) => _held.Add((who, q, nowMs));

        public void Clear() => _held.Clear();

        /// <summary>A friend who left has nobody to answer: whatever of theirs still waits is dropped.</summary>
        public int DropPlayers(Func<byte, bool> gone) => _held.RemoveAll(x => gone(x.Who));

        /// <summary>Tries every waiting request again, oldest first; those that are decided (or out of time) are delivered and dropped.</summary>
        public void Pump(long nowMs, Func<byte, ActionRequest, ActionReply> handle, Action<byte, ActionRequest, ActionReply> deliver)
        {
            for (int i = 0; i < _held.Count; )
            {
                var (who, q, since) = _held[i];
                var r = handle(who, q);
                if (r.Reason == Reason.HostBusy && nowMs - since < MaxWaitMs) { i++; continue; }
                _held.RemoveAt(i);
                deliver(who, q, r);
            }
        }
    }
}

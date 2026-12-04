using System.Linq;

namespace FusionMP.Core.Level
{
    /// <summary>The friend's side of the card pick: which host verdicts to take.</summary>
    public static class PickSync
    {
        /// <summary>The host's ready flag for me counts only in a state that answers my latest MyPicks (its echoed revision
        /// is the one I sent last). An older state, still on its way when I pressed ready, says nothing about my ready.</summary>
        public static bool AdoptHostReady(ushort lastSentRev, PlayerPicks me) => me.Rev == lastSentRev;

        /// <summary>What makes a pick state new for the friend's driver (it skips a state with the same key).</summary>
        public static string StateKey(Net.PickState s, byte myId)
            => string.Join(";", s.Players.Select(p => p.Id + ":" + string.Join(",", p.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : ""))) + "/" + string.Join(",", p.Forced)
                + (p.Id == myId ? $"|r{(p.Ready ? 1 : 0)}v{p.Rev}" : "")));   // my ready and revision too (final review)
    }
}

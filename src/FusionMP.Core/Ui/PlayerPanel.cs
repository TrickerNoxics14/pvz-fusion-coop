using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Ui
{
    /// <summary>A row of the in-level player list. Here: the player is in this level and has loaded it.</summary>
    public sealed record PanelRow(byte Id, string Name, bool IsHost, bool Here, IReadOnlyList<Pick> Plants);

    public static class PlayerPanel
    {
        /// <summary>Rows in roster order; empty without a level or with nobody else to show.</summary>
        public static IReadOnlyList<PanelRow> Rows(IReadOnlyList<PlayerEntry> roster, PickState? state)
        {
            if (state == null || roster.Count < 2) return new PanelRow[0];
            return roster.Select(p =>
            {
                var s = state.Players.FirstOrDefault(x => x.Id == p.Id);
                var plants = s == null ? new List<Pick>() : s.Forced.Select(f => new Pick(f, false)).Concat(s.Picks).ToList();
                return new PanelRow(p.Id, p.Name, p.Id == 0, s != null && s.Loaded, plants);
            }).ToList();
        }
    }
}

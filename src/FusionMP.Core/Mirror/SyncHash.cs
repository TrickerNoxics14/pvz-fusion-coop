using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FusionMP.Core.Mirror
{
    /// <summary>What the sync check compares for one entity (design 6.4): id, type, row, quantized position, health, armor, status bits.</summary>
    public readonly record struct EntitySample(uint Id, EntityKind Kind, int Type, int Row, float X, float Y, int Health, int Armor1, int Armor2, ushort Status);

    /// <summary>
    /// The once-a-second sync check (design 6.4). Order does not matter (sorted by id); positions are compared in steps of
    /// 0.05 world units so the friend's 100 ms display delay and float noise never count as a difference. FNV-1a 64.
    /// </summary>
    public static class SyncHash
    {
        public const float Quantum = 0.05f;
        const ulong Offset = 14695981039346656037UL, Prime = 1099511628211UL;

        static int Q(float v) => (int)Math.Round(v / Quantum, MidpointRounding.AwayFromZero);

        static ulong Mix(ulong h, int v)
        {
            unchecked
            {
                for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (i * 8)); h *= Prime; }
                return h;
            }
        }

        static ulong Fold(ulong h, EntitySample e)
        {
            h = Mix(h, (int)e.Id); h = Mix(h, (int)e.Kind); h = Mix(h, e.Type); h = Mix(h, e.Row);
            h = Mix(h, Q(e.X)); h = Mix(h, Q(e.Y)); h = Mix(h, e.Health); h = Mix(h, e.Armor1); h = Mix(h, e.Armor2);
            return Mix(h, e.Status);
        }

        public static ulong Of(IEnumerable<EntitySample> s, int sun, int wave)
        {
            ulong h = Offset;
            int n = 0;
            foreach (var e in s.OrderBy(x => x.Id)) { h = Fold(h, e); n++; }
            h = Mix(h, n); h = Mix(h, sun); return Mix(h, wave);
        }

        public static uint OfOne(EntitySample e)
        {
            ulong h = Fold(Offset, e);
            return unchecked((uint)(h ^ (h >> 32)));
        }

        static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>One line per difference, naming the id, kind and field: what the SYNC log shows on a mismatch.</summary>
        public static List<string> Diff(IReadOnlyList<EntitySample> host, IReadOnlyList<EntitySample> friend)
        {
            var d = new List<string>();
            var f = friend.ToDictionary(x => x.Id);
            var hIds = new HashSet<uint>();
            foreach (var h in host.OrderBy(x => x.Id))
            {
                hIds.Add(h.Id);
                if (!f.TryGetValue(h.Id, out var o)) { d.Add($"id {h.Id} {h.Kind} missing on friend"); continue; }
                string who = $"id {h.Id} {h.Kind}";
                if (h.Kind != o.Kind) d.Add($"{who} kind {h.Kind} vs {o.Kind}");
                if (h.Type != o.Type) d.Add($"{who} type {h.Type} vs {o.Type}");
                if (h.Row != o.Row) d.Add($"{who} row {h.Row} vs {o.Row}");
                if (Q(h.X) != Q(o.X)) d.Add($"{who} x {F(h.X)} vs {F(o.X)}");
                if (Q(h.Y) != Q(o.Y)) d.Add($"{who} y {F(h.Y)} vs {F(o.Y)}");
                if (h.Health != o.Health) d.Add($"{who} health {h.Health} vs {o.Health}");
                if (h.Armor1 != o.Armor1) d.Add($"{who} armor1 {h.Armor1} vs {o.Armor1}");
                if (h.Armor2 != o.Armor2) d.Add($"{who} armor2 {h.Armor2} vs {o.Armor2}");
                if (h.Status != o.Status) d.Add($"{who} status {h.Status} vs {o.Status}");
            }
            foreach (var o in friend.OrderBy(x => x.Id)) if (!hIds.Contains(o.Id)) d.Add($"id {o.Id} {o.Kind} extra on friend");
            return d;
        }
    }
}

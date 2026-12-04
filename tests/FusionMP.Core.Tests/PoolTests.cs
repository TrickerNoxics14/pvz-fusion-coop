using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Owner 2026-12-04: the host chooses whose plants friends pick from. Off (a pool is sent): everything the
    /// host has unlocked, even plants the friend has not. On (no pool): the friend's own.</summary>
    public static partial class SessionTests
    {
        static string PoolPicks(Rig rig, byte id) => string.Join(",", Entry(rig, id).Picks.Select(p => p.Plant));

        static void PickWith(int[] pool, int[] friendUnlocked, string expected)
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(seq => Enter(rig)(seq) with { Pool = pool });
            rig.Pump(() => a.Level.Enter != null, "enter");
            Check.Equal(string.Join(",", pool), string.Join(",", a.Level.Enter!.Pool));
            a.SendLoaded(true, "", friendUnlocked);
            a.SendPicks(new[] { new Pick(1, false), new Pick(2, false) }, false);
            rig.Pump(() => PoolPicks(rig, 1) == expected, "Ann holds " + expected);
            Check.Equal(string.Join(",", pool.Length > 0 ? pool.OrderBy(x => x) : friendUnlocked.OrderBy(x => x)),
                string.Join(",", rig.Host.Level!.Cards(1)!.Value.Unlocked.OrderBy(x => x)));
        }

        [Test] public static void Pool_Off_FriendUsesTheHostsPlants_NotItsOwnExtras() => PickWith(new[] { 1 }, new[] { 2 }, "1");
        [Test] public static void Pool_On_FriendUsesItsOwnPlants() => PickWith(Array.Empty<int>(), new[] { 2 }, "2");
    }
}

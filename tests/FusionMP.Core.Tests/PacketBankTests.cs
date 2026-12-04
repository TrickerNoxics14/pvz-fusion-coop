using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Plan 3b Task 2: the host's record of one friend's seed packets (cost, cooldown, uses), checked before the
    /// host plants for that friend.</summary>
    public static class PacketBankTests
    {
        const int Pea = 0, Sun = 1, Puff = 8, Forced = 40;

        // Cost 100 / 7.5 s cooldown for everything, 0 = no use limit; the extra copy costs 50 more.
        static (int, float, int) Data(int type, bool extra) => (extra ? 150 : 100, 7.5f, type == Puff ? 3 : 0);

        static PacketBank Bank(params Pick[] picks) => PacketBank.Build(picks, Array.Empty<int>(), new HashSet<int>(), Data);

        [Test]
        public static void PacketBank_Ready_Ok()
        {
            var b = Bank(new Pick(Pea, false));
            Check.Equal(Reason.Ok, b.Check(Pea, false, 100));
            var p = b.All.Single();
            Check.Equal(100, p.Cost); Check.Within(7.5, p.FullCd, 1e-6); Check.Within(7.5, p.Cd, 1e-6);
        }

        [Test]
        public static void PacketBank_Cooling_RejectsUntilTicked()
        {
            var b = Bank(new Pick(Pea, false));
            b.Used(Pea, false);
            Check.Equal(Reason.Cooling, b.Check(Pea, false, 1000));
            b.Tick(7.4f);
            Check.Equal(Reason.Cooling, b.Check(Pea, false, 1000));
            Check.Within(7.4, b.All[0].Cd, 1e-4);
            b.Tick(0.2f);
            Check.Equal(Reason.Ok, b.Check(Pea, false, 1000));
            Check.Within(7.5, b.All[0].Cd, 1e-6);   // capped at FullCd
        }

        [Test]
        public static void PacketBank_TickZero_NoChange()
        {
            var b = Bank(new Pick(Pea, false));
            b.Used(Pea, false);
            b.Tick(0f); b.Tick(-1f);
            Check.Within(0, b.All[0].Cd, 1e-9);
        }

        [Test]
        public static void PacketBank_NoSun()
        {
            var b = Bank(new Pick(Pea, false));
            Check.Equal(Reason.NoSun, b.Check(Pea, false, 99));
            Check.Equal(Reason.Ok, b.Check(Pea, false, 100));
        }

        [Test]
        public static void PacketBank_NotYours()
        {
            var b = Bank(new Pick(Pea, false));
            Check.Equal(Reason.NotYours, b.Check(Sun, false, 1000));
            Check.Equal(Reason.NotYours, b.Check(Pea, true, 1000));
        }

        [Test]
        public static void PacketBank_CardKey_LevelCardsAreKeyedByTheirPlant()
        {
            // Hammer level (probe 2026-12-03): two cards report seed type 0 and their plant in the plant type.
            Check.Equal(1173, PacketBank.CardKey(0, 1173));
            Check.Equal(1179, PacketBank.CardKey(0, 1179));
            Check.Equal(239, PacketBank.CardKey(239, 239));
            Check.Equal(0, PacketBank.CardKey(0, 0));        // a Peashooter card stays a Peashooter
            Check.Equal(3, PacketBank.CardKey(3, 0));        // an unset plant type never replaces the seed type
        }

        [Test]
        public static void PacketBank_NormalAndExtra_Separate()
        {
            var b = Bank(new Pick(Pea, false), new Pick(Pea, true));
            Check.Equal(150, b.All.Single(p => p.Extra).Cost);
            b.Used(Pea, false);
            Check.Equal(Reason.Cooling, b.Check(Pea, false, 1000));
            Check.Equal(Reason.Ok, b.Check(Pea, true, 1000));
            Check.Equal(Reason.NoSun, b.Check(Pea, true, 149));
        }

        [Test]
        public static void PacketBank_ForcedNotUnlocked_NoPacket()
        {
            var b = PacketBank.Build(new[] { new Pick(Pea, false) }, new[] { Forced, Sun }, new HashSet<int> { Sun }, Data);
            Check.Equal(2, b.All.Count);
            Check.True(b.All.All(p => p.Type != Forced), "a forced card the friend has not unlocked gets no packet");
            Check.Equal(Reason.Locked, b.Check(Forced, false, 1000));
            Check.Equal(Reason.Ok, b.Check(Sun, false, 1000));
        }

        [Test]
        public static void PacketBank_MaxUses_PlantingsPerCooldown()
        {
            // Probe 3b (f): maxUsedTimes is plantings before the cooldown starts, not a level limit (Peashooter 1/1 is
            // available again after its cooldown). Puff-shroom: 1 + 2 = three plantings, then the cooldown.
            var b = Bank(new Pick(Puff, false));
            for (int i = 0; i < 2; i++) { b.Used(Puff, false); Check.Equal(Reason.Ok, b.Check(Puff, false, 1000), "no cooldown after use " + (i + 1)); }
            b.Used(Puff, false);
            Check.Equal(Reason.Cooling, b.Check(Puff, false, 1000));
            Check.Equal(0, b.All[0].Uses);
            b.Tick(7.5f);
            Check.Equal(Reason.Ok, b.Check(Puff, false, 1000));
            for (int round = 0; round < 3; round++) { b.Used(Puff, false); b.Used(Puff, false); b.Used(Puff, false); b.Tick(7.5f); }
            Check.Equal(Reason.Ok, b.Check(Puff, false, 1000));   // never used up
        }

        [Test]
        public static void PacketBank_NoData_NoPacket()
        {
            // Final review: a plant without game data must not become a free, never-cooling packet (fail closed).
            var b = PacketBank.Build(new[] { new Pick(Pea, false), new Pick(Sun, false) }, Array.Empty<int>(), new HashSet<int>(),
                (t, x) => t == Sun ? (-1, 0f, 0) : Data(t, x));
            Check.Equal(1, b.All.Count);
            Check.Equal(Reason.Unsupported, b.Check(Sun, false, 1000));
            Check.Equal(Reason.Ok, b.Check(Pea, false, 1000));
        }

        [Test]
        public static void PacketBank_Used_RestartsCooldownAndCountsUse()
        {
            var b = Bank(new Pick(Pea, false), new Pick(Sun, false));
            b.Used(Pea, false);
            var pea = b.All.Single(p => p.Type == Pea);
            Check.Within(0, pea.Cd, 1e-9); Check.Equal(0, pea.Uses);   // no limit given: every planting starts the cooldown
            Check.Within(7.5, b.All.Single(p => p.Type == Sun).Cd, 1e-6);   // the other packet is untouched
            Check.Throws<InvalidOperationException>(() => b.Used(Puff, false));
        }
    }
}

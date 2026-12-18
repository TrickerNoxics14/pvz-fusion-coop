using System;
using System.Collections.Generic;
using CustomizeLib.MelonLoader;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: MelonInfo(typeof(FloatingPot.FloatingPotMod), "FloatingPot", "1.0.0", "FusionMP")]
[assembly: MelonGame("LanPiaoPiao", "PlantsVsZombiesRH")]
[assembly: MelonAdditionalDependencies("CustomizeLib.MelonLoader")]

namespace FloatingPot
{
    /// <summary>
    /// Floating Pot (owner 2026-12-09; spec docs/superpowers/specs/2026-12-09-floating-pot-design.md): Flower Pot + Lily Pad.
    /// Goes on land, roof or pool and holds only water plants. A separate mod on CustomizeLib (Fusion+'s plant library):
    /// removing FloatingPot.dll removes the plant. Nothing of the game's own plants, recipes or rules is changed.
    /// </summary>
    public sealed class FloatingPotMod : MelonMod
    {
        /// <summary>Unused by the game (enum ends at 5010) and by Fusion+ (6000s) as of 2026-12-09; checked at start.</summary>
        public const int Id = 9126;
        public const int Cost = 50;
        public static PlantType Type => (PlantType)Id;
        internal static bool Registered;

        /// <summary>A plant that may sit in the Floating Pot: a water plant other than the plain lily pads.</summary>
        internal static bool FitsInPot(PlantType t)
            => Rules.FloatPotRule.FitsInPot(TypeMgr.IsWaterPlant(t), t == PlantType.LilyPad || t == PlantType.Tower_lilyPad);
        internal static MelonLogger.Instance Log = null!;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            PrepareHooks();
        }

        /// <summary>
        /// Compiles every hook of this mod now, at load. Seen 2026-12-11: the first Pot death in a game was inside the game's
        /// Board.Start (a friend's copy, challenge 60 after a glove move in 59), and compiling DiePatch.Postfix right there
        /// never finished, so the game froze; compiled at load, the same steps passed every time. Only the moment of
        /// compiling changes, not what any hook does.
        /// </summary>
        static void PrepareHooks()
        {
            int done = 0;
            foreach (var t in typeof(FloatingPotMod).Assembly.GetTypes())
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public
                             | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    if (m.IsGenericMethodDefinition) continue;
                    try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); done++; }
                    catch (Exception ex) { Log.Warning($"Floating Pot: could not compile {t.Name}.{m.Name} at load: {ex.Message}"); }
                }
            }
            Log.Msg($"Floating Pot: {done} hook method(s) compiled at load");
        }

        /// <summary>Runs just before the game loads its resources, ahead of CustomizeLib's own LoadResources prefix that
        /// copies registered plants into the game (Unity objects made in OnInitializeMelon did not survive to that point).</summary>
        internal static void Register()
        {
            if (Registered) return;
            if (Enum.IsDefined(typeof(PlantType), Id) || CustomCore.CustomPlantTypes.Contains(Type))
            {
                Log.Error($"plant id {Id} is already taken by the game or another mod; the Floating Pot is not added");
                return;
            }
            var (prefab, preview) = Build.Placeholders();
            // Real look and numbers are filled in after the game loads its own plants (Build.Fill, GameAPP.LoadResources).
            CustomCore.RegisterCustomPlant<Pot>(Id, prefab, preview,
                new List<(int, int)> { ((int)PlantType.Pot, (int)PlantType.LilyPad), ((int)PlantType.LilyPad, (int)PlantType.Pot) },
                0f, 0f, 0, 300, 7.5f, Cost);
            CustomCore.AddPlantAlmanacStrings(Type, "Floating Pot",
                "Lets you grow water plants anywhere: on land, on the roof or in the pool.",
                "Made from a Flower Pot and a Lily Pad. Only water plants fit in it.", Cost);
            // Counted as a pot, so a plant on it sits raised as on a Flower Pot; where things may go is PlacementPatch's.
            if (!CustomCore.TypeMgrExtra.IsPot.Contains(Type)) CustomCore.TypeMgrExtra.IsPot.Add(Type);
            Registered = true;
            Log.Msg($"Floating Pot registered as plant {Id}");
        }
    }

    [HarmonyPatch(typeof(GameAPP), nameof(GameAPP.LoadResources))]
    static class LoadResourcesPatch
    {
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        static void Prefix()
        {
            try { FloatingPotMod.Register(); }
            catch (Exception ex) { FloatingPotMod.Log.Error("Floating Pot: could not register: " + ex); }
        }

        static void Postfix()
        {
            if (!FloatingPotMod.Registered) return;
            try { Build.Fill(); }
            catch (Exception ex) { FloatingPotMod.Log.Error("Floating Pot: could not build its look: " + ex); }
        }
    }
}

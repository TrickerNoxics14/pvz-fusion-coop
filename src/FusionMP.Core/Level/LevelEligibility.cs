using System;
using System.Collections.Generic;

namespace FusionMP.Core.Level
{
    /// <summary>What the game says about the level just loaded (read at runtime, never from level numbers).</summary>
    public sealed record LevelFlags(int LevelType, bool CanSelectCard, bool HasLevelData, bool HasTutor, IReadOnlyDictionary<string, bool> BoardTags);

    public static class LevelEligibility
    {
        /// <summary>Level styles stage 2 cannot play together (research m2-level-flow.md section 3). Tutorial levels (isTutor, TutorManager)
        /// are played together (owner, 2026-12-02: "Play them together"); HasTutor is only logged.</summary>
        public static readonly string[] BlockingTags =
        {
            "isConvey", "isExchange", "disableSelectCard", "disableInInterlude", "isBoss", "isBoss2", "isScaryPot",
            "isIZ", "isBejeweled", "isBubbleGame", "isSeedRain", "isTowerDefence", "isShooting", "rogueShooting", "newShooting",
            "isRogue", "isTreasure", "isSuperRandom", "isNormalRandom", "isElementRandom", "isDrawCards", "isUltimateSuperRandom", "isHappyRandom",
        };

        /// <summary>A hammer challenge level ("Whack a Zombie"): challenge type with the hammer tag and nothing else blocking
        /// but its missing interlude.</summary>
        public static bool IsHammer(LevelFlags f)
        {
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("isHammerZombie", out bool hammer) || !hammer) return false;
            foreach (var t in BlockingTags)
                if (t != "disableInInterlude" && (!f.BoardTags.TryGetValue(t, out bool on) || on)) return false;
            return !f.HasLevelData;
        }

        /// <summary>The "I, Zombie" challenge against the computer's plants (stage 3g).</summary>
        public static bool IsIZombie(LevelFlags f)
        {
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("Iz_ai", out bool iz) || !iz) return false;
            foreach (var t in BlockingTags)
                if (t != "disableInInterlude" && (!f.BoardTags.TryGetValue(t, out bool on) || on)) return false;
            return !f.HasLevelData;
        }

        /// <summary>Rules a conveyor minigame may add on top of the belt.</summary>
        static readonly string[] BeltRules = { "isNight", "isRoof", "bungiBattle", "isSquash", "isLoonGame", "smallZombie" };   // boss fights (77, 144) unproven: solo

        /// <summary>A conveyor level: Adventure 27, 36, 45, or a challenge-menu minigame on a belt. Cards arrive on a belt
        /// and are dealt in turn (BeltDeal).</summary>
        public static bool IsConveyor(LevelFlags f)
        {
            if (f.LevelType == 1) return IsBeltMinigame(f);
            if (f.LevelType != 0 || f.BoardTags == null || f.HasLevelData) return false;
            foreach (var t in BlockingTags)
            {
                if (!f.BoardTags.TryGetValue(t, out bool on)) return false;
                if (t == "isConvey" || t == "disableSelectCard") { if (!on) return false; }
                else if (on && t != "disableInInterlude") return false;
            }
            return true;
        }

        static bool IsBeltMinigame(LevelFlags f)
        {
            if (f.BoardTags == null || f.HasLevelData || !f.BoardTags.TryGetValue("isConvey", out bool belt) || !belt
                || !f.BoardTags.TryGetValue("disableSelectCard", out bool noPick) || !noPick) return false;
            foreach (var t in BlockingTags) if (!f.BoardTags.ContainsKey(t)) return false;
            foreach (var kv in f.BoardTags)
                if (kv.Value && kv.Key != "isConvey" && kv.Key != "disableSelectCard" && kv.Key != "disableInInterlude" && System.Array.IndexOf(BeltRules, kv.Key) < 0) return false;
            return true;
        }

        /// <summary>A Survival level: a card pick before each round; day, night, roof and endless (travel stays solo).</summary>
        public static bool IsSurvival(LevelFlags f)
        {
            if (f.LevelType != 3 || !f.CanSelectCard || f.BoardTags == null) return false;
            foreach (var t in BlockingTags) if (!f.BoardTags.TryGetValue(t, out bool on) || on) return false;
            foreach (var kv in f.BoardTags) if (kv.Value && kv.Key != "isNight" && kv.Key != "isRoof" && kv.Key != "isEndless") return false;
            return true;
        }

        /// <summary>A Puzzle menu level ("I, Zombie" 2 to 10): they have level data; the first tile (Auto-fight &amp; Sandbox) has
        /// none and stays solo (probe 2026-12-04).</summary>
        public static bool IsPuzzle(LevelFlags f)
        {
            if (f.LevelType != 2 || !f.HasLevelData || f.BoardTags == null || !f.BoardTags.TryGetValue("isIZ", out bool iz) || !iz) return false;
            foreach (var t in BlockingTags)
                if (t != "isIZ" && t != "disableInInterlude" && t != "disableSelectCard" && (!f.BoardTags.TryGetValue(t, out bool on) || on)) return false;
            return true;
        }

        /// <summary>Vasebreaker: starts by itself with vases on the lawn; cards come out of them.</summary>
        public static bool IsVasebreaker(LevelFlags f)
        {
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("isScaryPot", out bool pot) || !pot) return false;
            foreach (var t in BlockingTags)
                if (t != "isScaryPot" && t != "disableInInterlude" && t != "disableSelectCard" && (!f.BoardTags.TryGetValue(t, out bool on) || on)) return false;
            return true;
        }

        /// <summary>The level's cards are zombies.</summary>
        public static bool ZombieCards(LevelFlags f) => IsIZombie(f) || IsPuzzle(f);

        /// <summary>Played together without a card pick: the level gives its own cards.</summary>
        public static bool NoCardPick(LevelFlags f) => IsHammer(f) || IsIZombie(f) || IsConveyor(f) || IsPuzzle(f) || IsVasebreaker(f);

        /// <summary>Rules that mirrored correctly in two copies (trial 2026-12-04). Any other true tag keeps the level solo.</summary>
        public static readonly string[] ChallengeRules =
        {
            "isNight", "isRoof", "isScaredyDream", "isColumn", "isMirror", "isIndestructible", "disableSummonZombie", "freeCamera",
            "isBigMap", "isLookStar", "fastZombie", "isHugeGravity", "lightShadow", "isFlagGame", "disableMower", "HorseBoss", "isSeedRain",
        };

        /// <summary>A challenge with a card pick and zombie waves, plain or with one of the rules above.</summary>
        public static bool IsPlainChallenge(LevelFlags f)
        {
            if (f.LevelType != 1 || !f.CanSelectCard || f.HasLevelData || f.BoardTags == null) return false;
            foreach (var t in BlockingTags) if (!f.BoardTags.ContainsKey(t)) return false;
            foreach (var kv in f.BoardTags) if (kv.Value && System.Array.IndexOf(ChallengeRules, kv.Key) < 0) return false;
            return true;
        }

        /// <summary>Null when the level can be played together; else a short reason for UserText.SoloReason.</summary>
        public static string? WhyNot(LevelFlags f)
        {
            if (NoCardPick(f)) return null;   // stages 3f, 3g: played together without a card pick
            if (IsPlainChallenge(f) || IsSurvival(f)) return null;
            if (f.LevelType != 0) return "not classic Adventure";
            if (!f.CanSelectCard) return "no card pick";
            if (f.HasLevelData) return "a preset level";
            foreach (var t in BlockingTags)
                if (f.BoardTags == null || !f.BoardTags.TryGetValue(t, out bool on) || on) return t; // unknown counts as blocking
            return null;
        }
    }
}

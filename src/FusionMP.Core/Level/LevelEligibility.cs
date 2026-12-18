using System;
using System.Collections.Generic;

namespace FusionMP.Core.Level
{
    /// <summary>What the game says about the level just loaded (read at runtime, never from level numbers).</summary>
    public sealed record LevelFlags(int LevelType, bool CanSelectCard, bool HasLevelData, bool HasTutor, IReadOnlyDictionary<string, bool> BoardTags);

    /// <summary>What the host does with the board it reads right after EnterGame while the pan is held.</summary>
    public enum EarlyReading { Wait, Go, Release }

    public static class LevelEligibility
    {
        /// <summary>Right after EnterGame: a card level needs its slots read (else wait a little); a level that gives its own cards
        /// needs none; anything else is not offered early (released at once, the old flow decides at the card screen).</summary>
        public static EarlyReading EarlyRead(LevelFlags f, int slots, bool proven)
            => proven ? EarlyReading.Go
             : f.CanSelectCard ? (slots > 0 ? EarlyReading.Go : EarlyReading.Wait)
             : NoCardPick(f) ? EarlyReading.Go : EarlyReading.Release;

        /// <summary>The early look and the look at the card screen (or InGame) come to the same decision.</summary>
        public static bool EarlyLookAgrees(LevelFlags early, LevelFlags now)
            => NoCardPick(early) == NoCardPick(now) && IsConveyor(early) == IsConveyor(now) && (WhyNot(early) == null) == (WhyNot(now) == null);

        /// <summary>Level styles stage 2 cannot play together (research m2-level-flow.md section 3). Tutorial levels (isTutor, TutorManager)
        /// are played together (owner, 2026-12-02: "Play them together"); HasTutor is only logged.</summary>
        public static readonly string[] BlockingTags =
        {
            "isConvey", "isExchange", "disableSelectCard", "disableInInterlude", "isBoss", "isBoss2", "isScaryPot",
            "isIZ", "isBejeweled", "isBubbleGame", "isSeedRain", "isTowerDefence", "isShooting", "rogueShooting", "newShooting",
            "isTreasure", "isSuperRandom", "isNormalRandom", "isElementRandom", "isDrawCards", "isUltimateSuperRandom", "isHappyRandom",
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
        /// <summary>Dr. Zomboss on a belt (77; 144 is a snow boss, tag snowBoss: still solo) is played together since 2026-12-10: the boss's own choices are blocked on
        /// friends and its parts come from the host. (The adventure boss belt is not a challenge: IsConveyor's type 0 path.)</summary>
        static readonly string[] BeltRules = { "isNight", "isRoof", "bungiBattle", "isSquash", "isLoonGame", "smallZombie", "isSuperRandom", "isElementRandom", "enableAllTravelPlant", "isBoss", "isBoss2" };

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

        /// <summary>The Gods challenges: each card is a plant's upgrade button, so the host picks them on the card screen
        /// and every player then has the same ones (owner 2026-12-05).</summary>
        public static bool HostPicks(int levelType, int number)
            => levelType == TowerType || levelType == 1 && number is 40 or 41 or 72 or 73 or 84 or 85 or 88 or 113 or 121 or 130 or 159 or 170 or 196;

        /// <summary>Levels whose cards change or cost differently per game (gacha, tower defense): friends see the
        /// host's cards and plant from them (4.2).</summary>
        public static bool SharedCards(int levelType, int number) => levelType == TowerType || levelType == 1 && number is 179 or 180 or 181 or 196;

        /// <summary>The game's tower defense mode ("Classic Tower: Defense Mode", LevelType.TowerLevel): a mode of its own,
        /// shared 2026-12-12. The host picks the cards; friends have the same ones at the host's prices.</summary>
        public const int TowerType = 9;

        /// <summary>The level types whose board the mod may tear down on a friend (LevelType: Adventure, challenge, puzzle,
        /// survival, tower defense). A friend brought into a type missing here could never leave it.</summary>
        public static bool CanTearDown(int levelType) => levelType is 0 or 1 or 2 or 3 or TowerType;

        /// <summary>Levels outside Travel that open the upgrade-card menu: everyone votes, as on Travel.</summary>
        public static bool CardVotes(int levelType, int number) => levelType == 1 && number == 181;

        /// <summary>The game's multiple-choice screen (DifficultyMgr), everyone votes: Blessings and Curses (challenges 119, 120: its
        /// difficulty) and Odyssey Investment (Survival 37, 38, 40: Casual or Challenge mode; 2026-12-10).</summary>
        public static bool ChoiceVotes(int levelType, int number) => levelType == 1 && number is 119 or 120 || levelType == 3 && number is 37 or 38 or 40;

        /// <summary>Scratch Off: one scratch card for everyone, bought and scratched by any player.</summary>
        public static bool ScratchCards(int levelType, int number) => levelType == 1 && number == 195;

        /// <summary>Challenges shared because a two-copy run showed the same on both screens (2026-12-05), whatever their
        /// rules: others with the same rules did not (151: treasure mounds in other places). NoPick: the level gives cards.</summary>
        public static bool Proven(int levelType, int number, out bool noPick)
        {
            if (HostPicks(levelType, number) || SharedCards(levelType, number)) { noPick = true; return true; }
            noPick = number is 93 or 95 or 112 or 167 or 169 or 114 or 98 or 195;
            return levelType == 1 && (noPick || number is 183 or 184 or 193 or 119 or 120);
        }

        /// <summary>Host alone (trial 2026-12-05): 37, 38 and 40 open a mode-choice box on every screen; the shop of 24
        /// did not finish a round in the trial.</summary>
        /// <summary>Levels whose opening camera pan is held for friends (2026-12-10): the host decides from the board right after
        /// EnterGame. Challenges read their cards from the bank (later); host-picks levels need the host's cards first: both stay as they were.</summary>
        public static bool PanSync(int levelType, int number) => levelType is 0 or 3 && !HostPicks(levelType, number) && !TravelStaysSolo(levelType, number);

        /// <summary>No Travel level stays solo since 2026-12-10 (Investment's mode box is a vote: ChoiceVotes).</summary>
        public static bool TravelStaysSolo(int levelType, int number) => false;

        /// <summary>A Survival level: a card pick before each round; day, night, roof, endless and Travel.</summary>
        public static bool IsSurvival(LevelFlags f)
        {
            if (f.LevelType != 3 || !f.CanSelectCard || f.BoardTags == null) return false;
            foreach (var t in BlockingTags) if (!f.BoardTags.TryGetValue(t, out bool on) || on) return false;
            foreach (var kv in f.BoardTags) if (kv.Value && kv.Key != "isNight" && kv.Key != "isRoof" && kv.Key != "isEndless" && kv.Key != "isTravel" && kv.Key != "enableTravelPlant" && kv.Key != "randomTravel") return false;  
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

        /// <summary>Zombies vs Zombies: zombie cards on your side, and one zombie you steer and swap.</summary>
        public static bool IsZombieBattle(LevelFlags f)
        {
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("zombieBattle", out bool on) || !on
                || !f.BoardTags.TryGetValue("disableSelectCard", out bool noPick) || !noPick) return false;
            foreach (var t in BlockingTags)
                if (t != "disableSelectCard" && t != "disableInInterlude" && (!f.BoardTags.TryGetValue(t, out bool blocked) || blocked)) return false;
            return true;
        }

        /// <summary>Chinese Chess: plants are pieces, moved with the glove; zombies attack after each move.</summary>
        public static bool IsChess(LevelFlags f)
        {
            // Level 131 starts by itself without the disableSelectCard flag (run 2026-12-05).
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("isChess", out bool on) || !on) return false;
            foreach (var t in BlockingTags)
                if (t != "disableSelectCard" && t != "disableInInterlude" && (!f.BoardTags.TryGetValue(t, out bool blocked) || blocked)) return false;
            return true;
        }

        /// <summary>2048: one board; W A S D slide every plant and equal ones merge.</summary>
        public static bool Is2048(LevelFlags f)
        {
            if (f.LevelType != 1 || f.BoardTags == null || !f.BoardTags.TryGetValue("is2048", out bool on) || !on) return false;
            foreach (var t in BlockingTags)
                if (t != "is2048" && t != "disableSelectCard" && t != "disableInInterlude" && (!f.BoardTags.TryGetValue(t, out bool blocked) || blocked)) return false;
            return true;
        }

        /// <summary>The level's cards are zombies.</summary>
        public static bool ZombieCards(LevelFlags f) => IsIZombie(f) || IsPuzzle(f) || IsZombieBattle(f);

        /// <summary>Test copies trying out solo levels: every level is treated as shareable. Never set for players.</summary>
        public static bool Trial;

        /// <summary>Played together without a card pick: the level gives its own cards.</summary>
        public static bool NoCardPick(LevelFlags f) => IsHammer(f) || IsIZombie(f) || IsConveyor(f) || IsPuzzle(f) || IsVasebreaker(f) || IsZombieBattle(f) || IsChess(f) || Is2048(f) || Trial && !f.CanSelectCard;

        /// <summary>Rules that mirrored correctly in two copies (trial 2026-12-04). Any other true tag keeps the level solo.</summary>
        public static readonly string[] ChallengeRules =
        {
            "isNight", "isRoof", "isScaredyDream", "isColumn", "isMirror", "isIndestructible", "disableSummonZombie", "freeCamera",
            "isBigMap", "isLookStar", "fastZombie", "isHugeGravity", "lightShadow", "isFlagGame", "disableMower", "HorseBoss", "isSeedRain",
            "isNormalRandom", "enableAllTravelPlant", "isRandomMix", "isRandomMix2",
        };

        /// <summary>The gift box: a plant that turns into a random one.</summary>
        public const int GiftPlant = 256;

        /// <summary>Plant Gacha (challenges 15 and 17): the gift box is the level's only card.</summary>
        public static bool IsPlantGacha(LevelFlags f)
            => f.LevelType == 1 && f.BoardTags != null && f.BoardTags.TryGetValue("isNormalRandom", out bool on) && on;

        /// <summary>Every player's own gift card, dealt like a level's own cards.</summary>
        public static (byte Id, int Plant)[] GachaCards(System.Collections.Generic.IEnumerable<byte> players)
            => System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(players, id => (id, GiftPlant)));

        /// <summary>A challenge with a card pick and zombie waves, plain or with one of the rules above.</summary>
        public static bool IsPlainChallenge(LevelFlags f)
        {
            if (f.LevelType != 1 || !f.CanSelectCard || f.HasLevelData || f.BoardTags == null) return false;
            foreach (var t in BlockingTags) if (!f.BoardTags.ContainsKey(t)) return false;
            bool On(string t) => f.BoardTags.TryGetValue(t, out bool v) && v;
            bool mix = On("isRandomMix") || On("isRandomMix2");   // "super random" worked only as part of a random mix
            foreach (var kv in f.BoardTags)
                if (kv.Value && System.Array.IndexOf(ChallengeRules, kv.Key) < 0 && !(mix && kv.Key == "isSuperRandom")) return false;
            return true;
        }

        /// <summary>Null when the level can be played together; else a short reason for UserText.SoloReason.</summary>
        public static string? WhyNot(LevelFlags f)
        {
            if (Trial) return null;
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

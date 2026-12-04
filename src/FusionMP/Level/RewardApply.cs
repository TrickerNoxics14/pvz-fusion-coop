using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Level
{
    /// <summary>The friend's reward for a level won together (design 2026-12-03 rewards): the level marked in this game's
    /// own progress, the game's own progress step when it was the current level, the team's coins, then the game's own
    /// save (the only save a joiner makes in a session). Main thread.</summary>
    public static class RewardApply
    {
        /// <summary>This save is the reward's: the joiner save block lets it through.</summary>
        public static bool Saving { get; private set; }

        /// <summary>Set when the last level was rewarded; the driver shows it once back in the lobby.</summary>
        public static bool Given { get; set; }

        public static void Take(JoinSession j)
        {
            var won = j.Won;
            if (won == null) return;
            j.Won = null;
            try
            {
                bool challenge = GameCalls.BoardAlive() && (GameAPP.theBoardType == LevelType.Challenge || GameAPP.theBoardType == LevelType.IZ);
                challenge |= GameCalls.BoardAlive() && GameAPP.theBoardType == LevelType.Survival;
                if (!GameCalls.BoardAlive() || (!challenge && GameAPP.theBoardType != LevelType.Advanture))
                {
                    MpLog.I.Info(LogCat.LEVEL, $"reward: level {won.LevelSeq} is not an adventure or challenge level here ({GameCalls.Brief()}); nothing to save");
                    return;
                }
                if (challenge) { TakeChallenge(won.Coins); return; }
                int level = GameAPP.theBoardLevel, current = GameAPP.advantureLevel;
                var done = GameAPP.advLevelCompleted;
                var copy = done == null ? Array.Empty<bool>() : done.ToArray();
                var (mark, advance) = Reward.For(level, copy, current);
                if (!mark || done == null) { MpLog.I.Warn(LogCat.LEVEL, $"reward: no reward for level {level} ({copy.Length} entries)"); return; }
                var save = SaveInfo.Instance;
                if (save == null) { MpLog.I.Error(LogCat.ERROR, "reward: no save object; level " + level + " not saved"); return; }
                MpLog.I.Info(LogCat.LEVEL, $"reward: level {level} (completed before: {copy[level]}), on level {current}, advance {advance}, coins {won.Coins}, money {GameAPP.theMoneyCount}, round {GameAPP.advantureZhouMu}");
                done[level] = true;
                if (advance)
                {
                    // The game's own step, on an inactive prize that never starts.
                    var go = new GameObject("FusionMP_RewardPrize");
                    go.SetActive(false);
                    try { go.AddComponent<PrizeMgr>().AdvantureSettings(); }
                    finally { UnityEngine.Object.Destroy(go); }
                }
                GameAPP.theMoneyCount += won.Coins;
                Saving = true;
                try { save.SavePlayerData(); }
                finally { Saving = false; }
                Given = true;
                MpLog.I.Info(LogCat.LEVEL, $"reward: saved; now on level {GameAPP.advantureLevel}, money {GameAPP.theMoneyCount}, round {GameAPP.advantureZhouMu}");
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "reward: failed: " + ex); }
        }

        /// <summary>A challenge win: the game's own mark (PrizeMgr.Clicked), the coins, the game's own save.</summary>
        static void TakeChallenge(long coins)
        {
            int level = GameAPP.theBoardLevel;
            // A puzzle win has its own list (PrizeMgr.Clicked).
            var done = GameAPP.theBoardType == LevelType.IZ ? GameAPP.IZLevelCompleted
                : GameAPP.theBoardType == LevelType.Survival ? GameAPP.survivalLevelCompleted : GameAPP.clgLevelCompleted;
            var save = SaveInfo.Instance;
            if (done == null || save == null || !Reward.ForChallenge(level, done.ToArray())) { MpLog.I.Warn(LogCat.LEVEL, $"reward: no reward for challenge {level} (save {(save == null ? "missing" : "ok")})"); return; }
            MpLog.I.Info(LogCat.LEVEL, $"reward: challenge {level} (completed before: {done[level]}), coins {coins}, money {GameAPP.theMoneyCount}");
            done[level] = true;
            GameAPP.theMoneyCount += coins;
            Saving = true;
            try { save.SavePlayerData(); }
            finally { Saving = false; }
            Given = true;
            MpLog.I.Info(LogCat.LEVEL, $"reward: saved; challenge {level} done, money {GameAPP.theMoneyCount}");
        }
    }
}

using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Progress;
using FusionMP.Core.Session;
using Il2Cpp;

namespace FusionMP.Level
{
    /// <summary>
    /// Writes a friend's catch-up into their own save (design 2026-12-05). In the lobby only: reload from disk, back up,
    /// mark pending, set the three progress values, the game's own save, check the file key by key. Anything wrong: the
    /// backup goes back and is loaded; if memory cannot be put back, nothing more is saved until the game is closed.
    /// </summary>
    public static class CatchUpApply
    {
        /// <summary>This save is the catch-up's: the joiner save block lets it through.</summary>
        public static bool Saving { get; private set; }
        /// <summary>Test copies: spoil the file after the save, to prove the undo.</summary>
        public static bool FailAfterSave;
        /// <summary>Test copies: stop the process right after the save, before the check.</summary>
        public static bool DieAfterSave;

        static string Folder => Path.Combine(GameInfo.GameDir, "UserData", "FusionMP");

        /// <summary>At game start: finish what a killed catch-up left.</summary>
        public static void RecoverAtStart()
        {
            var done = PendingMarker.Recover(Folder);
            if (done != null) MpLog.I.Warn(LogCat.STATE, "catch-up: the last one did not finish; " + done);
        }

        /// <returns>true when the save now holds the wanted progress.</returns>
        public static bool Run(AdvProgress host)
        {
            try
            {
                if (GameCalls.BoardAlive() || !GameCalls.AtMenu()) return No("not at the menu");
                var save = SaveInfo.Instance;
                if (save == null || GameHooks.AllSavesBlocked) return No("no save object, or saving is blocked");
                string dir = SaveInfo.GetDataPath(), file = Path.Combine(dir, "playerData.json");
                if (!SaveCheck.Parses(file)) return No("the save file does not read: " + file);
                // Something this game could not save (a block during co-op) is only in memory: reloading would lose it.
                // The friend's own settings and loadouts changed during the session: write those first (allow-listed keys only), so the reload keeps them.
                if (!FriendSave.Flush("before catch-up")) return No("your settings could not be saved yet; try again after leaving the session");
                // Memory exactly as the file: nothing a host's level left behind can ride along.
                var inMemory = GameCalls.ReadProgress();
                save.LoadPlayerData();
                var onDisk = GameCalls.ReadProgress();
                if (inMemory == null || onDisk == null || inMemory.Current != onDisk.Current || inMemory.Round != onDisk.Round || !inMemory.Done.SequenceEqual(onDisk.Done))
                    return No("the game and its save file did not agree");
                var mine = GameCalls.ReadProgress();
                var want = mine == null ? null : CatchUp.Merge(mine, host, crossRoundProven: false);
                if (mine == null || want == null) return No("nothing to catch up");

                var (error, dest) = SaveBackupFiles.Run(dir, Path.Combine(Folder, "catch-up-backups"), DateTime.Now, int.MaxValue);
                if (error != null || dest == null) return No(error ?? "no backup");
                string backup = Path.Combine(dest, "playerData.json");
                if (!SaveCheck.Parses(backup) || !File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(file))) return No("the backup is not the same as the save");
                MpLog.I.Info(LogCat.STATE, $"catch-up: backup {dest}; level {mine.Current} -> {want.Current}");

                PendingMarker.Write(Folder, file, backup, want);
                try
                {
                    for (int i = 1; i < CatchUp.Length; i++) if (want.Done[i]) Completion.Mark(LevelType.Advanture, i);
                    GameAPP.advantureLevel = want.Current;
                    GameAPP.advantureZhouMu = want.Round;
                    PlantDataManager.UpdateUnlockStatus();
                    Saving = true;
                    try { save.SavePlayerData(); }
                    finally { Saving = false; }
                    if (FailAfterSave) File.AppendAllText(file, "x");
                    if (DieAfterSave) { MpLog.I.Flush(); System.Diagnostics.Process.GetCurrentProcess().Kill(); }
                    var wrong = SaveCheck.Compare(File.ReadAllText(backup), File.ReadAllText(file), want);
                    if (wrong != null) throw new InvalidDataException("the saved file is wrong at " + wrong);
                }
                catch (Exception ex)
                {
                    MpLog.I.Error(LogCat.ERROR, "catch-up: failed, putting the save back: " + ex);
                    Undo(save, file, backup, mine);
                    return false;
                }
                try { PendingMarker.Clear(Folder); }   // a marker left over never replaces a readable save
                catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "catch-up: the marker stays: " + ex.Message); }
                MpLog.I.Info(LogCat.STATE, $"catch-up: done; now on level {GameAPP.advantureLevel}");
                return true;
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "catch-up: " + ex); return false; }
        }

        static bool No(string why) { MpLog.I.Warn(LogCat.STATE, "catch-up: not done: " + why); return false; }

        static void Undo(SaveInfo save, string file, string backup, AdvProgress old)
        {
            try
            {
                if (!SaveCheck.PutBack(backup, file)) throw new IOException("the backup could not be copied back");
                save.LoadPlayerData();
                PlantDataManager.UpdateUnlockStatus();
                var now = GameCalls.ReadProgress();
                if (now == null || now.Current != old.Current || now.Round != old.Round || !now.Done.SequenceEqual(old.Done))
                    throw new InvalidDataException("memory still differs after loading the backup");
                PendingMarker.Clear(Folder);
                MpLog.I.Warn(LogCat.STATE, "catch-up: the old save is back");
            }
            catch (Exception ex)
            {
                GameHooks.AllSavesBlocked = true;   // the marker stays: the next start restores the file
                MpLog.I.Error(LogCat.ERROR, "catch-up: could not undo; nothing will be saved until the game is closed: " + ex);
            }
        }
    }
}

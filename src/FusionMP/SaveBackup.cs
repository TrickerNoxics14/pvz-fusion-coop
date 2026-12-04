using System;
using System.IO;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.TestMode;
using UnityEngine;

namespace FusionMP
{
    /// <summary>Design 6.5: a copy of this player's save before every session (Host or Join). Main thread only.</summary>
    public static class SaveBackup
    {
        /// <returns>null when done (or there was nothing to copy); otherwise the text to show, and no session starts.</returns>
        public static string? Run()
        {
            MainThread.Assert("SaveBackup.Run");
            string src;
            try { src = TestCopy.Active ? TestCopy.SaveDir : Application.persistentDataPath; }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "save backup: no save path: " + ex.Message); return UserText.BackupFailed; }
            string root = Path.Combine(GameInfo.GameDir, "UserData", "FusionMP", "save-backups");
            try { Directory.CreateDirectory(root); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "save backup: cannot create " + root + ": " + ex.Message); return UserText.BackupFailed; }
            var (err, dest) = SaveBackupFiles.Run(src, root, DateTime.Now);
            if (err != null) { MpLog.I.Error(LogCat.ERROR, err + " (source " + src + ")"); return UserText.BackupFailed; }
            MpLog.I.Info(LogCat.STATE, dest == null ? "save backup: no save folder at " + src : "save backup: " + src + " -> " + dest);
            return null;
        }
    }
}

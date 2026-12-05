using System;
using System.IO;
using System.Linq;

namespace FusionMP.Core.Progress
{
    /// <summary>"A catch-up is being written": present from just before the game's save until the save was checked. Found
    /// at the next start (the game was killed or crashed), a broken or wrong save file gets its backup back.</summary>
    public static class PendingMarker
    {
        const string Name = "catch-up.pending";
        static string At(string dir) => Path.Combine(dir, Name);

        public static void Write(string dir, string savePath, string backupPath, AdvProgress want)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllLines(At(dir), new[] { savePath, backupPath, want.Round.ToString(), want.Current.ToString(),
                string.Concat(want.Done.Select(d => d ? '1' : '0')) });
        }

        public static void Clear(string dir) => File.Delete(At(dir));

        /// <summary>Only a save that no longer reads is replaced. A readable one may have been played on since (also
        /// without the mod), so it is always kept.</summary>
        /// <returns>null with no marker; else what was done ("restored ..." or "kept ..." or "failed ...").</returns>
        public static string? Recover(string dir)
        {
            if (!File.Exists(At(dir))) return null;
            try
            {
                var l = File.ReadAllLines(At(dir));
                string save = l[0], backup = l[1];
                if (SaveCheck.Parses(save))
                {
                    Clear(dir);
                    return "kept: the save file reads; the older one is in " + backup;
                }
                if (!SaveCheck.Parses(backup)) return "failed: the backup does not read either: " + backup;
                if (File.Exists(save)) File.Copy(save, backup + ".broken", true);
                File.Copy(backup, save, true);
                Clear(dir);
                return "restored the save from " + backup;
            }
            catch (Exception ex) { return "failed: " + ex.Message; }
        }
    }
}

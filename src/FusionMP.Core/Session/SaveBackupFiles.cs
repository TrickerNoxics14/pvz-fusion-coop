using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FusionMP.Core.Session
{
    /// <summary>Design 6.5: before a session, copy the player's save folder to save-backups/&lt;yyyyMMdd-HHmmss&gt;/ and keep the newest 10.</summary>
    public static class SaveBackupFiles
    {
        public const int Keep = 10;
        static readonly Regex Dated = new Regex(@"^\d{8}-\d{6}(-\d+)?$", RegexOptions.CultureInvariant);

        static bool IsPlayerLog(string name)
            => name.Equals("Player.log", StringComparison.OrdinalIgnoreCase) || name.Equals("Player-prev.log", StringComparison.OrdinalIgnoreCase);

        /// <returns>(null, dest) on success; (null, null) when there is no save folder; (error, null) on failure (the partial copy is removed).</returns>
        public static (string? Error, string? Dest) Run(string source, string backupsRoot, DateTime now, int keep = Keep)
        {
            if (!Directory.Exists(source)) return (null, null);
            string stamp = now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string dest = Path.Combine(backupsRoot, stamp);
            for (int n = 2; Directory.Exists(dest); n++) dest = Path.Combine(backupsRoot, stamp + "-" + n);
            string current = "";
            try
            {
                Directory.CreateDirectory(dest);
                int want = 0, got = 0;
                foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    if (IsPlayerLog(Path.GetFileName(f))) continue;
                    want++;
                    current = Path.GetRelativePath(source, f);
                    string to = Path.Combine(dest, current);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to, false);
                    got++;
                }
                if (got != want) throw new IOException($"copied {got} of {want} files");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try { Directory.Delete(dest, true); } catch { }
                return ($"save backup failed at \"{current}\": {ex.Message}", null);
            }

            foreach (var old in Directory.GetDirectories(backupsRoot)
                         .Where(d => Dated.IsMatch(Path.GetFileName(d)))
                         .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
                         .Skip(keep))
            {
                try { Directory.Delete(old, true); } catch { }
            }
            return (null, dest);
        }
    }
}

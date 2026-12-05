using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FusionMP.Core.Logging
{
    public sealed record LogFile(string Name, long Bytes, DateTime Written);

    /// <summary>Old log files go: anything older than a week, and the oldest beyond a total size. The newest few always
    /// stay (one session wrote 240 MB, and nothing was ever removed).</summary>
    public static class LogRetention
    {
        public static IReadOnlyList<string> ToDelete(IEnumerable<LogFile> files, DateTime now, int maxAgeDays = 7,
            long maxTotalBytes = 500_000_000, int keepNewest = 6)
        {
            var drop = new List<string>();
            long total = 0;
            int seen = 0;
            bool full = false;
            foreach (var f in files.OrderByDescending(f => f.Written))
            {
                seen++;
                if (!full && total + f.Bytes > maxTotalBytes) full = true;   // once full, everything older goes
                if (seen > keepNewest && (full || (now - f.Written).TotalDays > maxAgeDays)) drop.Add(f.Name);
                else total += f.Bytes;
            }
            return drop;
        }

        /// <summary>Cleans a log folder (only the mod's own .log and .jsonl files). Returns how many went; never throws.</summary>
        public static int Clean(string dir, DateTime now)
        {
            int gone = 0;
            try
            {
                if (!Directory.Exists(dir)) return 0;
                var files = new DirectoryInfo(dir).GetFiles().Where(f => f.Extension is ".log" or ".jsonl" && !f.Name.StartsWith("incident_", StringComparison.OrdinalIgnoreCase))   // incident files are small and stay
                    .Select(f => new LogFile(f.FullName, f.Length, f.LastWriteTime)).ToList();
                foreach (var path in ToDelete(files, now))
                    try { File.Delete(path); gone++; } catch { }
            }
            catch { }
            return gone;
        }
    }
}

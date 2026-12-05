using System;
using System.IO;

namespace FusionMP.Core.Progress
{
    /// <summary>The save as it was before this game version first ran (4.2 shares 4.0's save folder): copied once, never
    /// overwritten.</summary>
    public static class SaveOnce
    {
        static void Mark(string done)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(done)!); File.WriteAllText(done, ""); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <returns>null when done or nothing to do, else what went wrong (nothing half copied is left).</returns>
        public static string? Copy(string save, string kept)
        {
            // The mark says the first start has been dealt with: a later copy would be of a save this version already wrote.
            string done = kept + ".done";
            if (File.Exists(done) || Directory.Exists(kept)) return null;
            if (!Directory.Exists(save)) { Mark(done); return null; }
            string part = kept + ".part";
            try
            {
                if (Directory.Exists(part)) Directory.Delete(part, true);
                Directory.CreateDirectory(part);
                foreach (var f in Directory.EnumerateFiles(save, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(f).StartsWith("Player", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                    string to = Path.Combine(part, Path.GetRelativePath(save, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to);
                }
                Directory.Move(part, kept);
                Mark(done);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return ex.Message; }
        }
    }
}

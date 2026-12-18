using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace FusionMP.Core.Launch
{
    /// <summary>The launcher's work on the game folder: find it, install it from the owner's zip, add the updater.</summary>
    public static class GameInstall
    {
        const string GameDir = "Game Files", Exe = "PlantsVsZombiesRH.exe";

        public static string ModsDir(string root) => Path.Combine(root, GameDir, "Mods");
        public static string PluginsDir(string root) => Path.Combine(root, GameDir, "Plugins");

        /// <summary>The install's root folder (the one holding "Game Files"), or null when there is no game there.</summary>
        public static string? Find(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            try
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (File.Exists(Path.Combine(full, GameDir, Exe))) return full;
                if (File.Exists(Path.Combine(full, Exe)) && string.Equals(Path.GetFileName(full), GameDir, StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(full);
                return null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Null when installed, else what to tell the player. Only into a new or empty folder. <paramref name="mustHave"/>: a file
        /// the zip's "Game Files" must hold (the launcher's 4.2 marker), or null for any game zip.</summary>
        public static string? Install(string zip, string target, Action<int>? percent = null, string? mustHave = null)
        {
            string staging = "";
            bool createdTarget = false;
            try
            {
                target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
                if (Path.GetDirectoryName(target) == null) return "Choose a folder, not a whole drive.";
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                    return "That folder already has files in it. Choose a new or empty folder.";
                using var a = ZipFile.OpenRead(zip);
                const string marker = GameDir + "/" + Exe;
                var game = a.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith(marker, StringComparison.OrdinalIgnoreCase));
                if (game == null) return "That zip is not the game.";
                string prefix = game.FullName.Replace('\\', '/');
                prefix = prefix.Substring(0, prefix.Length - marker.Length);
                // Only the co-op 4.2 game (its zip carries this file): checked before a gigabyte is unpacked, not after.
                if (mustHave != null && !a.Entries.Any(e => e.FullName.Replace('\\', '/').Equals(prefix + GameDir + "/" + mustHave, StringComparison.OrdinalIgnoreCase)))
                    return "That zip is not the 4.2 co-op game.";
                // Room for the unpacked game (and a little to spare), before anything is written.
                long need = a.Entries.Sum(e => e.Length) + 200L * 1024 * 1024;
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(target)!);
                    if (drive.AvailableFreeSpace < need) return $"Not enough free disk space on that drive (about {Math.Ceiling(need / (1024.0 * 1024 * 1024) * 10) / 10:0.0} GB are needed).";
                }
                catch (ArgumentException) { }   // a network path: no check

                // Straight into the folder the player chose: deleting or renaming that folder is refused on protected ones (Desktop,
                // OneDrive), and a "staging" folder next to it needs the same rights. What goes wrong is cleaned out again below.
                createdTarget = !Directory.Exists(target);   // before the check below makes it
                staging = target;
                string? bad = CheckWritable(target);
                if (bad != null) { if (createdTarget) { try { Directory.Delete(target, true); } catch (Exception) { } } staging = ""; return bad; }
                int done = 0;
                foreach (var e in a.Entries)
                {
                    percent?.Invoke(done++ * 100 / a.Entries.Count);
                    string name = e.FullName.Replace('\\', '/');
                    if (name.Split('/').Contains("..")) return "That zip is damaged or unsafe.";
                    if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length) continue;
                    string to = Path.GetFullPath(Path.Combine(staging, name.Substring(prefix.Length)));
                    if (!to.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "That zip is damaged or unsafe.";
                    if (name.EndsWith("/")) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    e.ExtractToFile(to);
                }
                staging = "";   // done: nothing to clean up
                return null;
            }
            catch (UnauthorizedAccessException) { return NotWritable; }
            catch (Exception ex) { return "Could not install: " + ex.Message; }
            finally
            {
                // A failed install leaves the folder as the player gave it: removed if we made it, emptied if it was theirs and empty.
                try
                {
                    if (staging.Length > 0 && Directory.Exists(staging))
                    {
                        if (createdTarget) Directory.Delete(staging, true);
                        else foreach (var entry in Directory.EnumerateFileSystemEntries(staging).ToList()) { if (Directory.Exists(entry)) Directory.Delete(entry, true); else File.Delete(entry); }
                    }
                }
                catch (Exception) { }
            }
        }

        public static readonly string NotWritable = "Windows does not let this program write into that folder (folders on the Desktop or in OneDrive are often protected). Choose a folder such as C:" + System.IO.Path.DirectorySeparatorChar + "Games" + System.IO.Path.DirectorySeparatorChar + "PvZFusion instead.";

        /// <summary>Makes sure a file can be created in the folder (made if missing) before anything is downloaded. Null when it can, else what to tell the player.</summary>
        public static string? CheckWritable(string folder)
        {
            string probe = "";
            try
            {
                Directory.CreateDirectory(folder);
                probe = Path.Combine(folder, ".fusionmp-write-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return null;
            }
            catch (Exception) { try { if (probe.Length > 0 && File.Exists(probe)) File.Delete(probe); } catch (Exception) { } return NotWritable; }
        }

        /// <summary>Unpacks a zip into a folder. Every entry is checked first: one that would land outside the folder (a path
        /// with "..", a drive or a leading slash) refuses the whole zip, and nothing is written. Null when done.</summary>
        public static string? ExtractSafe(string zip, string dest, Action<int>? percent = null)
        {
            try
            {
                dest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dest));
                using var a = ZipFile.OpenRead(zip);
                var plan = new System.Collections.Generic.List<(ZipArchiveEntry Entry, string To)>();
                foreach (var e in a.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (name.StartsWith("/") || name.Contains(':') || name.Split('/').Contains("..")) return "That download is damaged or unsafe.";
                    string to = Path.GetFullPath(Path.Combine(dest, name));
                    if (!to.StartsWith(dest + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "That download is damaged or unsafe.";
                    plan.Add((e, to));
                }
                int done = 0;
                foreach (var (e, to) in plan)
                {
                    percent?.Invoke(done++ * 100 / Math.Max(1, plan.Count));
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    ZipFileExtensions.ExtractToFile(e, to, true);
                }
                return null;
            }
            catch (Exception ex) { return "Could not unpack: " + ex.Message; }
        }

        public static void AddUpdater(string root, byte[] plugin)
        {
            Directory.CreateDirectory(PluginsDir(root));
            string to = Path.Combine(PluginsDir(root), "FusionMP.Updater.dll");
            if (File.Exists(to) && File.ReadAllBytes(to).SequenceEqual(plugin)) return;
            File.WriteAllBytes(to, plugin);
        }
    }
}

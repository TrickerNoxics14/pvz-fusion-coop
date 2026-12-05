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
                if (File.Exists(Path.Combine(full, Exe)) && Path.GetFileName(full) == GameDir) return Path.GetDirectoryName(full);
                return null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Null when installed, else what to tell the player. Only into a new or empty folder.</summary>
        public static string? Install(string zip, string target, Action<int>? percent = null)
        {
            string staging = "";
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

                staging = target + ".installing-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Directory.CreateDirectory(staging);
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
                if (Directory.Exists(target)) Directory.Delete(target);
                Directory.Move(staging, target);
                return null;
            }
            catch (Exception ex) { return "Could not install: " + ex.Message; }
            finally
            {
                try { if (staging.Length > 0 && Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
            }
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

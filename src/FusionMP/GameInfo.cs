using System;
using System.IO;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP
{
    public static class GameInfo
    {
        public static string GameDir { get; private set; } = "";
        public static (string Hash, BuildFile[] Files) Build { get; private set; } = ("", Array.Empty<BuildFile>());
        public static bool BuildOk { get; private set; }
        public static string BuildError { get; private set; } = "";

        /// <summary>Call once on the main thread at startup.</summary>
        public static void Init()
        {
            GameDir = "";
            // MelonLoader's root first, then the process exe directory, then the base directory. Stays "" only if all three fail.
            foreach (var pick in new Func<string?>[]
            {
                () => MelonLoader.Utils.MelonEnvironment.GameRootDirectory,
                () => Path.GetDirectoryName(Environment.ProcessPath),
                () => AppContext.BaseDirectory,
            })
            {
                try
                {
                    var d = pick();
                    if (!string.IsNullOrWhiteSpace(d)) { GameDir = Path.GetFullPath(d); return; }
                }
                catch { }
            }
        }

        /// <summary>Call once on the main thread at startup, after the log is configured.</summary>
        public static void ComputeBuild()
        {
            try
            {
                // Remembered hashes: GameAssembly.dll and the 208 MB Fusion+ DLL are not read again while unchanged
                // (performance work 2026-12-08).
                var cache = new FusionMP.Core.IO.FileHashCache(System.IO.Path.Combine(GameDir, "UserData", "FusionMP", "file-hashes.txt"));
                Build = BuildHash.Compute(GameDir, cache);
                cache.Save();
                BuildOk = true;
                MpLog.I.Info(LogCat.SYNC, "build hash " + Build.Hash + " (" + Build.Files.Length + " files)");
            }
            catch (Exception ex)
            {
                BuildOk = false;
                BuildError = ex.Message;
                MpLog.I.Error(LogCat.ERROR, "build hash failed: " + ex);
            }
        }

        public static string PlayerNameFromSave()
        {
            try { return Il2Cpp.GameAPP.playerName ?? ""; }
            catch { return ""; }
        }
    }
}

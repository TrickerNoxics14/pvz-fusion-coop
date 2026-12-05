using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using FusionMP.Core.Logging;
using HarmonyLib;

namespace FusionMP.TestMode
{
    /// <summary>Keeps a test copy away from the owner's real save. If isolation cannot be proven, Apply returns false and the caller exits.</summary>
    public static class SaveIsolation
    {
        static FileSystemWatcher? _watcher;
        static int _alarms;
        public static bool Applied { get; private set; }
        public static int Alarms => Volatile.Read(ref _alarms);

        /// <summary>Everything that touches Il2Cpp types lives in NoInlining helpers so a type-load failure is caught here as a failure.</summary>
        public static bool Apply(HarmonyLib.Harmony h)
        {
            if (!TestCopy.Active) return false;
            try { Seed(); } catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "save seeding failed: " + ex); }

            bool a = false, b = false;
            try { PatchBoth(h, out a, out b); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "save isolation patch exception: " + ex); return false; }
            if (!a || !b)
            {
                MpLog.I.Error(LogCat.ERROR, "SAVE ISOLATION FAILED (GetDataPath=" + a + ", SaveLastSelectedSave=" + b + ")");
                return false;
            }

            List<string> blocks;
            try { blocks = SaveWriteBlocks.Apply(h); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "SAVE ISOLATION FAILED: write blocks threw: " + ex); return false; }
            if (blocks.Count > 0)
            {
                MpLog.I.Error(LogCat.ERROR, "SAVE ISOLATION FAILED: these blocks did not attach: " + string.Join(", ", blocks));
                return false;
            }

            string? live;
            try { live = ReadDataPath(); }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "SAVE ISOLATION FAILED: GetDataPath() probe threw: " + ex); return false; }
            if (!SamePath(live, TestCopy.SaveDir))
            {
                MpLog.I.Error(LogCat.ERROR, $"SAVE ISOLATION FAILED: GetDataPath() returned \"{live}\" but expected \"{TestCopy.SaveDir}\"");
                return false;
            }
            // Other mods write under Unity's own data folder (CustomizeLib: Skin/skin.json), past the game's save path.
            try
            {
                if (!PatchDataFolder(h) || !SamePath(ReadDataFolder(), TestCopy.SaveDir))
                {
                    MpLog.I.Error(LogCat.ERROR, $"SAVE ISOLATION FAILED: Application.persistentDataPath is \"{ReadDataFolder()}\"");
                    return false;
                }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "SAVE ISOLATION FAILED: data folder redirect threw: " + ex); return false; }
            Applied = true;
            MpLog.I.Info(LogCat.STATE, "save isolation active and verified: GetDataPath() = " + live);
            StartWatcher();
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void PatchBoth(HarmonyLib.Harmony h, out bool a, out bool b)
        {
            var t = typeof(Il2Cpp.SaveInfo);
            a = Patches.TryPatch(h, t.GetMethod("GetDataPath", Type.EmptyTypes) ?? t.GetMethod("GetDataPath"),
                "SaveInfo.GetDataPath (isolation)", new HarmonyMethod(typeof(SaveIsolation).GetMethod(nameof(GetDataPathPrefix))));
            b = Patches.TryPatch(h, t.GetMethod("SaveLastSelectedSave"),
                "SaveInfo.SaveLastSelectedSave (isolation)", new HarmonyMethod(typeof(SaveIsolation).GetMethod(nameof(SkipPrefix))));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool PatchDataFolder(HarmonyLib.Harmony h)
            => Patches.TryPatch(h, typeof(UnityEngine.Application).GetProperty("persistentDataPath")?.GetGetMethod(),
                "Application.persistentDataPath (isolation)", new HarmonyMethod(typeof(SaveIsolation).GetMethod(nameof(DataFolderPrefix))));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static string ReadDataFolder() => UnityEngine.Application.persistentDataPath;

        public static bool DataFolderPrefix(ref string __result) { __result = TestCopy.SaveDir; return false; }

        /// <summary>Calls the (patched) game method. Main thread or init only.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string? ReadDataPath() => Il2Cpp.SaveInfo.GetDataPath();

        public static bool SamePath(string? a, string? b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                static string N(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
                return string.Equals(N(a), N(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Test copies: a save profile, as the game lays them out (Saves/name), inside the test save.</summary>
        public static string? Profile;

        public static bool GetDataPathPrefix(ref string __result)
        {
            __result = Profile == null ? TestCopy.SaveDir : Path.Combine(TestCopy.SaveDir, "Saves", Profile);
            return false;
        }
        public static bool SkipPrefix() => false;

        static void Seed()
        {
            string dir = TestCopy.SaveDir;
            Directory.CreateDirectory(dir);
            if (File.Exists(Path.Combine(dir, "playerData.json"))) return;
            const string root = @"C:\Games\PvZF_MP";
            // Manual backups (owner-save.ps1 -Backup: owner-save-backup-*) and the launcher's own (owner-save-backups\launch-*): newest wins.
            var candidates = new System.Collections.Generic.List<string>();
            if (Directory.Exists(root)) candidates.AddRange(Directory.GetDirectories(root, "owner-save-backup-*"));
            var launches = Path.Combine(root, "owner-save-backups");
            if (Directory.Exists(launches)) candidates.AddRange(Directory.GetDirectories(launches, "launch-*"));
            var src = candidates.Where(d => !Path.GetFileName(d).StartsWith("INVALID", StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => Directory.GetLastWriteTimeUtc(d)).LastOrDefault();
            if (src == null || Path.GetFileName(src).StartsWith("INVALID", StringComparison.OrdinalIgnoreCase))
            {
                MpLog.I.Warn(LogCat.STATE, "no owner-save-backup-* folder to seed the test save from; starting with an empty save");
                return;
            }
            int n = CopyTree(src, dir);
            MpLog.I.Info(LogCat.STATE, $"seeded test save from {src} ({n} files)");
        }

        static int CopyTree(string from, string to)
        {
            int n = 0;
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from))
            {
                string name = Path.GetFileName(f);
                if (name.Equals("registry.reg", StringComparison.OrdinalIgnoreCase) || IsPlayerLog(name)) continue;
                File.Copy(f, Path.Combine(to, name), true); n++;
            }
            foreach (var d in Directory.GetDirectories(from)) n += CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
            return n;
        }

        static bool IsPlayerLog(string fileName)
            => fileName.Equals("Player.log", StringComparison.OrdinalIgnoreCase) || fileName.Equals("Player-prev.log", StringComparison.OrdinalIgnoreCase);

        static void Alarm(string what)
        {
            Interlocked.Increment(ref _alarms);
            MpLog.I.Error(LogCat.ERROR, "owner save folder written: " + what);
        }

        static void StartWatcher()
        {
            try
            {
                string owner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "LanPiaoPiao", "PlantsVsZombiesRH");
                if (!Directory.Exists(owner)) { MpLog.I.Info(LogCat.STATE, "owner save folder not present; no alarm watcher needed"); return; }
                var w = new FileSystemWatcher(owner) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime };
                FileSystemEventHandler h = (_, e) => { if (!IsPlayerLog(e.Name == null ? "" : Path.GetFileName(e.Name))) Alarm(e.FullPath); };
                w.Changed += h; w.Created += h; w.Deleted += h;
                w.Renamed += (_, e) => { if (!IsPlayerLog(Path.GetFileName(e.FullPath)) || !IsPlayerLog(Path.GetFileName(e.OldFullPath))) Alarm(e.FullPath + " (renamed from " + e.OldName + ")"); };
                w.Error += (_, e) => Alarm("watcher error (events may have been lost): " + e.GetException().Message);
                w.EnableRaisingEvents = true;
                _watcher = w;
                MpLog.I.Info(LogCat.STATE, "watching owner save folder (alarm only, Player.log ignored): " + owner);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.ERROR, "owner save watcher failed: " + ex.Message); }
        }
    }
}

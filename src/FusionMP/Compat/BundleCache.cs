using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using FusionMP.Core.Bundle;
using FusionMP.Core.Logging;
using HarmonyLib;
using UnityEngine;

namespace FusionMP.Compat
{
    /// <summary>
    /// Fusion+'s asset bundles are packed as one LZMA block each: the game has to unpack every bundle completely into memory
    /// when it loads it (about 1.7 GB for Fusion+, taking most of the start-up time). Here each bundle is rewritten once into
    /// a copy made of small LZ4 chunks, which the game reads from disk piece by piece. The first start behaves as before
    /// and makes the copies in the background; later starts load the copies. Any trouble means the original is loaded.
    /// </summary>
    public static class BundleCache
    {
        static readonly object Gate = new object();
        static readonly List<(Assembly Assembly, string Resource, string Name, string Path)> Queue = new List<(Assembly, string, string, string)>();
        static readonly HashSet<string> Used = new HashSet<string>();
        static string _dir = "";
        static bool _on, _worker;
        static int _hits, _misses;
        /// <summary>When a bundle was last asked for (UTC ticks): the copies wait until loading has gone quiet.</summary>
        static long _lastAsked;
        /// <summary>The Fusion+ builds seen this start (the first 8 letters of their id, as in the copies' names).</summary>
        static readonly HashSet<string> Modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static PropertyInfo? _loaded;

        public static void Apply(HarmonyLib.Harmony h)
        {
            try
            {
                bool off = Environment.GetEnvironmentVariable("FUSIONMP_NO_BUNDLE_CACHE") != null;
                bool check = Environment.GetEnvironmentVariable("FUSIONMP_BUNDLE_CHECK") != null;
                if (off && !check) return;
                var type = CustomizeLibTypes.Find("CustomizeLib.MelonLoader.CustomCore");
                var target = type == null ? null : AccessTools.Method(type, "GetAssetBundle", new[] { typeof(Assembly), typeof(string) });
                if (target == null) return;   // no Fusion+ here
                _loaded = type!.GetProperty("LoadedAssetBundles", BindingFlags.Public | BindingFlags.Static);
                if (_loaded == null) return;
                _dir = Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "FusionMP", "bundle-cache");
                Directory.CreateDirectory(_dir);
                h.Patch(target, prefix: off ? null : new HarmonyMethod(typeof(BundleCache), nameof(Prefix)),
                    postfix: check ? new HarmonyMethod(typeof(BundleCache), nameof(Check)) : null);
                _on = !off;
                MpLog.I.Info(LogCat.PATCH, (off ? "bundle cache OFF (check only): " : "bundle cache on: ") + _dir);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.PATCH, "bundle cache not applied: " + ex.Message); }
        }

        static string FileFor(Assembly assembly, string name)
        {
            string id = assembly.ManifestModule.ModuleVersionId.ToString("N") + "|" + name;
            using var sha = SHA256.Create();
            string key = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(id))).Substring(0, 24);
            return Path.Combine(_dir, assembly.ManifestModule.ModuleVersionId.ToString("N").Substring(0, 8) + "-" + key + ".ab");
        }

        /// <summary>CustomCore.GetAssetBundle(assembly, name): a ready copy is loaded from disk; otherwise the original runs and the copy is made later.</summary>
        static bool Prefix(Assembly assembly, string name, ref AssetBundle __result)
        {
            if (!_on) return true;
            try
            {
                var loaded = (IDictionary)_loaded!.GetValue(null)!;
                string path = FileFor(assembly, name);
                // Counted as in use before the library's own cache answers, so its copy is never taken for an old one.
                lock (Gate) { Used.Add(path); Modules.Add(Path.GetFileName(path).Substring(0, 8)); }
                if (loaded.Contains(name)) return true;   // the library's own cache answers
                Interlocked.Exchange(ref _lastAsked, DateTime.UtcNow.Ticks);   // a real load: the copies wait for these to end
                if (File.Exists(path))
                {
                    var ab = AssetBundle.LoadFromFile(path);
                    if (ab != null)
                    {
                        loaded.Add(name, ab);
                        _hits++;
                        MelonLoader.MelonLogger.Msg("[CustomizeLib] Successfully load AssetBundle " + name + ".");
                        MpLog.I.Debug(LogCat.STATE, "bundle cache: copy used for " + name);
                        __result = ab;
                        return false;
                    }
                    try { File.Delete(path); } catch (Exception) { }   // unreadable: make it again
                }
                _misses++;
                string resource = assembly.GetManifestResourceNames().FirstOrDefault(r => r == assembly.FullName!.Split(',')[0] + "." + name || r == name) ?? "";
                if (resource.Length > 0) lock (Gate) { Queue.Add((assembly, resource, name, path)); if (!_worker) { _worker = true; new Thread(Work) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "FusionMP bundle cache" }.Start(); } }
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "bundle cache: " + ex.Message); }
            return true;
        }

        /// <summary>Test copies (FUSIONMP_BUNDLE_CHECK=1): what each bundle holds, so a start with copies and one without can be compared.</summary>
        static void Check(string name, AssetBundle __result)
        {
            try
            {
                var names = __result == null ? Array.Empty<string>() : __result.GetAllAssetNames().ToArray();
                using var sha = SHA256.Create();
                string digest = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", names.OrderBy(n => n, StringComparer.Ordinal))))).Substring(0, 12);
                MpLog.I.Info(LogCat.STATE, $"bundle check {name}: {names.Length} assets {digest}");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "bundle check: " + ex.Message); }
        }

        /// <summary>Makes the copies one after the other, after the game has settled into its menu.</summary>
        static void Work()
        {
            try
            {
                // Once the game has stopped loading bundles for a while (it is at its menu), not after a fixed 45 s: a
                // friend who closed the game within the first minute never got copies and paid the slow start again
                // (start test 2026-12-18: 35 s first start, 16 s with copies). At least 10 s after the first miss.
                // Never more than 2 minutes, should the game keep loading now and then.
                Thread.Sleep(10000);
                var latest = DateTime.UtcNow.AddMinutes(2);
                while (DateTime.UtcNow < latest && DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastAsked) < TimeSpan.FromSeconds(8).Ticks) Thread.Sleep(1000);
                long freeNeeded = 1L * 1024 * 1024 * 1024;   // the copies take about 420 MB
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_dir))!).AvailableFreeSpace < freeNeeded) { MpLog.I.Warn(LogCat.STATE, "bundle cache: not enough free disk space, no copies made"); return; }
                var started = DateTime.UtcNow; long bytes = 0; int made = 0;
                while (true)
                {
                    (Assembly Assembly, string Resource, string Name, string Path) item;
                    // Done: a bundle loaded later starts a new worker (one used to start only once per game).
                    lock (Gate) { if (Queue.Count == 0) { _worker = false; break; } item = Queue[0]; Queue.RemoveAt(0); }
                    if (File.Exists(item.Path)) continue;
                    try
                    {
                        byte[] raw;
                        using (var s = item.Assembly.GetManifestResourceStream(item.Resource)!) { var m = new MemoryStream(); s.CopyTo(m); raw = m.ToArray(); }
                        var again = UnityFs.Recompress(raw);
                        if (again == null) continue;   // not a shape we handle: it keeps loading as before
                        string temp = item.Path + ".tmp";
                        File.WriteAllBytes(temp, again);
                        File.Move(temp, item.Path);
                        made++; bytes += again.Length;
                    }
                    catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "bundle cache: " + item.Name + ": " + ex.Message); }
                    Thread.Sleep(50);
                }
                // Copies of a Fusion+ version that is no longer here; a copy of this version that was not asked for yet (a
                // bundle loaded later in the game) is kept.
                int removed = 0;
                lock (Gate)
                    foreach (var f in Directory.GetFiles(_dir))
                    {
                        string file = Path.GetFileName(f);
                        bool old = !f.EndsWith(".tmp") && !Used.Contains(f) && (file.Length < 8 || !Modules.Contains(file.Substring(0, 8)));
                        if (old) { try { File.Delete(f); removed++; } catch (Exception) { } }
                    }
                MpLog.I.Info(LogCat.STATE, $"bundle cache: {made} copies made ({bytes >> 20} MB) in {(DateTime.UtcNow - started).TotalSeconds:0} s, {removed} old removed; this start used {_hits} copies and loaded {_misses} bundles the old way");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.STATE, "bundle cache worker: " + ex.Message); }
        }

        /// <summary>For a test or the log: how this start went.</summary>
        public static string Summary => _on ? $"bundle cache: {_hits} from copies, {_misses} the old way" : "bundle cache off";
    }
}

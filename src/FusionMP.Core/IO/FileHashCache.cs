using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace FusionMP.Core.IO
{
    /// <summary>
    /// SHA-256 of files, remembered with each file's stamp (size, last write time, creation time) so a file that has not
    /// changed is never opened again (performance work 2026-12-08). Reading the game's 848 MB cold took 9-18 s on the
    /// owner's PC against 0.8 s warm: Windows Defender scans every file the first time it is opened after a reboot or a
    /// definition update. Each answer is trusted for <see cref="MaxAge"/> at most, then the file is read again, so a file
    /// swapped with its old stamps put back is caught within a week. Hashes are upper-case hex. Not thread safe, except
    /// that <see cref="HashAll"/> reads the files it must on several threads.
    /// </summary>
    public sealed class FileHashCache
    {
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
        const string Header = "FusionMP file hashes 1";

        sealed record Entry(long Length, long WriteTicks, long CreateTicks, long HashedTicks, string Hash);

        readonly string _store;
        readonly Func<DateTime> _utcNow;
        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        int _reads;
        bool _dirty;

        /// <summary>Files actually opened and hashed by this instance (the rest came from the store).</summary>
        public int Reads => _reads;

        public FileHashCache(string storePath, Func<DateTime>? utcNow = null)
        {
            _store = storePath;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            Load();
        }

        void Load()
        {
            try
            {
                if (!File.Exists(_store)) return;
                var lines = File.ReadAllLines(_store, Encoding.UTF8);
                if (lines.Length == 0 || lines[0] != Header) return;
                foreach (var line in lines.Skip(1))
                {
                    var f = line.Split('\t');
                    if (f.Length != 6 || f[0].Length == 0 || f[5].Length != 64 || !f[5].All(Uri.IsHexDigit)) continue;
                    if (!long.TryParse(f[1], out long len) || !long.TryParse(f[2], out long w) || !long.TryParse(f[3], out long c) || !long.TryParse(f[4], out long h)) continue;
                    _entries[f[0]] = new Entry(len, w, c, h, f[5].ToUpperInvariant());
                }
            }
            catch (Exception) { _entries.Clear(); }   // a damaged store is only a slower start
        }

        /// <summary>Writes the store (to a temporary file first, so a crash never leaves half of it).</summary>
        public void Save()
        {
            if (!_dirty) return;
            try
            {
                var dir = Path.GetDirectoryName(_store);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder(Header).Append('\n');
                foreach (var (path, e) in _entries)
                    sb.Append(path).Append('\t').Append(e.Length).Append('\t').Append(e.WriteTicks).Append('\t').Append(e.CreateTicks)
                      .Append('\t').Append(e.HashedTicks).Append('\t').Append(e.Hash).Append('\n');
                string temp = _store + ".tmp";
                File.WriteAllText(temp, sb.ToString(), Encoding.UTF8);
                File.Move(temp, _store, true);
                _dirty = false;
            }
            catch (Exception) { }   // not saved: the next start reads the files again
        }

        static (long Length, long Write, long Create) Stamp(string path)
        {
            var i = new FileInfo(path);
            return (i.Length, i.LastWriteTimeUtc.Ticks, i.CreationTimeUtc.Ticks);
        }

        bool TryCached(string full, out string hash, out (long, long, long) stamp)
        {
            stamp = Stamp(full);
            hash = "";
            if (!_entries.TryGetValue(full, out var e)) return false;
            if ((e.Length, e.WriteTicks, e.CreateTicks) != stamp) return false;
            var age = _utcNow() - new DateTime(e.HashedTicks, DateTimeKind.Utc);
            if (age < TimeSpan.Zero || age >= MaxAge) return false;
            hash = e.Hash;
            return true;
        }

        static string Read(string path)
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(s));
        }

        void Remember(string full, (long Length, long Write, long Create) stamp, string hash)
        {
            _entries[full] = new Entry(stamp.Length, stamp.Write, stamp.Create, _utcNow().Ticks, hash);
            _dirty = true;
        }

        /// <summary>The file's SHA-256, from the store when the file is unchanged. Throws as File.Open does.</summary>
        public string Hash(string path)
        {
            string full = Path.GetFullPath(path);
            if (TryCached(full, out var hash, out var stamp)) return hash;
            hash = Read(full);
            _reads++;
            // The stamp is taken again: a file written while it was read is not remembered with the old one.
            var after = Stamp(full);
            if (after == stamp) Remember(full, stamp, hash);
            return hash;
        }

        /// <summary>Hashes of many files; the ones not in the store are read on up to <paramref name="threads"/> threads
        /// (Defender scans each file as it is opened, so overlapping them helps most when nothing is cached). A file that
        /// cannot be read is left out of the answer.</summary>
        public Dictionary<string, string> HashAll(IEnumerable<string> paths, int threads = 4, Action<int, int>? progress = null)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var todo = new List<(string Path, string Full, (long, long, long) Stamp)>();
            foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string full;
                try
                {
                    full = Path.GetFullPath(p);
                    if (TryCached(full, out var h, out var stamp)) { result[p] = h; continue; }
                    todo.Add((p, full, stamp));
                }
                catch (Exception) { }
            }
            int total = result.Count + todo.Count, done = result.Count;
            progress?.Invoke(done, total);
            var read = new ConcurrentDictionary<string, (string Hash, (long, long, long) Stamp)>(StringComparer.OrdinalIgnoreCase);
            // Biggest first, so the long reads start together instead of one at the end.
            var order = todo.OrderByDescending(t => t.Stamp.Item1).ToList();
            Parallel.ForEach(order, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, t =>
            {
                try { read[t.Path] = (Read(t.Full), t.Stamp); }
                catch (Exception) { }
                progress?.Invoke(System.Threading.Interlocked.Increment(ref done), total);
            });
            foreach (var t in todo)
            {
                if (!read.TryGetValue(t.Path, out var r)) continue;
                _reads++;
                result[t.Path] = r.Hash;
                try { if (Stamp(t.Full) == r.Stamp) Remember(t.Full, r.Stamp, r.Hash); } catch (Exception) { }
            }
            return result;
        }
    }
}

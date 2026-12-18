using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace FusionMP.Core.Launch
{
    /// <summary>
    /// Downloads for the launcher and the updater plugin (launcher work 2026-12-18). A big file comes in several pieces at
    /// once (GitHub's file servers allow that), a cut connection is picked up where it stopped instead of starting the file
    /// again, a connection that sends nothing for a while is dropped and tried again, and a download stopped by closing the
    /// launcher continues on the next try (the progress is kept beside the file). What arrives is still checked by the
    /// caller (pinned or signed hashes): this class only moves bytes.
    /// </summary>
    public sealed class Downloader
    {
        public static readonly HttpClient Shared = MakeClient("FusionMP-Launcher");

        public static HttpClient MakeClient(string agent)
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(20),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 16,
            };
            var c = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            c.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
            return c;
        }

        readonly HttpClient _http;
        public Downloader(HttpClient? http = null) { _http = http ?? Shared; }

        /// <summary>No data for this long: the connection is dropped and tried again.</summary>
        public TimeSpan Stall { get; set; } = TimeSpan.FromSeconds(30);
        /// <summary>Tries in a row that bring no new data before a piece gives up (a try that brings data starts the count again).</summary>
        public int Attempts { get; set; } = 6;
        /// <summary>How many pieces a big file is fetched in at the same time.</summary>
        public int Parts { get; set; } = 4;
        /// <summary>Files smaller than this come in one piece.</summary>
        public long SplitFrom { get; set; } = 8L * 1024 * 1024;
        /// <summary>The wait before try n (n from 1).</summary>
        public Func<int, TimeSpan> Backoff { get; set; } = n => TimeSpan.FromSeconds(Math.Min(15, 1 << Math.Min(n, 4)));

        /// <summary>The progress file beside a download: "total" then one "start got end" line per piece.</summary>
        public static string ProgressFile(string path) => path + ".progress";

        /// <summary>Fetches <paramref name="url"/> into <paramref name="path"/>, continuing an earlier unfinished try of the same
        /// file. <paramref name="progress"/> gets (bytes so far, total or 0 when unknown), from any thread.</summary>
        public async Task ToFile(string url, string path, Action<long, long>? progress = null, CancellationToken cancel = default)
        {
            var (total, ranges) = await Probe(url, cancel).ConfigureAwait(false);
            if (total <= 0 || !ranges)
            {
                // The server cannot send pieces: the whole file again on each try.
                try { File.Delete(ProgressFile(path)); } catch (IOException) { }
                await Whole(url, path, progress, cancel).ConfigureAwait(false);
                return;
            }
            var parts = LoadProgress(path, total) ?? Plan(total, total >= SplitFrom ? Math.Max(1, Parts) : 1);
            using (var f = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) if (f.Length != total) f.SetLength(total);
            long done = parts.Sum(p => p.Got);
            object gate = new object();
            // Reported under the lock, so the count the player sees never goes backwards.
            void Add(long n) { lock (gate) { done += n; progress?.Invoke(done, total); } }
            progress?.Invoke(done, total);
            var saver = new Timer(_ => SaveProgress(path, total, parts, gate), null, 2000, 2000);
            // One piece that gives up stops the others at once (they would otherwise fetch the rest for nothing).
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            Exception? first = null;
            Microsoft.Win32.SafeHandles.SafeFileHandle? handle = null;
            async Task Run(Part p)
            {
                try { await Piece(url, handle!, p, gate, Add, stop.Token).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    lock (gate) first ??= ex;
                    stop.Cancel();
                }
            }
            try
            {
                handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.Read, FileOptions.Asynchronous);
                await Task.WhenAll(parts.Where(p => p.Got < p.Length).Select(Run)).ConfigureAwait(false);
            }
            finally
            {
                handle?.Dispose();
                // The timer's own save must be over before the last one (they share a file).
                using (var stopped = new ManualResetEvent(false)) { if (saver.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(10)); }
                SaveProgress(path, total, parts, gate);
            }
            cancel.ThrowIfCancellationRequested();
            if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            if (new FileInfo(path).Length != total || parts.Any(p => p.Got != p.Length)) throw new IOException("the download was cut short");
            try { File.Delete(ProgressFile(path)); } catch (IOException) { }
        }

        /// <summary>A small file into memory (manifests, the mod). <paramref name="total"/> caps the whole fetch when the
        /// caller cannot wait long (the game's start); otherwise only a stalled connection ends a try.</summary>
        public async Task<byte[]> ToBytes(string url, long maxBytes, TimeSpan? total = null, CancellationToken cancel = default)
        {
            using var all = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            if (total is { } t) all.CancelAfter(t);
            long gotThisTry = 0;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    gotThisTry = 0;
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
                    stall.CancelAfter(Stall);
                    using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > maxBytes) throw new IOException("the file is larger than expected");
                    using var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    var m = new MemoryStream();
                    var buffer = new byte[1 << 16];
                    int n;
                    while ((n = await input.ReadAsync(buffer.AsMemory(), stall.Token).ConfigureAwait(false)) > 0)
                    {
                        stall.CancelAfter(Stall);
                        m.Write(buffer, 0, n);
                        gotThisTry = m.Length;
                        if (m.Length > maxBytes) throw new IOException("the file is larger than expected");
                    }
                    long? want = response.Content.Headers.ContentLength;
                    if (want != null && m.Length != want) throw new IOException("the download was cut short");
                    return m.ToArray();
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && !all.IsCancellationRequested && Retryable(ex) && (attempt < Attempts || gotThisTry > 0))
                {
                    if (gotThisTry > 0) attempt = 0;   // it was moving: the count starts again
                    try { await Task.Delay(Backoff(attempt), all.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException("no answer in time"); }
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested && all.IsCancellationRequested)
                {
                    throw new TimeoutException("no answer in time");
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("the connection stopped sending");
                }
            }
        }

        /// <summary>Errors worth another try: the network, a stalled connection, a server error. A missing file (404) is not.</summary>
        static bool Retryable(Exception ex) => ex switch
        {
            HttpRequestException h => h.StatusCode == null || (int)h.StatusCode >= 500 || h.StatusCode == HttpStatusCode.RequestTimeout || (int)h.StatusCode == 429,
            OperationCanceledException => true,   // the stall timer
            IOException io => io.Message != "the file is larger than expected",
            _ => false,
        };

        /// <summary>Disk full: trying again cannot help.</summary>
        static bool DiskFull(Exception ex) => ex is IOException && (ex.HResult == unchecked((int)0x80070070) || ex.HResult == unchecked((int)0x80070027));

        /// <summary>The file's size and whether the server sends pieces, from a one-byte request.</summary>
        async Task<(long Total, bool Ranges)> Probe(string url, CancellationToken cancel)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    stall.CancelAfter(Stall);
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(0, 0);
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange is { HasLength: true } r)
                        return (r.Length!.Value, true);
                    response.EnsureSuccessStatusCode();
                    return (response.Content.Headers.ContentLength ?? 0, false);
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && Retryable(ex) && attempt < Attempts)
                {
                    await Task.Delay(Backoff(attempt), cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("the server did not answer");
                }
            }
        }

        sealed class Part
        {
            public long Start, Length, Got;
        }

        static List<Part> Plan(long total, int count)
        {
            var list = new List<Part>();
            long size = total / count;
            for (int i = 0; i < count; i++)
            {
                long start = i * size;
                list.Add(new Part { Start = start, Length = i == count - 1 ? total - start : size });
            }
            return list;
        }

        static List<Part>? LoadProgress(string path, long total)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length != total) return null;
                var lines = File.ReadAllLines(ProgressFile(path));
                if (lines.Length < 2 || long.Parse(lines[0], CultureInfo.InvariantCulture) != total) return null;
                var parts = new List<Part>();
                foreach (var line in lines.Skip(1))
                {
                    var f = line.Split(' ');
                    var p = new Part { Start = long.Parse(f[0], CultureInfo.InvariantCulture), Got = long.Parse(f[1], CultureInfo.InvariantCulture), Length = long.Parse(f[2], CultureInfo.InvariantCulture) };
                    if (p.Start < 0 || p.Length <= 0 || p.Got < 0 || p.Got > p.Length) return null;
                    parts.Add(p);
                }
                // The pieces must cover the file exactly once, in order.
                long at = 0;
                foreach (var p in parts) { if (p.Start != at) return null; at += p.Length; }
                return at == total ? parts : null;
            }
            catch (Exception) { return null; }
        }

        static void SaveProgress(string path, long total, List<Part> parts, object gate)
        {
            try
            {
                string text;
                lock (gate) text = total.ToString(CultureInfo.InvariantCulture) + "\n" + string.Join("\n", parts.Select(p => FormattableString.Invariant($"{p.Start} {p.Got} {p.Length}")));
                string temp = ProgressFile(path) + ".tmp";
                File.WriteAllText(temp, text);
                File.Move(temp, ProgressFile(path), true);
            }
            catch (Exception) { }   // only the resume after a closed launcher is lost
        }

        async Task Piece(string url, Microsoft.Win32.SafeHandles.SafeFileHandle handle, Part p, object gate, Action<long> add, CancellationToken cancel)
        {
            var buffer = new byte[1 << 17];
            int failures = 0;
            while (true)
            {
                long from;
                lock (gate) { if (p.Got >= p.Length) return; from = p.Start + p.Got; }
                bool gotSome = false;
                try
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    stall.CancelAfter(Stall);
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(from, p.Start + p.Length - 1);
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.PartialContent) { response.EnsureSuccessStatusCode(); throw new IOException("the server stopped sending pieces"); }
                    if (response.Content.Headers.ContentRange?.From != from) throw new IOException("the server sent the wrong piece");
                    using var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    while (true)
                    {
                        long left;
                        lock (gate) left = p.Length - p.Got;
                        if (left <= 0) return;
                        int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), stall.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        stall.CancelAfter(Stall);
                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), from, cancel).ConfigureAwait(false);
                        from += n;
                        lock (gate) p.Got += n;
                        add(n);
                        gotSome = true;
                    }
                    lock (gate) if (p.Got >= p.Length) return;
                    throw new IOException("the connection closed early");
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && !DiskFull(ex) && (Retryable(ex) || ex is IOException))
                {
                    failures = gotSome ? 1 : failures + 1;
                    if (failures >= Attempts) throw ex is OperationCanceledException ? new TimeoutException("the connection stopped sending") : ex;
                    await Task.Delay(Backoff(failures), cancel).ConfigureAwait(false);
                }
            }
        }

        /// <summary>The whole file in one go, for a server that does not send pieces.</summary>
        async Task Whole(string url, string path, Action<long, long>? progress, CancellationToken cancel)
        {
            long gotThisTry = 0;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    stall.CancelAfter(Stall);
                    using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    long total = response.Content.Headers.ContentLength ?? 0, got = 0;
                    gotThisTry = 0;
                    using (var input = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        var buffer = new byte[1 << 17];
                        int n;
                        while ((n = await input.ReadAsync(buffer.AsMemory(), stall.Token).ConfigureAwait(false)) > 0)
                        {
                            stall.CancelAfter(Stall);
                            await output.WriteAsync(buffer.AsMemory(0, n), cancel).ConfigureAwait(false);
                            got += n;
                            gotThisTry = got;
                            progress?.Invoke(got, total);
                        }
                    }
                    if (total > 0 && got != total) throw new IOException("the download was cut short");
                    return;
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && !DiskFull(ex) && (Retryable(ex) || ex is IOException) && (attempt < Attempts || gotThisTry > 0))
                {
                    if (gotThisTry > 0) attempt = 0;   // it was moving: the count starts again
                    await Task.Delay(Backoff(Math.Max(1, attempt)), cancel).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new TimeoutException("the connection stopped sending");
                }
            }
        }

        /// <summary>A plain sentence for the player from a download error.</summary>
        public static string Explain(Exception ex) => ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "the file is not on the server (404)",
            HttpRequestException { StatusCode: { } code } => "the server answered " + (int)code,
            HttpRequestException h => "no connection (" + (h.InnerException?.Message ?? h.Message) + ")",
            TimeoutException t => t.Message,
            IOException io when DiskFull(io) => "the disk is full",
            _ => ex.Message,
        };
    }
}

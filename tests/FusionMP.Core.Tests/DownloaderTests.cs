using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FusionMP.Core.Launch;

namespace FusionMP.Core.Tests
{
    public static class DownloaderTests
    {
        /// <summary>A tiny web server on this PC: sends a file whole or in pieces, and can cut or stall connections on purpose.</summary>
        sealed class Server : IDisposable
        {
            readonly TcpListener _l = new TcpListener(IPAddress.Loopback, 0);
            readonly byte[] _data;
            public bool Ranges = true;
            /// <summary>The first this-many file requests are cut after CutAt bytes.</summary>
            public int Cuts; public int CutAt = 100_000;
            /// <summary>The first this-many file requests send their headers and then nothing.</summary>
            public int Stalls;
            public int Requests, RangeRequests;
            /// <summary>File bytes sent, the size probe not counted.</summary>
            public long Served;
            public int Status = 200;
            public Server(byte[] data) { _data = data; _l.Start(); _ = Loop(); }
            public string Url => "http://127.0.0.1:" + ((IPEndPoint)_l.LocalEndpoint).Port + "/file";

            async Task Loop()
            {
                while (true)
                {
                    TcpClient c;
                    try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    _ = Task.Run(() => Serve(c));
                }
            }

            async Task Serve(TcpClient c)
            {
                using var _ = c;
                try
                {
                    var s = c.GetStream();
                    var head = new StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n")) { if (await s.ReadAsync(one, 0, 1) == 0) return; head.Append((char)one[0]); }
                    string? range = head.ToString().Split("\r\n").FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                    int n = Interlocked.Increment(ref Requests);
                    if (Status != 200) { await Write(s, $"HTTP/1.1 {Status} X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
                    long from = 0, to = _data.Length - 1; bool partial = false;
                    if (range != null && Ranges)
                    {
                        Interlocked.Increment(ref RangeRequests);
                        var spec = range.Substring(range.IndexOf('=') + 1).Trim().Split('-');
                        from = long.Parse(spec[0]); if (spec[1].Length > 0) to = Math.Min(to, long.Parse(spec[1]));
                        partial = true;
                    }
                    long len = to - from + 1;
                    bool tiny = range != null && range.Replace(" ", "").EndsWith("bytes=0-0");   // the size probe is never cut, ranges or not
                    string hdr = partial
                        ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{_data.Length}\r\nContent-Length: {len}\r\nConnection: close\r\n\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Length: {len}\r\n" + (Ranges ? "Accept-Ranges: bytes\r\n" : "") + "Connection: close\r\n\r\n";
                    await Write(s, hdr);
                    if (!tiny && Interlocked.Decrement(ref Stalls) >= 0) { await Task.Delay(5000); return; }
                    bool cut = !tiny && Interlocked.Decrement(ref Cuts) >= 0;
                    long send = cut ? Math.Min(len, CutAt) : len;
                    if (!tiny) Interlocked.Add(ref Served, send);
                    await s.WriteAsync(_data, (int)from, (int)send);
                    await s.FlushAsync();
                }
                catch (Exception) { }
            }

            static Task Write(NetworkStream s, string text) { var b = Encoding.ASCII.GetBytes(text); return s.WriteAsync(b, 0, b.Length); }
            public void Dispose() => _l.Stop();
        }

        static byte[] Data(int size) { var d = new byte[size]; new Random(size).NextBytes(d); return d; }
        static string TempFile() => Path.Combine(Path.GetTempPath(), "fmp-dl-" + Guid.NewGuid().ToString("N") + ".bin");
        static Downloader Quick() => new Downloader(Downloader.MakeClient("test")) { Backoff = _ => TimeSpan.FromMilliseconds(10), Stall = TimeSpan.FromSeconds(1), SplitFrom = 1 << 20 };
        static void Clean(string f) { foreach (var p in new[] { f, Downloader.ProgressFile(f) }) try { File.Delete(p); } catch { } }

        [Test]
        public static void Downloader_BigFileComesInPiecesAndWhole()
        {
            var data = Data(5_000_123);
            using var s = new Server(data);
            string f = TempFile();
            try
            {
                long last = 0;
                Quick().ToFile(s.Url, f, (got, total) => { Check.True(total == data.Length, "total known"); Interlocked.Exchange(ref last, got); }).GetAwaiter().GetResult();
                Check.True(File.ReadAllBytes(f).SequenceEqual(data), "same bytes");
                Check.True(s.RangeRequests >= 5, "a probe and four pieces: " + s.RangeRequests);
                Check.True(Interlocked.Read(ref last) == data.Length, "progress reached the end");
                Check.True(!File.Exists(Downloader.ProgressFile(f)), "no progress file left");
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_CutConnectionsContinueWhereTheyStopped()
        {
            var data = Data(3_000_000);
            using var s = new Server(data) { Cuts = 3, CutAt = 200_000 };
            string f = TempFile();
            try
            {
                Quick().ToFile(s.Url, f).GetAwaiter().GetResult();
                Check.True(File.ReadAllBytes(f).SequenceEqual(data), "same bytes after three cuts");
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_StalledConnectionIsTriedAgain()
        {
            var data = Data(2_500_000);
            using var s = new Server(data) { Stalls = 2 };
            string f = TempFile();
            try
            {
                Quick().ToFile(s.Url, f).GetAwaiter().GetResult();
                Check.True(File.ReadAllBytes(f).SequenceEqual(data), "same bytes after two stalls");
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_ContinuesAnEarlierUnfinishedTry()
        {
            var data = Data(4_000_000);
            string f = TempFile();
            try
            {
                using (var s = new Server(data) { Cuts = 1000, CutAt = 300_000 })
                {
                    var d = Quick(); d.Attempts = 1;
                    try { d.ToFile(s.Url, f).GetAwaiter().GetResult(); Check.True(false, "should have failed"); } catch (IOException) { }
                }
                Check.True(File.Exists(Downloader.ProgressFile(f)), "progress kept for the next try");
                long kept = File.ReadAllLines(Downloader.ProgressFile(f)).Skip(1).Sum(l => long.Parse(l.Split(' ')[1]));
                Check.True(kept > 0, "some bytes kept: " + kept);
                using (var s = new Server(data))
                {
                    Quick().ToFile(s.Url, f).GetAwaiter().GetResult();
                    Check.True(File.ReadAllBytes(f).SequenceEqual(data), "same bytes");
                    // The second try fetched only what the first did not keep.
                    Check.True(s.Served == data.Length - kept, "only the missing bytes were sent: " + s.Served);
                }
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_ServerWithoutPiecesStillWorks()
        {
            var data = Data(2_000_000);
            using var s = new Server(data) { Ranges = false, Cuts = 1, CutAt = 500_000 };
            string f = TempFile();
            try
            {
                Quick().ToFile(s.Url, f).GetAwaiter().GetResult();
                Check.True(File.ReadAllBytes(f).SequenceEqual(data), "same bytes, whole file again after a cut");
                Check.True(s.Served == 500_000 + data.Length, "the cut try, then the whole file: " + s.Served);
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_MissingFileIsNotRetried()
        {
            using var s = new Server(Data(10)) { Status = 404 };
            string f = TempFile();
            try
            {
                try { Quick().ToFile(s.Url, f).GetAwaiter().GetResult(); Check.True(false, "should have failed"); }
                catch (System.Net.Http.HttpRequestException ex) { Check.True(Downloader.Explain(ex).Contains("404"), Downloader.Explain(ex)); }
                Check.True(s.Requests == 1, "one request: " + s.Requests);
            }
            finally { Clean(f); }
        }

        [Test]
        public static void Downloader_SmallFilesIntoMemory()
        {
            var data = Data(300_000);
            using var s = new Server(data) { Cuts = 2, CutAt = 1000 };
            var got = Quick().ToBytes(s.Url, 1 << 20).GetAwaiter().GetResult();
            Check.True(got.SequenceEqual(data), "same bytes after two cuts");
            try { Quick().ToBytes(s.Url, 1000).GetAwaiter().GetResult(); Check.True(false, "too big"); }
            catch (IOException ex) { Check.True(ex.Message.Contains("larger"), ex.Message); }
            using var slow = new Server(data) { Stalls = 100 };
            var d = Quick(); d.Stall = TimeSpan.FromSeconds(10);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { d.ToBytes(slow.Url, 1 << 20, TimeSpan.FromMilliseconds(800)).GetAwaiter().GetResult(); Check.True(false, "should time out"); }
            catch (TimeoutException) { }
            Check.True(sw.ElapsedMilliseconds < 4000, "the whole-fetch cap holds: " + sw.ElapsedMilliseconds);
        }
    }
}

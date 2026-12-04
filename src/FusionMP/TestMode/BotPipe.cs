using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using FusionMP.Core.Logging;
using UnityEngine;

namespace FusionMP.TestMode
{
    /// <summary>Named-pipe JSON-lines server for test automation. Its thread never touches game objects; BotCommands marshals to the main thread.</summary>
    public static class BotPipe
    {
        public const int MaxRequestBytes = 64 * 1024;
        public const int IdleReadTimeoutMs = 30000;
        const int RetryMs = 2000;
        static Thread? _thread;
        static volatile bool _stop;

        public static void Start()
        {
            if (!TestCopy.Active || _thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "FusionMP-botpipe" };
            _thread.Start();
            MpLog.I.Info(LogCat.STATE, "bot pipe: \\\\.\\pipe\\FusionMP-" + TestCopy.Id);
        }

        public static void Stop() { _stop = true; }

        static void Loop()
        {
            string name = "FusionMP-" + TestCopy.Id;
            bool reported = false;
            while (!_stop)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    reported = false;
                }
                catch (Exception ex)
                {
                    // Name already in use (another process owns it) or access denied: say so once, then retry slowly.
                    if (!reported) { MpLog.I.Error(LogCat.ERROR, "bot pipe " + name + " cannot be created (in use?): " + ex.Message + "; retrying every 2 s"); reported = true; }
                    Thread.Sleep(RetryMs);
                    continue;
                }
                try
                {
                    using (pipe)
                    {
                        pipe.WaitForConnection();
                        Serve(pipe);
                    }
                }
                catch (IOException) { } // client vanished mid-conversation; accept the next one
                catch (ObjectDisposedException) { }
                catch (Exception ex) { MpLog.I.Warn(LogCat.ERROR, "bot pipe: " + ex.Message); Thread.Sleep(200); }
            }
        }

        /// <summary>Reads one line (without the newline). Returns null on EOF, idle timeout or a too-large line (tooLarge set).</summary>
        static string? ReadLine(Stream s, List<byte> pending, byte[] buf, out bool tooLarge)
        {
            tooLarge = false;
            while (true)
            {
                int nl = pending.IndexOf((byte)'\n');
                if (nl >= 0)
                {
                    var line = Encoding.UTF8.GetString(pending.GetRange(0, nl).ToArray());
                    pending.RemoveRange(0, nl + 1);
                    return line.TrimEnd('\r');
                }
                if (pending.Count > MaxRequestBytes) { tooLarge = true; return null; }
                int n;
                using (var cts = new CancellationTokenSource(IdleReadTimeoutMs))
                {
                    try { n = s.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { MpLog.I.Debug(LogCat.STATE, "bot pipe: idle client dropped after 30 s"); return null; }
                }
                if (n <= 0) return null;
                for (int i = 0; i < n; i++) pending.Add(buf[i]);
            }
        }

        static void Write(Stream s, string json)
        {
            var b = new UTF8Encoding(false).GetBytes(json + "\n");
            s.Write(b, 0, b.Length);
            s.Flush();
        }

        static string Resp(long id, bool ok, object? data, string? error)
        {
            try { return JsonSerializer.Serialize(new Dictionary<string, object?> { ["id"] = id, ["ok"] = ok, ["data"] = ok ? data : null, ["error"] = ok ? null : error }); }
            catch (Exception ex) { return JsonSerializer.Serialize(new Dictionary<string, object?> { ["id"] = id, ["ok"] = false, ["data"] = null, ["error"] = "serialize failed: " + ex.Message }); }
        }

        static void Serve(NamedPipeServerStream pipe)
        {
            var pending = new List<byte>(); var buf = new byte[4096];
            while (!_stop && pipe.IsConnected)
            {
                string? line = ReadLine(pipe, pending, buf, out bool tooLarge);
                if (tooLarge) { try { Write(pipe, Resp(0, false, null, "request too large")); } catch { } return; }
                if (line == null) return;
                if (line.Length == 0) continue;
                long id = 0; bool ok = false; object? data = null; string? error = null; bool quit = false;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) throw new BotError("request must be an object");
                    if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number) idEl.TryGetInt64(out id);
                    string cmd = root.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
                    var args = root.TryGetProperty("args", out var a) ? a.Clone() : default;
                    data = BotCommands.Execute(cmd, args, out quit);
                    ok = true;
                }
                catch (BotError ex) { error = ex.Message; }
                catch (JsonException ex) { error = "bad json: " + ex.Message; }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                try { Write(pipe, Resp(id, ok, data, error)); } catch { return; }
                if (quit)
                {
                    MpLog.I.Info(LogCat.STATE, "bot requested quit");
                    MpLog.I.Flush();
                    MainThread.Post(Application.Quit);
                    return;
                }
            }
        }
    }
}

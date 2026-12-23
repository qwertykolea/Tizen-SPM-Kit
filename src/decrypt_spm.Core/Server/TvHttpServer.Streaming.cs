using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Server
{
    public partial class TvHttpServer
    {
        private async Task ServeLogsAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var logs = _recentLogs.ToArray();
            string? sinceRaw = request.QueryString["since"];
            if (!string.IsNullOrEmpty(sinceRaw) && long.TryParse(sinceRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sinceSeq))
            {
                long latestSeq = logs.Length > 0 ? logs[logs.Length - 1].Seq : Interlocked.Read(ref _logSequence);
                var sbInc = new StringBuilder(256);
                sbInc.Append("{\"seq\":").Append(latestSeq).Append(",\"lines\":[");
                bool first = true;
                for (int i = 0; i < logs.Length; i++)
                {
                    if (logs[i].Seq <= sinceSeq) continue;
                    if (!first) sbInc.Append(',');
                    first = false;
                    sbInc.Append('"').Append(EscapeJson(logs[i].Line)).Append('"');
                }
                sbInc.Append("]}");
                await WriteJsonResponseAsync(response, sbInc.ToString()).ConfigureAwait(false);
                return;
            }

            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < logs.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(EscapeJson(logs[i].Line)).Append('"');
            }
            sb.Append(']');
            await WriteJsonResponseAsync(response, sb.ToString()).ConfigureAwait(false);
        }

        private async Task HandleLogsClearAsync(HttpListenerResponse response)
        {
            while (_recentLogs.TryDequeue(out _)) { }
            await WriteJsonResponseAsync(response, "{\"cleared\":true}").ConfigureAwait(false);
        }

        private async Task ServePreviousLogsAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            string content = FileLog?.ReadPreviousLog() ?? string.Empty;
            if (request.QueryString["raw"] == "1")
            {
                await WriteTextResponseAsync(response, content, 200).ConfigureAwait(false);
                return;
            }

            string json = new JsonObjectBuilder(256)
                .Field("previousRun", FileLog?.PreviousRun)
                .Field("previousLast", FileLog?.PreviousLast)
                .Field("content", content)
                .ToString();
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task ServeLogsExportAsync(HttpListenerResponse response)
        {
            string? fullLog = FileLog?.ReadCurrentLog();
            string content = !string.IsNullOrEmpty(fullLog)
                ? fullLog!
                : string.Join("\r\n", System.Linq.Enumerable.Select(_recentLogs.ToArray(), x => x.Line));
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            string filename = $"tizen-spm-kit-logs_{DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.log";
            response.ContentType = "text/plain; charset=utf-8";
            response.StatusCode = 200;
            response.Headers["Content-Disposition"] = $"attachment; filename=\"{filename}\"";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            response.OutputStream.Close();
        }

        private async Task ServeLogsStreamAsync(HttpListenerContext context)
        {
            var response = context.Response;
            int active = Interlocked.Increment(ref _activeSseClients);
            if (active > MaxSseClients)
            {
                Interlocked.Decrement(ref _activeSseClients);
                await WriteTextResponseAsync(response, "Too many active log stream subscribers.", 503).ConfigureAwait(false);
                return;
            }

            response.ContentType = "text/event-stream; charset=utf-8";
            response.Headers["Cache-Control"] = "no-cache, no-transform";
            response.KeepAlive = true;
            response.SendChunked = true;
            response.StatusCode = 200;

            const int MaxQueue = 300;
            var queue = new ConcurrentQueue<(string? EventName, string Payload)>();
            var signal = new SemaphoreSlim(0, 1);
            int signaled = 0;

            void SignalOnce()
            {
                if (Interlocked.Exchange(ref signaled, 1) == 0)
                {
                    try { signal.Release(); } catch { }
                }
            }

            void EnqueueBounded(string? ev, string payload)
            {
                queue.Enqueue((ev, payload));
                while (queue.Count > MaxQueue)
                {
                    queue.TryDequeue(out _);
                }
                SignalOnce();
            }

            void OnLog(string line) => EnqueueBounded(null, line);

            // Subscribe BEFORE taking snapshot so no log lines are lost in the gap
            var liveBuffer = new ConcurrentQueue<(string? EventName, string Payload)>();
            bool snapshotDone = false;
            void OnLogBuffered(string line)
            {
                if (Volatile.Read(ref snapshotDone)) OnLog(line);
                else liveBuffer.Enqueue((null, line));
            }
            void OnProgressBuffered(int pct, string msg)
            {
                string json = new JsonObjectBuilder(128).Field("percent", pct).Field("message", msg).ToString();
                if (Volatile.Read(ref snapshotDone)) EnqueueBounded("progress", json);
                else liveBuffer.Enqueue(("progress", json));
            }

            LogEmitted += OnLogBuffered;
            ProgressEmitted += OnProgressBuffered;

            StreamWriter? writer = null;
            var token = _cts?.Token ?? CancellationToken.None;
            try
            {
                foreach (var entry in _recentLogs.ToArray())
                {
                    queue.Enqueue((null, entry.Line));
                }
                Volatile.Write(ref snapshotDone, true);
                while (liveBuffer.TryDequeue(out var buffered))
                {
                    queue.Enqueue(buffered);
                }
                if (!queue.IsEmpty)
                {
                    SignalOnce();
                }

                writer = new StreamWriter(response.OutputStream, Utf8NoBom, 4096, leaveOpen: true);
                var metricsTimer = System.Diagnostics.Stopwatch.StartNew();
                long nextMetricsMs = 0;

                while (_isRunning && !token.IsCancellationRequested)
                {
                    bool hasSignal = await signal.WaitAsync(2500, token).ConfigureAwait(false);
                    Interlocked.Exchange(ref signaled, 0);

                    bool wroteAny = false;
                    while (queue.TryDequeue(out var item))
                    {
                        await WriteSseFrameAsync(writer, item.EventName, item.Payload).ConfigureAwait(false);
                        wroteAny = true;
                    }

                    long elapsedMs = metricsTimer.ElapsedMilliseconds;
                    if (elapsedMs >= nextMetricsMs)
                    {
                        nextMetricsMs = elapsedMs + 2500;
                        try
                        {
                            string mJson = decrypt_spm.Core.Services.Detectors.CpuAndMemoryDetector.GetQuickMetricsJson();
                            await WriteSseFrameAsync(writer, "metrics", mJson).ConfigureAwait(false);
                            wroteAny = true;
                        }
                        catch { }
                    }

                    if (!hasSignal && !wroteAny)
                    {
                        await writer.WriteAsync(": heartbeat\n\n").ConfigureAwait(false);
                    }
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
            catch { }
            finally
            {
                LogEmitted -= OnLogBuffered;
                ProgressEmitted -= OnProgressBuffered;
                try { writer?.Dispose(); } catch { }
                try { response.Close(); } catch { }
                signal.Dispose();
                Interlocked.Decrement(ref _activeSseClients);
            }
        }

        private static async Task WriteSseFrameAsync(StreamWriter writer, string? eventName, string payload)
        {
            if (!string.IsNullOrEmpty(eventName))
            {
                string safeEvent = eventName!.Replace("\r", "").Replace("\n", "");
                await writer.WriteAsync($"event: {safeEvent}\n").ConfigureAwait(false);
            }

            string normalized = (payload ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = normalized.Split('\n');
            foreach (var part in lines)
            {
                await writer.WriteAsync($"data: {part}\n").ConfigureAwait(false);
            }
            await writer.WriteAsync("\n").ConfigureAwait(false);
        }
    }
}

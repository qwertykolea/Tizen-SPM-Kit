using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Engine;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Qr;
using decrypt_spm.Core.Services;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("decrypt_spm.Tests")]

namespace decrypt_spm.Core.Server
{
    public partial class TvHttpServer : IDisposable
    {
        private readonly IDrmService _drmService;
        private readonly ZipArchiveService _archiveService;
        private readonly IStorageScannerService _scannerService;
        private readonly DecryptionEngine _decryptionEngine;
        private readonly ArchiveDecryptionWorkflow _workflow;
        private readonly OperationHistoryService _historyService;
        private readonly TvInformationService _tvInfoService = new TvInformationService();
        private readonly Action? _shutdownCallback;

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _listenCts;
        private Task? _listenTask;
        private Timer? _watchdogTimer;
        private readonly object _lifecycleLock = new object();
        private readonly object _activeDecryptLock = new object();
        private CancellationTokenSource? _activeDecryptCts;
        private readonly SemaphoreSlim _heavyOpLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _uploadConcurrencyLock = new SemaphoreSlim(2, 2);
        private readonly object _qrCacheLock = new object();
        private string? _lastQrUrl;
        private byte[]? _lastQrPng;
        private volatile bool _stopping;
        private volatile bool _isRunning;
        private int _activeSseClients;
        private long _logSequence;
        private readonly ConcurrentQueue<(long Seq, string Line)> _recentLogs = new ConcurrentQueue<(long Seq, string Line)>();

        private const int MaxLogHistory = 100;
        private const int MaxSseClients = 16;
        private const int HeavyOpAcquireTimeoutMs = 30_000;
        private static readonly AsyncLocal<bool> _requestAcceptsGzip = new AsyncLocal<bool>();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Regex ProgressLineRegex = new Regex(@"^\[Progress:\s*(\d+)%\]\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AutostartEnabledRegex = new Regex(@"""enabled""\s*:\s*(true|false)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> OriginProtectedGetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/api/scan",
            "/api/inspect",
            "/api/storage/download",
            "/api/storage/dirs",
            "/api/tv-info",
            "/api/tv-info/export",
            "/api/logs",
            "/api/logs/previous",
            "/api/logs/export",
            "/api/logs/stream",
            "/api/history"
        };

        public int Port { get; }
        public bool IsRunning => _isRunning;
        public LogFile? FileLog { get; }
        public AutostartService? Autostart { get; }

        public event Action<string>? LogEmitted;
        public event Action<int, string>? ProgressEmitted;
        public event Action<string>? NotificationEmitted;

        public TvHttpServer(
            IDrmService drmService,
            ZipArchiveService archiveService,
            IStorageScannerService scannerService,
            DecryptionEngine decryptionEngine,
            int port = AppConstants.DefaultHttpPort,
            OperationHistoryService? historyService = null,
            LogFile? fileLog = null,
            AutostartService? autostart = null,
            Action? shutdownCallback = null)
        {
            _drmService = drmService ?? throw new ArgumentNullException(nameof(drmService));
            _archiveService = archiveService ?? throw new ArgumentNullException(nameof(archiveService));
            _scannerService = scannerService ?? throw new ArgumentNullException(nameof(scannerService));
            _decryptionEngine = decryptionEngine ?? throw new ArgumentNullException(nameof(decryptionEngine));
            _workflow = new ArchiveDecryptionWorkflow(_drmService, _archiveService, _scannerService, _decryptionEngine);
            _historyService = historyService ?? new OperationHistoryService();
            FileLog = fileLog;
            Autostart = autostart;
            _shutdownCallback = shutdownCallback;
            Port = port;
        }

        public void Start(bool logStartup = true)
        {
            lock (_lifecycleLock)
            {
                if (_isRunning) return;

                _stopping = false;
                _isRunning = true;
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
                CleanupOldTempFilesAndDirectories();

                try
                {
                    BindListenerLocked();
                }
                catch
                {
                    _isRunning = false;
                    throw;
                }

                if (logStartup)
                {
                    Log($"[HTTP Server] Listening on http://{LocalNetworkInfo.GetPrimaryIpAddress()}:{Port}");
                }

                _watchdogTimer?.Dispose();
                _watchdogTimer = new Timer(_ =>
                {
                    if (_stopping || !_isRunning) return;
                    var listener = _listener;
                    var task = _listenTask;
                    if (listener == null || !listener.IsListening || task == null || task.IsCompleted)
                    {
                        Relisten("HTTP listener or accept loop stopped");
                    }
                }, null, 30000, 30000);
            }
        }

        private void BindListenerLocked()
        {
            var oldListenCts = Interlocked.Exchange(ref _listenCts, new CancellationTokenSource());
            try { oldListenCts?.Cancel(); oldListenCts?.Dispose(); } catch { }

            string[] prefixCandidates = new[]
            {
                $"http://*:{Port}/",
                $"http://+:{Port}/",
                $"http://127.0.0.1:{Port}/"
            };

            Exception? lastEx = null;
            HttpListener? bound = null;
            foreach (var prefix in prefixCandidates)
            {
                HttpListener? listener = null;
                try
                {
                    listener = new HttpListener();
                    listener.Prefixes.Add(prefix);
                    if (prefix.Contains("127.0.0.1"))
                    {
                        listener.Prefixes.Add($"http://localhost:{Port}/");
                    }
                    listener.Start();
                    bound = listener;
                    listener = null;
                    break;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { listener?.Close(); } catch { }
                }
            }

            if (bound == null || !bound.IsListening)
            {
                throw lastEx ?? new InvalidOperationException($"Failed to bind HTTP server to port {Port}");
            }

            _listener = bound;
            var ct = _listenCts!.Token;
            var capturedListener = bound;
            _listenTask = Task.Run(() => ListenLoopAsync(capturedListener, ct));
        }

        private void Relisten(string reason)
        {
            if (!Monitor.TryEnter(_lifecycleLock)) return;
            try
            {
                if (_stopping || !_isRunning) return;
                Log($"[HTTP Watchdog] {reason} — rebinding port {Port}...");
                var old = _listener;
                _listener = null;
                var oldListenCts = Interlocked.Exchange(ref _listenCts, null);
                try { oldListenCts?.Cancel(); oldListenCts?.Dispose(); } catch { }
                try { old?.Stop(); old?.Close(); } catch { }

                for (int attempt = 0; attempt < 5 && !_stopping; attempt++)
                {
                    try
                    {
                        BindListenerLocked();
                        Log($"[HTTP Watchdog] Port {Port} rebound successfully");
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log($"[HTTP Watchdog] Rebind attempt {attempt + 1} failed: {ex.Message}");
                        Thread.Sleep(1500);
                    }
                }
            }
            finally
            {
                Monitor.Exit(_lifecycleLock);
            }
        }

        /// <summary>
        /// Asynchronously verifies the HTTP listener is alive without blocking thread pool threads.
        /// </summary>
        public async Task<bool> EnsureListeningAsync()
        {
            if (_stopping) return false;
            if (!_isRunning)
            {
                try
                {
                    Start();
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            var currentListener = _listener;
            var currentTask = _listenTask;
            if (currentListener == null || !currentListener.IsListening || currentTask == null || currentTask.IsCompleted)
            {
                Relisten("EnsureListening detected inactive listener");
                return _listener != null && _listener.IsListening;
            }

            try
            {
                using (var probe = new TcpClient())
                {
                    var connectTask = probe.ConnectAsync("127.0.0.1", Port);
                    var completed = await Task.WhenAny(connectTask, Task.Delay(1500)).ConfigureAwait(false);
                    if (completed == connectTask)
                    {
                        await connectTask.ConfigureAwait(false);
                        if (probe.Connected)
                        {
                            return true;
                        }
                    }
                    else
                    {
                        // Observe late socket faults after probe disposal so they never surface as UnobservedTaskException
                        _ = connectTask.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    }
                }
            }
            catch { }

            Relisten("Port did not respond to local TCP probe");
            return _listener != null && _listener.IsListening;
        }

        private static void CleanupOldTempFilesAndDirectories()
        {
            try
            {
                string tempRoot = Path.GetTempPath();
                if (!Directory.Exists(tempRoot)) return;

                var cutoff = DateTime.UtcNow.AddHours(-1);

                foreach (var dir in Directory.GetDirectories(tempRoot, "spm_*"))
                {
                    try
                    {
                        if (new DirectoryInfo(dir).LastWriteTimeUtc < cutoff)
                        {
                            Directory.Delete(dir, true);
                        }
                    }
                    catch { }
                }

                foreach (var file in Directory.GetFiles(tempRoot, "spm_*"))
                {
                    try
                    {
                        if (new FileInfo(file).LastWriteTimeUtc < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public void Stop()
        {
            lock (_lifecycleLock)
            {
                if (!_isRunning && _stopping) return;

                _stopping = true;
                _isRunning = false;
                try
                {
                    _watchdogTimer?.Dispose();
                    _watchdogTimer = null;
                    try { _listenCts?.Cancel(); } catch { }
                    try { _cts?.Cancel(); } catch { }
                    var old = _listener;
                    _listener = null;
                    old?.Stop();
                    old?.Close();
                }
                catch { }
            }

            Log("[HTTP Server] Stopped");
        }

        public void Log(string message)
        {
            string line = string.Format(CultureInfo.InvariantCulture, "[{0:HH:mm:ss}] {1}", DateTime.Now, message);
            long seq = Interlocked.Increment(ref _logSequence);
            _recentLogs.Enqueue((seq, line));
            while (_recentLogs.Count > MaxLogHistory)
            {
                _recentLogs.TryDequeue(out _);
            }
            FileLog?.Add(message);
            LogEmitted?.Invoke(line);

            var pm = ProgressLineRegex.Match(message);
            if (pm.Success && int.TryParse(pm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
            {
                EmitProgress(pct, pm.Groups[2].Value);
            }
        }

        public void EmitProgress(int percent, string message)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            ProgressEmitted?.Invoke(clamped, message ?? string.Empty);
        }

        private async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _isRunning && listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleRequestAsync(context));
                }
                catch (HttpListenerException) when (ct.IsCancellationRequested || !_isRunning || !listener.IsListening)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log($"[Server Error] {ex.Message}");
                    try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            string acceptEnc = request.Headers["Accept-Encoding"] ?? string.Empty;
            _requestAcceptsGzip.Value = acceptEnc.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0;

            // Baseline security headers on all responses
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["X-Frame-Options"] = "DENY";

            // DNS Rebinding protection: reject arbitrary external domain Host headers
            string? hostHeader = request.Headers["Host"];
            if (!StorageAccessPolicy.IsAllowedHostHeader(hostHeader))
            {
                await WriteTextResponseAsync(response, "Forbidden: untrusted Host header.", 403).ConfigureAwait(false);
                return;
            }

            string origin = (request.Headers["Origin"] ?? string.Empty).Trim();
            bool hasOrigin = !string.IsNullOrEmpty(origin);
            IPAddress? remoteIp = null;
            try { remoteIp = request.RemoteEndPoint?.Address; } catch { }
            bool originAllowed = !hasOrigin || StorageAccessPolicy.IsAllowedCorsOrigin(origin, remoteIp, hostHeader);

            if (hasOrigin && originAllowed)
            {
                response.Headers["Access-Control-Allow-Origin"] = origin;
                AppendVaryHeader(response, "Origin");
                response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS";
                response.Headers["Access-Control-Allow-Headers"] = "Content-Type, X-Requested-With";
                if (string.Equals(request.Headers["Access-Control-Request-Private-Network"], "true", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
                {
                    response.Headers["Access-Control-Allow-Private-Network"] = "true";
                }
            }

            if (request.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = originAllowed ? 200 : 403;
                response.Close();
                return;
            }

            string path = request.Url.AbsolutePath.TrimEnd('/');
            if (string.IsNullOrEmpty(path)) path = "/";

            if (hasOrigin && !originAllowed &&
                (request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
                 request.HttpMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase) ||
                 request.HttpMethod.Equals("PUT", StringComparison.OrdinalIgnoreCase) ||
                 OriginProtectedGetPaths.Contains(path)))
            {
                await WriteTextResponseAsync(response, "Forbidden: untrusted browser origin.", 403).ConfigureAwait(false);
                return;
            }

            try
            {
                switch (path)
                {
                    case "/":
                    case "/index.html":
                        await ServeWebUiAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/app.css":
                        await ServeStaticAssetAsync(request, response, "text/css; charset=utf-8",
                            WebUiContent.GetCssBytes, WebUiContent.GetCssETag, isHtml: false).ConfigureAwait(false);
                        break;

                    case "/app.js":
                        await ServeStaticAssetAsync(request, response, "application/javascript; charset=utf-8",
                            WebUiContent.GetJsBytes, WebUiContent.GetJsETag, isHtml: false).ConfigureAwait(false);
                        break;

                    case "/favicon.ico":
                        response.StatusCode = 204;
                        response.Close();
                        break;

                    case "/api/status":
                        await ServeStatusAsync(response).ConfigureAwait(false);
                        break;

                    case "/api/autostart":
                        await HandleAutostartAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/service/stop":
                        await HandleServiceStopAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/recovery/dismiss":
                        await HandleRecoveryDismissAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/metrics":
                        await ServeMetricsAsync(response).ConfigureAwait(false);
                        break;

                    case "/api/logs":
                        if (request.HttpMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
                        {
                            await HandleLogsClearAsync(response).ConfigureAwait(false);
                        }
                        else
                        {
                            await ServeLogsAsync(request, response).ConfigureAwait(false);
                        }
                        break;

                    case "/api/logs/previous":
                        await ServePreviousLogsAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/logs/export":
                        await ServeLogsExportAsync(response).ConfigureAwait(false);
                        break;

                    case "/api/logs/stream":
                        await ServeLogsStreamAsync(context).ConfigureAwait(false);
                        break;

                    case "/api/history":
                        if (request.HttpMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
                        {
                            await HandleHistoryClearAsync(response).ConfigureAwait(false);
                        }
                        else
                        {
                            await ServeHistoryAsync(response).ConfigureAwait(false);
                        }
                        break;

                    case "/api/storages":
                        await ServeStoragesAsync(response).ConfigureAwait(false);
                        break;

                    case "/api/scan":
                        await ServeScanAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/storage/download":
                        await HandleStorageDownloadAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/storage/dirs":
                        await HandleStorageDirsAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/storage/mkdir":
                        await HandleStorageMkdirAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/storage/upload":
                        await HandleStorageUploadAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/storage/delete":
                        await HandleStorageDeleteAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/decrypt-tv":
                        await HandleDecryptTvAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/decrypt/cancel":
                        await HandleDecryptCancelAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/remote-decrypt":
                        await HandleRemoteDecryptMultipartAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/tv-info":
                        await ServeTvInfoAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/tv-info/export":
                        await HandleExportTvInfoAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/telemetry/serial":
                        if (request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
                        {
                            await HandleSetSerialAsync(request, response).ConfigureAwait(false);
                        }
                        else
                        {
                            await ServeTvInfoAsync(request, response).ConfigureAwait(false);
                        }
                        break;

                    case "/api/health":
                        await ServeHealthAsync(response).ConfigureAwait(false);
                        break;

                    case "/api/inspect":
                        await HandleInspectAsync(request, response).ConfigureAwait(false);
                        break;

                    case "/api/qr":
                        await ServeQrAsync(request, response).ConfigureAwait(false);
                        break;

                    default:
                        await WriteTextResponseAsync(response, "Not Found", 404).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                if (IsClientDisconnectException(ex))
                {
                    return;
                }
                Log($"[Request Error] {request.HttpMethod} {path}: {ex.Message}");
                try
                {
                    await WriteTextResponseAsync(response, $"Internal Server Error: {ex.Message}", 500).ConfigureAwait(false);
                }
                catch { }
            }
        }

        internal static bool IsClientDisconnectException(Exception? ex)
        {
            while (ex != null)
            {
                if (ex is SocketException sockEx &&
                    (sockEx.SocketErrorCode == SocketError.ConnectionReset ||
                     sockEx.SocketErrorCode == SocketError.ConnectionAborted ||
                     sockEx.SocketErrorCode == SocketError.Shutdown))
                {
                    return true;
                }

                if (ex is HttpListenerException httpEx &&
                    (httpEx.ErrorCode == 64 || httpEx.ErrorCode == 995 || httpEx.ErrorCode == 1229))
                {
                    return true;
                }

                if (ex is IOException || ex is HttpListenerException || ex is SocketException)
                {
                    string msg = ex.Message ?? string.Empty;
                    if (msg.IndexOf("broken pipe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        msg.IndexOf("connection reset", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        msg.IndexOf("forcibly closed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        msg.IndexOf("network name is no longer available", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                ex = ex.InnerException;
            }
            return false;
        }

        private Task ServeWebUiAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            return ServeStaticAssetAsync(
                request,
                response,
                "text/html; charset=utf-8",
                gzip => gzip ? WebUiContent.GetGzipBytes() : WebUiContent.GetUtf8Bytes(),
                WebUiContent.GetETag,
                isHtml: true);
        }

        private async Task ServeStaticAssetAsync(
            HttpListenerRequest request,
            HttpListenerResponse response,
            string contentType,
            Func<bool, byte[]> getPayload,
            Func<bool, string> getETag,
            bool isHtml)
        {
            string? acceptEncoding = request.Headers["Accept-Encoding"];
            bool supportsGzip = !string.IsNullOrEmpty(acceptEncoding) &&
                                acceptEncoding.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0;

            string etag = getETag(supportsGzip);
            response.Headers["ETag"] = etag;
            response.Headers["Cache-Control"] = isHtml ? "no-cache" : "public, max-age=31536000, immutable";
            if (isHtml)
            {
                response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src 'self'; frame-ancestors 'none'";
            }
            AppendVaryHeader(response, "Accept-Encoding");

            string? ifNoneMatch = request.Headers["If-None-Match"];
            if (!string.IsNullOrEmpty(ifNoneMatch) && ifNoneMatch.IndexOf(etag, StringComparison.Ordinal) >= 0)
            {
                response.StatusCode = 304;
                response.Close();
                return;
            }

            byte[] payload = getPayload(supportsGzip);
            if (supportsGzip)
            {
                response.Headers["Content-Encoding"] = "gzip";
            }

            response.ContentType = contentType;
            response.ContentLength64 = payload.Length;
            await response.OutputStream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
            response.OutputStream.Close();
        }

        private static void AppendVaryHeader(HttpListenerResponse response, string token)
        {
            string? existing = response.Headers["Vary"];
            if (string.IsNullOrWhiteSpace(existing))
            {
                response.Headers["Vary"] = token;
                return;
            }
            if (existing!.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
            {
                response.Headers["Vary"] = existing + ", " + token;
            }
        }

        private async Task ServeQrAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            string? target = request.QueryString["url"];
            if (string.IsNullOrWhiteSpace(target))
            {
                string ip = LocalNetworkInfo.GetPrimaryIpAddress();
                target = $"http://{ip}:{Port}";
            }
            else
            {
                target = target!.Trim();
                if (target.Length > 512 ||
                    !Uri.TryCreate(target, UriKind.Absolute, out Uri? parsed) ||
                    (!parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                     !parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
                {
                    await WriteTextResponseAsync(response, "Invalid QR URL: must be an http(s) URL up to 512 characters.", 400).ConfigureAwait(false);
                    return;
                }
            }

            byte[]? png;
            lock (_qrCacheLock)
            {
                png = string.Equals(_lastQrUrl, target, StringComparison.Ordinal) ? _lastQrPng : null;
            }
            if (png == null)
            {
                using var qrGen = new QRCodeGenerator();
                using var qrData = qrGen.CreateQrCode(target, QRCodeGenerator.ECCLevel.M);
                using var qrCode = new PngByteQRCode(qrData);
                png = qrCode.GetGraphic(5);
                lock (_qrCacheLock)
                {
                    _lastQrUrl = target;
                    _lastQrPng = png;
                }
            }

            response.ContentType = "image/png";
            response.Headers["Cache-Control"] = "no-cache";
            response.ContentLength64 = png.Length;
            await response.OutputStream.WriteAsync(png, 0, png.Length).ConfigureAwait(false);
            response.OutputStream.Close();
        }

        private async Task ServeStatusAsync(HttpListenerResponse response)
        {
            bool autoEnabled = Autostart?.IsEnabled ?? true;

            string json = new JsonObjectBuilder()
                .Field("appName", AppConstants.AppName)
                .Field("version", AppConstants.AppVersion)
                .Field("buildTimeUtc", AppConstants.BuildTimeUtc)
                .Field("isRunning", _isRunning)
                .Field("port", Port)
                .Field("autostartEnabled", autoEnabled)
                .Field("previousRun", FileLog?.PreviousRun)
                .Field("previousLast", FileLog?.PreviousLast)
                .Field("recoveryDismissed", FileLog?.RecoveryDismissed ?? false)
                .ToString();
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleAutostartAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (Autostart == null)
            {
                await WriteJsonResponseAsync(response, "{\"enabled\":true}").ConfigureAwait(false);
                return;
            }

            if (request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                string body;
                try
                {
                    body = await ReadBoundedBodyAsync(request, 4096).ConfigureAwait(false);
                }
                catch (PayloadTooLargeException ex)
                {
                    await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 413).ConfigureAwait(false);
                    return;
                }

                string? q = request.QueryString["enabled"];
                bool targetState;
                if (!string.IsNullOrWhiteSpace(q))
                {
                    targetState = q!.Equals("true", StringComparison.OrdinalIgnoreCase) || q == "1";
                }
                else
                {
                    var match = AutostartEnabledRegex.Match(body);
                    if (match.Success)
                    {
                        targetState = match.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        string trimmedBody = body.Trim();
                        if (trimmedBody.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmedBody == "1")
                            targetState = true;
                        else if (trimmedBody.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmedBody == "0")
                            targetState = false;
                        else
                            targetState = !Autostart.IsEnabled;
                    }
                }

                Autostart.SetEnabled(targetState);
                Log($"[Autostart] User set boot autostart to {(targetState ? "ENABLED" : "DISABLED")}");
            }

            string json = new JsonObjectBuilder(64)
                .Field("enabled", Autostart.IsEnabled)
                .ToString();
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleServiceStopAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextResponseAsync(response, "Method Not Allowed", 405).ConfigureAwait(false);
                return;
            }

            Log("[Service] Stop requested by user — shutting down background service...");
            CancelActiveDecryption();
            await WriteJsonResponseAsync(response, "{\"stopping\":true}").ConfigureAwait(false);

            var cb = _shutdownCallback;
            if (cb != null)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    try { cb(); } catch { }
                });
            }
        }

        private async Task HandleRecoveryDismissAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextResponseAsync(response, "Method Not Allowed", 405).ConfigureAwait(false);
                return;
            }

            FileLog?.DismissRecovery();
            await WriteJsonResponseAsync(response, "{\"dismissed\":true}").ConfigureAwait(false);
        }

        private async Task ServeHistoryAsync(HttpListenerResponse response)
        {
            var records = _historyService.GetHistory(100);
            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < records.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var r = records[i];
                sb.Append(new JsonObjectBuilder(192)
                    .Field("id", r.Id)
                    .Field("timestamp", r.Timestamp)
                    .Field("packageName", r.PackageName)
                    .Field("targetFormat", r.TargetFormat)
                    .Field("durationMs", r.DurationMs)
                    .Field("success", r.Success)
                    .Field("errorMessage", r.ErrorMessage)
                    .Field("outputSize", r.OutputSize)
                    .ToString());
            }
            sb.Append(']');
            await WriteJsonResponseAsync(response, sb.ToString()).ConfigureAwait(false);
        }

        private async Task HandleHistoryClearAsync(HttpListenerResponse response)
        {
            _historyService.ClearHistory();
            await WriteJsonResponseAsync(response, "{\"success\":true}").ConfigureAwait(false);
        }

        private async Task ServeStoragesAsync(HttpListenerResponse response)
        {
            var storages = await _scannerService.GetAvailableStoragesAsync().ConfigureAwait(false);
            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < storages.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var s = storages[i];
                sb.Append(new JsonObjectBuilder(160)
                    .Field("displayName", s.DisplayName)
                    .Field("rootPath", s.RootPath)
                    .Field("deviceType", (int)s.DeviceType)
                    .Field("totalSizeBytes", s.TotalSizeBytes)
                    .Field("availableSizeBytes", s.AvailableSizeBytes)
                    .ToString());
            }
            sb.Append(']');
            await WriteJsonResponseAsync(response, sb.ToString()).ConfigureAwait(false);
        }

        private (CancellationTokenSource Scope, CancellationToken Token) BeginDecryptCancellationScope()
        {
            var baseToken = _cts?.Token ?? CancellationToken.None;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(baseToken);
            lock (_activeDecryptLock)
            {
                _activeDecryptCts = linked;
            }
            return (linked, linked.Token);
        }

        private void EndDecryptCancellationScope(CancellationTokenSource scope)
        {
            lock (_activeDecryptLock)
            {
                if (ReferenceEquals(_activeDecryptCts, scope))
                {
                    _activeDecryptCts = null;
                }
            }
            try { scope.Dispose(); } catch { }
        }

        private bool CancelActiveDecryption()
        {
            CancellationTokenSource? active;
            lock (_activeDecryptLock)
            {
                active = _activeDecryptCts;
            }
            if (active == null) return false;
            try
            {
                if (!active.IsCancellationRequested)
                {
                    active.Cancel();
                    return true;
                }
            }
            catch (ObjectDisposedException) { }
            return false;
        }

        private async Task ServeScanAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            string? rawPath = request.QueryString["path"];
            if (string.IsNullOrEmpty(rawPath))
            {
                await WriteTextResponseAsync(response, "Missing path query parameter", 400).ConfigureAwait(false);
                return;
            }

            string path = rawPath!.Trim();
            bool includeAll = request.QueryString["all"] == "1" ||
                              string.Equals(request.QueryString["all"], "true", StringComparison.OrdinalIgnoreCase);

            if (!StorageAccessPolicy.IsStoragePathAllowed(path))
            {
                await WriteTextResponseAsync(response, "Access denied: scan path is outside permitted storage domains.", 403).ConfigureAwait(false);
                return;
            }

            Log($"[API] Scanning path: {path}");
            if (!await TryAcquireHeavyOpAsync(response, jsonError: false).ConfigureAwait(false))
            {
                return;
            }

            ScanResult scan;
            var token = _cts?.Token ?? CancellationToken.None;
            try
            {
                scan = await _scannerService.ScanStorageAsync(path, null, token, includeAll).ConfigureAwait(false);
            }
            finally
            {
                _heavyOpLock.Release();
            }

            var pkgsSb = new StringBuilder("[");
            for (int i = 0; i < scan.Packages.Count; i++)
            {
                if (i > 0) pkgsSb.Append(',');
                var p = scan.Packages[i];
                string licJson = p.MatchedLicense != null
                    ? new JsonObjectBuilder(128)
                        .Field("fileName", p.MatchedLicense.FileName)
                        .Field("filePath", p.MatchedLicense.FilePath)
                        .ToString()
                    : "null";

                pkgsSb.Append(new JsonObjectBuilder(256)
                    .Field("fileName", p.FileName)
                    .Field("filePath", p.FilePath)
                    .Field("relativeDirectory", p.RelativeDirectory)
                    .Field("sizeBytes", p.SizeBytes)
                    .Field("isSelected", p.IsSelected)
                    .Field("isArchiveContainer", p.IsArchiveContainer)
                    .Field("status", (int)p.Status)
                    .RawField("matchedLicense", licJson)
                    .ToString());
            }
            pkgsSb.Append(']');

            var archSb = new StringBuilder("[");
            for (int i = 0; i < scan.Archives.Count; i++)
            {
                if (i > 0) archSb.Append(',');
                var a = scan.Archives[i];
                archSb.Append(new JsonObjectBuilder(160)
                    .Field("fileName", a.FileName)
                    .Field("filePath", a.FilePath)
                    .Field("sizeBytes", a.SizeBytes)
                    .Field("extension", a.Extension)
                    .ToString());
            }
            archSb.Append(']');

            var otherSb = new StringBuilder("[");
            for (int i = 0; i < scan.OtherFiles.Count; i++)
            {
                if (i > 0) otherSb.Append(',');
                var o = scan.OtherFiles[i];
                otherSb.Append(new JsonObjectBuilder(160)
                    .Field("fileName", o.FileName)
                    .Field("filePath", o.FilePath)
                    .Field("sizeBytes", o.SizeBytes)
                    .Field("extension", o.Extension)
                    .ToString());
            }
            otherSb.Append(']');

            string json = new JsonObjectBuilder(512)
                .Field("totalFilesScanned", scan.TotalFilesScanned)
                .Field("otherFilesTruncated", scan.OtherFilesTruncated)
                .RawField("packages", pkgsSb.ToString())
                .RawField("archives", archSb.ToString())
                .RawField("otherFiles", otherSb.ToString())
                .ToString();

            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task<bool> TryAcquireHeavyOpAsync(HttpListenerResponse response, bool jsonError)
        {
            if (_stopping)
            {
                await WriteBusyResponseAsync(response, "Server is shutting down.", jsonError).ConfigureAwait(false);
                return false;
            }

            var token = _cts?.Token ?? CancellationToken.None;
            try
            {
                if (await _heavyOpLock.WaitAsync(HeavyOpAcquireTimeoutMs, token).ConfigureAwait(false))
                {
                    return true;
                }

                await WriteBusyResponseAsync(response, "Server busy: another heavy operation is currently in progress. Please retry shortly.", jsonError).ConfigureAwait(false);
                return false;
            }
            catch (OperationCanceledException)
            {
                await WriteBusyResponseAsync(response, "Server is shutting down.", jsonError).ConfigureAwait(false);
                return false;
            }
            catch (ObjectDisposedException)
            {
                await WriteBusyResponseAsync(response, "Server is shutting down.", jsonError).ConfigureAwait(false);
                return false;
            }
        }

        private async Task<(bool Acquired, List<MultipartFile>? Files)> ParseMultipartBoundedAsync(
            HttpListenerRequest request,
            HttpListenerResponse response,
            string boundary,
            long maxBodyBytes,
            bool jsonError)
        {
            var token = _cts?.Token ?? CancellationToken.None;
            bool entered = false;
            try
            {
                entered = await _uploadConcurrencyLock.WaitAsync(10_000, token).ConfigureAwait(false);
                if (!entered)
                {
                    await WriteBusyResponseAsync(response, "Too many concurrent uploads in progress. Please retry shortly.", jsonError).ConfigureAwait(false);
                    return (false, null);
                }

                var parsed = MultipartParser.Parse(request.InputStream, boundary, maxBodyBytes);
                return (true, parsed);
            }
            catch (OperationCanceledException)
            {
                await WriteBusyResponseAsync(response, "Server is shutting down.", jsonError).ConfigureAwait(false);
                return (false, null);
            }
            finally
            {
                if (entered) _uploadConcurrencyLock.Release();
            }
        }

        private static Task WriteBusyResponseAsync(HttpListenerResponse response, string message, bool jsonError)
        {
            return jsonError
                ? WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", message).ToString(), 503)
                : WriteTextResponseAsync(response, message, 503);
        }

        private static async Task<string> ReadBoundedBodyAsync(HttpListenerRequest request, int maxBytes)
        {
            if (request.ContentLength64 > maxBytes)
            {
                throw new PayloadTooLargeException($"Request body exceeds maximum allowed size of {maxBytes} bytes.");
            }

            using var ms = new MemoryStream();
            byte[] buf = new byte[Math.Min(4096, Math.Max(256, maxBytes))];
            int total = 0;
            int read;
            while ((read = await request.InputStream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new PayloadTooLargeException($"Request body exceeds maximum allowed size of {maxBytes} bytes.");
                }
                ms.Write(buf, 0, read);
            }

            var encoding = request.ContentEncoding ?? Encoding.UTF8;
            return encoding.GetString(ms.ToArray());
        }

        private static async Task SendFileDownloadResponseAsync(HttpListenerResponse response, string filePath, string downloadName)
        {
            string safeName = StorageAccessPolicy.SanitizeDownloadFileName(downloadName);
            var fileInfo = new FileInfo(filePath);
            response.StatusCode = 200;
            response.ContentType = safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? "application/zip"
                : "application/octet-stream";
            response.Headers["Content-Disposition"] = $"attachment; filename=\"{safeName}\"";
            response.ContentLength64 = fileInfo.Length;

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            {
                await fs.CopyToAsync(response.OutputStream).ConfigureAwait(false);
            }
            response.OutputStream.Close();
        }

        private static async Task WriteJsonResponseAsync(HttpListenerResponse response, string json, int statusCode = 200)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";

            if (bytes.Length > 1024 && _requestAcceptsGzip.Value)
            {
                using var ms = new MemoryStream(bytes.Length / 2);
                using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                {
                    gz.Write(bytes, 0, bytes.Length);
                }
                bytes = ms.ToArray();
                response.Headers["Content-Encoding"] = "gzip";
                AppendVaryHeader(response, "Accept-Encoding");
            }

            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            response.OutputStream.Close();
        }

        private static async Task WriteTextResponseAsync(HttpListenerResponse response, string text, int statusCode = 200)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            response.StatusCode = statusCode;
            response.ContentType = "text/plain; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            response.OutputStream.Close();
        }

        public static string EscapeJson(string? s)
        {
            return JsonObjectBuilder.Escape(s);
        }

        public void Dispose()
        {
            Stop();
            _listenCts?.Dispose();
            _cts?.Dispose();
        }
    }
}

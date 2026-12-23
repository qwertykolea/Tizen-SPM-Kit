using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Engine;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Server;
using decrypt_spm.Core.Services;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class FakeScannerService : IStorageScannerService
    {
        public Task<IReadOnlyList<DiscoveredStorage>> GetAvailableStoragesAsync()
        {
            var list = new List<DiscoveredStorage>
            {
                new DiscoveredStorage
                {
                    DisplayName = "USB Drive 1",
                    RootPath = "/mnt/media_rw/usb1",
                    DeviceType = StorageDeviceType.UsbExternal,
                    TotalSizeBytes = 1000000000,
                    AvailableSizeBytes = 500000000
                }
            };
            return Task.FromResult<IReadOnlyList<DiscoveredStorage>>(list);
        }

        public Task<ScanResult> ScanStorageAsync(string rootPath, IProgress<string>? progress = null, CancellationToken ct = default, bool includeAllFiles = false)
        {
            var result = new ScanResult
            {
                TotalFilesScanned = includeAllFiles ? 2 : 1,
                Packages = new List<SpmPackage>
                {
                    new SpmPackage(Path.Combine(rootPath, "app.spm"), 1024)
                    {
                        Status = PackageStatus.Pending
                    }
                }
            };
            if (includeAllFiles)
            {
                result.OtherFiles.Add(new DiscoveredFile
                {
                    FileName = "widget.license",
                    FilePath = Path.Combine(rootPath, "widget.license"),
                    SizeBytes = 256,
                    Extension = ".license"
                });
            }
            return Task.FromResult(result);
        }
    }

    [Collection("StoragePolicy")]
    public class TvHttpServerTests : IDisposable
    {
        private readonly string _tempHistoryPath;
        private readonly string _tempAutostartDir;
        private readonly MockDrmService _drmService;
        private readonly ZipArchiveService _archiveService;
        private readonly FakeScannerService _scannerService;
        private readonly DecryptionEngine _engine;
        private readonly AutostartService _autostart;
        private readonly TvHttpServer _server;
        private readonly int _testPort;
        private readonly HttpClient _client;

        private static int GetAvailablePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static OperationHistoryService CreateIsolatedHistory(out string path)
        {
            path = Path.Combine(Path.GetTempPath(), "spm_test_hist_" + Guid.NewGuid().ToString("N") + ".json");
            return new OperationHistoryService(path);
        }

        public TvHttpServerTests()
        {
            StorageAccessPolicy.EnforceLinuxUsbRootsOverride = false;
            _testPort = GetAvailablePort();
            _drmService = new MockDrmService();
            _archiveService = new ZipArchiveService();
            _scannerService = new FakeScannerService();
            _engine = new DecryptionEngine(_drmService, _archiveService);
            var history = CreateIsolatedHistory(out _tempHistoryPath);
            _tempAutostartDir = Path.Combine(Path.GetTempPath(), "spm_test_as_" + Guid.NewGuid().ToString("N"));
            _autostart = new AutostartService(_tempAutostartDir);

            _server = new TvHttpServer(
                _drmService,
                _archiveService,
                _scannerService,
                _engine,
                _testPort,
                history,
                autostart: _autostart);

            _server.Start();
            _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_testPort}") };
        }

        public void Dispose()
        {
            StorageAccessPolicy.EnforceLinuxUsbRootsOverride = null;
            _client.Dispose();
            _server.Dispose();
            try { if (File.Exists(_tempHistoryPath)) File.Delete(_tempHistoryPath); } catch { }
            try { if (Directory.Exists(_tempAutostartDir)) Directory.Delete(_tempAutostartDir, true); } catch { }
        }

        [Fact]
        public async Task GetStatus_ReturnsSuccessAndAppName()
        {
            var res = await _client.GetAsync("/api/status");
            Assert.True(res.IsSuccessStatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("Tizen SPM Kit", json);
            Assert.Contains(AppConstants.AppVersion, json);
        }

        [Fact]
        public async Task GetLogsExport_ReturnsLogAttachment()
        {
            var res = await _client.GetAsync("/api/logs/export");
            Assert.True(res.IsSuccessStatusCode);
            Assert.Equal("text/plain", res.Content.Headers.ContentType?.MediaType);
            Assert.StartsWith("attachment; filename=\"tizen-spm-kit-logs_", res.Content.Headers.ContentDisposition?.ToString());

            // DELETE /api/logs clears in-memory log buffer so reload stays clean
            var delRes = await _client.DeleteAsync("/api/logs");
            Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
            string after = await _client.GetStringAsync("/api/logs");
            Assert.Equal("[]", after);
        }

        [Fact]
        public async Task RemovedLegacyRoutes_Return404NotFound()
        {
            string[] removed = new[]
            {
                "/api/ping",
                "/api/debug-sysfs?path=/proc/meminfo",
                "/api/history/clear",
                "/api/remote-decrypt-archive",
                "/api/apps/export?id=test"
            };
            foreach (var route in removed)
            {
                var res = await _client.GetAsync(route);
                Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            }
        }

        [Fact]
        public async Task GetRoot_ReturnsWebUiHtmlAndSecurityHeaders()
        {
            var res = await _client.GetAsync("/");
            Assert.True(res.IsSuccessStatusCode);
            Assert.True(res.Headers.Contains("X-Content-Type-Options"));
            Assert.True(res.Headers.Contains("X-Frame-Options"));
            Assert.True(res.Headers.Contains("Content-Security-Policy"));
            string html = await res.Content.ReadAsStringAsync();
            Assert.Contains("Tizen SPM Kit", html);
            Assert.Contains("<!DOCTYPE html>", html);
        }

        [Fact]
        public async Task GetStorages_ReturnsDiscoveredStoragesJson()
        {
            var res = await _client.GetAsync("/api/storages");
            Assert.True(res.IsSuccessStatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("USB Drive 1", json);
        }

        [Fact]
        public async Task PostRemoteDecrypt_SpmAndLicense_DefaultZipFormat_ReturnsZip()
        {
            byte[] decryptedBytes = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x99, 0x88 };
            _drmService.OnDecryptSpm = (h, f) => (0, decryptedBytes);

            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(new byte[] { 1, 2, 3 }), "spmFile", "test_app.spm");
            form.Add(new ByteArrayContent(new byte[] { 4, 5, 6 }), "licenseFile", "test_app.license");

            var res = await _client.PostAsync("/api/remote-decrypt", form);

            Assert.True(res.IsSuccessStatusCode);
            Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
            Assert.Contains("test_app_", res.Content.Headers.ContentDisposition?.FileName);
            Assert.EndsWith(".zip", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
            byte[] result = await res.Content.ReadAsByteArrayAsync();
            Assert.True(_archiveService.IsZipArchive(result), "Even a single decrypted .spm must be packed inside a ZIP archive.");
            using var ms = new MemoryStream(result);
            var entries = _archiveService.InspectArchive(ms);
            Assert.Contains(entries, e => e.Name == "test_app.wgt" || e.Name == "test_app");
        }

        [Fact]
        public async Task PostRemoteDecrypt_WgtFormatRequested_ReturnsWgt()
        {
            byte[] decryptedBytes = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x11, 0x22 };
            _drmService.OnDecryptSpm = (h, f) => (0, decryptedBytes);

            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(new byte[] { 1, 2, 3 }), "packageFile", "emby.spm");
            form.Add(new ByteArrayContent(new byte[] { 0xAA, 0xBB }), "licenseFile", "widget.license");

            var res = await _client.PostAsync("/api/remote-decrypt?format=wgt", form);

            Assert.True(res.IsSuccessStatusCode);
            Assert.Contains("emby_", res.Content.Headers.ContentDisposition?.FileName);
            Assert.EndsWith(".wgt", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
            byte[] result = await res.Content.ReadAsByteArrayAsync();
            Assert.True(_archiveService.IsZipArchive(result), "Even a single decrypted .spm must be packed inside a WGT archive.");
            using var ms = new MemoryStream(result);
            var entries = _archiveService.InspectArchive(ms);
            Assert.Contains(entries, e => e.Name == "emby.wgt" || e.Name == "emby");
        }

        [Fact]
        public async Task PostRemoteDecrypt_WithFormFieldWithoutFileName_DoesNotThrowAccessDenied()
        {
            byte[] decryptedBytes = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0xAA, 0xBB };
            _drmService.OnDecryptSpm = (h, f) => (0, decryptedBytes);

            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("zip"), "format");
            form.Add(new ByteArrayContent(new byte[] { 1, 2, 3 }), "packageFile", "emby.spm");
            form.Add(new ByteArrayContent(new byte[] { 0xAA, 0xBB }), "licenseFile", "widget.license");

            var res = await _client.PostAsync("/api/remote-decrypt", form);

            Assert.True(res.IsSuccessStatusCode);
            Assert.Contains("emby_", res.Content.Headers.ContentDisposition?.FileName);
            Assert.EndsWith(".zip", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        }

        [Fact]
        public async Task GetTvInfo_ReturnsRichSystemInformationAndCompactSummary()
        {
            var res = await _client.GetAsync("/api/tv-info");
            Assert.True(res.IsSuccessStatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("modelName", json);
            Assert.Contains("exactModelName", json);
            Assert.Contains("deviceFriendlyName", json);
            Assert.Contains("displayDiagonal", json);
            Assert.Contains("displayResolution", json);
            Assert.Contains("countryCode", json);
            Assert.Contains("installedAppDetails", json);
            Assert.DoesNotContain("\"installedApps\":", json);
            Assert.DoesNotContain("\"deviceDuid\":", json);
            Assert.DoesNotContain("\"buildId\":", json);
            Assert.DoesNotContain("\"openFileDescriptors\":", json);
            Assert.Contains("platformVersion", json);
            Assert.Contains("cpuHardware", json);
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux))
                Assert.Contains("\"drmStatus\":", json);
            else
                Assert.Contains("\"drmStatus\":\"Mock / Desktop\"", json);
            Assert.Contains("storageDrives", json);
            Assert.Contains("networkInterfaces", json);
            Assert.Contains("totalRamMb", json);
            Assert.Contains("loadAverages", json);

            var sumRes = await _client.GetAsync("/api/tv-info?summary=1");
            Assert.Equal(HttpStatusCode.OK, sumRes.StatusCode);
            string sumJson = await sumRes.Content.ReadAsStringAsync();
            Assert.Contains("platformVersion", sumJson);
            Assert.Contains("activeIps", sumJson);
            Assert.DoesNotContain("installedAppDetails", sumJson);
            Assert.True(sumJson.Length < json.Length);
        }

        [Fact]
        public async Task History_GetAndDeleteWorkProperly()
        {
            var getRes = await _client.GetAsync("/api/history");
            Assert.True(getRes.IsSuccessStatusCode);
            string json = await getRes.Content.ReadAsStringAsync();
            Assert.StartsWith("[", json.Trim());
            Assert.EndsWith("]", json.Trim());

            var delRes = await _client.DeleteAsync("/api/history");
            Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
            Assert.Contains("success", await delRes.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task GetLogsStream_ReturnsEventStreamAndDeliversInitialFrame()
        {
            _server.Log("[Test] SSE hello frame");
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/logs/stream");
            using var cts = new CancellationTokenSource(3000);
            using var res = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);

            using var stream = await res.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? firstLine = await reader.ReadLineAsync();
            Assert.NotNull(firstLine);
            Assert.StartsWith("data:", firstLine);
        }

        [Fact]
        public async Task Scan_SystemDirectoryPath_ReturnsForbiddenOrHandled()
        {
            var res = await _client.GetAsync("/api/scan?path=/etc");
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.False(StorageAccessPolicy.IsStoragePathAllowed(@"\\evil-server\share"));
        }

        [Fact]
        public async Task PostAutostart_UpdatesEnabledState()
        {
            Assert.True(_autostart.IsEnabled);

            var res = await _client.PostAsync("/api/autostart", new StringContent("{\"enabled\":false}", Encoding.UTF8, "application/json"));
            Assert.True(res.IsSuccessStatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("\"enabled\":false", json);
            Assert.False(_autostart.IsEnabled);
        }

        [Fact]
        public async Task PostDecryptCancel_ReturnsJsonAndRejectsGet()
        {
            var getRes = await _client.GetAsync("/api/decrypt/cancel");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, getRes.StatusCode);

            var postRes = await _client.PostAsync("/api/decrypt/cancel", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
            string json = await postRes.Content.ReadAsStringAsync();
            Assert.Contains("\"cancelled\":true", json);
        }

        [Fact]
        public async Task PostServiceStop_EnforcesMethodOriginAndInvokesShutdownCallback()
        {
            var shutdownTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int port = GetAvailablePort();
            using var stopServer = new TvHttpServer(
                _drmService,
                _archiveService,
                _scannerService,
                _engine,
                port,
                CreateIsolatedHistory(out string histPath),
                autostart: _autostart,
                shutdownCallback: () => shutdownTcs.TrySetResult(true));

            try
            {
                stopServer.Start();
                using var stopClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

                var getRes = await stopClient.GetAsync("/api/service/stop");
                Assert.Equal(HttpStatusCode.MethodNotAllowed, getRes.StatusCode);
                Assert.False(shutdownTcs.Task.IsCompleted);

                var badOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/service/stop")
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
                badOriginReq.Headers.Add("Origin", "https://evil.example");
                var badOriginRes = await stopClient.SendAsync(badOriginReq);
                Assert.Equal(HttpStatusCode.Forbidden, badOriginRes.StatusCode);
                Assert.False(shutdownTcs.Task.IsCompleted);

                var postRes = await stopClient.PostAsync("/api/service/stop", new StringContent("{}", Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
                string json = await postRes.Content.ReadAsStringAsync();
                Assert.Contains("\"stopping\":true", json);

                var completed = await Task.WhenAny(shutdownTcs.Task, Task.Delay(3000));
                Assert.Same(shutdownTcs.Task, completed);
                Assert.True(await shutdownTcs.Task);
            }
            finally
            {
                try { if (File.Exists(histPath)) File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task PostRecoveryDismiss_EnforcesMethodOriginAndPersistsInStatus()
        {
            string logDir = Path.Combine(Path.GetTempPath(), "spm_test_recdim_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(logDir);
            int port = GetAvailablePort();

            using (var log = new LogFile(logDir))
            using (var server = new TvHttpServer(
                _drmService,
                _archiveService,
                _scannerService,
                _engine,
                port,
                CreateIsolatedHistory(out string histPath),
                fileLog: log,
                autostart: _autostart))
            {
                try
                {
                    server.Start();
                    using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

                    string statusBefore = await client.GetStringAsync("/api/status");
                    Assert.Contains("\"recoveryDismissed\":false", statusBefore);

                    var getRes = await client.GetAsync("/api/recovery/dismiss");
                    Assert.Equal(HttpStatusCode.MethodNotAllowed, getRes.StatusCode);

                    var badOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/recovery/dismiss")
                    {
                        Content = new StringContent("{}", Encoding.UTF8, "application/json")
                    };
                    badOriginReq.Headers.Add("Origin", "https://evil.example");
                    var badOriginRes = await client.SendAsync(badOriginReq);
                    Assert.Equal(HttpStatusCode.Forbidden, badOriginRes.StatusCode);
                    Assert.False(log.RecoveryDismissed);

                    var postRes = await client.PostAsync("/api/recovery/dismiss", new StringContent("{}", Encoding.UTF8, "application/json"));
                    Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
                    string dismissJson = await postRes.Content.ReadAsStringAsync();
                    Assert.Contains("\"dismissed\":true", dismissJson);
                    Assert.True(log.RecoveryDismissed);

                    string statusAfter = await client.GetStringAsync("/api/status");
                    Assert.Contains("\"recoveryDismissed\":true", statusAfter);
                }
                finally
                {
                    try { if (File.Exists(histPath)) File.Delete(histPath); } catch { }
                    try { Directory.Delete(logDir, true); } catch { }
                }
            }
        }

        [Fact]
        public async Task ScanWithAllFlag_IncludesOtherFiles()
        {
            var res = await _client.GetAsync("/api/scan?path=/mnt/media_rw/usb1&all=1");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("\"otherFiles\"", json);
            Assert.Contains("widget.license", json);
            Assert.Contains("\"otherFilesTruncated\":false", json);
        }

        [Fact]
        public async Task StorageAccessPolicy_ValidatesUsbWriteDirsFolderNamesAndUploadPaths()
        {
            Assert.True(StorageAccessPolicy.IsStorageWriteDirAllowed("/opt/media/USBDriveA1", enforceLinuxUsbRoots: true));
            Assert.True(StorageAccessPolicy.IsStorageWriteDirAllowed("/opt/media/USBDriveA1/tizen/userwidget", enforceLinuxUsbRoots: true));
            Assert.False(StorageAccessPolicy.IsStorageWriteDirAllowed("/opt/media", enforceLinuxUsbRoots: true));
            Assert.False(StorageAccessPolicy.IsStorageWriteDirAllowed("/opt/usr/home/owner/content", enforceLinuxUsbRoots: true));

            Assert.Equal("My Folder 1", StorageAccessPolicy.ValidateNewFolderName("  My Folder 1.. "));
            Assert.Null(StorageAccessPolicy.ValidateNewFolderName(".."));
            Assert.Null(StorageAccessPolicy.ValidateNewFolderName("bad/name"));
            Assert.Null(StorageAccessPolicy.ValidateNewFolderName("bad:name"));

            string baseDir = Path.Combine(Path.GetTempPath(), "spm_up_path_" + Guid.NewGuid().ToString("N"));
            string? resolved = StorageAccessPolicy.ResolveSafeUploadTargetPath(baseDir, "sub/dir/test*.txt", out string? err);
            Assert.Null(err);
            Assert.NotNull(resolved);
            Assert.StartsWith(Path.GetFullPath(baseDir) + Path.DirectorySeparatorChar, resolved!, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("test_.txt", resolved!, StringComparison.OrdinalIgnoreCase);

            Assert.Null(StorageAccessPolicy.ResolveSafeUploadTargetPath(baseDir, "../escape.txt", out string? errTraversal));
            Assert.NotNull(errTraversal);
        }

        [Fact]
        public async Task StorageDirsMkdirAndUpload_WorkAndEnforceSecurityBoundaries()
        {
            string usbRoot = Path.Combine(Path.GetTempPath(), "spm_usb_mgr_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(usbRoot);
            Directory.CreateDirectory(Path.Combine(usbRoot, "existing"));
            try
            {
                // 1. Directory listing + security
                var badMethodDirs = await _client.PostAsync("/api/storage/dirs?path=" + Uri.EscapeDataString(usbRoot), new StringContent("{}"));
                Assert.Equal(HttpStatusCode.MethodNotAllowed, badMethodDirs.StatusCode);

                var badOriginDirs = new HttpRequestMessage(HttpMethod.Get, "/api/storage/dirs?path=" + Uri.EscapeDataString(usbRoot));
                badOriginDirs.Headers.Add("Origin", "https://evil.example");
                Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(badOriginDirs)).StatusCode);

                var dirsRes = await _client.GetAsync("/api/storage/dirs?path=" + Uri.EscapeDataString(usbRoot) + "&root=" + Uri.EscapeDataString(usbRoot));
                Assert.Equal(HttpStatusCode.OK, dirsRes.StatusCode);
                string dirsJson = await dirsRes.Content.ReadAsStringAsync();
                Assert.Contains("\"existing\"", dirsJson);

                // 2. Mkdir
                var mkdirRes = await _client.PostAsync("/api/storage/mkdir", new StringContent(
                    "{\"parentPath\":" + "\"" + TvHttpServer.EscapeJson(usbRoot) + "\",\"name\":\"widgets\"}",
                    Encoding.UTF8,
                    "application/json"));
                Assert.Equal(HttpStatusCode.OK, mkdirRes.StatusCode);
                string widgetsDir = Path.Combine(usbRoot, "widgets");
                Assert.True(Directory.Exists(widgetsDir));

                // 3. Multipart upload with folder structure & overwrite=0 conflict resolution
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using var mp = new MultipartFormDataContent();
                    mp.Add(new StringContent("[\"app/widget.license\"]", Encoding.UTF8), "paths");
                    var bytes = Encoding.UTF8.GetBytes(attempt == 0 ? "LIC_V1" : "LIC_V2");
                    var fc = new ByteArrayContent(bytes);
                    mp.Add(fc, "file", "widget.license");

                    var upRes = await _client.PostAsync(
                        "/api/storage/upload?path=" + Uri.EscapeDataString(widgetsDir) + "&overwrite=0",
                        mp);
                    Assert.Equal(HttpStatusCode.OK, upRes.StatusCode);
                }

                Assert.Equal("LIC_V1", File.ReadAllText(Path.Combine(widgetsDir, "app", "widget.license")));
                Assert.Equal("LIC_V2", File.ReadAllText(Path.Combine(widgetsDir, "app", "widget (1).license")));

                // 4. Real StorageScannerService with includeAllFiles=true finds the uploaded .license
                var realScanner = new StorageScannerService();
                var scanAll = await realScanner.ScanStorageAsync(usbRoot, includeAllFiles: true);
                Assert.Contains(scanAll.OtherFiles, f => f.FileName == "widget.license");
                Assert.Contains(scanAll.OtherFiles, f => f.FileName == "widget (1).license");
            }
            finally
            {
                try { Directory.Delete(usbRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task StorageDownloadAndDelete_WorkAndEnforceSecurityBoundaries()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_usbops_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string sampleFile = Path.Combine(tempRoot, "sample_decrypted.zip");
            File.WriteAllText(sampleFile, "TEST_PAYLOAD_12345");

            try
            {
                // Untrusted origin on download -> 403
                var badOriginDl = new HttpRequestMessage(HttpMethod.Get, $"/api/storage/download?path={Uri.EscapeDataString(sampleFile)}");
                badOriginDl.Headers.Add("Origin", "https://evil.example.com");
                var badOriginRes = await _client.SendAsync(badOriginDl);
                Assert.Equal(HttpStatusCode.Forbidden, badOriginRes.StatusCode);

                // Valid download -> 200 with attachment
                var dlRes = await _client.GetAsync($"/api/storage/download?path={Uri.EscapeDataString(sampleFile)}");
                Assert.Equal(HttpStatusCode.OK, dlRes.StatusCode);
                Assert.Equal("TEST_PAYLOAD_12345", await dlRes.Content.ReadAsStringAsync());
                Assert.Contains("sample_decrypted.zip", dlRes.Content.Headers.ContentDisposition?.ToString() ?? string.Empty);

                // Directory cannot be deleted -> 403
                var dirDelRes = await _client.PostAsync("/api/storage/delete", new StringContent($"{{\"path\":\"{TvHttpServer.EscapeJson(tempRoot)}\"}}", Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.Forbidden, dirDelRes.StatusCode);

                // Linux USB boundary policy verification
                Assert.True(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/media/USBDriveA1/emby.zip", enforceLinuxUsbRoots: true));
                Assert.True(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/media/USBDriveB1/sub/file.tmg", enforceLinuxUsbRoots: true));
                Assert.False(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/media/USBDriveA1", enforceLinuxUsbRoots: true));
                Assert.False(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/media", enforceLinuxUsbRoots: true));
                Assert.False(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/usr/apps/tizenspmkt/bin/app.dll", enforceLinuxUsbRoots: true));
                Assert.False(StorageAccessPolicy.IsStorageDeletePathAllowed("/mnt/drm/key.bin", enforceLinuxUsbRoots: true));
                Assert.False(StorageAccessPolicy.IsStorageDeletePathAllowed("/opt/media/USBDriveA1/../../etc/passwd", enforceLinuxUsbRoots: true));

                // Disk space check sanity
                var (okSpace, _) = StorageAccessPolicy.CheckFreeDiskSpace(tempRoot, 1024, "test");
                Assert.True(okSpace);
                var (tooHuge, errMsg) = StorageAccessPolicy.CheckFreeDiskSpace(tempRoot, long.MaxValue / 2, "test");
                Assert.False(tooHuge);
                Assert.Contains("Insufficient free space", errMsg ?? string.Empty);

                // Valid file delete -> 200 and file removed
                var delRes = await _client.PostAsync("/api/storage/delete", new StringContent($"{{\"path\":\"{TvHttpServer.EscapeJson(sampleFile)}\"}}", Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
                Assert.False(File.Exists(sampleFile));
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task PostDecryptTv_ContainerArchiveWithEmbeddedLicense_DecryptsAndOutputsZipOrWgt()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_tmg_" + Guid.NewGuid().ToString("N"));
            string innerDir = Path.Combine(tempRoot, "inner");
            string storageDir = Path.Combine(tempRoot, "usb");
            Directory.CreateDirectory(innerDir);
            Directory.CreateDirectory(storageDir);

            int port = GetAvailablePort();
            var drm = new MockDrmService();
            var archive = new ZipArchiveService();
            var scanner = new StorageScannerService();
            var engine = new DecryptionEngine(drm, archive);
            var history = CreateIsolatedHistory(out string histPath);
            using var server = new TvHttpServer(drm, archive, scanner, engine, port, history);
            server.Start();

            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            try
            {
                File.WriteAllText(Path.Combine(innerDir, "index.html.spm"), "ENCRYPTED_MOCK_PAYLOAD");
                File.WriteAllText(Path.Combine(innerDir, "widget.license"), "MOCK_LICENSE");
                string tmgPath = Path.Combine(storageDir, "sample.tmg");
                archive.CreateArchiveFromDirectory(innerDir, tmgPath);

                string jsonBody = $"{{\"paths\":[\"{tmgPath.Replace("\\", "\\\\")}\"]}}";
                var res = await client.PostAsync("/api/decrypt-tv", new StringContent(jsonBody, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);

                string json = await res.Content.ReadAsStringAsync();
                Assert.Contains("\"success\":true", json);
                Assert.Contains("\"decryptedCount\":1", json);

                string expectedOut = Directory.GetFiles(storageDir, "sample_*.zip").FirstOrDefault() ?? string.Empty;
                Assert.True(File.Exists(expectedOut), "Expected timestamped decrypted .zip output next to container archive by default.");
                var entries = archive.InspectArchive(expectedOut);
                Assert.DoesNotContain(entries, e => e.Name.EndsWith(".license", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".spm", StringComparison.OrdinalIgnoreCase));

                string jsonWgtBody = $"{{\"paths\":[\"{tmgPath.Replace("\\", "\\\\")}\"],\"format\":\"wgt\"}}";
                var resWgt = await client.PostAsync("/api/decrypt-tv", new StringContent(jsonWgtBody, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, resWgt.StatusCode);
                string expectedWgt = Directory.GetFiles(storageDir, "sample_*.wgt").FirstOrDefault() ?? string.Empty;
                Assert.True(File.Exists(expectedWgt), "Expected timestamped decrypted .wgt output when format=wgt is specified.");
            }
            finally
            {
                server.Stop();
                try { Directory.Delete(tempRoot, true); } catch { }
                try { File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task PostDecryptTv_SingleSpmWithExternalLicense_PacksIntoArchiveWithOriginalName()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_spm_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            int port = GetAvailablePort();
            var drm = new MockDrmService();
            var archive = new ZipArchiveService();
            var scanner = new StorageScannerService();
            var engine = new DecryptionEngine(drm, archive);
            var history = CreateIsolatedHistory(out string histPath);
            using var server = new TvHttpServer(drm, archive, scanner, engine, port, history);
            server.Start();

            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            try
            {
                string spmPath = Path.Combine(tempRoot, "index.html.spm");
                File.WriteAllText(spmPath, "ENCRYPTED_MOCK_PAYLOAD");
                File.WriteAllText(Path.Combine(tempRoot, "widget.license"), "MOCK_LICENSE");

                string jsonBody = $"{{\"paths\":[\"{spmPath.Replace("\\", "\\\\")}\"]}}";
                var res = await client.PostAsync("/api/decrypt-tv", new StringContent(jsonBody, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);

                string json = await res.Content.ReadAsStringAsync();
                Assert.Contains("\"success\":true", json);
                Assert.Contains("\"decryptedCount\":1", json);

                string outZip = Directory.GetFiles(tempRoot, "index.html_*.zip").FirstOrDefault() ?? string.Empty;
                Assert.True(File.Exists(outZip), "Single .spm decryption on TV must be packed in a timestamped archive.");
                var entries = archive.InspectArchive(outZip);
                Assert.Contains(entries, e => e.Name == "index.html");
            }
            finally
            {
                server.Stop();
                try { Directory.Delete(tempRoot, true); } catch { }
                try { File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task PostDecryptTv_MultipleSpmBatch_PacksIntoSingleDecryptedArchive()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_tvbatch_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            int port = GetAvailablePort();
            var drm = new MockDrmService();
            var archive = new ZipArchiveService();
            var scanner = new StorageScannerService();
            var engine = new DecryptionEngine(drm, archive);
            var history = CreateIsolatedHistory(out string histPath);
            using var server = new TvHttpServer(drm, archive, scanner, engine, port, history);
            server.Start();

            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            try
            {
                string spm1 = Path.Combine(tempRoot, "index.html.spm");
                string spm2 = Path.Combine(tempRoot, "app.js.spm");
                File.WriteAllText(spm1, "ENCRYPTED_1");
                File.WriteAllText(spm2, "ENCRYPTED_2");
                File.WriteAllText(Path.Combine(tempRoot, "widget.license"), "MOCK_LICENSE");

                string jsonBody = $"{{\"paths\":[\"{spm1.Replace("\\", "\\\\")}\",\"{spm2.Replace("\\", "\\\\")}\"],\"format\":\"zip\"}}";
                var res = await client.PostAsync("/api/decrypt-tv", new StringContent(jsonBody, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);

                string json = await res.Content.ReadAsStringAsync();
                Assert.Contains("\"success\":true", json);
                Assert.Contains("\"decryptedCount\":2", json);

                string outZip = Directory.GetFiles(tempRoot, "decrypted_*.zip").FirstOrDefault() ?? string.Empty;
                Assert.True(File.Exists(outZip), "Batch .spm decryption on TV must output one combined decrypted archive.");
                var entries = archive.InspectArchive(outZip);
                Assert.Contains(entries, e => e.Name == "index.html");
                Assert.Contains(entries, e => e.Name == "app.js");
            }
            finally
            {
                server.Stop();
                try { Directory.Delete(tempRoot, true); } catch { }
                try { File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task PostRemoteDecrypt_MultipleSpmAndLicenses_ReturnsOneZipWithOriginalNames()
        {
            int port = GetAvailablePort();
            var drm = new MockDrmService();
            var archive = new ZipArchiveService();
            var scanner = new StorageScannerService();
            var engine = new DecryptionEngine(drm, archive);
            var history = CreateIsolatedHistory(out string histPath);
            using var server = new TvHttpServer(drm, archive, scanner, engine, port, history);
            server.Start();

            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            try
            {
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("PAYLOAD_1")), "files", "index.html.spm");
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("PAYLOAD_2")), "files", "main.js.spm");
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("LIC_1")), "files", "index.html.license");
                form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("LIC_2")), "files", "widget.license");

                var res = await client.PostAsync("/api/remote-decrypt?format=zip", form);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);

                byte[] zipBytes = await res.Content.ReadAsByteArrayAsync();
                Assert.True(archive.IsZipArchive(zipBytes), "Remote decrypt response must be a valid ZIP archive.");
                using var ms = new MemoryStream(zipBytes);
                var entries = archive.InspectArchive(ms);
                Assert.Contains(entries, e => e.Name == "index.html");
                Assert.Contains(entries, e => e.Name == "main.js");
                Assert.DoesNotContain(entries, e => e.Name.EndsWith(".license", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".spm", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                server.Stop();
                try { File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task PostRemoteDecrypt_NestedContainerArchive_UnpacksAndDecryptsAllInnerFiles()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_nested_" + Guid.NewGuid().ToString("N"));
            string innerAppDir = Path.Combine(tempRoot, "inner_app");
            string outerWrapDir = Path.Combine(tempRoot, "outer_wrap", "userwidget");
            Directory.CreateDirectory(innerAppDir);
            Directory.CreateDirectory(outerWrapDir);

            int port = GetAvailablePort();
            var drm = new MockDrmService();
            var archive = new ZipArchiveService();
            var scanner = new StorageScannerService();
            var engine = new DecryptionEngine(drm, archive);
            var history = CreateIsolatedHistory(out string histPath);
            using var server = new TvHttpServer(drm, archive, scanner, engine, port, history);
            server.Start();

            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            try
            {
                File.WriteAllText(Path.Combine(innerAppDir, "index.html.spm"), "ENCRYPTED_INNER");
                File.WriteAllText(Path.Combine(innerAppDir, "config.xml"), "<widget/>");
                string innerTmg = Path.Combine(outerWrapDir, "emby.tmg");
                archive.CreateArchiveFromDirectory(innerAppDir, innerTmg);
                File.WriteAllText(Path.Combine(outerWrapDir, "widget.license"), "OUTER_LICENSE");

                string outerZip = Path.Combine(tempRoot, "exemple.zip");
                archive.CreateArchiveFromDirectory(Path.Combine(tempRoot, "outer_wrap"), outerZip);

                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(File.ReadAllBytes(outerZip)), "files", "exemple.zip");

                var res = await client.PostAsync("/api/remote-decrypt?format=zip", form);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);

                byte[] zipBytes = await res.Content.ReadAsByteArrayAsync();
                Assert.True(archive.IsZipArchive(zipBytes));
                using var ms = new MemoryStream(zipBytes);
                var entries = archive.InspectArchive(ms);
                Assert.Contains(entries, e => e.FullName == "index.html");
                Assert.Contains(entries, e => e.FullName == "config.xml");
                Assert.DoesNotContain(entries, e => e.Name.EndsWith(".license", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                server.Stop();
                try { Directory.Delete(tempRoot, true); } catch { }
                try { File.Delete(histPath); } catch { }
            }
        }

        [Fact]
        public async Task GetHealth_ReturnsStructuredStatus()
        {
            var res = await _client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            string json = await res.Content.ReadAsStringAsync();
            Assert.Contains("\"isRunning\":true", json);
            Assert.Contains("\"dataDirWritable\":", json);
            Assert.Contains("\"version\":", json);
        }

        [Fact]
        public async Task Cors_BlocksExternalWebsiteOrigin_AndRestrictsNullOriginToLoopback()
        {
            // POST with untrusted origin -> 403
            var reqBad = new HttpRequestMessage(HttpMethod.Post, "/api/autostart");
            reqBad.Headers.Add("Origin", "https://malicious.example.com");
            reqBad.Content = new StringContent("{\"enabled\":false}", Encoding.UTF8, "application/json");
            var resBad = await _client.SendAsync(reqBad);
            Assert.Equal(HttpStatusCode.Forbidden, resBad.StatusCode);
            Assert.False(resBad.Headers.Contains("Access-Control-Allow-Origin"));

            // Sensitive GET with untrusted origin -> 403
            var reqBadGet = new HttpRequestMessage(HttpMethod.Get, "/api/tv-info");
            reqBadGet.Headers.Add("Origin", "https://malicious.example.com");
            var resBadGet = await _client.SendAsync(reqBadGet);
            Assert.Equal(HttpStatusCode.Forbidden, resBadGet.StatusCode);

            // Origin: null allowed on loopback (TV WGT widget), blocked from LAN/external IPs
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("null", IPAddress.Loopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("file://", IPAddress.Loopback));
            Assert.False(StorageAccessPolicy.IsAllowedCorsOrigin("null", IPAddress.Parse("198.51.100.10")));
            Assert.False(StorageAccessPolicy.IsAllowedCorsOrigin("file://", IPAddress.Parse("192.0.2.20")));

            var reqGood = new HttpRequestMessage(HttpMethod.Options, "/api/status");
            reqGood.Headers.Add("Origin", "http://localhost:3000");
            reqGood.Headers.Add("Access-Control-Request-Private-Network", "true");
            var resGood = await _client.SendAsync(reqGood);
            Assert.Equal(HttpStatusCode.OK, resGood.StatusCode);
            Assert.Contains("http://localhost:3000", resGood.Headers.GetValues("Access-Control-Allow-Origin"));
            Assert.Contains("true", resGood.Headers.GetValues("Access-Control-Allow-Private-Network"));
        }

        [Fact]
        public async Task GetRoot_SupportsETagNotModifiedAndGzipEncoding()
        {
            var res = await _client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            string etag = res.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrEmpty(etag));

            var req304 = new HttpRequestMessage(HttpMethod.Get, "/");
            req304.Headers.Add("If-None-Match", etag);
            var res304 = await _client.SendAsync(req304);
            Assert.Equal(HttpStatusCode.NotModified, res304.StatusCode);

            // Explicitly test gzip representation & distinct ETag & Vary header
            using var rawHandler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None };
            using var rawClient = new HttpClient(rawHandler) { BaseAddress = _client.BaseAddress };
            var reqGzip = new HttpRequestMessage(HttpMethod.Get, "/");
            reqGzip.Headers.Add("Accept-Encoding", "gzip");
            var resGzip = await rawClient.SendAsync(reqGzip);
            Assert.Equal(HttpStatusCode.OK, resGzip.StatusCode);
            Assert.Contains("gzip", resGzip.Content.Headers.ContentEncoding);
            string gzipEtag = resGzip.Headers.ETag?.Tag ?? string.Empty;
            Assert.NotEqual(etag, gzipEtag);
            Assert.Contains("Accept-Encoding", string.Join(",", resGzip.Headers.Vary));

            byte[] gzBytes = await resGzip.Content.ReadAsByteArrayAsync();
            using var ms = new MemoryStream(gzBytes);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            using var sr = new StreamReader(gz, Encoding.UTF8);
            string html = await sr.ReadToEndAsync();
            Assert.Contains("Tizen SPM Kit", html);
        }

        [Fact]
        public async Task InspectArchive_GetAndMultipartPostWorkAndRemovedExportReturns404()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "spm_test_inspect_" + Guid.NewGuid().ToString("N"));
            string sampleDir = Path.Combine(tempRoot, "com.test.sampleapp");
            Directory.CreateDirectory(sampleDir);
            File.WriteAllText(Path.Combine(sampleDir, "config.xml"), "<widget id=\"com.test.sampleapp\"/>");
            File.WriteAllText(Path.Combine(sampleDir, "index.html"), "<h1>App</h1>");

            string archiveFile = Path.Combine(tempRoot, "preview.zip");
            _archiveService.CreateArchiveFromDirectory(sampleDir, archiveFile);

            try
            {
                // Removed /api/apps/export route must return 404
                var removedExport = await _client.GetAsync("/api/apps/export?id=com.test.sampleapp");
                Assert.Equal(HttpStatusCode.NotFound, removedExport.StatusCode);

                // GET /api/inspect
                var inspectRes = await _client.GetAsync($"/api/inspect?path={Uri.EscapeDataString(archiveFile)}");
                Assert.Equal(HttpStatusCode.OK, inspectRes.StatusCode);
                string inspectJson = await inspectRes.Content.ReadAsStringAsync();
                Assert.Contains("com.test.sampleapp", inspectJson);
                Assert.Contains("index.html", inspectJson);

                // POST /api/inspect multipart upload
                using var form = new MultipartFormDataContent();
                form.Add(new ByteArrayContent(File.ReadAllBytes(archiveFile)), "file", "preview.zip");
                var postInspectRes = await _client.PostAsync("/api/inspect", form);
                Assert.Equal(HttpStatusCode.OK, postInspectRes.StatusCode);
                string postInspectJson = await postInspectRes.Content.ReadAsStringAsync();
                Assert.Contains("preview.zip", postInspectJson);
                Assert.Contains("config.xml", postInspectJson);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task PostSerial_ValidatesInputFormatAndSize()
        {
            var badRes = await _client.PostAsync("/api/telemetry/serial", new StringContent("bad!@#", Encoding.UTF8, "text/plain"));
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);

            var tooBigRes = await _client.PostAsync("/api/telemetry/serial", new StringContent(new string('A', 5000), Encoding.UTF8, "text/plain"));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBigRes.StatusCode);
        }

        [Fact]
        public void OperationHistory_QuotesBracesAndNestedObjects_RoundTripsCleanly()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "spm_hist_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var svc = new OperationHistoryService(tempFile);
                svc.RecordOperation(new OperationRecord
                {
                    PackageName = "test.spm",
                    TargetFormat = "zip",
                    Success = false,
                    DurationMs = 42,
                    ErrorMessage = "Failed with \"quotes\" and {braces}\nand newline"
                });

                var reloaded = new OperationHistoryService(tempFile);
                var items = reloaded.GetHistory(10);
                Assert.Single(items);
                Assert.Equal("test.spm", items[0].PackageName);
                Assert.False(items[0].Success);
                Assert.Equal("Failed with \"quotes\" and {braces}\nand newline", items[0].ErrorMessage);
                Assert.Empty(reloaded.GetHistory(0));
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
                try { File.Delete(tempFile + ".tmp"); } catch { }
            }
        }

        [Fact]
        public void StorageAccessPolicy_AllowsIPv4MappedLoopbackForLocalOrigins()
        {
            var mappedLoopback = IPAddress.Parse("::ffff:127.0.0.1");
            Assert.True(StorageAccessPolicy.IsLoopbackAddress(mappedLoopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("file://", mappedLoopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("null", mappedLoopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("widget://", mappedLoopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("app://", mappedLoopback));
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("http://tizenspmkit", mappedLoopback));
            Assert.False(StorageAccessPolicy.IsAllowedCorsOrigin("http://tizenspmkit", IPAddress.Parse("192.168.1.50")));
            Assert.False(StorageAccessPolicy.IsAllowedCorsOrigin("file://", IPAddress.Parse("192.168.1.50")));
            // Same-origin LAN allowed, cross-host LAN blocked (prevents LAN-to-LAN CSRF)
            Assert.True(StorageAccessPolicy.IsAllowedCorsOrigin("http://192.168.1.100:8088", IPAddress.Parse("192.168.1.50"), "192.168.1.100:8088"));
            Assert.False(StorageAccessPolicy.IsAllowedCorsOrigin("http://192.168.1.77:8080", IPAddress.Parse("192.168.1.50"), "192.168.1.100:8088"));
        }

        [Fact]
        public void TvHttpServer_IsClientDisconnectException_DetectsBrokenPipeAndIgnoresAppErrors()
        {
            Assert.True(TvHttpServer.IsClientDisconnectException(
                new IOException("Unable to write data to the transport connection: Broken pipe.")));
            Assert.True(TvHttpServer.IsClientDisconnectException(
                new Exception("wrapper", new IOException("Connection reset by peer"))));
            Assert.False(TvHttpServer.IsClientDisconnectException(
                new InvalidOperationException("boom")));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DiscUtils.SquashFs;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Core.Server
{
    public partial class TvHttpServer
    {
        private static readonly Regex SafeSerialRegex = new Regex(@"^[A-Za-z0-9-]{8,32}$", RegexOptions.Compiled);

        [DllImport("libc.so.6", EntryPoint = "realpath", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr LibcRealpath(string path, IntPtr resolvedPath);

        [DllImport("libc.so.6", EntryPoint = "free", CallingConvention = CallingConvention.Cdecl)]
        private static extern void LibcFreeDiag(IntPtr ptr);

        private async Task ServeMetricsAsync(HttpListenerResponse response)
        {
            var (cpu, ramPct, usedMb, totalMb) = _tvInfoService.GetQuickMetrics();
            string json = new JsonObjectBuilder(128)
                .Field("cpuUsagePercent", cpu)
                .Field("ramUsedPercent", ramPct)
                .Field("usedRamMb", usedMb)
                .Field("totalRamMb", totalMb)
                .ToString();
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task ServeTvInfoAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            string? summary = request.QueryString["summary"];
            bool isSummary = !string.IsNullOrEmpty(summary) &&
                             (summary == "1" || summary!.Equals("true", StringComparison.OrdinalIgnoreCase));

            if (isSummary)
            {
                var summaryInfo = _tvInfoService.GetTvSummaryInformation(Port);
                string summaryJson = TvInfoJsonBuilder.BuildTvInfoSummaryJson(summaryInfo);
                await WriteJsonResponseAsync(response, summaryJson).ConfigureAwait(false);
                return;
            }

            var info = _tvInfoService.GetTvInformation(Port);
            string json = TvInfoJsonBuilder.BuildTvInfoJson(info);
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleExportTvInfoAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            var info = _tvInfoService.GetTvInformation(Port);
            string format = request.QueryString["format"]?.ToLowerInvariant() ?? "json";
            string safeModel = TvInfoJsonBuilder.SanitizeFilename(string.IsNullOrEmpty(info.ExactModelName) ? info.ModelName : info.ExactModelName);
            if (string.IsNullOrEmpty(safeModel)) safeModel = "samsung-tv";
            string dateStr = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

            if (format == "txt")
            {
                string textReport = TvInfoJsonBuilder.BuildTvInfoTextReport(info);
                byte[] bytes = Encoding.UTF8.GetBytes(textReport);
                response.ContentType = "text/plain; charset=utf-8";
                response.ContentLength64 = bytes.Length;
                response.Headers["Content-Disposition"] = $"attachment; filename=\"tv-diagnostics-{safeModel}-{dateStr}.txt\"";
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                response.OutputStream.Close();
            }
            else
            {
                string json = TvInfoJsonBuilder.BuildTvInfoJson(info);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                response.ContentType = "application/json; charset=utf-8";
                response.ContentLength64 = bytes.Length;
                response.Headers["Content-Disposition"] = $"attachment; filename=\"tv-diagnostics-{safeModel}-{dateStr}.json\"";
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                response.OutputStream.Close();
            }
        }

        private async Task HandleSetSerialAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            try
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

                string serial;
                if (body.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    serial = JsonReader.ExtractJsonValue(body, "serialNumber");
                    if (string.IsNullOrEmpty(serial))
                        serial = JsonReader.ExtractJsonValue(body, "serial");
                }
                else
                {
                    serial = body.Trim();
                }

                if (!string.IsNullOrEmpty(serial) &&
                    SafeSerialRegex.IsMatch(serial) &&
                    !string.Equals(serial, "20090804RCR", StringComparison.OrdinalIgnoreCase))
                {
                    _tvInfoService.SetCachedSerial(serial);
                    string okJson = new JsonObjectBuilder(96)
                        .Field("status", "ok")
                        .Field("serialNumber", serial)
                        .ToString();
                    await WriteJsonResponseAsync(response, okJson).ConfigureAwait(false);
                    return;
                }
                await WriteJsonResponseAsync(response, "{\"error\":\"Invalid serial number (expected 8-32 alphanumeric characters)\"}", 400).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 500).ConfigureAwait(false);
            }
        }

        private async Task ServeHealthAsync(HttpListenerResponse response)
        {
            bool dataWritable = AppConstants.IsDataDirectoryWritable();
            bool isLinux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
            bool drmLibPresent = isLinux && (
                File.Exists("/usr/lib/libappdrm.so.0") ||
                File.Exists("/lib/libappdrm.so.0") ||
                File.Exists("/usr/lib64/libappdrm.so.0"));

            string status = _isRunning && dataWritable && (!isLinux || drmLibPresent) ? "ok" : "degraded";
            string json = new JsonObjectBuilder()
                .Field("status", status)
                .Field("version", AppConstants.AppVersion)
                .Field("buildTimeUtc", AppConstants.BuildTimeUtc)
                .Field("isRunning", _isRunning)
                .Field("port", Port)
                .Field("platform", isLinux ? "linux-tizen" : "desktop")
                .Field("drmLibraryPresent", drmLibPresent)
                .Field("dataDirWritable", dataWritable)
                .Field("previousRun", FileLog?.PreviousRun)
                .ToString();

            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleStorageDownloadAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextResponseAsync(response, "Method Not Allowed. Use GET.", 405).ConfigureAwait(false);
                return;
            }

            string? rawPath = request.QueryString["path"];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                await WriteTextResponseAsync(response, "Missing path query parameter", 400).ConfigureAwait(false);
                return;
            }

            string candidate = rawPath!.Trim();
            if (!StorageAccessPolicy.IsStoragePathAllowed(candidate))
            {
                await WriteTextResponseAsync(response, "Access denied: path is outside permitted storage domains.", 403).ConfigureAwait(false);
                return;
            }

            if (!File.Exists(candidate))
            {
                await WriteTextResponseAsync(response, "File not found", 404).ConfigureAwait(false);
                return;
            }

            try
            {
                if ((File.GetAttributes(candidate) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                {
                    await WriteTextResponseAsync(response, "Access denied: symlinks and directories cannot be downloaded.", 403).ConfigureAwait(false);
                    return;
                }

                string? resolved = TryResolveRealPathLinux(candidate);
                if (string.IsNullOrEmpty(resolved) || !StorageAccessPolicy.IsStoragePathAllowed(resolved))
                {
                    await WriteTextResponseAsync(response, "Access denied: resolved path is outside permitted storage domains.", 403).ConfigureAwait(false);
                    return;
                }

                // Outside removable USB storage, allow downloading only supported package/archive/license files
                string? parentDir = Path.GetDirectoryName(resolved!);
                if (!StorageAccessPolicy.IsStorageWriteDirAllowed(parentDir))
                {
                    string ext = Path.GetExtension(resolved!);
                    bool allowedExt =
                        ext.Equals(".spm", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".tmg", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".wgt", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".license", StringComparison.OrdinalIgnoreCase);
                    if (!allowedExt)
                    {
                        await WriteTextResponseAsync(response, "Access denied: only package, archive, and .license files may be downloaded from internal partitions.", 403).ConfigureAwait(false);
                        return;
                    }
                }

                string fileName = Path.GetFileName(resolved!);
                Log($"[Web API] Downloading storage file: {fileName}");
                await SendFileDownloadResponseAsync(response, resolved!, fileName).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await WriteTextResponseAsync(response, "Access denied reading file.", 403).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteTextResponseAsync(response, $"Download error: {ex.Message}", 500).ConfigureAwait(false);
            }
        }

        private async Task HandleStorageDeleteAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                !request.HttpMethod.Equals("DELETE", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Method Not Allowed. Use POST or DELETE.\"}", 405).ConfigureAwait(false);
                return;
            }

            string? rawPath = request.QueryString["path"];
            if (string.IsNullOrWhiteSpace(rawPath) && request.HasEntityBody)
            {
                string body;
                try
                {
                    body = await ReadBoundedBodyAsync(request, 8192).ConfigureAwait(false);
                }
                catch (PayloadTooLargeException ex)
                {
                    await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 413).ConfigureAwait(false);
                    return;
                }

                if (body.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    rawPath = JsonReader.ExtractJsonValue(body, "path");
                }
                else
                {
                    rawPath = body.Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Missing path parameter\"}", 400).ConfigureAwait(false);
                return;
            }

            string candidate = rawPath!.Trim();
            if (!StorageAccessPolicy.IsStorageDeletePathAllowed(candidate))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: only files inside removable USB storage may be deleted.\"}", 403).ConfigureAwait(false);
                return;
            }

            if (Directory.Exists(candidate))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: directories cannot be deleted.\"}", 403).ConfigureAwait(false);
                return;
            }

            if (!File.Exists(candidate))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"File not found\"}", 404).ConfigureAwait(false);
                return;
            }

            try
            {
                if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                {
                    await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: symbolic links cannot be deleted.\"}", 403).ConfigureAwait(false);
                    return;
                }

                string? resolved = TryResolveRealPathLinux(candidate);
                if (string.IsNullOrEmpty(resolved) || !StorageAccessPolicy.IsStorageDeletePathAllowed(resolved))
                {
                    await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: resolved path is outside removable USB storage.\"}", 403).ConfigureAwait(false);
                    return;
                }

                File.Delete(resolved!);
                Log($"[Web API] Deleted USB file: {resolved}");
                string json = new JsonObjectBuilder(160)
                    .Field("deleted", true)
                    .Field("path", resolved)
                    .ToString();
                await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied deleting file (read-only storage or insufficient permissions).\"}", 403).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 500).ConfigureAwait(false);
            }
        }

        private async Task HandleInspectAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            string? tempFile = null;
            List<MultipartFile>? uploaded = null;

            try
            {
                string? targetArchivePath;
                string displayName;

                // Validate & spool upload BEFORE acquiring _heavyOpLock so slow uploads never starve other requests
                if (request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    string? boundary = MultipartParser.ExtractBoundary(request.ContentType);
                    if (string.IsNullOrEmpty(boundary))
                    {
                        await WriteJsonResponseAsync(response, "{\"error\":\"Invalid Content-Type or missing boundary for inspect upload\"}", 400).ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        var (acquired, parsed) = await ParseMultipartBoundedAsync(request, response, boundary!, MultipartParser.DefaultMaxBodyBytes, jsonError: true).ConfigureAwait(false);
                        if (!acquired) return;
                        uploaded = parsed!;
                    }
                    catch (PayloadTooLargeException ex)
                    {
                        await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 413).ConfigureAwait(false);
                        return;
                    }

                    var firstFile = uploaded.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.FileName));
                    if (firstFile == null)
                    {
                        await WriteJsonResponseAsync(response, "{\"error\":\"No archive file uploaded for inspection\"}", 400).ConfigureAwait(false);
                        return;
                    }

                    displayName = Path.GetFileName(firstFile.FileName);
                    string safeExt = Path.GetExtension(StorageAccessPolicy.SanitizeDownloadFileName(displayName));
                    tempFile = Path.Combine(Path.GetTempPath(), "spm_inspect_" + Guid.NewGuid().ToString("N") + safeExt);
                    firstFile.MoveOrCopyToFile(tempFile);
                    targetArchivePath = tempFile;
                }
                else
                {
                    string? rawPath = request.QueryString["path"];
                    if (string.IsNullOrWhiteSpace(rawPath))
                    {
                        await WriteJsonResponseAsync(response, "{\"error\":\"Missing path query parameter\"}", 400).ConfigureAwait(false);
                        return;
                    }

                    string candidate = rawPath!.Trim();
                    if (!StorageAccessPolicy.IsStoragePathAllowed(candidate))
                    {
                        await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: archive path is outside permitted storage domains.\"}", 403).ConfigureAwait(false);
                        return;
                    }

                    if (!File.Exists(candidate))
                    {
                        await WriteJsonResponseAsync(response, "{\"error\":\"Archive file not found\"}", 404).ConfigureAwait(false);
                        return;
                    }

                    targetArchivePath = candidate;
                    displayName = Path.GetFileName(candidate);
                }

                if (!await TryAcquireHeavyOpAsync(response, jsonError: true).ConfigureAwait(false))
                {
                    return;
                }

                IReadOnlyList<ArchiveEntryInfo> entries;
                string? manifestXml;
                try
                {
                    (entries, manifestXml) = _archiveService.InspectArchiveWithManifest(targetArchivePath!);
                }
                finally
                {
                    _heavyOpLock.Release();
                }

                long totalUncompressed = 0;
                var entriesSb = new StringBuilder("[");
                for (int i = 0; i < entries.Count; i++)
                {
                    if (i > 0) entriesSb.Append(',');
                    var e = entries[i];
                    totalUncompressed += e.Length;
                    entriesSb.Append(new JsonObjectBuilder(160)
                        .Field("fullName", e.FullName)
                        .Field("name", e.Name)
                        .Field("length", e.Length)
                        .Field("compressedLength", e.CompressedLength)
                        .Field("isDirectory", e.IsDirectory)
                        .ToString());
                }
                entriesSb.Append(']');

                string json = new JsonObjectBuilder(512)
                    .Field("fileName", displayName)
                    .Field("filePath", tempFile == null ? targetArchivePath : displayName)
                    .Field("totalEntries", entries.Count)
                    .Field("totalUncompressedBytes", totalUncompressed)
                    .Field("manifestXml", manifestXml)
                    .RawField("entries", entriesSb.ToString())
                    .ToString();

                await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 400).ConfigureAwait(false);
            }
            finally
            {
                MultipartParser.DisposeAll(uploaded);
                if (tempFile != null && File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
        }

        private static string? TryResolveRealPathLinux(string path)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                return path;

            try
            {
                IntPtr ptr = LibcRealpath(path, IntPtr.Zero);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    return Marshal.PtrToStringAnsi(ptr);
                }
                finally
                {
                    LibcFreeDiag(ptr);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}

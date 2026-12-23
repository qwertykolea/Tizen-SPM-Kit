using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Engine;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Core.Server
{
    public partial class TvHttpServer
    {
        private async Task HandleDecryptCancelAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Method Not Allowed. Use POST.\"}", 405).ConfigureAwait(false);
                return;
            }

            bool wasActive = CancelActiveDecryption();
            if (wasActive)
            {
                Log("[Cancelled] Cancellation requested by user...");
            }

            string json = new JsonObjectBuilder(64)
                .Field("cancelled", true)
                .Field("wasActive", wasActive)
                .ToString();
            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleRemoteDecryptMultipartAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextResponseAsync(response, "Method Not Allowed. Use POST.", 405).ConfigureAwait(false);
                return;
            }

            const long MaxUploadSize = MultipartParser.DefaultMaxBodyBytes;
            if (request.ContentLength64 > MaxUploadSize)
            {
                await WriteTextResponseAsync(response, "Payload Too Large: Maximum allowed multipart upload is 400 MB.", 413).ConfigureAwait(false);
                return;
            }

            if (request.ContentLength64 > 0)
            {
                long requiredTmp = Math.Min(request.ContentLength64 * 2 + 16L * 1024 * 1024, 320L * 1024 * 1024);
                var (hasSpace, spaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(Path.GetTempPath(), requiredTmp, "TV temporary storage (/tmp)");
                if (!hasSpace)
                {
                    await WriteTextResponseAsync(response, $"Insufficient Storage: {spaceErr}", 507).ConfigureAwait(false);
                    return;
                }
            }

            string? boundary = MultipartParser.ExtractBoundary(request.ContentType);
            if (string.IsNullOrEmpty(boundary))
            {
                await WriteTextResponseAsync(response, "Invalid Content-Type or missing boundary for multipart/form-data", 400).ConfigureAwait(false);
                return;
            }

            // Parse & spool multipart upload BEFORE acquiring _heavyOpLock so slow Wi-Fi uploads never block other endpoints
            List<MultipartFile>? files = null;
            string tempDir = Path.Combine(Path.GetTempPath(), "spm_web_" + Guid.NewGuid().ToString("N"));
            var sw = Stopwatch.StartNew();

            try
            {
                try
                {
                    var (acquired, parsed) = await ParseMultipartBoundedAsync(request, response, boundary!, MaxUploadSize, jsonError: false).ConfigureAwait(false);
                    if (!acquired) return;
                    files = parsed!;
                }
                catch (PayloadTooLargeException ex)
                {
                    await WriteTextResponseAsync(response, ex.Message, 413).ConfigureAwait(false);
                    return;
                }

                if (files.Count == 0)
                {
                    await WriteTextResponseAsync(response, "No files uploaded in request", 400).ConfigureAwait(false);
                    return;
                }

                var uploadFiles = files.Where(f => !string.IsNullOrWhiteSpace(f.FileName)).ToList();
                if (uploadFiles.Count == 0)
                {
                    await WriteTextResponseAsync(response, "No valid file attachments found in request", 400).ConfigureAwait(false);
                    return;
                }

                // Preserve optional relative folder paths sent by Web UI folder drop (e.g. userwidget/app1/widget.license)
                var relPathByFile = new Dictionary<MultipartFile, string>(uploadFiles.Count);
                var pathsPart = files.FirstOrDefault(f => f.Name == "paths" && string.IsNullOrWhiteSpace(f.FileName));
                List<string>? parsedRelPaths = null;
                if (pathsPart != null)
                {
                    try
                    {
                        parsedRelPaths = JsonReader.ExtractJsonStringArray(Encoding.UTF8.GetString(pathsPart.Data));
                    }
                    catch { }
                }
                for (int idx = 0; idx < uploadFiles.Count; idx++)
                {
                    string rel = (parsedRelPaths != null && idx < parsedRelPaths.Count && !string.IsNullOrWhiteSpace(parsedRelPaths[idx]))
                        ? parsedRelPaths[idx]
                        : uploadFiles[idx].FileName;
                    relPathByFile[uploadFiles[idx]] = rel;
                }

                string format = "zip";
                string? queryFormat = request.QueryString["format"];
                if (!string.IsNullOrEmpty(queryFormat))
                {
                    format = queryFormat!.Equals("wgt", StringComparison.OrdinalIgnoreCase) ? "wgt" : "zip";
                }
                var formatPart = files.FirstOrDefault(f => f.Name == "format" || f.Name == "outputFormat");
                if (formatPart != null)
                {
                    string partVal = Encoding.UTF8.GetString(formatPart.Data).Trim();
                    format = partVal.Equals("wgt", StringComparison.OrdinalIgnoreCase) ? "wgt" : "zip";
                }

                var archiveUploads = new List<MultipartFile>();
                var pkgUploads = new List<MultipartFile>();
                var licUploads = new List<MultipartFile>();

                foreach (var f in uploadFiles)
                {
                    if (f.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                        f.FileName.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase) ||
                        (f.FileName.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase) && _archiveService.IsSupportedArchive(f.ReadHeaderBytes(4))))
                    {
                        archiveUploads.Add(f);
                    }
                    else if (f.FileName.EndsWith(".spm", StringComparison.OrdinalIgnoreCase) ||
                             f.FileName.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase))
                    {
                        pkgUploads.Add(f);
                    }
                    else if (f.FileName.EndsWith(".license", StringComparison.OrdinalIgnoreCase))
                    {
                        licUploads.Add(f);
                    }
                }

                if (archiveUploads.Count == 0 && (pkgUploads.Count == 0 || licUploads.Count == 0))
                {
                    await WriteTextResponseAsync(response, "Please upload encrypted package(s) (.spm or .tmg) along with .license file(s), or an archive (.zip / .wgt) containing them.", 400).ConfigureAwait(false);
                    return;
                }

                if (!await TryAcquireHeavyOpAsync(response, jsonError: false).ConfigureAwait(false))
                {
                    return;
                }

                Directory.CreateDirectory(tempDir);
                string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string? readyDownloadPath = null;
                string? readyDownloadName = null;
                string? failureMessage = null;
                bool wasCancelled = false;
                var (cancelScope, ct) = BeginDecryptCancellationScope();

                try
                {
                    if (archiveUploads.Count > 0)
                    {
                        long totalArchiveBytes = archiveUploads.Sum(a => a.ContentLength);
                        long requiredTmp = Math.Min(totalArchiveBytes * 2 + 8L * 1024 * 1024, 300L * 1024 * 1024);
                        var (hasSpace, spaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(tempDir, requiredTmp, "TV temporary storage");
                        if (!hasSpace)
                        {
                            failureMessage = spaceErr;
                        }
                        else if (archiveUploads.Count > 1 && format == "wgt")
                        {
                            // Multi-widget batch with format=wgt: decrypt each container into its own .wgt, then bundle into one .zip
                            var budget = new ExtractionBudget();
                            string bundleDir = Path.Combine(tempDir, "wgt_bundle");
                            Directory.CreateDirectory(bundleDir);
                            string extrasDir = Path.Combine(tempDir, "extras");
                            Directory.CreateDirectory(extrasDir);

                            foreach (var extra in pkgUploads.Concat(licUploads))
                            {
                                ct.ThrowIfCancellationRequested();
                                string rel = relPathByFile.TryGetValue(extra, out var r) ? r : extra.FileName;
                                string? dstExtra = StorageAccessPolicy.ResolveSafeUploadTargetPath(extrasDir, rel, out _);
                                if (!string.IsNullOrEmpty(dstExtra))
                                {
                                    string? parent = Path.GetDirectoryName(dstExtra);
                                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
                                    extra.MoveOrCopyToFile(dstExtra!);
                                }
                            }

                            int okWidgets = 0;
                            string? lastWidgetErr = null;
                            for (int i = 0; i < archiveUploads.Count; i++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var arch = archiveUploads[i];
                                string safeArchiveName = StorageAccessPolicy.SanitizeDownloadFileName(arch.FileName);
                                string itemDir = Path.Combine(tempDir, $"widget_{i}");
                                string itemUnpack = Path.Combine(itemDir, "unpacked");
                                Directory.CreateDirectory(itemUnpack);

                                string archivePath = Path.Combine(itemDir, safeArchiveName);
                                arch.MoveOrCopyToFile(archivePath);
                                _workflow.ExtractArchiveWithBudget(archivePath, itemUnpack, budget, ct);
                                try { File.Delete(archivePath); } catch { }

                                // Attach matching license(s) from the same relative folder if uploaded alongside this archive
                                string archRelDir = (Path.GetDirectoryName(relPathByFile.TryGetValue(arch, out var ar) ? ar : arch.FileName) ?? string.Empty).Replace('\\', '/');
                                string? matchingLicDir = string.IsNullOrEmpty(archRelDir)
                                    ? extrasDir
                                    : StorageAccessPolicy.ResolveSafeUploadTargetPath(extrasDir, archRelDir, out _);
                                if (!string.IsNullOrEmpty(matchingLicDir) && Directory.Exists(matchingLicDir))
                                {
                                    foreach (var licFile in Directory.EnumerateFiles(matchingLicDir, "*.license", SearchOption.TopDirectoryOnly))
                                    {
                                        File.Copy(licFile, Path.Combine(itemUnpack, Path.GetFileName(licFile)), overwrite: true);
                                    }
                                }

                                string widgetOutName = StorageAccessPolicy.SanitizeDownloadFileName($"{Path.GetFileNameWithoutExtension(safeArchiveName)}_{timestamp}.wgt");
                                string widgetOutPath = ArchiveDecryptionWorkflow.ResolveUniqueDestinationPath(bundleDir, widgetOutName);
                                int pStart = 15 + (int)(70.0 * i / archiveUploads.Count);
                                int pSpan = Math.Max(10, 70 / archiveUploads.Count);
                                var (wOk, _, _, wErr) = await _workflow.DecryptUnpackedArchiveAsync(itemUnpack, widgetOutPath, pStart, pSpan, budget, Log, ct).ConfigureAwait(false);
                                if (wOk) okWidgets++;
                                else lastWidgetErr = wErr;
                                ArchiveDecryptionWorkflow.CleanupTempDirectory(itemDir);
                            }

                            if (okWidgets == 0)
                            {
                                failureMessage = lastWidgetErr ?? "Archive decryption failed";
                            }
                            else
                            {
                                string bundleName = $"decrypted_widgets_{timestamp}.zip";
                                string bundleZipPath = Path.Combine(tempDir, bundleName);
                                _archiveService.CreateArchiveFromDirectory(bundleDir, bundleZipPath);
                                Log($"[Progress: 100%] Created multi-widget bundle: {bundleName} ({okWidgets}/{archiveUploads.Count} .wgt)");
                                long outBytesLen = new FileInfo(bundleZipPath).Length;
                                _historyService.RecordOperation(new OperationRecord
                                {
                                    PackageName = $"{archiveUploads.Count} archives",
                                    TargetFormat = "zip (wgt bundle)",
                                    DurationMs = sw.ElapsedMilliseconds,
                                    Success = true,
                                    OutputSize = Formatting.FormatMegabytesTwoDecimals(outBytesLen)
                                });
                                readyDownloadPath = bundleZipPath;
                                readyDownloadName = bundleName;
                            }
                        }
                        else
                        {
                            var budget = new ExtractionBudget();
                            string unpackDir = Path.Combine(tempDir, "unpacked");
                            Directory.CreateDirectory(unpackDir);

                            for (int i = 0; i < archiveUploads.Count; i++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var arch = archiveUploads[i];
                                string safeArchiveName = StorageAccessPolicy.SanitizeDownloadFileName(arch.FileName);
                                Log($"[Web API] Remote decrypt archive uploaded: {safeArchiveName} ({arch.ContentLength / 1024} KB)");
                                string archivePath = Path.Combine(tempDir, $"upload_{i}_{safeArchiveName}");
                                arch.MoveOrCopyToFile(archivePath);

                                string targetSub = archiveUploads.Count == 1
                                    ? unpackDir
                                    : ArchiveDecryptionWorkflow.GetUniqueSubdirectory(unpackDir, Path.GetFileNameWithoutExtension(safeArchiveName));
                                Directory.CreateDirectory(targetSub);

                                _workflow.ExtractArchiveWithBudget(archivePath, targetSub, budget, ct, (cur, tot, _) =>
                                {
                                    if (tot > 0 && (cur == 1 || cur == tot || cur % 50 == 0))
                                    {
                                        int pct = 5 + (int)(10.0 * cur / tot);
                                        EmitProgress(pct, $"Extracting {safeArchiveName} ({cur}/{tot})...");
                                    }
                                });
                                try { File.Delete(archivePath); } catch { }
                            }

                            Log("[Progress: 10%] Unpacked uploaded archive(s)...");

                            foreach (var extra in pkgUploads.Concat(licUploads))
                            {
                                ct.ThrowIfCancellationRequested();
                                string rel = relPathByFile.TryGetValue(extra, out var r) ? r : extra.FileName;
                                string? dstExtra = StorageAccessPolicy.ResolveSafeUploadTargetPath(unpackDir, rel, out _);
                                if (!string.IsNullOrEmpty(dstExtra))
                                {
                                    string? parent = Path.GetDirectoryName(dstExtra);
                                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
                                    extra.MoveOrCopyToFile(dstExtra!);
                                    Log($"[Web API] Attached additional file alongside archive: {rel}");
                                }
                            }

                            string baseNameRepack = archiveUploads.Count == 1
                                ? Path.GetFileNameWithoutExtension(Path.GetFileName(archiveUploads[0].FileName))
                                : "decrypted";
                            string downloadName = $"{baseNameRepack}_{timestamp}.{format}";
                            string outRepack = Path.Combine(tempDir, StorageAccessPolicy.SanitizeDownloadFileName(downloadName));

                            var (ok, _, _, errMsg) = await _workflow.DecryptUnpackedArchiveAsync(unpackDir, outRepack, 20, 60, budget, Log, ct).ConfigureAwait(false);
                            if (!ok)
                            {
                                failureMessage = errMsg ?? "Archive decryption failed";
                            }
                            else
                            {
                                Log($"[Progress: 100%] Created clean decrypted package: {downloadName}");
                                long outBytesLen = new FileInfo(outRepack).Length;
                                _historyService.RecordOperation(new OperationRecord
                                {
                                    PackageName = archiveUploads.Count == 1 ? Path.GetFileName(archiveUploads[0].FileName) : $"{archiveUploads.Count} archives",
                                    TargetFormat = format,
                                    DurationMs = sw.ElapsedMilliseconds,
                                    Success = true,
                                    OutputSize = Formatting.FormatMegabytesTwoDecimals(outBytesLen)
                                });
                                readyDownloadPath = outRepack;
                                readyDownloadName = downloadName;
                            }
                        }
                    }
                    else
                    {
                        long totalRawBytes = pkgUploads.Sum(p => p.ContentLength);
                        long requiredTmp = Math.Min(totalRawBytes * 2 + 4L * 1024 * 1024, 256L * 1024 * 1024);
                        var (hasSpace, spaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(tempDir, requiredTmp, "TV temporary storage");
                        if (!hasSpace)
                        {
                            failureMessage = spaceErr;
                        }
                        else
                        {
                            string batchDir = Path.Combine(tempDir, "batch");
                            Directory.CreateDirectory(batchDir);

                            var savedPkgPaths = new List<string>();
                            for (int i = 0; i < pkgUploads.Count; i++)
                            {
                                ct.ThrowIfCancellationRequested();
                                var p = pkgUploads[i];
                                string rel = relPathByFile.TryGetValue(p, out var r) ? r : p.FileName;
                                string? dst = StorageAccessPolicy.ResolveSafeUploadTargetPath(batchDir, rel, out _);
                                if (!string.IsNullOrEmpty(dst))
                                {
                                    if (File.Exists(dst))
                                    {
                                        string sub = Path.Combine(batchDir, $"dup_{i}");
                                        Directory.CreateDirectory(sub);
                                        dst = Path.Combine(sub, Path.GetFileName(dst));
                                    }
                                    string? parent = Path.GetDirectoryName(dst);
                                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
                                    p.MoveOrCopyToFile(dst!);
                                    savedPkgPaths.Add(dst!);
                                }
                            }
                            foreach (var l in licUploads)
                            {
                                string rel = relPathByFile.TryGetValue(l, out var r) ? r : l.FileName;
                                string? dstLic = StorageAccessPolicy.ResolveSafeUploadTargetPath(batchDir, rel, out _);
                                if (!string.IsNullOrEmpty(dstLic))
                                {
                                    string? parent = Path.GetDirectoryName(dstLic);
                                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent!);
                                    l.MoveOrCopyToFile(dstLic!);
                                }
                            }

                            Log($"[Web API] Remote decrypt batch uploaded: {savedPkgPaths.Count} package(s), {licUploads.Count} license(s)");
                            Log("[Progress: 15%] Preparing batch decryption...");

                            string batchBaseName = savedPkgPaths.Count == 1
                                ? Path.GetFileNameWithoutExtension(savedPkgPaths[0])
                                : "decrypted";
                            string downloadNameBatch = $"{batchBaseName}_{timestamp}.{format}";
                            string outBatchPath = Path.Combine(tempDir, StorageAccessPolicy.SanitizeDownloadFileName(downloadNameBatch));

                            var batchErrors = new List<string>();
                            int batchProcessed = await _workflow.DecryptRawPackagePathsToArchiveAsync(
                                savedPkgPaths,
                                batchDir,
                                tempDir,
                                outBatchPath,
                                batchErrors,
                                StorageAccessPolicy.SanitizeDownloadFileName,
                                Log,
                                ct).ConfigureAwait(false);
                            if (batchProcessed == 0)
                            {
                                failureMessage = batchErrors.Count > 0 ? string.Join("; ", batchErrors) : "Decryption failed";
                            }
                            else
                            {
                                long outBatchLen = new FileInfo(outBatchPath).Length;
                                Log($"[Progress: 100%] Packed {batchProcessed}/{savedPkgPaths.Count} decrypted file(s) into {downloadNameBatch} ({outBatchLen / 1024} KB)");

                                _historyService.RecordOperation(new OperationRecord
                                {
                                    PackageName = pkgUploads.Count == 1 ? Path.GetFileName(pkgUploads[0].FileName) : $"{pkgUploads.Count} SPM files",
                                    TargetFormat = format,
                                    DurationMs = sw.ElapsedMilliseconds,
                                    Success = true,
                                    OutputSize = Formatting.FormatMegabytesTwoDecimals(outBatchLen)
                                });
                                readyDownloadPath = outBatchPath;
                                readyDownloadName = downloadNameBatch;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                    Log("[Cancelled] Remote decryption cancelled by user.");
                    EmitProgress(0, "Cancelled by user");
                }
                finally
                {
                    EndDecryptCancellationScope(cancelScope);
                    _heavyOpLock.Release();
                }

                if (wasCancelled)
                {
                    await WriteTextResponseAsync(response, "Decryption cancelled by user.", 409).ConfigureAwait(false);
                    return;
                }

                if (failureMessage != null)
                {
                    await WriteTextResponseAsync(response, failureMessage, 400).ConfigureAwait(false);
                    return;
                }

                await SendFileDownloadResponseAsync(response, readyDownloadPath!, readyDownloadName!).ConfigureAwait(false);
            }
            finally
            {
                MultipartParser.DisposeAll(files);
                ArchiveDecryptionWorkflow.CleanupTempDirectory(tempDir);
            }
        }

        private async Task HandleDecryptTvAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextResponseAsync(response, "Method Not Allowed. Use POST.", 405).ConfigureAwait(false);
                return;
            }

            List<string> paths;
            string format;
            try
            {
                (paths, format) = await ExtractRequestedPackagePathsAndFormatAsync(request).ConfigureAwait(false);
            }
            catch (PayloadTooLargeException ex)
            {
                await WriteTextResponseAsync(response, ex.Message, 413).ConfigureAwait(false);
                return;
            }

            if (paths.Count == 0)
            {
                await WriteTextResponseAsync(response, "No valid package paths (.spm, .tmg, .zip, or .wgt) provided for decryption", 400).ConfigureAwait(false);
                return;
            }

            bool streamDownload = request.QueryString["download"] == "1" ||
                                  string.Equals(request.QueryString["download"], "true", StringComparison.OrdinalIgnoreCase);
            if (streamDownload)
            {
                await HandleDecryptTvDownloadAsync(paths[0], format, response).ConfigureAwait(false);
                return;
            }

            Log($"[Web API] Decrypt on TV requested for {paths.Count} package(s) (format: .{format})");

            int successCount = 0;
            bool wasCancelled = false;
            var outputs = new List<string>();
            var outputFileMetas = new List<(string FileName, string FilePath, long SizeBytes)>();
            var errors = new List<string>();
            var archivePaths = new List<string>();
            var rawPaths = new List<string>();

            foreach (var path in paths)
            {
                string fileName = Path.GetFileName(path);
                if (!StorageAccessPolicy.IsStoragePathAllowed(path))
                {
                    string msg = $"Access denied for {fileName}: path is outside permitted storage domains.";
                    errors.Add(msg);
                    Log($"[Web API Error] {msg}");
                    continue;
                }
                if (!File.Exists(path))
                {
                    string msg = $"File not found: {fileName}";
                    errors.Add(msg);
                    Log($"[Web API Error] {msg}");
                    continue;
                }

                if (_workflow.IsSupportedArchiveFile(path)) archivePaths.Add(path);
                else rawPaths.Add(path);
            }

            if (archivePaths.Count > 0 || rawPaths.Count > 0)
            {
                if (!await TryAcquireHeavyOpAsync(response, jsonError: true).ConfigureAwait(false))
                {
                    return;
                }

                var (cancelScope, ct) = BeginDecryptCancellationScope();
                try
                {
                    foreach (var path in archivePaths)
                    {
                        ct.ThrowIfCancellationRequested();
                        var sw = Stopwatch.StartNew();
                        var budget = new ExtractionBudget();
                        string fileName = Path.GetFileName(path);
                        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                        string sourceDir = Path.GetDirectoryName(path) ?? "/tmp";
                        string? licPath = LicenseResolver.ResolveOnDisk(path, boundaryRoot: null, log: Log);
                        long archiveLen = new FileInfo(path).Length;
                        long requiredTmp = Math.Min(archiveLen * 2 + 16L * 1024 * 1024, 300L * 1024 * 1024);
                        string tempDir = CreateWorkTempDir(sourceDir, requiredTmp, "spm_tv_");

                        try
                        {
                            var (hasTmpSpace, tmpSpaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(tempDir, requiredTmp, "TV temporary storage");
                            if (!hasTmpSpace)
                            {
                                errors.Add($"{fileName}: {tmpSpaceErr}");
                                Log($"[Web API Error] {fileName}: {tmpSpaceErr}");
                                continue;
                            }

                            Log($"[Progress: 10%] Unpacking archive {fileName}...");
                            string unpackDir = Path.Combine(tempDir, "unpacked");
                            Directory.CreateDirectory(unpackDir);
                            _workflow.ExtractArchiveWithBudget(path, unpackDir, budget, ct);

                            if (!string.IsNullOrEmpty(licPath) && File.Exists(licPath))
                            {
                                string destLic = Path.Combine(unpackDir, Path.GetFileName(licPath!));
                                if (!File.Exists(destLic))
                                {
                                    await ArchiveDecryptionWorkflow.CopyFileStreamAsync(licPath!, destLic, ct).ConfigureAwait(false);
                                }
                            }

                            string baseName = Path.GetFileNameWithoutExtension(path);
                            string outFileName = $"{baseName}_{timestamp}.{format}";
                            string tempRepack = Path.Combine(tempDir, StorageAccessPolicy.SanitizeDownloadFileName(outFileName));

                            var (ok, processedInner, totalInner, errMsg) = await _workflow.DecryptUnpackedArchiveAsync(unpackDir, tempRepack, 20, 60, budget, Log, ct).ConfigureAwait(false);
                            if (!ok)
                            {
                                string msg = $"{fileName}: {errMsg ?? "Archive decryption failed"}";
                                errors.Add(msg);
                                Log($"[Web API Error] {msg}");
                                continue;
                            }

                            long repackedLen = new FileInfo(tempRepack).Length;
                            var (hasDstSpace, dstSpaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(sourceDir, repackedLen + 2L * 1024 * 1024, sourceDir);
                            if (!hasDstSpace)
                            {
                                Log($"[Web API] Warning: {dstSpaceErr} Trying writable fallback destination...");
                            }

                            string finalOutPath = await ArchiveDecryptionWorkflow.WriteFileToWritableDestinationAsync(tempRepack, sourceDir, outFileName, ct).ConfigureAwait(false);
                            long outBytesLen = new FileInfo(finalOutPath).Length;

                            successCount++;
                            outputs.Add(finalOutPath);
                            outputFileMetas.Add((Path.GetFileName(finalOutPath), finalOutPath, outBytesLen));
                            Log($"[Progress: 100%] Decrypted on TV: {fileName} ({processedInner}/{totalInner} entries) -> {finalOutPath}");

                            _historyService.RecordOperation(new OperationRecord
                            {
                                PackageName = fileName,
                                TargetFormat = format,
                                DurationMs = sw.ElapsedMilliseconds,
                                Success = true,
                                OutputSize = Formatting.FormatMegabytesTwoDecimals(outBytesLen)
                            });
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            string msg = $"{fileName}: {ex.Message}";
                            errors.Add(msg);
                            Log($"[Web API Error] {msg}");
                        }
                        finally
                        {
                            ArchiveDecryptionWorkflow.CleanupTempDirectory(tempDir);
                        }
                    }

                    if (rawPaths.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var sw = Stopwatch.StartNew();
                        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                        string firstSourceDir = Path.GetDirectoryName(rawPaths[0]) ?? "/tmp";
                        string tempDir = Path.Combine(Path.GetTempPath(), "spm_tvraw_" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(tempDir);

                        try
                        {
                            long totalRawLen = rawPaths.Sum(p => { try { return new FileInfo(p).Length; } catch { return 0L; } });
                            long requiredTmp = Math.Min(totalRawLen * 2 + 4L * 1024 * 1024, 256L * 1024 * 1024);
                            var (hasTmpSpace, tmpSpaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(tempDir, requiredTmp, "TV temporary storage");
                            if (!hasTmpSpace)
                            {
                                errors.Add(tmpSpaceErr!);
                                Log($"[Web API Error] {tmpSpaceErr}");
                            }
                            else
                            {
                                string baseArchiveName = rawPaths.Count == 1
                                    ? Path.GetFileNameWithoutExtension(rawPaths[0])
                                    : "decrypted";
                                string outFileName = $"{baseArchiveName}_{timestamp}.{format}";
                                string tempArchivePath = Path.Combine(tempDir, StorageAccessPolicy.SanitizeDownloadFileName(outFileName));

                                int batchProcessed = await _workflow.DecryptRawPackagePathsToArchiveAsync(
                                    rawPaths,
                                    null,
                                    tempDir,
                                    tempArchivePath,
                                    errors,
                                    StorageAccessPolicy.SanitizeDownloadFileName,
                                    Log,
                                    ct).ConfigureAwait(false);
                                if (batchProcessed > 0)
                                {
                                    string finalOutPath = await ArchiveDecryptionWorkflow.WriteFileToWritableDestinationAsync(tempArchivePath, firstSourceDir, outFileName, ct).ConfigureAwait(false);
                                    long outBytesLen = new FileInfo(finalOutPath).Length;

                                    successCount += batchProcessed;
                                    outputs.Add(finalOutPath);
                                    outputFileMetas.Add((Path.GetFileName(finalOutPath), finalOutPath, outBytesLen));
                                    Log($"[Progress: 100%] Decrypted on TV: {batchProcessed}/{rawPaths.Count} file(s) -> {finalOutPath}");

                                    _historyService.RecordOperation(new OperationRecord
                                    {
                                        PackageName = rawPaths.Count == 1 ? Path.GetFileName(rawPaths[0]) : $"{rawPaths.Count} SPM files",
                                        TargetFormat = format,
                                        DurationMs = sw.ElapsedMilliseconds,
                                        Success = true,
                                        OutputSize = Formatting.FormatMegabytesTwoDecimals(outBytesLen)
                                    });
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            string msg = $"Batch decryption failed: {ex.Message}";
                            errors.Add(msg);
                            Log($"[Web API Error] {msg}");
                        }
                        finally
                        {
                            ArchiveDecryptionWorkflow.CleanupTempDirectory(tempDir);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                    errors.Add("Cancelled by user");
                    Log("[Cancelled] TV decryption cancelled by user.");
                    EmitProgress(0, "Cancelled by user");
                }
                finally
                {
                    EndDecryptCancellationScope(cancelScope);
                    _heavyOpLock.Release();
                }
            }

            if (successCount > 0)
            {
                NotificationEmitted?.Invoke($"Decrypted {successCount}/{paths.Count} package(s) on TV");
            }
            else if (wasCancelled)
            {
                NotificationEmitted?.Invoke("Decryption cancelled");
            }
            else if (errors.Count > 0)
            {
                NotificationEmitted?.Invoke($"TV decryption failed: {errors[0]}");
            }

            var outSb = new StringBuilder("[");
            for (int i = 0; i < outputs.Count; i++)
            {
                if (i > 0) outSb.Append(',');
                outSb.Append('"').Append(EscapeJson(outputs[i])).Append('"');
            }
            outSb.Append(']');

            var outFilesSb = new StringBuilder("[");
            for (int i = 0; i < outputFileMetas.Count; i++)
            {
                if (i > 0) outFilesSb.Append(',');
                var m = outputFileMetas[i];
                outFilesSb.Append(new JsonObjectBuilder(192)
                    .Field("fileName", m.FileName)
                    .Field("filePath", m.FilePath)
                    .Field("sizeBytes", m.SizeBytes)
                    .ToString());
            }
            outFilesSb.Append(']');

            var errSb = new StringBuilder("[");
            for (int i = 0; i < errors.Count; i++)
            {
                if (i > 0) errSb.Append(',');
                errSb.Append('"').Append(EscapeJson(errors[i])).Append('"');
            }
            errSb.Append(']');

            string respJson = new JsonObjectBuilder(256)
                .Field("success", successCount > 0 && !wasCancelled)
                .Field("cancelled", wasCancelled)
                .Field("decryptedCount", successCount)
                .Field("totalRequested", paths.Count)
                .RawField("outputs", outSb.ToString())
                .RawField("outputFiles", outFilesSb.ToString())
                .RawField("errors", errSb.ToString())
                .ToString();

            await WriteJsonResponseAsync(response, respJson).ConfigureAwait(false);
        }

        private static async Task<(List<string> Paths, string Format)> ExtractRequestedPackagePathsAndFormatAsync(HttpListenerRequest request)
        {
            var paths = new List<string>();
            string format = "zip";

            string? queryFormat = request.QueryString["format"];
            if (!string.IsNullOrEmpty(queryFormat) && queryFormat!.Equals("wgt", StringComparison.OrdinalIgnoreCase))
            {
                format = "wgt";
            }

            if (!string.IsNullOrEmpty(request.QueryString["path"]))
            {
                paths.Add(request.QueryString["path"]!.Trim());
            }
            if (!string.IsNullOrEmpty(request.QueryString["paths"]))
            {
                var split = request.QueryString["paths"]!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var s in split)
                {
                    paths.Add(s.Trim());
                }
            }

            if (request.HasEntityBody)
            {
                string body = await ReadBoundedBodyAsync(request, 64 * 1024).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(body))
                {
                    string trimmedBody = body.Trim();
                    if (trimmedBody.StartsWith("{", StringComparison.Ordinal) || trimmedBody.StartsWith("[", StringComparison.Ordinal))
                    {
                        ParseDecryptRequestJson(trimmedBody, paths, ref format);
                    }
                    else if (paths.Count == 0)
                    {
                        var lines = body.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                        foreach (var l in lines)
                        {
                            string trimmed = l.Trim().Trim('"', '\'');
                            if (ArchiveDecryptionWorkflow.IsSupportedPackageOrArchiveExtension(trimmed))
                            {
                                paths.Add(trimmed);
                            }
                        }
                    }
                }
            }

            return (paths, format);
        }

        private static void ParseDecryptRequestJson(string json, List<string> paths, ref string format)
        {
            int i = 0;
            int n = json.Length;

            void SkipWs() { while (i < n && char.IsWhiteSpace(json[i])) i++; }

            string ReadJsonString()
            {
                if (i >= n || json[i] != '"') return string.Empty;
                i++;
                var sb = new StringBuilder();
                while (i < n)
                {
                    char c = json[i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && i < n)
                    {
                        char esc = json[i++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 4 <= n && ushort.TryParse(json.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                                break;
                            default: sb.Append(esc); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            void ReadStringArray(List<string> target)
            {
                if (i >= n || json[i] != '[') return;
                i++;
                while (i < n)
                {
                    SkipWs();
                    if (i >= n || json[i] == ']') { if (i < n) i++; return; }
                    if (json[i] == ',') { i++; continue; }
                    if (json[i] == '"')
                    {
                        string val = ReadJsonString().Trim();
                        if (ArchiveDecryptionWorkflow.IsSupportedPackageOrArchiveExtension(val))
                            target.Add(val);
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            void SkipAnyValue()
            {
                SkipWs();
                if (i >= n) return;
                char c = json[i];
                if (c == '"') { ReadJsonString(); return; }
                if (c == '{' || c == '[')
                {
                    char open = c;
                    char close = c == '{' ? '}' : ']';
                    int depth = 0;
                    while (i < n)
                    {
                        if (json[i] == '"') { ReadJsonString(); continue; }
                        char cur = json[i++];
                        if (cur == open) depth++;
                        else if (cur == close && --depth <= 0) return;
                    }
                    return;
                }
                while (i < n && json[i] != ',' && json[i] != '}' && json[i] != ']') i++;
            }

            SkipWs();
            if (i < n && json[i] == '[')
            {
                if (paths.Count == 0) ReadStringArray(paths);
                return;
            }

            if (i >= n || json[i] != '{') return;
            i++;

            var extractedPaths = new List<string>();
            while (i < n)
            {
                SkipWs();
                if (i >= n || json[i] == '}') break;
                if (json[i] == ',') { i++; continue; }
                if (json[i] != '"') { i++; continue; }

                string key = ReadJsonString();
                SkipWs();
                if (i < n && json[i] == ':') i++;
                SkipWs();
                if (i >= n) break;

                if (key.Equals("format", StringComparison.OrdinalIgnoreCase) && json[i] == '"')
                {
                    string f = ReadJsonString().Trim();
                    if (f.Equals("wgt", StringComparison.OrdinalIgnoreCase)) format = "wgt";
                    else if (f.Equals("zip", StringComparison.OrdinalIgnoreCase)) format = "zip";
                }
                else if (key.Equals("paths", StringComparison.OrdinalIgnoreCase) && json[i] == '[')
                {
                    ReadStringArray(extractedPaths);
                }
                else if (key.Equals("path", StringComparison.OrdinalIgnoreCase) && json[i] == '"')
                {
                    string single = ReadJsonString().Trim();
                    if (ArchiveDecryptionWorkflow.IsSupportedPackageOrArchiveExtension(single))
                        extractedPaths.Add(single);
                }
                else
                {
                    SkipAnyValue();
                }
            }

            if (paths.Count == 0 && extractedPaths.Count > 0)
            {
                paths.AddRange(extractedPaths);
            }
        }

        private async Task HandleDecryptTvDownloadAsync(string path, string format, HttpListenerResponse response)
        {
            string fileName = Path.GetFileName(path);
            if (!StorageAccessPolicy.IsStoragePathAllowed(path))
            {
                await WriteTextResponseAsync(response, "Access denied: path is outside permitted storage domains.", 403).ConfigureAwait(false);
                return;
            }
            if (!File.Exists(path))
            {
                await WriteTextResponseAsync(response, $"File not found: {fileName}", 404).ConfigureAwait(false);
                return;
            }
            if (!await TryAcquireHeavyOpAsync(response, jsonError: false).ConfigureAwait(false))
            {
                return;
            }

            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = Path.GetFileNameWithoutExtension(path);
            string outFileName = $"{baseName}_{timestamp}.{format}";
            string sourceDir = Path.GetDirectoryName(path) ?? Path.GetTempPath();
            long fileLen = new FileInfo(path).Length;
            long requiredTmp = Math.Min(fileLen * 2 + 16L * 1024 * 1024, 300L * 1024 * 1024);
            string tempDir = CreateWorkTempDir(sourceDir, requiredTmp, "spm_dl_");
            string readyOutPath = Path.Combine(tempDir, StorageAccessPolicy.SanitizeDownloadFileName(outFileName));
            var sw = Stopwatch.StartNew();
            var (cancelScope, ct) = BeginDecryptCancellationScope();

            try
            {
                Log($"[Web API] Decrypt & Download requested for {fileName} (format: .{format})");
                string? licPath = LicenseResolver.ResolveOnDisk(path, boundaryRoot: null, log: Log);

                if (_workflow.IsSupportedArchiveFile(path))
                {
                    var budget = new ExtractionBudget();
                    string unpackDir = Path.Combine(tempDir, "unpacked");
                    Directory.CreateDirectory(unpackDir);
                    Log($"[Progress: 10%] Unpacking archive {fileName}...");
                    _workflow.ExtractArchiveWithBudget(path, unpackDir, budget, ct);

                    if (!string.IsNullOrEmpty(licPath) && File.Exists(licPath))
                    {
                        string destLic = Path.Combine(unpackDir, Path.GetFileName(licPath!));
                        if (!File.Exists(destLic))
                            await ArchiveDecryptionWorkflow.CopyFileStreamAsync(licPath!, destLic, ct).ConfigureAwait(false);
                    }

                    var (ok, processedInner, totalInner, errMsg) = await _workflow.DecryptUnpackedArchiveAsync(unpackDir, readyOutPath, 20, 65, budget, Log, ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        await WriteTextResponseAsync(response, errMsg ?? "Archive decryption failed", 400).ConfigureAwait(false);
                        return;
                    }
                    Log($"[Progress: 100%] Ready for download: {outFileName} ({processedInner}/{totalInner} entries)");
                }
                else
                {
                    var errs = new List<string>();
                    int okCount = await _workflow.DecryptRawPackagePathsToArchiveAsync(
                        new[] { path },
                        null,
                        tempDir,
                        readyOutPath,
                        errs,
                        StorageAccessPolicy.SanitizeDownloadFileName,
                        Log,
                        ct).ConfigureAwait(false);
                    if (okCount == 0)
                    {
                        await WriteTextResponseAsync(response, errs.Count > 0 ? string.Join("; ", errs) : "Decryption failed", 400).ConfigureAwait(false);
                        return;
                    }
                }

                long outLen = new FileInfo(readyOutPath).Length;
                _historyService.RecordOperation(new OperationRecord
                {
                    PackageName = fileName,
                    TargetFormat = format,
                    DurationMs = sw.ElapsedMilliseconds,
                    Success = true,
                    OutputSize = Formatting.FormatMegabytesTwoDecimals(outLen)
                });

                await SendFileDownloadResponseAsync(response, readyOutPath, outFileName).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Log("[Cancelled] Decrypt & Download cancelled by user.");
                await WriteTextResponseAsync(response, "Decryption cancelled by user.", 409).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"[Web API Error] {fileName}: {ex.Message}");
                await WriteTextResponseAsync(response, ex.Message, 500).ConfigureAwait(false);
            }
            finally
            {
                EndDecryptCancellationScope(cancelScope);
                _heavyOpLock.Release();
                ArchiveDecryptionWorkflow.CleanupTempDirectory(tempDir);
            }
        }

        private static string CreateWorkTempDir(string fallbackUsbDir, long requiredBytes, string prefix)
        {
            // Prefer fast /tmp tmpfs when sufficient space is available; spill to writable USB only when /tmp is tight.
            string tmpRoot = Path.GetTempPath();
            var (hasTmpSpace, _) = StorageAccessPolicy.CheckFreeDiskSpace(tmpRoot, requiredBytes, "TV temporary storage");
            if (hasTmpSpace)
            {
                string fastDir = Path.Combine(tmpRoot, prefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(fastDir);
                return fastDir;
            }

            if (!string.IsNullOrWhiteSpace(fallbackUsbDir) &&
                StorageAccessPolicy.IsStorageDeletePathAllowed(Path.Combine(fallbackUsbDir, "probe.tmp")))
            {
                string candidate = Path.Combine(fallbackUsbDir, "." + prefix + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(candidate);
                    string probe = Path.Combine(candidate, ".w");
                    File.WriteAllBytes(probe, new byte[] { 1 });
                    File.Delete(probe);
                    return candidate;
                }
                catch
                {
                    ArchiveDecryptionWorkflow.CleanupTempDirectory(candidate);
                }
            }

            string fallback = Path.Combine(tmpRoot, prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Core.Engine
{
    /// <summary>
    /// Orchestrates recursive container expansion, hardware license caching/matching,
    /// package decryption, license stripping, and destination staging.
    /// </summary>
    public sealed class ArchiveDecryptionWorkflow
    {
        private readonly IDrmService _drmService;
        private readonly ZipArchiveService _archiveService;
        private readonly IStorageScannerService _scannerService;
        private readonly DecryptionEngine _decryptionEngine;

        public ArchiveDecryptionWorkflow(
            IDrmService drmService,
            ZipArchiveService archiveService,
            IStorageScannerService scannerService,
            DecryptionEngine decryptionEngine)
        {
            _drmService = drmService ?? throw new ArgumentNullException(nameof(drmService));
            _archiveService = archiveService ?? throw new ArgumentNullException(nameof(archiveService));
            _scannerService = scannerService ?? throw new ArgumentNullException(nameof(scannerService));
            _decryptionEngine = decryptionEngine ?? throw new ArgumentNullException(nameof(decryptionEngine));
        }

        public void ExtractArchiveWithBudget(
            string archivePath,
            string destinationDirectory,
            ExtractionBudget budget,
            CancellationToken ct,
            Action<int, int, string>? onProgress = null)
        {
            ct.ThrowIfCancellationRequested();
            _archiveService.ExtractArchive(archivePath, destinationDirectory, budget, (cur, tot, name) =>
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke(cur, tot, name);
            });
        }

        public async Task<(bool Success, int ProcessedCount, int TotalCount, string? ErrorMessage)> DecryptUnpackedArchiveAsync(
            string unpackDir,
            string outputArchivePath,
            int progressStartPct,
            int progressSpanPct,
            ExtractionBudget budget,
            Action<string> log,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string expandParent = Path.GetDirectoryName(unpackDir) ?? Path.GetTempPath();
            string tempExpandRoot = Path.Combine(expandParent, "spm_expand_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempExpandRoot);

            try
            {
                string workingDir = await ExpandNestedArchivesAsync(unpackDir, tempExpandRoot, budget, log, ct).ConfigureAwait(false);

                var localScanner = _scannerService as StorageScannerService ?? new StorageScannerService();
                var scan = await localScanner.ScanStorageAsync(workingDir, null, ct).ConfigureAwait(false);
                log($"[Web API] Archive contains {scan.Packages.Count} packages (SPM/TMG), {scan.Licenses.Count} licenses");

                if (scan.Packages.Count == 0)
                {
                    return (false, 0, 0, "Archive contains no .spm or .tmg packages");
                }

                int totalPkgs = scan.Packages.Count;
                int processedPkgs = 0;
                int lastReportedPct = -1;
                var licCache = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    foreach (var pkg in scan.Packages)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (pkg.MatchedLicense == null)
                        {
                            continue;
                        }

                        string pkgLicPath = pkg.MatchedLicense.FilePath;
                        if (!licCache.TryGetValue(pkgLicPath, out IntPtr licHandle))
                        {
                            int lRes = _drmService.LoadLicense(pkgLicPath, out licHandle);
                            if (lRes != 0 || licHandle == IntPtr.Zero)
                            {
                                log($"[Web API] Warning: Failed to load license {pkg.MatchedLicense.FileName} (code: {lRes})");
                                continue;
                            }
                            licCache[pkgLicPath] = licHandle;
                        }

                        int pct = progressStartPct + (int)((float)processedPkgs / totalPkgs * progressSpanPct);
                        if (pct != lastReportedPct && (pct - lastReportedPct >= 2 || processedPkgs == 0 || processedPkgs == totalPkgs - 1))
                        {
                            lastReportedPct = pct;
                            log($"[Progress: {pct}%] Hardware decrypting ({processedPkgs + 1}/{totalPkgs}) {pkg.FileName}...");
                        }

                        string outDir = Path.GetDirectoryName(pkg.FilePath) ?? workingDir;
                        var decResult = await _decryptionEngine.DecryptSinglePackageAsync(
                            pkg.FilePath,
                            pkgLicPath,
                            outDir,
                            targetFormat: "wgt",
                            stripLicenses: true,
                            ct: ct,
                            existingLicenseHandle: licHandle).ConfigureAwait(false);

                        if (!decResult.Success)
                        {
                            log($"[Web API] Warning: Decryption failed for {pkg.FileName}: {decResult.ErrorMessage}");
                            continue;
                        }

                        pkg.Status = PackageStatus.Completed;
                        pkg.OutputPath = decResult.OutputPath;

                        try { File.Delete(pkg.FilePath); } catch { }
                        processedPkgs++;
                    }
                }
                finally
                {
                    foreach (var h in licCache.Values)
                    {
                        if (h != IntPtr.Zero) _drmService.CloseLicense(h);
                    }
                    licCache.Clear();
                }

                ct.ThrowIfCancellationRequested();
                if (processedPkgs == 0)
                {
                    return (false, 0, totalPkgs, "No packages inside archive could be decrypted (missing or invalid license)");
                }

                log("[Progress: 85%] Cleaning licenses and repacking output package...");
                try
                {
                    foreach (var lic in Directory.GetFiles(workingDir, "*.license", SearchOption.AllDirectories))
                    {
                        try { File.Delete(lic); } catch { }
                    }
                    RemoveEmptyDirectories(workingDir);
                }
                catch { }

                ct.ThrowIfCancellationRequested();
                _archiveService.CreateArchiveFromDirectory(workingDir, outputArchivePath, excludeLicenseAndSpm: processedPkgs == totalPkgs);
                return (true, processedPkgs, totalPkgs, null);
            }
            finally
            {
                CleanupTempDirectory(tempExpandRoot);
            }
        }

        public async Task<int> DecryptRawPackagePathsToArchiveAsync(
            IReadOnlyList<string> rawPaths,
            string? licenseBoundRoot,
            string tempDir,
            string outputArchivePath,
            List<string> errors,
            Func<string?, string> sanitizeName,
            Action<string> log,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string outStageDir = Path.Combine(tempDir, "out_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outStageDir);

            int batchProcessed = 0;
            var licCache = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

            try
            {
                for (int i = 0; i < rawPaths.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string rawPath = rawPaths[i];
                    string rawName = Path.GetFileName(rawPath);
                    string? licPath = LicenseResolver.ResolveOnDisk(rawPath, licenseBoundRoot, log);

                    if (string.IsNullOrEmpty(licPath))
                    {
                        string msg = $"No license found for {rawName}";
                        errors.Add(msg);
                        log($"[Web API Error] {msg}");
                        continue;
                    }

                    if (!licCache.TryGetValue(licPath!, out IntPtr licHandle))
                    {
                        int lRes = _drmService.LoadLicense(licPath!, out licHandle);
                        if (lRes != 0 || licHandle == IntPtr.Zero)
                        {
                            string msg = $"Failed to load license {Path.GetFileName(licPath)} for {rawName} (code: {lRes})";
                            errors.Add(msg);
                            log($"[Web API Error] {msg}");
                            continue;
                        }
                        licCache[licPath!] = licHandle;
                    }

                    string itemTmpDir = Path.Combine(tempDir, $"item_{i}");
                    Directory.CreateDirectory(itemTmpDir);

                    try
                    {
                        int pct = 20 + (int)((float)i / rawPaths.Count * 60f);
                        log($"[Progress: {pct}%] Hardware decrypting ({i + 1}/{rawPaths.Count}) {rawName}...");

                        var decResult = await _decryptionEngine.DecryptSinglePackageAsync(
                            rawPath,
                            licPath!,
                            itemTmpDir,
                            targetFormat: "wgt",
                            stripLicenses: true,
                            ct: ct,
                            existingLicenseHandle: licHandle).ConfigureAwait(false);

                        if (!decResult.Success || string.IsNullOrEmpty(decResult.OutputPath) || !File.Exists(decResult.OutputPath))
                        {
                            string msg = $"Decryption failed for {rawName}: {decResult.ErrorMessage}";
                            errors.Add(msg);
                            log($"[Web API Error] {msg}");
                            continue;
                        }

                        string outEntryName = Path.GetFileName(decResult.OutputPath!);
                        string destEntryPath = Path.Combine(outStageDir, outEntryName);
                        if (File.Exists(destEntryPath))
                        {
                            string parentTag = sanitizeName(Path.GetFileName(Path.GetDirectoryName(rawPath) ?? "item"));
                            string subDir = Path.Combine(outStageDir, parentTag);
                            Directory.CreateDirectory(subDir);
                            destEntryPath = Path.Combine(subDir, outEntryName);

                            if (File.Exists(destEntryPath))
                            {
                                string stem = Path.GetFileNameWithoutExtension(outEntryName);
                                string ext = Path.GetExtension(outEntryName);
                                destEntryPath = Path.Combine(subDir, $"{stem}_{i}{ext}");
                            }
                        }

                        await CopyFileStreamAsync(decResult.OutputPath!, destEntryPath, ct).ConfigureAwait(false);
                        batchProcessed++;
                    }
                    finally
                    {
                        CleanupTempDirectory(itemTmpDir);
                    }
                }
            }
            finally
            {
                foreach (var h in licCache.Values)
                {
                    if (h != IntPtr.Zero) _drmService.CloseLicense(h);
                }
                licCache.Clear();
            }

            ct.ThrowIfCancellationRequested();
            if (batchProcessed > 0)
            {
                log("[Progress: 85%] Packing decrypted output archive...");
                _archiveService.CreateArchiveFromDirectory(outStageDir, outputArchivePath, excludeLicenseAndSpm: true);
            }

            return batchProcessed;
        }

        private async Task<string> ExpandNestedArchivesAsync(
            string rootDir,
            string tempStageRoot,
            ExtractionBudget budget,
            Action<string> log,
            CancellationToken ct,
            int depth = 0)
        {
            ct.ThrowIfCancellationRequested();
            if (depth >= 3 || !Directory.Exists(rootDir))
                return rootDir;

            var allFiles = Directory.GetFiles(rootDir, "*", SearchOption.AllDirectories);
            var nestedContainers = allFiles
                .Where(f => IsSupportedPackageOrArchiveExtension(f) &&
                            !f.EndsWith(".spm", StringComparison.OrdinalIgnoreCase) &&
                            IsSupportedArchiveFile(f))
                .ToList();

            if (nestedContainers.Count == 0)
                return rootDir;

            bool hasOtherContentFiles = allFiles.Any(f =>
                !nestedContainers.Contains(f) &&
                !f.EndsWith(".license", StringComparison.OrdinalIgnoreCase));

            if (nestedContainers.Count == 1 && !hasOtherContentFiles)
            {
                string containerPath = nestedContainers[0];
                string? matchedLic = LicenseResolver.ResolveOnDisk(containerPath, rootDir, log);
                string singleDir = Path.Combine(tempStageRoot, $"nested_{depth}_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(singleDir);

                log($"[Web API] Expanding nested container: {Path.GetFileName(containerPath)}...");
                ExtractArchiveWithBudget(containerPath, singleDir, budget, ct);

                if (!string.IsNullOrEmpty(matchedLic) && File.Exists(matchedLic))
                {
                    string destLic = Path.Combine(singleDir, Path.GetFileName(matchedLic!));
                    if (!File.Exists(destLic))
                    {
                        await CopyFileStreamAsync(matchedLic!, destLic, ct).ConfigureAwait(false);
                    }
                }

                return await ExpandNestedArchivesAsync(singleDir, tempStageRoot, budget, log, ct, depth + 1).ConfigureAwait(false);
            }

            foreach (var containerPath in nestedContainers)
            {
                ct.ThrowIfCancellationRequested();
                string? matchedLic = LicenseResolver.ResolveOnDisk(containerPath, rootDir, log);
                string parent = Path.GetDirectoryName(containerPath) ?? rootDir;
                string subOut = GetUniqueSubdirectory(parent, Path.GetFileNameWithoutExtension(containerPath));
                Directory.CreateDirectory(subOut);

                log($"[Web API] Expanding nested container: {Path.GetFileName(containerPath)}...");
                ExtractArchiveWithBudget(containerPath, subOut, budget, ct);

                if (!string.IsNullOrEmpty(matchedLic) && File.Exists(matchedLic))
                {
                    string destLic = Path.Combine(subOut, Path.GetFileName(matchedLic!));
                    if (!File.Exists(destLic))
                    {
                        await CopyFileStreamAsync(matchedLic!, destLic, ct).ConfigureAwait(false);
                    }
                }

                try { File.Delete(containerPath); } catch { }
            }

            return await ExpandNestedArchivesAsync(rootDir, tempStageRoot, budget, log, ct, depth + 1).ConfigureAwait(false);
        }

        public static bool IsSupportedPackageOrArchiveExtension(string path)
        {
            return path.EndsWith(".spm", StringComparison.OrdinalIgnoreCase) ||
                   path.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase) ||
                   path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                   path.EndsWith(".wgt", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsSupportedArchiveFile(string path)
        {
            try
            {
                byte[] header = new byte[4];
                using var fs = File.OpenRead(path);
                int read = fs.Read(header, 0, header.Length);
                if (read < 4) return false;
                return _archiveService.IsSupportedArchive(header);
            }
            catch
            {
                return false;
            }
        }

        public static string GetUniqueSubdirectory(string parentDir, string baseName)
        {
            string safeBase = string.IsNullOrWhiteSpace(baseName) ? "archive" : baseName;
            string candidate = Path.Combine(parentDir, safeBase);
            int suffix = 1;
            while (Directory.Exists(candidate) || File.Exists(candidate))
            {
                candidate = Path.Combine(parentDir, $"{safeBase}_{suffix++}");
            }
            return candidate;
        }

        /// <summary>
        /// Streams bytes directly via File.Create instead of File.Copy so FAT32/exFAT USB mounts
        /// on Tizen do not throw UnauthorizedAccessException when Mono tries to copy POSIX permissions/timestamps.
        /// </summary>
        public static async Task<string> WriteFileToWritableDestinationAsync(string sourceFilePath, string preferredDir, string fileName, CancellationToken ct = default)
        {
            string[] candidates = new[]
            {
                preferredDir,
                "/opt/usr/home/owner/content",
                AppConstants.GetDataDirectory(),
                Path.GetTempPath()
            };

            Exception? lastEx = null;
            foreach (var dir in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string destPath = ResolveUniqueDestinationPath(dir, fileName);
                try
                {
                    Directory.CreateDirectory(dir);
                    await CopyFileStreamAsync(sourceFilePath, destPath, ct).ConfigureAwait(false);
                    return destPath;
                }
                catch (OperationCanceledException)
                {
                    try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                }
            }

            throw lastEx ?? new IOException($"Unable to write output file {fileName}");
        }

        internal static string ResolveUniqueDestinationPath(string dir, string fileName)
        {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate)) return candidate;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int idx = 2; idx < 10000; idx++)
            {
                string next = Path.Combine(dir, $"{stem}_{idx}{ext}");
                if (!File.Exists(next)) return next;
            }
            return Path.Combine(dir, $"{stem}_{Guid.NewGuid().ToString("N").Substring(0, 6)}{ext}");
        }

        public static async Task CopyFileStreamAsync(string sourceFilePath, string destFilePath, CancellationToken ct = default)
        {
            using var src = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            using var dst = new FileStream(destFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            await src.CopyToAsync(dst, 65536, ct).ConfigureAwait(false);
            await dst.FlushAsync(ct).ConfigureAwait(false);
        }

        public static void CleanupTempDirectory(string tempDir)
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
            catch { }
        }

        private static void RemoveEmptyDirectories(string rootDir)
        {
            foreach (var dir in Directory.GetDirectories(rootDir))
            {
                RemoveEmptyDirectories(dir);
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                    }
                }
                catch { }
            }
        }
    }
}

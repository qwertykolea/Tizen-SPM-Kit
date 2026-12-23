using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using DiscUtils.SquashFs;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services
{
    /// <summary>
    /// Cumulative resource budget threaded across outer and nested archive extractions
    /// to prevent multi-level zip bombs from bypassing per-archive caps.
    /// </summary>
    public sealed class ExtractionBudget
    {
        public long MaxTotalBytes { get; }
        public int MaxTotalEntries { get; }
        public int MaxDepth { get; }

        public long ExtractedBytes { get; private set; }
        public int ExtractedEntries { get; private set; }

        public ExtractionBudget(
            long maxTotalBytes = ZipArchiveService.MaxExtractedTotalBytes,
            int maxTotalEntries = ZipArchiveService.MaxExtractedEntries,
            int maxDepth = ZipArchiveService.MaxArchiveDirectoryDepth)
        {
            MaxTotalBytes = maxTotalBytes;
            MaxTotalEntries = maxTotalEntries;
            MaxDepth = maxDepth;
        }

        public void ChargeEntry(string context)
        {
            ExtractedEntries++;
            if (ExtractedEntries > MaxTotalEntries)
            {
                throw new InvalidOperationException($"Archive exceeds maximum allowed entry count ({MaxTotalEntries}) at '{context}'.");
            }
        }

        public void ChargeBytes(long delta, string entryName)
        {
            ExtractedBytes += delta;
            if (ExtractedBytes > MaxTotalBytes)
            {
                throw new InvalidOperationException($"Archive extraction aborted: uncompressed payload exceeded {MaxTotalBytes / (1024 * 1024)} MB safety limit at '{entryName}'.");
            }
        }
    }

    public class ZipArchiveService
    {
        private static readonly byte[] ZipLeadBytes = new byte[] { 0x50, 0x4B, 0x03, 0x04 }; // PK\x03\x04
        private static readonly byte[] ZipEmptyBytes = new byte[] { 0x50, 0x4B, 0x05, 0x06 }; // PK\x05\x06 (empty archive)
        private static readonly byte[] ZipSpannedBytes = new byte[] { 0x50, 0x4B, 0x07, 0x08 };
        private static readonly byte[] SquashFsMagicLe = new byte[] { 0x68, 0x73, 0x71, 0x73 }; // "hsqs"
        private static readonly byte[] SquashFsMagicBe = new byte[] { 0x73, 0x71, 0x73, 0x68 }; // "sqsh"

        private static readonly StringComparison PathPrefixComparison =
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

        private static readonly HashSet<string> SupportedArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip",
            ".wgt",
            ".tmg"
        };

        public const long MaxExtractedTotalBytes = 2L * 1024 * 1024 * 1024; // 2 GB safety limit
        public const int MaxExtractedEntries = 25000;
        public const int MaxInspectEntries = 10000;
        public const int MaxArchiveDirectoryDepth = 32;
        private const int MaxCompressionRatioForLargeEntry = 250;
        private const long LargeEntryRatioCheckThreshold = 1L * 1024 * 1024; // 1 MB actual decompressed bytes

        public bool IsZipArchive(byte[] headerOrData)
        {
            if (headerOrData == null || headerOrData.Length < 4)
                return false;

            return MatchesMagic(headerOrData, ZipLeadBytes) ||
                   MatchesMagic(headerOrData, ZipEmptyBytes) ||
                   MatchesMagic(headerOrData, ZipSpannedBytes);
        }

        public bool IsSquashFsArchive(byte[] headerOrData)
        {
            if (headerOrData == null || headerOrData.Length < 4)
                return false;

            return MatchesMagic(headerOrData, SquashFsMagicLe) ||
                   MatchesMagic(headerOrData, SquashFsMagicBe);
        }

        public bool IsSupportedArchive(byte[] headerOrData)
        {
            return IsZipArchive(headerOrData) || IsSquashFsArchive(headerOrData);
        }

        private static bool MatchesMagic(byte[] data, byte[] magic)
        {
            if (data.Length < magic.Length) return false;
            for (int i = 0; i < magic.Length; i++)
            {
                if (data[i] != magic[i]) return false;
            }
            return true;
        }

        public IReadOnlyList<ArchiveEntryInfo> InspectArchive(string filePath)
        {
            return InspectArchiveWithManifest(filePath, includeManifest: false).Entries;
        }

        public (IReadOnlyList<ArchiveEntryInfo> Entries, string? ManifestXml) InspectArchiveWithManifest(string filePath, bool includeManifest = true, int maxManifestBytes = 32 * 1024)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Archive file not found", filePath);

            byte[] header = new byte[4];
            using (var fs = File.OpenRead(filePath))
            {
                fs.Read(header, 0, header.Length);
            }

            if (IsZipArchive(header))
            {
                using var zipStream = File.OpenRead(filePath);
                return InspectZipStreamWithManifest(zipStream, includeManifest, maxManifestBytes);
            }

            if (IsSquashFsArchive(header) || filePath.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(filePath);
                return InspectSquashFsStreamWithManifest(stream, includeManifest, maxManifestBytes);
            }

            using var fallbackZipStream = File.OpenRead(filePath);
            return InspectZipStreamWithManifest(fallbackZipStream, includeManifest, maxManifestBytes);
        }

        public IReadOnlyList<ArchiveEntryInfo> InspectArchive(Stream stream)
        {
            return InspectZipStreamWithManifest(stream, includeManifest: false, maxManifestBytes: 0).Entries;
        }

        private (IReadOnlyList<ArchiveEntryInfo> Entries, string? ManifestXml) InspectZipStreamWithManifest(Stream stream, bool includeManifest, int maxManifestBytes)
        {
            var list = new List<ArchiveEntryInfo>();
            string? manifestXml = null;
            ZipArchiveEntry? fallbackManifestEntry = null;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            foreach (var entry in archive.Entries)
            {
                bool isDir = string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\");

                if (list.Count < MaxInspectEntries)
                {
                    list.Add(new ArchiveEntryInfo
                    {
                        FullName = entry.FullName,
                        Name = entry.Name,
                        CompressedLength = entry.CompressedLength,
                        Length = entry.Length,
                        IsDirectory = isDir
                    });
                }

                if (includeManifest && manifestXml == null && !isDir)
                {
                    if (entry.Name.Equals("config.xml", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using var s = entry.Open();
                            manifestXml = ReadBoundedUtf8(s, maxManifestBytes);
                        }
                        catch { }
                    }
                    else if (fallbackManifestEntry == null && entry.Name.Equals("tizen-manifest.xml", StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackManifestEntry = entry;
                    }
                }
            }

            if (includeManifest && manifestXml == null && fallbackManifestEntry != null)
            {
                try
                {
                    using var s = fallbackManifestEntry.Open();
                    manifestXml = ReadBoundedUtf8(s, maxManifestBytes);
                }
                catch { }
            }

            return (list, manifestXml);
        }

        private (IReadOnlyList<ArchiveEntryInfo> Entries, string? ManifestXml) InspectSquashFsStreamWithManifest(Stream stream, bool includeManifest, int maxManifestBytes)
        {
            var list = new List<ArchiveEntryInfo>();
            string? configPath = null;
            string? tizenManifestPath = null;
            using var reader = new SquashFileSystemReader(stream);
            CollectSquashFsEntries(reader, "", list, 0, ref configPath, ref tizenManifestPath);

            string? manifestXml = null;
            string? target = configPath ?? tizenManifestPath;
            if (includeManifest && target != null)
            {
                try
                {
                    using var s = reader.OpenFile(target, FileMode.Open, FileAccess.Read);
                    manifestXml = ReadBoundedUtf8(s, maxManifestBytes);
                }
                catch { }
            }

            return (list, manifestXml);
        }

        private static string ReadBoundedUtf8(Stream s, int maxBytes)
        {
            if (maxBytes <= 0) return string.Empty;
            byte[] buf = new byte[maxBytes];
            int total = 0;
            while (total < maxBytes)
            {
                int r = s.Read(buf, total, maxBytes - total);
                if (r <= 0) break;
                total += r;
            }
            return System.Text.Encoding.UTF8.GetString(buf, 0, total);
        }

        private void CollectSquashFsEntries(SquashFileSystemReader reader, string currentDir, List<ArchiveEntryInfo> list, int depth, ref string? configPath, ref string? tizenManifestPath)
        {
            if (depth > MaxArchiveDirectoryDepth || (list.Count >= MaxInspectEntries && configPath != null)) return;

            string[] files;
            try { files = reader.GetFiles(currentDir); }
            catch { return; }

            foreach (var file in files)
            {
                string rel = file.Replace('\\', '/').TrimStart('/');
                string name = Path.GetFileName(rel);
                if (configPath == null && name.Equals("config.xml", StringComparison.OrdinalIgnoreCase))
                    configPath = file;
                else if (tizenManifestPath == null && name.Equals("tizen-manifest.xml", StringComparison.OrdinalIgnoreCase))
                    tizenManifestPath = file;

                if (list.Count >= MaxInspectEntries) continue;

                long len = 0;
                try
                {
                    len = reader.GetFileLength(file);
                }
                catch { }

                list.Add(new ArchiveEntryInfo
                {
                    FullName = rel,
                    Name = name,
                    Length = len,
                    CompressedLength = len,
                    IsDirectory = false
                });
            }

            string[] dirs;
            try { dirs = reader.GetDirectories(currentDir); }
            catch { return; }

            foreach (var dir in dirs)
            {
                if (list.Count >= MaxInspectEntries && configPath != null) return;

                if (list.Count < MaxInspectEntries)
                {
                    string relDir = dir.Replace('\\', '/').TrimStart('/');
                    list.Add(new ArchiveEntryInfo
                    {
                        FullName = relDir + "/",
                        Name = Path.GetFileName(relDir),
                        Length = 0,
                        CompressedLength = 0,
                        IsDirectory = true
                    });
                }
                CollectSquashFsEntries(reader, dir, list, depth + 1, ref configPath, ref tizenManifestPath);
            }
        }

        public void ExtractArchive(string archivePath, string destinationDirectory, Action<int, int, string>? onProgress = null)
        {
            ExtractArchive(archivePath, destinationDirectory, new ExtractionBudget(), onProgress);
        }

        public void ExtractArchive(string archivePath, string destinationDirectory, ExtractionBudget budget, Action<int, int, string>? onProgress = null)
        {
            if (!File.Exists(archivePath))
                throw new FileNotFoundException("Archive file not found", archivePath);
            if (budget == null)
                throw new ArgumentNullException(nameof(budget));

            byte[] header = new byte[4];
            using (var fs = File.OpenRead(archivePath))
            {
                fs.Read(header, 0, header.Length);
            }

            if (IsZipArchive(header))
            {
                using var zipStream = File.OpenRead(archivePath);
                ExtractStream(zipStream, destinationDirectory, budget, onProgress);
                return;
            }

            if (IsSquashFsArchive(header) || archivePath.EndsWith(".tmg", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(archivePath);
                ExtractSquashFsStream(stream, destinationDirectory, budget, onProgress);
                return;
            }

            using var fallbackZipStream = File.OpenRead(archivePath);
            ExtractStream(fallbackZipStream, destinationDirectory, budget, onProgress);
        }

        private void ExtractSquashFsStream(Stream stream, string destinationDirectory, ExtractionBudget budget, Action<int, int, string>? onProgress)
        {
            Directory.CreateDirectory(destinationDirectory);
            string fullDestDir = NormalizeDestinationRoot(destinationDirectory);
            using var reader = new SquashFileSystemReader(stream);

            int countedEntries = 0;
            int totalFiles = CountSquashFsEntries(reader, "", ref countedEntries, budget.MaxTotalEntries, 0);

            int[] counter = new int[] { 0 };
            byte[] sharedBuffer = new byte[64 * 1024];
            ExtractDiscUtilsDirectory(reader, "", fullDestDir, onProgress, counter, totalFiles, budget, sharedBuffer, 0);
        }

        internal static string NormalizeDestinationRoot(string destinationDirectory)
        {
            string fullDestDir = Path.GetFullPath(destinationDirectory);
            if (!fullDestDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullDestDir += Path.DirectorySeparatorChar;
            }
            return fullDestDir;
        }

        internal static string EnsureSafeDestinationPath(string fullDestDir, string entryRelativePath)
        {
            return EnsureSafeDestinationPath(fullDestDir, entryRelativePath, PathPrefixComparison);
        }

        internal static string EnsureSafeDestinationPath(string fullDestDir, string entryRelativePath, StringComparison comparison)
        {
            string normalizedRel = entryRelativePath
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)
                .TrimStart(Path.DirectorySeparatorChar);

            if (string.IsNullOrWhiteSpace(normalizedRel) || normalizedRel == ".")
            {
                return fullDestDir;
            }

            string destPath = Path.GetFullPath(Path.Combine(fullDestDir, normalizedRel));
            bool inside = destPath.StartsWith(fullDestDir, comparison) ||
                          string.Equals(destPath + Path.DirectorySeparatorChar, fullDestDir, comparison);
            if (!inside)
            {
                throw new InvalidOperationException($"Malicious archive entry detected escaping target folder: {entryRelativePath}");
            }
            return destPath;
        }

        private static int CountSquashFsEntries(SquashFileSystemReader reader, string currentDir, ref int totalEntries, int maxEntries, int depth)
        {
            if (depth > MaxArchiveDirectoryDepth)
            {
                throw new InvalidOperationException($"Archive directory nesting exceeds maximum depth ({MaxArchiveDirectoryDepth}).");
            }

            int filesCount = 0;
            foreach (var _ in reader.GetFiles(currentDir))
            {
                filesCount++;
                totalEntries++;
                if (totalEntries > maxEntries)
                {
                    throw new InvalidOperationException($"Archive exceeds maximum allowed entry count ({maxEntries}).");
                }
            }

            foreach (var dir in reader.GetDirectories(currentDir))
            {
                totalEntries++;
                if (totalEntries > maxEntries)
                {
                    throw new InvalidOperationException($"Archive exceeds maximum allowed entry count ({maxEntries}).");
                }
                filesCount += CountSquashFsEntries(reader, dir, ref totalEntries, maxEntries, depth + 1);
            }

            return filesCount;
        }

        private void ExtractDiscUtilsDirectory(
            SquashFileSystemReader reader,
            string currentDir,
            string fullDestDir,
            Action<int, int, string>? onProgress,
            int[] counter,
            int totalFiles,
            ExtractionBudget budget,
            byte[] sharedBuffer,
            int depth)
        {
            if (depth > budget.MaxDepth)
            {
                throw new InvalidOperationException($"Archive directory nesting exceeds maximum depth ({budget.MaxDepth}).");
            }

            var files = reader.GetFiles(currentDir);
            foreach (var file in files)
            {
                budget.ChargeEntry(file);
                counter[0]++;
                onProgress?.Invoke(counter[0], totalFiles, file);

                string relative = file.Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (string.IsNullOrWhiteSpace(relative) || relative == ".") continue;

                string dest = EnsureSafeDestinationPath(fullDestDir, relative);
                if (string.Equals(dest, fullDestDir, PathPrefixComparison) || Directory.Exists(dest)) continue;

                string? parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                Stream src;
                try
                {
                    src = reader.OpenFile(file, FileMode.Open, FileAccess.Read);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is NotSupportedException || ex is IOException)
                {
                    // Skip broken symlinks or special device/FIFO inodes inside SquashFS images
                    continue;
                }

                using (src)
                using (var dst = File.Create(dest))
                {
                    CopyStreamWithLimit(src, dst, sharedBuffer, budget, compressedLength: 0, entryName: file);
                }
            }

            var subDirs = reader.GetDirectories(currentDir);
            foreach (var dir in subDirs)
            {
                budget.ChargeEntry(dir);
                string safeSubDir = EnsureSafeDestinationPath(fullDestDir, dir);
                Directory.CreateDirectory(safeSubDir);
                ExtractDiscUtilsDirectory(reader, dir, fullDestDir, onProgress, counter, totalFiles, budget, sharedBuffer, depth + 1);
            }
        }

        private void ExtractStream(Stream stream, string destinationDirectory, ExtractionBudget budget, Action<int, int, string>? onProgress)
        {
            Directory.CreateDirectory(destinationDirectory);
            string fullDestDir = NormalizeDestinationRoot(destinationDirectory);

            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            int total = archive.Entries.Count;
            if (total > budget.MaxTotalEntries)
            {
                throw new InvalidOperationException($"Archive exceeds maximum allowed entry count ({budget.MaxTotalEntries}).");
            }

            int current = 0;
            byte[] sharedBuffer = new byte[64 * 1024];

            foreach (var entry in archive.Entries)
            {
                budget.ChargeEntry(entry.FullName);
                current++;
                onProgress?.Invoke(current, total, entry.FullName);

                string destPath = EnsureSafeDestinationPath(fullDestDir, entry.FullName);

                if (string.IsNullOrEmpty(entry.Name) ||
                    entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                    entry.FullName.EndsWith("\\", StringComparison.Ordinal) ||
                    string.Equals(destPath, fullDestDir, PathPrefixComparison))
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }

                // Quick upfront header check (still enforced against actual streamed bytes below!)
                if (entry.CompressedLength > 0 &&
                    entry.Length > LargeEntryRatioCheckThreshold &&
                    (entry.Length / entry.CompressedLength) > MaxCompressionRatioForLargeEntry)
                {
                    throw new InvalidOperationException($"Suspicious compression ratio detected for archive entry: {entry.FullName}");
                }

                string? parent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                using var entryStream = entry.Open();
                using var destStream = File.Create(destPath);
                CopyStreamWithLimit(entryStream, destStream, sharedBuffer, budget, entry.CompressedLength, entry.FullName);
            }
        }

        private static void CopyStreamWithLimit(
            Stream src,
            Stream dst,
            byte[] buffer,
            ExtractionBudget budget,
            long compressedLength,
            string entryName)
        {
            long entryActualBytes = 0;
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                entryActualBytes += read;
                budget.ChargeBytes(read, entryName);

                // Enforce compression ratio against ACTUAL decompressed bytes (catches spoofed ZIP header lengths)
                if (compressedLength > 0 &&
                    entryActualBytes > LargeEntryRatioCheckThreshold &&
                    (entryActualBytes / compressedLength) > MaxCompressionRatioForLargeEntry)
                {
                    throw new InvalidOperationException($"Suspicious compression ratio detected during decompression of '{entryName}'.");
                }

                dst.Write(buffer, 0, read);
            }
        }

        private static readonly HashSet<string> PreCompressedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".woff2", ".mp4", ".webm", ".zip", ".wgt", ".gz", ".br"
        };

        public void CreateArchiveFromDirectory(string sourceDirectory, string destinationArchiveFilePath, bool excludeLicenseAndSpm = false)
        {
            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException($"Source directory not found: {sourceDirectory}");

            string? parent = Path.GetDirectoryName(destinationArchiveFilePath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            if (File.Exists(destinationArchiveFilePath))
            {
                File.Delete(destinationArchiveFilePath);
            }

            string normalizedRoot = Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            using var archive = ZipFile.Open(destinationArchiveFilePath, ZipArchiveMode.Create);
            foreach (var filePath in Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(filePath);
                if (excludeLicenseAndSpm && ShouldStripPath(filePath, fileName))
                    continue;

                string relPath = filePath.Substring(normalizedRoot.Length + 1).Replace('\\', '/');
                string ext = Path.GetExtension(fileName);
                var level = !string.IsNullOrEmpty(ext) && PreCompressedExtensions.Contains(ext)
                    ? CompressionLevel.NoCompression
                    : CompressionLevel.Fastest;
                archive.CreateEntryFromFile(filePath, relPath, level);
            }
        }

        private static bool ShouldStripPath(string fullPath, string fileName)
        {
            return fullPath.EndsWith(".license", StringComparison.OrdinalIgnoreCase) ||
                   fileName.Equals("widget.license", StringComparison.OrdinalIgnoreCase) ||
                   fullPath.EndsWith(".spm", StringComparison.OrdinalIgnoreCase);
        }

        private static bool ShouldStripEntry(ZipArchiveEntry entry)
        {
            return entry.FullName.EndsWith(".license", StringComparison.OrdinalIgnoreCase) ||
                   entry.Name.Equals("widget.license", StringComparison.OrdinalIgnoreCase) ||
                   entry.FullName.EndsWith(".spm", StringComparison.OrdinalIgnoreCase);
        }

        public void StripLicenseEntriesFromArchive(string archiveFilePath)
        {
            if (string.IsNullOrEmpty(archiveFilePath) || !File.Exists(archiveFilePath))
                return;

            try
            {
                // Cheap read-only scan first: skip opening ZipArchiveMode.Update (which buffers & rewrites) if nothing needs stripping
                bool needsStrip = false;
                using (var readArchive = ZipFile.OpenRead(archiveFilePath))
                {
                    foreach (var entry in readArchive.Entries)
                    {
                        if (ShouldStripEntry(entry))
                        {
                            needsStrip = true;
                            break;
                        }
                    }
                }

                if (!needsStrip) return;

                using (var archive = ZipFile.Open(archiveFilePath, ZipArchiveMode.Update))
                {
                    var toRemove = new List<ZipArchiveEntry>();
                    foreach (var entry in archive.Entries)
                    {
                        if (ShouldStripEntry(entry))
                        {
                            toRemove.Add(entry);
                        }
                    }

                    foreach (var entry in toRemove)
                    {
                        entry.Delete();
                    }
                }
            }
            catch
            {
                // Ignore if archive format does not support in-place zip updates
            }
        }
    }
}

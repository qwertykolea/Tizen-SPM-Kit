using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services
{
    public class StorageScannerService : IStorageScannerService
    {
        private const int MaxScanDepth = 32;
        private const int MaxScannedDirectories = 20_000;
        private const int MaxScannedFiles = 200_000;
        public const int MaxOtherFiles = 500;

        private static readonly HashSet<string> ArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".wgt"
        };

        private static readonly string[] IgnoredMountPrefixes = new[]
        {
            "/proc", "/sys", "/dev", "/run", "/etc", "/zone", "/boot", "/factory", "/tmp", "/usr",
            "/opt/GAIA", "/opt/systemrw", "/opt/zone"
        };

        private static readonly string[] IgnoredMountSubstrings = new[]
        {
            "/emps/", "/appbinarymanager/", "/resourcemanager/", "/lost+found"
        };

        internal static bool IsScannableStorageMount(string? rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) return false;
            string norm = rootPath!.Replace('\\', '/').TrimEnd('/');
            if (string.IsNullOrEmpty(norm)) return false; // "/" is never scannable
            if (norm.Equals("/opt/media", StringComparison.OrdinalIgnoreCase) ||
                norm.Equals("/opt", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (IgnoredMountPrefixes.Any(prefix =>
                norm.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            if (IgnoredMountSubstrings.Any(sub =>
                norm.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return false;
            }
            return Server.StorageAccessPolicy.IsStoragePathAllowed(rootPath);
        }

        public Task<IReadOnlyList<DiscoveredStorage>> GetAvailableStoragesAsync()
        {
            return Task.Run<IReadOnlyList<DiscoveredStorage>>(() =>
            {
                var storages = new List<DiscoveredStorage>();
                var mountMap = ReadProcMountsMap();

                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!d.IsReady) continue;
                            string root = d.RootDirectory.FullName;

                            if (!IsScannableStorageMount(root))
                            {
                                continue;
                            }

                            long totalSize = d.TotalSize;
                            if (totalSize == 0)
                            {
                                continue;
                            }

                            long freeSize = d.AvailableFreeSpace;

                            bool isUsb = d.DriveType == DriveType.Removable ||
                                         root.IndexOf("USBDrive", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         root.IndexOf("usb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         root.StartsWith("/media", StringComparison.OrdinalIgnoreCase) ||
                                         root.StartsWith("/opt/media", StringComparison.OrdinalIgnoreCase) ||
                                         root.StartsWith("/mnt/media_rw", StringComparison.OrdinalIgnoreCase);

                            string displayName;
                            if (isUsb)
                            {
                                string folder = Path.GetFileName(root.TrimEnd('/', '\\'));
                                if (string.IsNullOrEmpty(folder)) folder = d.Name;
                                string hwLabel = ResolveUsbHardwareLabel(root, mountMap);
                                displayName = !string.IsNullOrEmpty(hwLabel) ? $"USB: {hwLabel} ({folder})" : $"USB: {folder}";
                            }
                            else
                            {
                                displayName = root == "/" ? "Internal Storage (/)" : $"Internal ({root})";
                            }

                            storages.Add(new DiscoveredStorage
                            {
                                RootPath = root,
                                DisplayName = displayName,
                                DeviceType = isUsb ? StorageDeviceType.UsbExternal : StorageDeviceType.Internal,
                                TotalSizeBytes = totalSize,
                                AvailableSizeBytes = freeSize
                            });
                        }
                        catch { }
                    }

                    // Explicitly probe Tizen/Linux external media mount roots (/opt/media, /media, /mnt/media_rw)
                    string[] mediaRoots = new[] { "/opt/media", "/media", "/mnt/media_rw" };
                    foreach (var mRoot in mediaRoots)
                    {
                        try
                        {
                            if (!Directory.Exists(mRoot)) continue;

                            foreach (var dir in Directory.GetDirectories(mRoot))
                            {
                                try
                                {
                                    string norm = dir.Replace('\\', '/');
                                    string folder = Path.GetFileName(norm.TrimEnd('/'));
                                    if (storages.Any(s => s.RootPath.Equals(norm, StringComparison.OrdinalIgnoreCase) ||
                                        (s.DeviceType == StorageDeviceType.UsbExternal &&
                                         Path.GetFileName(s.RootPath.TrimEnd('/')).Equals(folder, StringComparison.OrdinalIgnoreCase))))
                                        continue;

                                    long total = 0;
                                    long free = 0;
                                    try
                                    {
                                        var di = new DriveInfo(dir);
                                        if (di.IsReady)
                                        {
                                            total = di.TotalSize;
                                            free = di.AvailableFreeSpace;
                                        }
                                    }
                                    catch { }

                                    string hwLabel = ResolveUsbHardwareLabel(norm, mountMap);
                                    string usbTitle = !string.IsNullOrEmpty(hwLabel) ? $"USB: {hwLabel} ({folder})" : $"USB: {folder}";
                                    storages.Add(new DiscoveredStorage
                                    {
                                        RootPath = norm,
                                        DisplayName = usbTitle,
                                        DeviceType = StorageDeviceType.UsbExternal,
                                        TotalSizeBytes = total,
                                        AvailableSizeBytes = free
                                    });
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                }
                catch
                {
                    // Leave list empty rather than adding non-scannable "/"
                }

                // Deduplicate identical roots and USB drive names (e.g. /opt/media/X vs /media/X bind mounts)
                var deduped = new List<DiscoveredStorage>();
                var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenUsbNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var s in storages)
                {
                    if (!seenRoots.Add(s.RootPath)) continue;
                    if (s.DeviceType == StorageDeviceType.UsbExternal)
                    {
                        if (!seenUsbNames.Add(s.DisplayName)) continue;
                    }
                    deduped.Add(s);
                }

                return deduped
                    .OrderByDescending(s => s.DeviceType == StorageDeviceType.UsbExternal)
                    .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            });
        }

        public async Task<ScanResult> ScanStorageAsync(string rootPath, IProgress<string>? progress = null, CancellationToken ct = default, bool includeAllFiles = false)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"Directory not found: {rootPath}");
            }

            string normalizedRoot = LicenseResolver.NormalizeDir(rootPath);
            var result = new ScanResult { RootPath = normalizedRoot };

            await Task.Run(() =>
            {
                var spmFiles = new List<FileInfo>();
                var licenseFiles = new List<LicenseFile>();
                var archiveFiles = new List<DiscoveredArchive>();
                var otherFiles = includeAllFiles ? new List<DiscoveredFile>() : null;

                var dirQueue = new Queue<(string Path, int Depth)>();
                dirQueue.Enqueue((normalizedRoot, 0));
                int visitedDirs = 0;

                while (dirQueue.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (visitedDirs >= MaxScannedDirectories || result.TotalFilesScanned >= MaxScannedFiles)
                        break;

                    var (currentDir, depth) = dirQueue.Dequeue();
                    visitedDirs++;
                    progress?.Report($"Scanning {currentDir}...");

                    try
                    {
                        var dirInfo = new DirectoryInfo(currentDir);

                        if (depth < MaxScanDepth)
                        {
                            foreach (var subDir in dirInfo.EnumerateDirectories())
                            {
                                ct.ThrowIfCancellationRequested();

                                // Skip hidden dirs (.git, .tizen) and symlinks/reparse points (prevents infinite cycles)
                                if (subDir.Name.StartsWith(".", StringComparison.Ordinal))
                                    continue;
                                if ((subDir.Attributes & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                dirQueue.Enqueue((subDir.FullName, depth + 1));
                            }
                        }

                        foreach (var file in dirInfo.EnumerateFiles())
                        {
                            ct.ThrowIfCancellationRequested();
                            if (result.TotalFilesScanned >= MaxScannedFiles)
                                break;

                            result.TotalFilesScanned++;

                            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                                continue;

                            string ext = file.Extension;
                            bool isPackage = string.Equals(ext, ".spm", StringComparison.OrdinalIgnoreCase) ||
                                             string.Equals(ext, ".tmg", StringComparison.OrdinalIgnoreCase);

                            if (isPackage)
                            {
                                spmFiles.Add(file);
                            }
                            else
                            {
                                bool isLicense = string.Equals(ext, ".license", StringComparison.OrdinalIgnoreCase);
                                bool isArchive = ArchiveExtensions.Contains(ext);
                                if (isLicense)
                                {
                                    licenseFiles.Add(new LicenseFile(file.FullName));
                                }
                                else if (isArchive)
                                {
                                    long aLen = 0;
                                    try { aLen = file.Length; } catch { }
                                    archiveFiles.Add(new DiscoveredArchive
                                    {
                                        FilePath = file.FullName,
                                        FileName = file.Name,
                                        SizeBytes = aLen,
                                        Extension = ext.ToLowerInvariant()
                                    });
                                }

                                if (otherFiles != null && !isArchive)
                                {
                                    if (otherFiles.Count < MaxOtherFiles)
                                    {
                                        long fLen = 0;
                                        try { fLen = file.Length; } catch { }
                                        otherFiles.Add(new DiscoveredFile
                                        {
                                            FilePath = file.FullName,
                                            FileName = file.Name,
                                            SizeBytes = fLen,
                                            Extension = ext.ToLowerInvariant()
                                        });
                                    }
                                    else
                                    {
                                        result.OtherFilesTruncated = true;
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Ignore permission errors in system subfolders
                    }
                    catch (DirectoryNotFoundException)
                    {
                        // Directory deleted or disconnected mid-scan
                    }
                    catch (IOException)
                    {
                        // Ignore filesystem I/O errors on removable drives
                    }
                    catch (Exception)
                    {
                        // Gracefully skip unreadable directories
                    }
                }

                result.Licenses = licenseFiles;
                result.Archives = archiveFiles;
                if (otherFiles != null)
                {
                    otherFiles.Sort((a, b) => string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase));
                    result.OtherFiles = otherFiles;
                }

                // Match licenses to SPM / TMG packages using pre-indexed O(P + L) LicenseResolver
                var licenseIndex = LicenseResolver.BuildIndex(normalizedRoot, licenseFiles);
                foreach (var file in spmFiles)
                {
                    ct.ThrowIfCancellationRequested();

                    long fileLen = 0;
                    try { fileLen = file.Length; } catch { }
                    var package = new SpmPackage(file.FullName, fileLen);

                    string fileDir = LicenseResolver.NormalizeDir(file.DirectoryName);
                    string relDir = "";
                    if (fileDir.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        relDir = fileDir.Substring(normalizedRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    }
                    package.RelativeDirectory = relDir;

                    // Detect whether a .tmg/.spm file is a readable archive container (SquashFS or ZIP)
                    if (string.Equals(file.Extension, ".tmg", StringComparison.OrdinalIgnoreCase) && fileLen >= 4)
                    {
                        package.IsArchiveContainer = HasArchiveMagicHeader(file.FullName);
                    }

                    package.MatchedLicense = licenseIndex.Resolve(file.FullName);
                    result.Packages.Add(package);
                }
            }, ct).ConfigureAwait(false);

            return result;
        }

        private static bool HasArchiveMagicHeader(string filePath)
        {
            try
            {
                byte[] magic = new byte[4];
                using var fs = File.OpenRead(filePath);
                if (fs.Read(magic, 0, 4) < 4) return false;

                // ZIP: PK\x03\x04
                if (magic[0] == 0x50 && magic[1] == 0x4B && magic[2] == 0x03 && magic[3] == 0x04)
                    return true;
                // SquashFS little-endian ("hsqs") or big-endian ("sqsh")
                if ((magic[0] == 0x68 && magic[1] == 0x73 && magic[2] == 0x71 && magic[3] == 0x73) ||
                    (magic[0] == 0x73 && magic[1] == 0x71 && magic[2] == 0x73 && magic[3] == 0x68))
                    return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Resolves the physical USB drive vendor &amp; model (e.g. "Kingston DataTraveler 3.0")
        /// by mapping mountPoint via /proc/mounts to /sys/block/sdX/device.
        /// </summary>
        public static string ResolveUsbHardwareLabel(string mountPoint)
        {
            if (string.IsNullOrWhiteSpace(mountPoint)) return string.Empty;
            return ResolveUsbHardwareLabel(mountPoint, ReadProcMountsMap());
        }

        private static string ResolveUsbHardwareLabel(string mountPoint, Dictionary<string, string>? mountsMap)
        {
            if (string.IsNullOrWhiteSpace(mountPoint) || mountsMap == null || mountsMap.Count == 0)
                return string.Empty;

            try
            {
                string normMount = mountPoint.TrimEnd('/');
                if (!mountsMap.TryGetValue(normMount, out string? dev) || string.IsNullOrEmpty(dev))
                    return string.Empty;

                if (!dev.StartsWith("/dev/sd", StringComparison.OrdinalIgnoreCase))
                    return string.Empty;

                string devName = Path.GetFileName(dev); // e.g. sda1
                string block = devName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'); // e.g. sda
                string sysDev = $"/sys/block/{block}/device";
                if (!Directory.Exists(sysDev)) return string.Empty;

                string vendor = File.Exists($"{sysDev}/vendor") ? File.ReadAllText($"{sysDev}/vendor").Trim() : "";
                string model = File.Exists($"{sysDev}/model") ? File.ReadAllText($"{sysDev}/model").Trim() : "";
                return $"{vendor} {model}".Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static Dictionary<string, string>? ReadProcMountsMap()
        {
            try
            {
                if (!File.Exists("/proc/mounts")) return null;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines("/proc/mounts"))
                {
                    var parts = line.Split(' ');
                    if (parts.Length < 2) continue;
                    string dev = parts[0];
                    string mnt = UnescapeProcMountPath(parts[1]).TrimEnd('/');
                    if (!string.IsNullOrEmpty(mnt) && !map.ContainsKey(mnt))
                    {
                        map[mnt] = dev;
                    }
                }
                return map;
            }
            catch
            {
                return null;
            }
        }

        internal static string UnescapeProcMountPath(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf('\\') < 0) return raw;
            var bytes = new List<byte>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '\\' && i + 3 < raw.Length &&
                    raw[i + 1] >= '0' && raw[i + 1] <= '7' &&
                    raw[i + 2] >= '0' && raw[i + 2] <= '7' &&
                    raw[i + 3] >= '0' && raw[i + 3] <= '7')
                {
                    int val = ((raw[i + 1] - '0') << 6) | ((raw[i + 2] - '0') << 3) | (raw[i + 3] - '0');
                    bytes.Add((byte)val);
                    i += 3;
                }
                else
                {
                    byte[] charBytes = Encoding.UTF8.GetBytes(new[] { raw[i] });
                    bytes.AddRange(charBytes);
                }
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
    }
}

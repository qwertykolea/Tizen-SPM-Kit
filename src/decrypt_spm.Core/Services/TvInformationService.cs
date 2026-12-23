using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services.Detectors;

namespace decrypt_spm.Core.Services
{
    public class TvInformationService
    {
        private static readonly long Tier2TtlTicks = Stopwatch.Frequency * 180; // 3 minutes (installed apps, serial retry)
        private static readonly long Tier3TtlTicks = Stopwatch.Frequency * 10;  // 10 seconds (live telemetry)

        private readonly object _cacheLock = new object();

        // Tier 1: boot-immutable hardware/OS/factory/Samsung API snapshot
        private TvInfoModel? _staticSnapshot;
        private bool _samsungApiPopulated;

        // Tier 2: slow-changing installed apps list
        private List<TvAppInfo>? _cachedAppDetails;
        private long _tier2ExpiryTicks;

        // Tier 3: live telemetry response cache
        private TvInfoModel? _cachedInfo;
        private long _tier3ExpiryTicks;

        public void InvalidateCache()
        {
            lock (_cacheLock)
            {
                _cachedInfo = null;
                _tier3ExpiryTicks = 0;
            }
        }

        public (string cpuPercent, int ramUsedPercent, long usedRamMb, long totalRamMb) GetQuickMetrics()
        {
            return CpuAndMemoryDetector.GetQuickMetrics();
        }

        public void SetCachedSerial(string serial)
        {
            SerialNumberResolver.SetCachedSerial(serial);
            InvalidateCache();
        }

        public static string? TryRefreshSerialFromUpnp(bool ignoreCooldown = false)
        {
            return SerialNumberResolver.TryRefreshSerialFromUpnp(ignoreCooldown);
        }

        public TvInfoModel GetTvInformation(int serverPort = AppConstants.DefaultHttpPort)
        {
            lock (_cacheLock)
            {
                long now = Stopwatch.GetTimestamp();
                if (_cachedInfo != null && _cachedInfo.Port == serverPort && now < _tier3ExpiryTicks)
                {
                    if (string.IsNullOrEmpty(_cachedInfo.SystemSettings.SerialNumber))
                    {
                        string? freshSn = SerialNumberResolver.GetCachedOrSavedSerial();
                        if (!string.IsNullOrEmpty(freshSn))
                        {
                            _cachedInfo.SystemSettings.SerialNumber = freshSn!;
                            if (_staticSnapshot != null) _staticSnapshot.SystemSettings.SerialNumber = freshSn!;
                        }
                    }
                    return _cachedInfo;
                }

                var info = BuildTvInformation(serverPort, now);
                _cachedInfo = info;
                _tier3ExpiryTicks = Stopwatch.GetTimestamp() + Tier3TtlTicks;
                return info;
            }
        }

        /// <summary>
        /// Lightweight header summary for TV UI (/api/tv-info?summary=1).
        /// Avoids scanning 400+ installed apps or enumerating all NICs/devices/drives.
        /// </summary>
        public TvInfoModel GetTvSummaryInformation(int serverPort = AppConstants.DefaultHttpPort)
        {
            lock (_cacheLock)
            {
                long now = Stopwatch.GetTimestamp();
                if (_cachedInfo != null && _cachedInfo.Port == serverPort && now < _tier3ExpiryTicks)
                {
                    if (string.IsNullOrEmpty(_cachedInfo.SystemSettings.SerialNumber))
                    {
                        string? freshSn = SerialNumberResolver.GetCachedOrSavedSerial();
                        if (!string.IsNullOrEmpty(freshSn))
                        {
                            _cachedInfo.SystemSettings.SerialNumber = freshSn!;
                            if (_staticSnapshot != null) _staticSnapshot.SystemSettings.SerialNumber = freshSn!;
                        }
                    }
                    return _cachedInfo;
                }

                EnsureStaticSnapshot(now, allowApiRetry: now >= _tier2ExpiryTicks);
                string primaryIp = LocalNetworkInfo.GetPrimaryIpAddress();
                var s = _staticSnapshot!;
                var ss = s.SystemSettings;
                return new TvInfoModel
                {
                    Port = serverPort,
                    ModelName = s.ModelName,
                    ExactModelName = s.ExactModelName,
                    DisplayDiagonal = s.DisplayDiagonal,
                    FirmwareVersion = s.FirmwareVersion,
                    PlatformVersion = s.PlatformVersion,
                    ActiveIps = primaryIp,
                    SystemSettings = new TvSystemSettingsInfo
                    {
                        SerialNumber = ss.SerialNumber,
                        FirmwareVersion = ss.FirmwareVersion
                    }
                };
            }
        }

        private void EnsureStaticSnapshot(long nowTicks, bool allowApiRetry)
        {
            if (_staticSnapshot == null)
            {
                var snap = new TvInfoModel
                {
                    ProcessorCount = Environment.ProcessorCount,
                    Hostname = Environment.MachineName,
                    OsDescription = RuntimeInformation.OSDescription,
                    Architecture = RuntimeInformation.OSArchitecture.ToString(),
                    FrameworkDescription = RuntimeInformation.FrameworkDescription,
                    DrmStatus = DetectDrmStatus()
                };

                SamsungApiDetector.Detect(snap);
                _samsungApiPopulated = !string.IsNullOrEmpty(snap.ExactModelName);
                SamsungSystemDetector.DetectStatic(snap);
                CpuAndMemoryDetector.DetectStatic(snap);
                _staticSnapshot = snap;
            }
            else if (allowApiRetry && !_samsungApiPopulated)
            {
                SamsungApiDetector.Detect(_staticSnapshot);
                if (!string.IsNullOrEmpty(_staticSnapshot.ExactModelName))
                {
                    _samsungApiPopulated = true;
                    SamsungSystemDetector.DetectStatic(_staticSnapshot);
                }
            }

            string? cachedSn = SerialNumberResolver.GetCachedOrSavedSerial();
            if (!string.IsNullOrEmpty(cachedSn))
            {
                _staticSnapshot.SystemSettings.SerialNumber = cachedSn!;
            }
            else if (allowApiRetry)
            {
                SamsungSystemDetector.RefreshSerial(_staticSnapshot);
            }
        }

        private TvInfoModel BuildTvInformation(int serverPort, long nowTicks)
        {
            bool tier2Due = _cachedAppDetails == null || nowTicks >= _tier2ExpiryTicks;

            // Tier 1: collect boot-immutable hardware/OS/factory data once (retry Samsung API on Tier 2 if boot raced it)
            EnsureStaticSnapshot(nowTicks, allowApiRetry: tier2Due);

            // Tier 2: slow-changing installed apps (SQLite + directory scans) cached for 3 minutes
            if (tier2Due)
            {
                var appsModel = new TvInfoModel();
                InstalledAppsDetector.Detect(appsModel);
                _cachedAppDetails = appsModel.InstalledAppDetails;
                _tier2ExpiryTicks = Stopwatch.GetTimestamp() + Tier2TtlTicks;
            }

            // Copy Tier 1 & Tier 2 into a fresh snapshot before running Tier 3 live telemetry
            var info = CloneStaticAndTier2(_staticSnapshot!, serverPort);

            // Tier 3: live CPU/RAM/network/Wi-Fi/devices/storage telemetry (5s cache)
            CpuAndMemoryDetector.DetectDynamic(info);
            NetworkDiagnosticsDetector.Detect(info);
            WifiDiagnosticsDetector.Detect(info);
            ConnectedDevicesDetector.Detect(info);
            DetectStorageDrives(info);

            return info;
        }

        private TvInfoModel CloneStaticAndTier2(TvInfoModel s, int serverPort)
        {
            var ss = s.SystemSettings;
            return new TvInfoModel
            {
                Port = serverPort,
                ModelName = s.ModelName,
                ExactModelName = s.ExactModelName,
                DeviceFriendlyName = s.DeviceFriendlyName,
                DisplayDiagonal = s.DisplayDiagonal,
                DisplayResolution = s.DisplayResolution,
                ScreenResolution = s.ScreenResolution,
                CountryCode = s.CountryCode,
                RegionName = s.RegionName,
                Language = s.Language,
                TizenId = s.TizenId,
                SoCPlatform = s.SoCPlatform,
                DeveloperMode = s.DeveloperMode,
                NetworkType = s.NetworkType,
                WifiSsid = s.WifiSsid,
                WifiMac = s.WifiMac,
                SmartHubAgreement = s.SmartHubAgreement,
                SupportedFeatures = s.SupportedFeatures,
                FirmwareVersion = s.FirmwareVersion,
                FirmwareBuild = s.FirmwareBuild,
                PlatformVersion = s.PlatformVersion,
                OsDescription = s.OsDescription,
                KernelVersion = s.KernelVersion,
                Architecture = s.Architecture,
                ProcessorCount = s.ProcessorCount,
                CpuHardware = s.CpuHardware,
                GpuHardware = s.GpuHardware,
                VideoDecoders = s.VideoDecoders,
                AudioHardware = s.AudioHardware,
                CpuBogoMips = s.CpuBogoMips,
                CpuFeatures = s.CpuFeatures,
                Hostname = s.Hostname,
                FrameworkDescription = s.FrameworkDescription,
                DrmStatus = s.DrmStatus,
                EmmcModel = s.EmmcModel,
                EmmcVendor = s.EmmcVendor,
                EmmcDate = s.EmmcDate,
                EmmcWear = s.EmmcWear,
                EmmcHealth = s.EmmcHealth,
                MicomController = s.MicomController,
                PanelLinkStatus = s.PanelLinkStatus,
                InstalledAppDetails = _cachedAppDetails != null ? new List<TvAppInfo>(_cachedAppDetails) : new List<TvAppInfo>(),
                SystemSettings = new TvSystemSettingsInfo
                {
                    ModelName = ss.ModelName,
                    ProductionDate = ss.ProductionDate,
                    SerialNumber = ss.SerialNumber,
                    FirmwareVersion = ss.FirmwareVersion,
                    FirmwareCode = ss.FirmwareCode,
                    ModelInfo = ss.ModelInfo,
                    LocationSet = ss.LocationSet,
                    MacAddress = ss.MacAddress,
                    AmpPeqVersion = ss.AmpPeqVersion,
                    FactoryDataVersion = ss.FactoryDataVersion,
                    TconDataVersion = ss.TconDataVersion
                }
            };
        }

        private static string DetectDrmStatus()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return "Mock / Desktop";
            }

            bool hasLib = File.Exists("/usr/lib/libappdrm.so.0") ||
                          File.Exists("/lib/libappdrm.so.0") ||
                          File.Exists("/usr/lib64/libappdrm.so.0");
            bool hasKeyStore = Directory.Exists("/mnt/drm");

            if (hasLib && hasKeyStore) return "Hardware DRM Active (libappdrm)";
            if (hasLib) return "Hardware DRM Ready (libappdrm)";
            if (hasKeyStore) return "DRM Keystore Present";
            return "Unavailable";
        }

        private static void DetectStorageDrives(TvInfoModel info)
        {
            var drives = new List<TvStorageDriveInfo>();
            var seenMounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        string mount = d.RootDirectory.FullName;
                        if (!IsRelevantDrive(mount) || !seenMounts.Add(mount)) continue;

                        long total = d.TotalSize;
                        long free = d.AvailableFreeSpace;
                        long used = Math.Max(0, total - free);
                        int usedPct = total > 0 ? (int)((used * 100) / total) : 0;
                        bool isExt = mount.StartsWith("/opt/media", StringComparison.OrdinalIgnoreCase) ||
                                     d.DriveType == DriveType.Removable;

                        drives.Add(new TvStorageDriveInfo
                        {
                            Name = GetFriendlyDriveTitle(mount),
                            MountPoint = mount,
                            FileSystemType = string.IsNullOrEmpty(d.DriveFormat) ? "ext4" : d.DriveFormat,
                            TotalSpace = Formatting.FormatBytes(total),
                            FreeSpace = Formatting.FormatBytes(free),
                            UsedPercent = usedPct,
                            IsExternal = isExt
                        });
                    }
                    catch { }
                }
            }
            catch { }

            // Fallback checking known Tizen paths + any dynamically mounted /opt/media/* USB volumes
            if (drives.Count == 0)
            {
                var checkPaths = new List<string> { "/", "/opt/usr/home/owner/content", "/opt/media", "/mnt/drm", "/tmp" };
                try
                {
                    if (Directory.Exists("/opt/media"))
                    {
                        foreach (var sub in Directory.EnumerateDirectories("/opt/media"))
                        {
                            checkPaths.Insert(2, sub);
                        }
                    }
                }
                catch { }
                foreach (var p in checkPaths)
                {
                    try
                    {
                        if (Directory.Exists(p) && seenMounts.Add(p))
                        {
                            var di = new DriveInfo(p);
                            if (di.IsReady)
                            {
                                long total = di.TotalSize;
                                long free = di.AvailableFreeSpace;
                                long used = Math.Max(0, total - free);
                                drives.Add(new TvStorageDriveInfo
                                {
                                    Name = GetFriendlyDriveTitle(p),
                                    MountPoint = p,
                                    FileSystemType = string.IsNullOrEmpty(di.DriveFormat) ? "ext4" : di.DriveFormat,
                                    TotalSpace = Formatting.FormatBytes(total),
                                    FreeSpace = Formatting.FormatBytes(free),
                                    UsedPercent = total > 0 ? (int)((used * 100) / total) : 0,
                                    IsExternal = p.StartsWith("/opt/media", StringComparison.OrdinalIgnoreCase)
                                });
                            }
                        }
                    }
                    catch { }
                }
            }

            // If any USB mount under /opt/media/ exists, remove redundant root /opt/media
            if (drives.Any(d => d.MountPoint.StartsWith("/opt/media/", StringComparison.OrdinalIgnoreCase)))
            {
                drives.RemoveAll(d => d.MountPoint.Equals("/opt/media", StringComparison.OrdinalIgnoreCase));
            }

            // Sort: External USB drives first, then user content, then system partitions
            info.StorageDrives = drives
                .OrderByDescending(d => d.IsExternal)
                .ThenBy(d => d.MountPoint, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool IsRelevantDrive(string mountPoint)
        {
            if (string.IsNullOrEmpty(mountPoint)) return false;
            if (mountPoint.Contains("/emps/") || mountPoint.Contains("/appbinarymanager/") || mountPoint.Contains("/resourcemanager/")) return false;
            if (mountPoint == "/" || mountPoint == "/mnt/drm" || mountPoint == "/tmp") return true;
            if (mountPoint.StartsWith("/opt/media", StringComparison.OrdinalIgnoreCase)) return true;
            if (mountPoint.Equals("/opt/usr/home/owner/content", StringComparison.OrdinalIgnoreCase)) return true;
            if (mountPoint.Equals("/opt/usr", StringComparison.OrdinalIgnoreCase)) return true;
            if (mountPoint.StartsWith("/media", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string GetFriendlyDriveTitle(string mountPoint)
        {
            if (mountPoint == "/") return "Root System (/)";
            if (mountPoint.StartsWith("/opt/media/", StringComparison.OrdinalIgnoreCase))
            {
                string trimmed = mountPoint.TrimEnd('/');
                string folder = Path.GetFileName(trimmed);
                string hwLabel = StorageScannerService.ResolveUsbHardwareLabel(trimmed);
                return !string.IsNullOrEmpty(hwLabel) ? $"USB: {hwLabel} ({folder})" : $"USB Flash Drive ({folder})";
            }
            if (mountPoint.Equals("/opt/media", StringComparison.OrdinalIgnoreCase)) return "External Media Root";
            if (mountPoint.Equals("/opt/usr/home/owner/content", StringComparison.OrdinalIgnoreCase)) return "User Apps & Storage (/content)";
            if (mountPoint.Equals("/opt/usr", StringComparison.OrdinalIgnoreCase)) return "User Partition (/opt/usr)";
            if (mountPoint.Equals("/mnt/drm", StringComparison.OrdinalIgnoreCase)) return "Hardware DRM Key Storage (/mnt/drm)";
            if (mountPoint.Equals("/tmp", StringComparison.OrdinalIgnoreCase)) return "Scratch Temp (/tmp)";
            return mountPoint;
        }
    }
}

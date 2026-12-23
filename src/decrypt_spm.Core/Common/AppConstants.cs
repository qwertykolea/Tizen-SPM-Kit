using System;
using System.Collections.Generic;
using System.IO;

namespace decrypt_spm.Core.Common
{
    public static class AppConstants
    {
        public const string AppId = "tizenspmkt";
        public const string AppName = "Tizen SPM Kit";
        public static string AppVersion => BuildInfo.Version;
        public static string BuildTimeUtc => BuildInfo.BuildTimestampUtc;
        public const int DefaultHttpPort = 8088;

        private static string? _configuredDataDir;
        private static volatile string? _cachedDataDir;
        private static volatile bool _cachedDataDirWritable;
        private static readonly object _dataDirLock = new object();

        /// <summary>
        /// Registers the Tizen runtime writable data directory (Current.DirectoryInfo.Data)
        /// so history, telemetry caches, and settings persist reliably inside the app sandbox.
        /// </summary>
        public static void ConfigureDataDirectory(string? dataDir)
        {
            if (!string.IsNullOrWhiteSpace(dataDir))
            {
                lock (_dataDirLock)
                {
                    _configuredDataDir = dataDir;
                    _cachedDataDir = null;
                    _cachedDataDirWritable = false;
                }
            }
        }

        public static string GetDataDirectory()
        {
            string? cached = _cachedDataDir;
            if (!string.IsNullOrEmpty(cached)) return cached!;

            lock (_dataDirLock)
            {
                if (!string.IsNullOrEmpty(_cachedDataDir)) return _cachedDataDir!;

                string[] candidates = new[]
                {
                    _configuredDataDir ?? string.Empty,
                    $"/opt/usr/home/owner/apps_rw/{AppId}/data",
                    $"/opt/usr/home/owner/apps_data/{AppId}/data",
                    BuildLocalAppDataCandidate()
                };

                foreach (var dir in candidates)
                {
                    if (IsDirectoryWritable(dir))
                    {
                        _cachedDataDirWritable = true;
                        _cachedDataDir = dir;
                        return dir;
                    }
                }

                string fallback = Path.GetTempPath();
                _cachedDataDirWritable = IsDirectoryWritable(fallback);
                _cachedDataDir = fallback;
                return fallback;
            }
        }

        public static bool IsDataDirectoryWritable()
        {
            string dir = GetDataDirectory();
            return _cachedDataDirWritable && !string.IsNullOrEmpty(dir) && Directory.Exists(dir);
        }

        private static string BuildLocalAppDataCandidate()
        {
            try
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(baseDir))
                    return Path.Combine(baseDir, "TizenSpmKit");
            }
            catch { }
            return string.Empty;
        }

        private static bool IsDirectoryWritable(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write_probe");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string HistoryFilePath => Path.Combine(GetDataDirectory(), "spm_history.json");

        /// <summary>
        /// Approved filesystem root prefixes for /api/scan to prevent Path Traversal vulnerabilities.
        /// </summary>
        public static readonly string[] AllowedScanRoots = new[]
        {
            "/opt/media",
            "/media",
            "/mnt/media_rw",
            "/mnt",
            "/opt/usr/home/owner/content",
            "/opt/usr/media",
            "/opt/storage",
            "/var/run/media",
            "/mnt/drm"
        };
    }
}

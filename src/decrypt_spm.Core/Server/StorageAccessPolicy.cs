using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Server
{
    /// <summary>
    /// Enforces path traversal protection, removable USB delete sandboxing,
    /// LAN/loopback CORS rules, disk space guards, and download filename sanitization.
    /// </summary>
    public static class StorageAccessPolicy
    {
        private static readonly string[] RemovableUsbMountContainers = new[]
        {
            "/opt/media/",
            "/media/",
            "/mnt/media_rw/",
            "/var/run/media/"
        };

        internal static bool IsAllowedHostHeader(string? hostHeader)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return true; // HTTP/1.0 clients may omit Host
            string raw = hostHeader!.Trim();
            if (raw.IndexOf('\r') >= 0 || raw.IndexOf('\n') >= 0 || raw.IndexOf('/') >= 0) return false;

            string host;
            if (raw.StartsWith("[", StringComparison.Ordinal))
            {
                int closeBracket = raw.IndexOf(']');
                if (closeBracket <= 1) return false;
                host = raw.Substring(1, closeBracket - 1);
            }
            else
            {
                int colon = raw.LastIndexOf(':');
                host = colon > 0 ? raw.Substring(0, colon) : raw;
            }

            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host, out _);
        }

        internal static bool IsLoopbackAddress(IPAddress? address)
        {
            if (address == null) return false;
            if (IPAddress.IsLoopback(address)) return true;
            if (address.IsIPv4MappedToIPv6) return IPAddress.IsLoopback(address.MapToIPv4());
            return false;
        }

        internal static bool IsAllowedCorsOrigin(string origin, IPAddress? remoteAddress = null, string? requestHost = null)
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            string trimmed = origin.Trim();
            if (trimmed.IndexOf('\r') >= 0 || trimmed.IndexOf('\n') >= 0) return false;

            // Only trust opaque "null" / file:// / Tizen widget:// / app:// / tizen:// / wgt:// origins when the request comes from local loopback
            if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("app://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("widget://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("tizen://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("wgt://", StringComparison.OrdinalIgnoreCase))
            {
                return IsLoopbackAddress(remoteAddress);
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
                return false;

            if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string host = uri.Host;
            if (host.Equals("tizenspmkit", StringComparison.OrdinalIgnoreCase))
            {
                return IsLoopbackAddress(remoteAddress);
            }

            // Same-origin match against request Host header (prevents LAN-to-LAN CSRF from unrelated devices)
            if (!string.IsNullOrWhiteSpace(requestHost))
            {
                string reqHostOnly = ExtractHostWithoutPort(requestHost!);
                if (!string.IsNullOrEmpty(reqHostOnly) &&
                    host.Equals(reqHostOnly, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // Always allow local loopback origin when request comes from loopback (TV UI wgt/index.html)
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                (IPAddress.TryParse(host, out IPAddress? ip) && IsLoopbackAddress(ip)))
            {
                return remoteAddress == null || IsLoopbackAddress(remoteAddress);
            }

            return false;
        }

        private static string ExtractHostWithoutPort(string hostHeader)
        {
            string raw = hostHeader.Trim();
            if (raw.StartsWith("[", StringComparison.Ordinal))
            {
                int close = raw.IndexOf(']');
                return close > 1 ? raw.Substring(1, close - 1) : string.Empty;
            }
            int colon = raw.LastIndexOf(':');
            return colon > 0 ? raw.Substring(0, colon) : raw;
        }

        public static bool IsStoragePathAllowed(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string trimmed = path!.Trim();
                if (trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                    trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    return false;
                }

                string fullPath = Path.GetFullPath(trimmed).Replace('\\', '/').TrimEnd('/');
                if (string.IsNullOrEmpty(fullPath) || fullPath == "/")
                {
                    return false;
                }

                string unixComparable = fullPath.Length >= 2 && fullPath[1] == ':'
                    ? fullPath.Substring(2)
                    : fullPath;
                if (unixComparable.Equals("/etc", StringComparison.OrdinalIgnoreCase) || unixComparable.StartsWith("/etc/", StringComparison.OrdinalIgnoreCase) ||
                    unixComparable.Equals("/sys", StringComparison.OrdinalIgnoreCase) || unixComparable.StartsWith("/sys/", StringComparison.OrdinalIgnoreCase) ||
                    unixComparable.Equals("/proc", StringComparison.OrdinalIgnoreCase) || unixComparable.StartsWith("/proc/", StringComparison.OrdinalIgnoreCase) ||
                    unixComparable.Equals("/dev", StringComparison.OrdinalIgnoreCase) || unixComparable.StartsWith("/dev/", StringComparison.OrdinalIgnoreCase) ||
                    unixComparable.Equals("/root", StringComparison.OrdinalIgnoreCase) || unixComparable.StartsWith("/root/", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (fullPath.StartsWith("//", StringComparison.Ordinal) ||
                    (fullPath.Length <= 3 && fullPath.EndsWith(":", StringComparison.Ordinal)))
                {
                    return false;
                }

                if (EnforceLinuxUsbRootsOverride == false || !RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    return true;
                }

                foreach (var root in AppConstants.AllowedScanRoots)
                {
                    string r = root.TrimEnd('/');
                    if (fullPath.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                        fullPath.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        internal static bool? EnforceLinuxUsbRootsOverride;

        public static bool IsStorageDeletePathAllowed(string? path)
        {
            return IsStorageDeletePathAllowed(path, EnforceLinuxUsbRootsOverride ?? RuntimeInformation.IsOSPlatform(OSPlatform.Linux));
        }

        internal static bool IsStorageDeletePathAllowed(string? path, bool enforceLinuxUsbRoots)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string trimmed = path!.Trim();
                if (trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                    trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    return false;
                }

                if (enforceLinuxUsbRoots)
                {
                    string normalized = NormalizePosixPath(trimmed);
                    if (string.IsNullOrEmpty(normalized)) return false;

                    foreach (var container in RemovableUsbMountContainers)
                    {
                        if (normalized.StartsWith(container, StringComparison.OrdinalIgnoreCase))
                        {
                            string remainder = normalized.Substring(container.Length);
                            int slashIdx = remainder.IndexOf('/');
                            return slashIdx > 0 && slashIdx < remainder.Length - 1;
                        }
                    }
                    return false;
                }

                if (!IsStoragePathAllowed(trimmed)) return false;
                string full = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string? root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !string.IsNullOrEmpty(full) && !string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsStorageWriteDirAllowed(string? path)
        {
            return IsStorageWriteDirAllowed(path, EnforceLinuxUsbRootsOverride ?? RuntimeInformation.IsOSPlatform(OSPlatform.Linux));
        }

        internal static bool IsStorageWriteDirAllowed(string? path, bool enforceLinuxUsbRoots)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string trimmed = path!.Trim();
                if (trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                    trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    return false;
                }

                if (enforceLinuxUsbRoots)
                {
                    string normalized = NormalizePosixPath(trimmed);
                    if (string.IsNullOrEmpty(normalized)) return false;

                    foreach (var container in RemovableUsbMountContainers)
                    {
                        if (normalized.StartsWith(container, StringComparison.OrdinalIgnoreCase))
                        {
                            string remainder = normalized.Substring(container.Length).Trim('/');
                            return remainder.Length > 0;
                        }
                    }
                    return false;
                }

                if (!IsStoragePathAllowed(trimmed)) return false;
                string full = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string? root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !string.IsNullOrEmpty(full) && !string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string? ValidateNewFolderName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string trimmed = name!.Trim().TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 120 || trimmed == "." || trimmed == "..")
            {
                return null;
            }

            foreach (char c in trimmed)
            {
                if (c < 0x20 || c == '/' || c == '\\' || c == ':' || c == '*' ||
                    c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                {
                    return null;
                }
            }
            return trimmed;
        }

        public static string? ResolveSafeUploadTargetPath(string targetDir, string? rawRelativePath, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(targetDir) || string.IsNullOrWhiteSpace(rawRelativePath))
            {
                error = "Missing upload target directory or file name.";
                return null;
            }

            string trimmedRel = rawRelativePath!.Trim();
            if (trimmedRel.IndexOf(':') >= 0)
            {
                error = "Invalid upload file path.";
                return null;
            }

            string[] rawParts = trimmedRel.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (rawParts.Length == 0)
            {
                error = "Missing upload file name.";
                return null;
            }

            var safeParts = new List<string>(rawParts.Length);
            foreach (string rawPart in rawParts)
            {
                string part = rawPart.Trim();
                if (part == "." || part == "..")
                {
                    error = "Path traversal segments are not allowed.";
                    return null;
                }

                var sb = new StringBuilder(part.Length);
                foreach (char c in part)
                {
                    if (c < 0x20 || c == '<' || c == '>' || c == ':' ||
                        c == '"' || c == '|' || c == '?' || c == '*')
                    {
                        sb.Append('_');
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                string clean = sb.ToString().TrimEnd('.', ' ');
                if (string.IsNullOrEmpty(clean) || clean == "." || clean == "..")
                {
                    error = "Invalid file or folder name in upload path.";
                    return null;
                }
                safeParts.Add(clean);
            }

            string fullBase = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string combined = fullBase;
            foreach (string seg in safeParts)
            {
                combined = Path.Combine(combined, seg);
            }
            string fullDest = Path.GetFullPath(combined);

            if (!fullDest.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                error = "Resolved upload path escapes target folder.";
                return null;
            }
            return fullDest;
        }

        internal static (bool Sufficient, string? ErrorMessage) CheckFreeDiskSpace(string? directoryPath, long requiredBytes, string label)
        {
            if (requiredBytes <= 0 || string.IsNullOrWhiteSpace(directoryPath))
            {
                return (true, null);
            }

            try
            {
                string full = Path.GetFullPath(directoryPath!);
                string? driveTarget = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? full : Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(driveTarget)) return (true, null);

                var di = new DriveInfo(driveTarget!);
                if (!di.IsReady || di.TotalSize <= 0) return (true, null);

                long avail = di.AvailableFreeSpace;
                if (avail < requiredBytes)
                {
                    return (false, $"Insufficient free space on {label}: need ~{Formatting.FormatBytes(requiredBytes)}, available {Formatting.FormatBytes(avail)}.");
                }
            }
            catch { }

            return (true, null);
        }

        public static string SanitizeDownloadFileName(string? name)
        {
            string baseName = Path.GetFileName((name ?? string.Empty).Trim());
            var sb = new StringBuilder(baseName.Length);
            foreach (char c in baseName)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_')
                {
                    sb.Append(c);
                }
                else if (c == ' ')
                {
                    sb.Append('_');
                }
            }
            string clean = sb.ToString().Trim('.');
            return string.IsNullOrEmpty(clean) ? "download.bin" : clean;
        }

        private static string NormalizePosixPath(string rawPath)
        {
            string normalized = rawPath.Replace('\\', '/');
            if (!normalized.StartsWith("/", StringComparison.Ordinal)) return string.Empty;

            var segments = new List<string>();
            foreach (var part in normalized.Split('/'))
            {
                if (string.IsNullOrEmpty(part) || part == ".") continue;
                if (part == "..")
                {
                    if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                }
                else
                {
                    segments.Add(part);
                }
            }
            return segments.Count == 0 ? "/" : "/" + string.Join("/", segments);
        }
    }
}

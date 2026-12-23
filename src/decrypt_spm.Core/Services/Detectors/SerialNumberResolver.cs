using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    /// <summary>
    /// Resolves and persists the Samsung TV hardware serial number across local cache,
    /// UPnP endpoints, native Tizen system_info / vconf, factory logs, and kernel/sysfs.
    /// </summary>
    public static class SerialNumberResolver
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Regex UpnpSerialTagRegex = new Regex(@"<serialNumber[^>]*>([^<]+)</serialNumber>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UpnpSerialCapRegex = new Regex(@"SerialNumber=([A-Za-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex KeyedSerialRegex = new Regex(@"(?i)(?:SN|Serial|SerialNumber|serial_number|serialno)\s*[:=]\s*([0-9A-Za-z]{10,20})", RegexOptions.Compiled);
        private static readonly Regex CodeSerialRegex = new Regex(@"\b(0[A-Z0-9]{13,15})\b", RegexOptions.Compiled);
        private static readonly Regex CmdlineSerialRegex = new Regex(@"(?:androidboot\.serialno|serialno|sn)=([^\s]+)", RegexOptions.Compiled);

        private static readonly HashSet<string> SkippedBinaryExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".db", ".sqlite", ".sqlite3", ".bin", ".so", ".gz", ".zip", ".tar",
            ".p12", ".pfx", ".der", ".pem", ".crt", ".key", ".png", ".jpg", ".jpeg", ".bmp", ".ttf", ".otf"
        };

        private static readonly object _serialLock = new object();
        private static string? _cachedSerial;
        private static long _serialNegativeCooldownUntilTicks;
        private static readonly long SerialNegativeCooldownTicks = Stopwatch.Frequency * 300; // 5 minutes

        private static string GetSerialFilePath() => Path.Combine(AppConstants.GetDataDirectory(), "tv_serial.txt");

        public static void SetCachedSerial(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return;
            string trimmed = serial.Trim();

            bool unchanged;
            lock (_serialLock)
            {
                unchanged = string.Equals(_cachedSerial, trimmed, StringComparison.Ordinal);
                _cachedSerial = trimmed;
                _serialNegativeCooldownUntilTicks = 0;
            }

            try
            {
                string filePath = GetSerialFilePath();
                if (unchanged && File.Exists(filePath))
                {
                    return;
                }

                if (File.Exists(filePath))
                {
                    string existingOnDisk = File.ReadAllText(filePath).Trim();
                    if (string.Equals(existingOnDisk, trimmed, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(filePath, trimmed, Utf8NoBom);
            }
            catch { }
        }

        public static string? GetCachedOrSavedSerial()
        {
            lock (_serialLock)
            {
                if (!string.IsNullOrEmpty(_cachedSerial)) return _cachedSerial;
            }

            try
            {
                string filePath = GetSerialFilePath();
                if (File.Exists(filePath))
                {
                    string saved = File.ReadAllText(filePath).Trim();
                    if (IsValidSerial(saved))
                    {
                        lock (_serialLock) { _cachedSerial = saved; }
                        return saved;
                    }
                }
            }
            catch { }
            return null;
        }

        public static string? TryRefreshSerialFromUpnp(bool ignoreCooldown = false)
        {
            string? existing = GetCachedOrSavedSerial();
            if (!string.IsNullOrEmpty(existing)) return existing;

            if (!ignoreCooldown && IsInNegativeCooldown())
            {
                return null;
            }

            try
            {
                string primaryIp = LocalNetworkInfo.GetPrimaryIpAddress();
                var candidateUrls = new List<string>();
                if (!string.IsNullOrEmpty(primaryIp) && primaryIp != "127.0.0.1")
                {
                    candidateUrls.Add($"http://{primaryIp}:9110/ip_control");
                    candidateUrls.Add($"http://{primaryIp}:9119/screen_sharing");
                    candidateUrls.Add($"http://{primaryIp}:9197/dmr");
                }
                candidateUrls.Add("http://127.0.0.1:9110/ip_control");
                candidateUrls.Add("http://127.0.0.1:9119/screen_sharing");
                candidateUrls.Add("http://127.0.0.1:9197/dmr");

                foreach (var url in candidateUrls)
                {
                    string? xml = LocalHttpClient.GetString(url, 400);
                    if (string.IsNullOrEmpty(xml)) continue;

                    var snMatch = UpnpSerialTagRegex.Match(xml);
                    if (snMatch.Success)
                    {
                        string sn = snMatch.Groups[1].Value.Trim();
                        if (IsValidSerial(sn))
                        {
                            SetCachedSerial(sn);
                            return sn;
                        }
                    }

                    var capMatch = UpnpSerialCapRegex.Match(xml);
                    if (capMatch.Success)
                    {
                        string sn = capMatch.Groups[1].Value.Trim();
                        if (IsValidSerial(sn))
                        {
                            SetCachedSerial(sn);
                            return sn;
                        }
                    }
                }
            }
            catch { }

            if (!ignoreCooldown)
            {
                StartNegativeCooldown();
            }

            return null;
        }

        internal static void TryReadSerial(TvSystemSettingsInfo ss)
        {
            if (!string.IsNullOrEmpty(ss.SerialNumber)) return;

            string? savedOrCached = GetCachedOrSavedSerial();
            if (!string.IsNullOrEmpty(savedOrCached))
            {
                ss.SerialNumber = savedOrCached!;
                return;
            }

            if (IsInNegativeCooldown())
            {
                return;
            }

            // 1. Try Native Tizen System Info API (fast, no network I/O)
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    string[] sysInfoKeys = new[]
                    {
                        "http://tizen.org/system/platform.communication_info.serial_number",
                        "http://tizen.org/system/serial_number",
                        "http://samsung.com/system/serial_number",
                        "http://samsung.com/system/sn",
                        "http://samsung.com/tv/serial_number"
                    };

                    foreach (var k in sysInfoKeys)
                    {
                        int ret = SystemInfoGetPlatformString(k, out IntPtr ptr);
                        if (ret == 0 && ptr != IntPtr.Zero)
                        {
                            string val;
                            try
                            {
                                val = Marshal.PtrToStringAnsi(ptr)?.Trim() ?? "";
                            }
                            finally
                            {
                                LibcFree(ptr);
                            }

                            if (IsValidSerial(val))
                            {
                                SetCachedSerial(val);
                                ss.SerialNumber = val;
                                return;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Try Samsung vconf database (C signature: char *vconf_get_str(const char *in_key))
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    string[] vconfKeys = new[]
                    {
                        "db/menu/serial_number",
                        "db/sys/serial_number",
                        "db/factory/serial_number",
                        "db/tv/serial_number",
                        "db/menu/sn",
                        "db/sys/sn",
                        "db/factory/sn",
                        "db/setting/serial_number",
                        "db/setting/sn",
                        "memory/factory/serial_number",
                        "memory/menu/serial_number",
                        "memory/private/system/serial_number",
                        "db/factory/set_serial",
                        "db/factory/main_serial"
                    };

                    foreach (var key in vconfKeys)
                    {
                        IntPtr vptr = VconfGetStr(key);
                        if (vptr != IntPtr.Zero)
                        {
                            string val;
                            try
                            {
                                val = Marshal.PtrToStringAnsi(vptr)?.Trim() ?? "";
                            }
                            finally
                            {
                                LibcFree(vptr);
                            }

                            if (IsValidSerial(val))
                            {
                                SetCachedSerial(val);
                                ss.SerialNumber = val;
                                return;
                            }
                        }
                    }
                }
            }
            catch { }

            // 3. Inspect Samsung Factory & Provisioning text logs & files
            try
            {
                string[] searchDirs = new[]
                {
                    "/opt/share/org.tizen.factory/data",
                    "/opt/share/org.tizen.factory",
                    "/opt/usr/share/org.tizen.factory/data",
                    "/opt/share/org.tizen.setting",
                    "/opt/share/com.samsung.tv.setting",
                    "/opt/etc",
                    "/factory"
                };

                foreach (var dir in searchDirs)
                {
                    if (!Directory.Exists(dir)) continue;

                    foreach (var f in Directory.GetFiles(dir))
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            if (fi.Length == 0 || fi.Length > 256 * 1024) continue;
                            string ext = Path.GetExtension(f);
                            if (!string.IsNullOrEmpty(ext) && SkippedBinaryExtensions.Contains(ext)) continue;

                            string content = ExtractSearchableText(File.ReadAllBytes(f));

                            var snMatch = KeyedSerialRegex.Match(content);
                            if (snMatch.Success)
                            {
                                string val = snMatch.Groups[1].Value.Trim();
                                if (IsValidSerial(val))
                                {
                                    SetCachedSerial(val);
                                    ss.SerialNumber = val;
                                    return;
                                }
                            }

                            var codeMatch = CodeSerialRegex.Match(content);
                            if (codeMatch.Success)
                            {
                                string val = codeMatch.Groups[1].Value.Trim();
                                if (IsValidSerial(val))
                                {
                                    SetCachedSerial(val);
                                    ss.SerialNumber = val;
                                    return;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // 4. Inspect Kernel / Sysfs / Device-Tree (never block _cacheLock with UPnP network I/O)
            try
            {
                string[] candidatePaths = new[]
                {
                    "/proc/device-tree/serial-number",
                    "/proc/device-tree/system-serial",
                    "/sys/firmware/devicetree/base/serial-number",
                    "/sys/firmware/devicetree/base/system-serial",
                    "/sys/devices/soc0/serial_number",
                    "/sys/devices/virtual/dmi/id/product_serial",
                    "/sys/class/dmi/id/product_serial",
                    "/sys/class/dmi/id/chassis_serial",
                    "/sys/class/dmi/id/board_serial"
                };

                foreach (var path in candidatePaths)
                {
                    try
                    {
                        if (File.Exists(path))
                        {
                            string val = File.ReadAllText(path).Trim('\0', '\r', '\n', ' ');
                            if (IsValidSerial(val))
                            {
                                SetCachedSerial(val);
                                ss.SerialNumber = val;
                                return;
                            }
                        }
                    }
                    catch { }
                }

                if (Directory.Exists("/proc/device-tree"))
                {
                    try
                    {
                        var dtCandidates = new List<string>();
                        dtCandidates.AddRange(Directory.GetFiles("/proc/device-tree", "*serial*", SearchOption.TopDirectoryOnly));
                        foreach (var sub in Directory.EnumerateDirectories("/proc/device-tree"))
                        {
                            try { dtCandidates.AddRange(Directory.GetFiles(sub, "*serial*", SearchOption.TopDirectoryOnly)); }
                            catch { }
                        }
                        foreach (var entry in dtCandidates)
                        {
                            try
                            {
                                string val = File.ReadAllText(entry).Trim('\0', '\r', '\n', ' ');
                                if (IsValidSerial(val))
                                {
                                    SetCachedSerial(val);
                                    ss.SerialNumber = val;
                                    return;
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                if (File.Exists("/proc/cmdline"))
                {
                    string cmdline = File.ReadAllText("/proc/cmdline");
                    var m = CmdlineSerialRegex.Match(cmdline);
                    if (m.Success)
                    {
                        string val = m.Groups[1].Value.Trim();
                        if (IsValidSerial(val))
                        {
                            SetCachedSerial(val);
                            ss.SerialNumber = val;
                            return;
                        }
                    }
                }
            }
            catch { }

            StartNegativeCooldown();
        }

        internal static bool IsValidSerial(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value!.Trim();
            if (trimmed.Length < 8 ||
                trimmed.EndsWith("RCR", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("0000000000", StringComparison.Ordinal) ||
                trimmed.Equals("1111111111", StringComparison.Ordinal) ||
                trimmed.Equals("1234567890", StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }

        private static bool IsInNegativeCooldown()
        {
            lock (_serialLock)
            {
                return _serialNegativeCooldownUntilTicks > 0 &&
                       Stopwatch.GetTimestamp() < _serialNegativeCooldownUntilTicks;
            }
        }

        private static void StartNegativeCooldown()
        {
            lock (_serialLock)
            {
                _serialNegativeCooldownUntilTicks = Stopwatch.GetTimestamp() + SerialNegativeCooldownTicks;
            }
        }

        internal static string ExtractSearchableText(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var sb = new StringBuilder(data.Length);
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                sb.Append(b == 0 ? ' ' : (char)b);
            }
            return sb.ToString();
        }

        [DllImport("libcapi-system-info.so.0", EntryPoint = "system_info_get_platform_string", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Cdecl)]
        private static extern int SystemInfoGetPlatformString(string key, out IntPtr value);

        [DllImport("libvconf.so.0", EntryPoint = "vconf_get_str", CharSet = CharSet.Ansi, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr VconfGetStr(string in_key);

        [DllImport("libc.so.6", EntryPoint = "free", CallingConvention = CallingConvention.Cdecl)]
        private static extern void LibcFree(IntPtr ptr);
    }
}

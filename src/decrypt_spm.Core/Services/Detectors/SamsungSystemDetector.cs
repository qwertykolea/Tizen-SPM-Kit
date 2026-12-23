using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class SamsungSystemDetector
    {
        private static readonly Regex FwBuildRegex = new Regex(@"-(\d+)(?:\.\d+)?", RegexOptions.Compiled);
        private static readonly Regex IsoDateRegex = new Regex(@"(20\d{2})-(\d{2})-(\d{2})T", RegexOptions.Compiled);
        private static readonly Regex OsBuildDateRegex = new Regex(@"BUILD_ID=[^\r\n]*?20(\d{2})(\d{2})(\d{2})", RegexOptions.Compiled);
        private static readonly Regex SimpleDateRegex = new Regex(@"20(\d{2})-(\d{2})-(\d{2})", RegexOptions.Compiled);

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;
            DetectStatic(info);
            RefreshSerial(info);
        }

        internal static void DetectStatic(TvInfoModel info)
        {
            if (info == null) return;

            var ss = info.SystemSettings;

            // 1. Model Name (MN)
            if (!string.IsNullOrEmpty(info.ExactModelName))
            {
                ss.ModelName = info.ExactModelName;
            }
            else if (!string.IsNullOrEmpty(info.ModelName))
            {
                ss.ModelName = info.ModelName;
            }

            // 2. Firmware Version (FW), Model Info (MI), Build Date from /etc/prd_info.ini
            string buildDateStr = "";
            try
            {
                if (File.Exists("/etc/prd_info.ini"))
                {
                    string[] lines = File.ReadAllLines("/etc/prd_info.ini");
                    foreach (var line in lines)
                    {
                        var trimmed = line.Trim().TrimEnd(';');
                        if (trimmed.StartsWith("Model=", StringComparison.OrdinalIgnoreCase))
                        {
                            ss.ModelInfo = trimmed.Substring(6).Trim();
                        }
                        else if (trimmed.StartsWith("Version=", StringComparison.OrdinalIgnoreCase))
                        {
                            ss.FirmwareVersion = trimmed.Substring(8).Trim();
                            info.FirmwareVersion = ss.FirmwareVersion;

                            // Extract firmware build number, e.g. "1000" from "T-EXAMPLE-1000.0"
                            var match = FwBuildRegex.Match(ss.FirmwareVersion);
                            if (match.Success)
                            {
                                info.FirmwareBuild = match.Groups[1].Value;
                            }
                        }
                        else if (trimmed.StartsWith("Date=", StringComparison.OrdinalIgnoreCase))
                        {
                            buildDateStr = trimmed.Substring(5).Trim();
                        }
                    }
                }
            }
            catch { }

            // 3. Primary Hardware MAC Address (MA) — dynamically discover NICs under /sys/class/net
            try
            {
                if (Directory.Exists("/sys/class/net"))
                {
                    string? wiredMac = null;
                    string? fallbackMac = null;
                    foreach (var nicDir in Directory.EnumerateDirectories("/sys/class/net"))
                    {
                        try
                        {
                            string nic = Path.GetFileName(nicDir);
                            if (string.IsNullOrEmpty(nic) ||
                                nic.Equals("lo", StringComparison.OrdinalIgnoreCase) ||
                                nic.StartsWith("p2p", StringComparison.OrdinalIgnoreCase) ||
                                nic.StartsWith("sit", StringComparison.OrdinalIgnoreCase) ||
                                nic.StartsWith("tun", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            string addrPath = Path.Combine(nicDir, "address");
                            if (!File.Exists(addrPath)) continue;
                            string rawMac = File.ReadAllText(addrPath).Trim();
                            string cleanMac = rawMac.Replace(":", "").Replace("-", "").ToUpperInvariant();
                            if (cleanMac.Length != 12 || cleanMac == "000000000000") continue;

                            if (nic.StartsWith("eth", StringComparison.OrdinalIgnoreCase) ||
                                nic.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            {
                                wiredMac ??= cleanMac;
                            }
                            else
                            {
                                fallbackMac ??= cleanMac;
                            }
                        }
                        catch { }
                    }
                    if (!string.IsNullOrEmpty(wiredMac ?? fallbackMac))
                    {
                        ss.MacAddress = wiredMac ?? fallbackMac!;
                    }
                }
            }
            catch { }

            // 4. Production Date (PD) from Factory Reset / Provisioning History
            try
            {
                string factoryHistoryPath = "/opt/share/org.tizen.factory/data/resetInfoHistory";
                if (!File.Exists(factoryHistoryPath))
                {
                    factoryHistoryPath = "/opt/share/org.tizen.factory/data/exeInfoHistory";
                }

                if (File.Exists(factoryHistoryPath))
                {
                    string content = File.ReadAllText(factoryHistoryPath);
                    var dateMatch = IsoDateRegex.Match(content);
                    if (dateMatch.Success)
                    {
                        int year = int.Parse(dateMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                        int month = int.Parse(dateMatch.Groups[2].Value, CultureInfo.InvariantCulture);
                        int day = int.Parse(dateMatch.Groups[3].Value, CultureInfo.InvariantCulture);
                        // Standard Samsung Settings format: M/D/YYYY
                        ss.ProductionDate = string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2}", month, day, year);
                    }
                }
            }
            catch { }

            // 5. Firmware Code (FC)
            try
            {
                string dateCompact = "";
                if (File.Exists("/etc/os-release"))
                {
                    string osContent = File.ReadAllText("/etc/os-release");
                    var matchBuild = OsBuildDateRegex.Match(osContent);
                    if (matchBuild.Success)
                    {
                        dateCompact = matchBuild.Groups[1].Value + matchBuild.Groups[2].Value + matchBuild.Groups[3].Value;
                    }
                }

                if (string.IsNullOrEmpty(dateCompact) && !string.IsNullOrEmpty(buildDateStr))
                {
                    var m = SimpleDateRegex.Match(buildDateStr);
                    if (m.Success)
                    {
                        dateCompact = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value;
                    }
                }

                string model = !string.IsNullOrEmpty(ss.ModelInfo) ? ss.ModelInfo : "";
                string fwNum = !string.IsNullOrEmpty(info.FirmwareBuild) ? info.FirmwareBuild : "";
                if (!string.IsNullOrEmpty(model) && !string.IsNullOrEmpty(fwNum) && !string.IsNullOrEmpty(dateCompact))
                {
                    ss.FirmwareCode = $"SWU-OU_{model}_{fwNum}_{dateCompact}";
                }
            }
            catch { }

            // 6. Language & Location Set (LS) — RegionName already includes country code ("US (United States)")
            if (!string.IsNullOrEmpty(info.RegionName))
            {
                ss.LocationSet = info.RegionName;
            }
            else if (!string.IsNullOrEmpty(info.CountryCode))
            {
                ss.LocationSet = info.CountryCode;
            }

            // 7. OS-level Tizen ID (/opt/etc/tizenid) — kept distinct from Samsung SmartHub DI
            try
            {
                if (File.Exists("/opt/etc/tizenid"))
                {
                    string tid = File.ReadAllText("/opt/etc/tizenid").Trim();
                    if (!string.IsNullOrEmpty(tid))
                    {
                        info.TizenId = tid;
                    }
                }
            }
            catch { }

            // 8. Real Factory Calibration Versions (/factory_peq)
            try
            {
                if (File.Exists("/factory_peq/amp/PEQ_VERSION"))
                {
                    ss.AmpPeqVersion = File.ReadAllText("/factory_peq/amp/PEQ_VERSION").Trim();
                }
                if (File.Exists("/factory_peq/factory-data/factory_ver.txt"))
                {
                    ss.FactoryDataVersion = File.ReadAllText("/factory_peq/factory-data/factory_ver.txt").Trim();
                }
                if (File.Exists("/factory_peq/tcon_data/tcon_version.txt"))
                {
                    ss.TconDataVersion = File.ReadAllText("/factory_peq/tcon_data/tcon_version.txt").Trim();
                }
            }
            catch { }

            DetectHardwareHealthAndPanel(info);
        }

        internal static void RefreshSerial(TvInfoModel info)
        {
            if (info == null) return;
            var ss = info.SystemSettings;
            if (string.IsNullOrEmpty(ss.SerialNumber))
            {
                SerialNumberResolver.TryReadSerial(ss);
            }
        }

        private static void DetectHardwareHealthAndPanel(TvInfoModel info)
        {
            try
            {
                string? mmcDir = null;
                if (Directory.Exists("/sys/block"))
                {
                    foreach (var blk in Directory.EnumerateDirectories("/sys/block", "mmcblk*"))
                    {
                        string devPath = Path.Combine(blk, "device");
                        if (Directory.Exists(devPath))
                        {
                            mmcDir = devPath;
                            break;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(mmcDir))
                {
                    if (File.Exists($"{mmcDir}/name"))
                        info.EmmcModel = File.ReadAllText($"{mmcDir}/name").Trim();
                    if (File.Exists($"{mmcDir}/date"))
                        info.EmmcDate = File.ReadAllText($"{mmcDir}/date").Trim();
                    if (File.Exists($"{mmcDir}/manfid"))
                    {
                        string manfRaw = File.ReadAllText($"{mmcDir}/manfid").Trim();
                        string vendor = manfRaw.ToLowerInvariant() switch
                        {
                            "0x000011" or "0x11" => "Toshiba / Kioxia",
                            "0x000015" or "0x15" => "Samsung",
                            "0x000045" or "0x45" => "SanDisk / WD",
                            "0x000090" or "0x90" => "SK Hynix",
                            "0x0000fe" or "0xfe" => "Micron",
                            _ => "eMMC"
                        };
                        info.EmmcVendor = $"{vendor} ({manfRaw})";
                    }
                    if (File.Exists($"{mmcDir}/life_time"))
                    {
                        string lt = File.ReadAllText($"{mmcDir}/life_time").Trim();
                        var parts = lt.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length > 0)
                        {
                            string? typeA = ParseEmmcLifeTimeBucket(parts[0]);
                            string? typeB = parts.Length > 1 ? ParseEmmcLifeTimeBucket(parts[1]) : null;

                            if (typeA != null && typeB != null && !string.Equals(typeA, typeB, StringComparison.Ordinal))
                            {
                                info.EmmcWear = $"SLC {typeA} / MLC {typeB} ({lt})";
                            }
                            else if (typeA != null || typeB != null)
                            {
                                info.EmmcWear = $"{typeA ?? typeB} ({lt})";
                            }
                            else
                            {
                                info.EmmcWear = lt;
                            }
                        }
                    }
                    if (File.Exists($"{mmcDir}/pre_eol_info"))
                    {
                        string eol = File.ReadAllText($"{mmcDir}/pre_eol_info").Trim();
                        string status = eol.ToLowerInvariant() switch
                        {
                            "0x01" or "0x1" => "Normal (<80% reserved blocks used)",
                            "0x02" or "0x2" => "Warning (80% reserved blocks used)",
                            "0x03" or "0x3" => "Urgent (90%+ reserved blocks used)",
                            _ => eol
                        };
                        info.EmmcHealth = status;
                    }
                }
            }
            catch { }

            try
            {
                if (File.Exists("/sys/class/rtc/rtc0/name"))
                {
                    string rtc = File.ReadAllText("/sys/class/rtc/rtc0/name").Trim();
                    var first = rtc.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    if (first.Length > 0) info.MicomController = first[0];
                }
            }
            catch { }

            try
            {
                if (Directory.Exists("/sys/class/drm"))
                {
                    foreach (var dir in Directory.GetDirectories("/sys/class/drm"))
                    {
                        try
                        {
                            string conn = Path.GetFileName(dir);
                            if (!conn.Contains("-")) continue;
                            string statusPath = Path.Combine(dir, "status");
                            if (!File.Exists(statusPath)) continue;
                            string st = File.ReadAllText(statusPath).Trim();
                            if (st.Equals("connected", StringComparison.OrdinalIgnoreCase))
                            {
                                string dpmsPath = Path.Combine(dir, "dpms");
                                string dpms = File.Exists(dpmsPath) ? File.ReadAllText(dpmsPath).Trim() : "";
                                string label = conn.StartsWith("card0-", StringComparison.OrdinalIgnoreCase) ? conn.Substring(6) : conn;
                                info.PanelLinkStatus = !string.IsNullOrEmpty(dpms) ? $"{label} Connected • DPMS {dpms}" : $"{label} Connected";
                                break;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static string? ParseEmmcLifeTimeBucket(string rawHex)
        {
            string hex = rawHex.Replace("0x", "").Replace("0X", "");
            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int val) && val >= 1 && val <= 11)
            {
                return val <= 10
                    ? string.Format(CultureInfo.InvariantCulture, "{0}–{1}% used", (val - 1) * 10, val * 10)
                    : ">100% (Exceeded)";
            }
            return null;
        }
    }
}

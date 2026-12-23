using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class CpuAndMemoryDetector
    {
        private static readonly Regex KernelVersionRegex = new Regex(@"Linux version ([^\s]+)", RegexOptions.Compiled);
        private static readonly Regex PlatformProcessorRegex = new Regex(@"platform:tizen\.org/system/platform\.processor:string\s+([^\r\n]+)", RegexOptions.Compiled);
        private static readonly Stopwatch AppUptimeStopwatch = Stopwatch.StartNew();

        private static long _lastIdleTime;
        private static long _lastTotalTime;
        private static double? _lastValidCpuPercent;
        private static long _lastQuickMetricsTicks;
        private static (string cpuPercent, int ramUsedPercent, long usedRamMb, long totalRamMb) _cachedQuickMetrics;
        private static string _cachedQuickMetricsJson = "{\"cpuUsagePercent\":\"\",\"ramUsedPercent\":0,\"usedRamMb\":0,\"totalRamMb\":0}";
        private static readonly long QuickMetricsCacheTicks = Stopwatch.Frequency; // 1000 ms
        private static readonly object _metricsLock = new object();

        private static double? SampleCpuUsagePercent()
        {
            lock (_metricsLock)
            {
                try
                {
                    if (!File.Exists("/proc/stat"))
                        return _lastValidCpuPercent;

                    string firstLine = File.ReadLines("/proc/stat").FirstOrDefault() ?? "";
                    if (!firstLine.StartsWith("cpu ", StringComparison.Ordinal))
                        return _lastValidCpuPercent;

                    var parts = firstLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5)
                        return _lastValidCpuPercent;

                    long user = long.Parse(parts[1], CultureInfo.InvariantCulture);
                    long nice = long.Parse(parts[2], CultureInfo.InvariantCulture);
                    long system = long.Parse(parts[3], CultureInfo.InvariantCulture);
                    long idle = long.Parse(parts[4], CultureInfo.InvariantCulture);
                    long iowait = parts.Length > 5 ? long.Parse(parts[5], CultureInfo.InvariantCulture) : 0;
                    long irq = parts.Length > 6 ? long.Parse(parts[6], CultureInfo.InvariantCulture) : 0;
                    long softirq = parts.Length > 7 ? long.Parse(parts[7], CultureInfo.InvariantCulture) : 0;

                    long currentIdle = idle + iowait;
                    long currentTotal = user + nice + system + idle + iowait + irq + softirq;

                    if (_lastTotalTime > 0)
                    {
                        long diffIdle = currentIdle - _lastIdleTime;
                        long diffTotal = currentTotal - _lastTotalTime;
                        if (diffTotal > 0)
                        {
                            double usage = (1.0 - (double)diffIdle / diffTotal) * 100.0;
                            _lastValidCpuPercent = Math.Max(0.0, Math.Min(100.0, usage));
                        }
                    }

                    _lastIdleTime = currentIdle;
                    _lastTotalTime = currentTotal;
                }
                catch { }

                return _lastValidCpuPercent;
            }
        }

        public static (string cpuPercent, int ramUsedPercent, long usedRamMb, long totalRamMb) GetQuickMetrics()
        {
            lock (_metricsLock)
            {
                long now = Stopwatch.GetTimestamp();
                if (_lastQuickMetricsTicks != 0 && (now - _lastQuickMetricsTicks) < QuickMetricsCacheTicks)
                {
                    return _cachedQuickMetrics;
                }

                double? cpuPct = SampleCpuUsagePercent();
                string cpuStr = cpuPct.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0:F0}%", cpuPct.Value)
                    : "";

                int ramPct = 0;
                long usedMb = 0;
                long totalMb = 0;

                try
                {
                    if (File.Exists("/proc/meminfo"))
                    {
                        long totalKb = 0, availKb = 0, freeKb = 0, cachedKb = 0, buffersKb = 0;
                        foreach (var line in File.ReadLines("/proc/meminfo"))
                        {
                            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) totalKb = ParseKb(line);
                            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) availKb = ParseKb(line);
                            else if (line.StartsWith("MemFree:", StringComparison.Ordinal)) freeKb = ParseKb(line);
                            else if (line.StartsWith("Cached:", StringComparison.Ordinal)) cachedKb = ParseKb(line);
                            else if (line.StartsWith("Buffers:", StringComparison.Ordinal)) buffersKb = ParseKb(line);
                        }
                        if (totalKb > 0)
                        {
                            long effectiveFreeKb = availKb > 0 ? availKb : Math.Min(totalKb, freeKb + cachedKb + buffersKb);
                            long usedKb = Math.Max(0, totalKb - effectiveFreeKb);
                            totalMb = totalKb / 1024;
                            usedMb = usedKb / 1024;
                            ramPct = (int)Math.Max(0, Math.Min(100, Math.Round((double)usedKb / totalKb * 100.0)));
                        }
                    }
                }
                catch { }

                _cachedQuickMetrics = (cpuStr, ramPct, usedMb, totalMb);
                _cachedQuickMetricsJson = new JsonObjectBuilder(128)
                    .Field("cpuUsagePercent", cpuStr)
                    .Field("ramUsedPercent", ramPct)
                    .Field("usedRamMb", usedMb)
                    .Field("totalRamMb", totalMb)
                    .ToString();
                _lastQuickMetricsTicks = now;
                return _cachedQuickMetrics;
            }
        }

        public static string GetQuickMetricsJson()
        {
            GetQuickMetrics();
            lock (_metricsLock)
            {
                return _cachedQuickMetricsJson;
            }
        }

        internal static void DetectStatic(TvInfoModel info)
        {
            if (info == null) return;
            DetectTizenRelease(info);
            DetectKernelVersion(info);
            DetectCpuStaticInfo(info);
            DetectGpuAndHardwareAccelerators(info);
            DetectAppCertificate(info);
        }

        internal static void DetectDynamic(TvInfoModel info)
        {
            if (info == null) return;
            DetectCpuFrequencyAndGovernor(info);
            DetectCpuUsage(info);
            DetectThermalZones(info);
            DetectRamInfo(info);
            DetectSystemStats(info);
            DetectAppProcessStats(info);
        }

        private static void DetectTizenRelease(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/etc/tizen-release"))
                {
                    string content = File.ReadAllText("/etc/tizen-release").Trim();
                    if (!string.IsNullOrEmpty(content))
                    {
                        info.PlatformVersion = content;
                    }
                }
                else if (File.Exists("/etc/os-release"))
                {
                    string[] lines = File.ReadAllLines("/etc/os-release");
                    foreach (var line in lines)
                    {
                        if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                        {
                            info.PlatformVersion = line.Substring(12).Trim('"', ' ');
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        private static void DetectKernelVersion(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/version"))
                {
                    string ver = File.ReadAllText("/proc/version").Trim();
                    var match = KernelVersionRegex.Match(ver);
                    if (match.Success)
                    {
                        info.KernelVersion = $"Linux {match.Groups[1].Value}";
                    }
                    else
                    {
                        info.KernelVersion = ver.Length > 60 ? ver.Substring(0, 60) + "..." : ver;
                    }
                }
            }
            catch { }
        }

        private static void DetectCpuStaticInfo(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/cpuinfo"))
                {
                    string[] lines = File.ReadAllLines("/proc/cpuinfo");
                    string? hardware = null;
                    string? bogomips = null;
                    string? features = null;

                    foreach (var line in lines)
                    {
                        if (line.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase))
                        {
                            var parts = line.Split(':');
                            if (parts.Length > 1) hardware = parts[1].Trim();
                        }
                        else if (line.StartsWith("BogoMIPS", StringComparison.OrdinalIgnoreCase) && bogomips == null)
                        {
                            var parts = line.Split(':');
                            if (parts.Length > 1) bogomips = parts[1].Trim();
                        }
                        else if (line.StartsWith("Features", StringComparison.OrdinalIgnoreCase) && features == null)
                        {
                            var parts = line.Split(':');
                            if (parts.Length > 1) features = parts[1].Trim();
                        }
                    }

                    if (!string.IsNullOrEmpty(hardware))
                    {
                        info.CpuHardware = $"{hardware} ({info.Architecture})";
                    }
                    else
                    {
                        info.CpuHardware = $"ARM {info.ProcessorCount}-Core ({info.Architecture})";
                    }

                    try
                    {
                        if (Directory.Exists("/etc/system_info_db"))
                        {
                            foreach (var dbFile in Directory.GetFiles("/etc/system_info_db"))
                            {
                                try
                                {
                                    string dbContent = File.ReadAllText(dbFile);
                                    var m = PlatformProcessorRegex.Match(dbContent);
                                    if (m.Success)
                                    {
                                        string proc = m.Groups[1].Value.Trim();
                                        if (!string.IsNullOrEmpty(proc) && !proc.Equals("none", StringComparison.OrdinalIgnoreCase))
                                        {
                                            if (info.CpuHardware.IndexOf(proc, StringComparison.OrdinalIgnoreCase) < 0)
                                            {
                                                info.CpuHardware = $"{proc} • {info.CpuHardware}";
                                            }
                                            break;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }

                    if (!string.IsNullOrEmpty(bogomips))
                    {
                        info.CpuBogoMips = bogomips!;
                    }

                    if (!string.IsNullOrEmpty(features))
                    {
                        info.CpuFeatures = features!;
                    }
                }
            }
            catch { }
        }

        private static void DetectCpuFrequencyAndGovernor(TvInfoModel info)
        {
            try
            {
                long curFreqKhz = 0, minFreqKhz = 0, maxFreqKhz = 0;
                if (File.Exists("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq"))
                {
                    long.TryParse(File.ReadAllText("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out curFreqKhz);
                }
                if (File.Exists("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_min_freq"))
                {
                    long.TryParse(File.ReadAllText("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_min_freq").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out minFreqKhz);
                }
                if (File.Exists("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq"))
                {
                    long.TryParse(File.ReadAllText("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out maxFreqKhz);
                }

                if (curFreqKhz > 0)
                {
                    string curText = FormatFrequencyKhz(curFreqKhz);
                    if (minFreqKhz > 0 && maxFreqKhz > 0)
                    {
                        string minText = FormatFrequencyKhz(minFreqKhz);
                        string maxText = FormatFrequencyKhz(maxFreqKhz);
                        info.CpuFrequency = $"{curText} (Scaling: {minText} - {maxText})";
                    }
                    else
                    {
                        info.CpuFrequency = curText;
                    }
                }

                string gov = "";
                if (File.Exists("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor"))
                {
                    gov = File.ReadAllText("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor").Trim();
                }

                string availGovs = "";
                if (File.Exists("/sys/devices/system/cpu/cpu0/cpufreq/scaling_available_governors"))
                {
                    availGovs = File.ReadAllText("/sys/devices/system/cpu/cpu0/cpufreq/scaling_available_governors").Trim();
                }

                if (!string.IsNullOrEmpty(gov))
                {
                    info.CpuGovernor = !string.IsNullOrEmpty(availGovs) ? $"{gov} (Modes: {availGovs})" : gov;
                }
            }
            catch { }
        }

        private static string FormatFrequencyKhz(long khz)
        {
            return khz >= 1000000
                ? string.Format(CultureInfo.InvariantCulture, "{0:F2} GHz", khz / 1000000.0)
                : string.Format(CultureInfo.InvariantCulture, "{0} MHz", khz / 1000);
        }

        private static void DetectGpuAndHardwareAccelerators(TvInfoModel info)
        {
            try
            {
                // 1. 3D Graphics Processing Unit (GPU) — check specific architectures BEFORE generic DRIVER=mali
                string gpuUevent = "/sys/class/misc/mali0/device/uevent";
                if (!File.Exists(gpuUevent)) gpuUevent = "/sys/devices/platform/soc/sdp_gpu/uevent";
                if (File.Exists(gpuUevent))
                {
                    string content = File.ReadAllText(gpuUevent);
                    string suffix = content.IndexOf("sdp", StringComparison.OrdinalIgnoreCase) >= 0 ? " (sdpgpu 3D Accelerator)" : "";
                    if (content.IndexOf("mali-valhall", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        info.GpuHardware = $"ARM Mali-Valhall{suffix}";
                    }
                    else if (content.IndexOf("mali-bifrost", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        info.GpuHardware = $"ARM Mali-Bifrost{suffix}";
                    }
                    else if (content.IndexOf("mali-midgard", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        info.GpuHardware = $"ARM Mali-Midgard{suffix}";
                    }
                    else if (content.IndexOf("DRIVER=mali", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        info.GpuHardware = $"ARM Mali{suffix}";
                    }
                }
                else if (Directory.Exists("/sys/class/misc/mali0") || Directory.Exists("/sys/module/mali") || Directory.Exists("/sys/module/mali_kbase"))
                {
                    info.GpuHardware = "ARM Mali Graphics Engine";
                }
                else if (Directory.Exists("/sys/module/pvrsrvkm") || Directory.Exists("/sys/class/misc/pvrsrvkm"))
                {
                    info.GpuHardware = "PowerVR Rogue GPU";
                }
                else if (Directory.Exists("/sys/class/kgsl/kgsl-3d0") || Directory.Exists("/sys/module/kgsl"))
                {
                    info.GpuHardware = "Qualcomm Adreno GPU";
                }

                // 2. Hardware Video Multi-Format Codec (MFC)
                string mfcUevent = "/sys/devices/platform/soc/videodec0/uevent";
                if (File.Exists(mfcUevent))
                {
                    string content = File.ReadAllText(mfcUevent);
                    if (content.IndexOf("sdp-mfc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        content.IndexOf("sdp_mfc", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        info.VideoDecoders = "Samsung SDP Multi-Format Codec (Hardware HEVC / VP9 / AV1 / H.264)";
                    }
                }
                else if (Directory.Exists("/sys/devices/platform/soc/videodec0") || Directory.Exists("/sys/devices/platform/soc/videodec1"))
                {
                    info.VideoDecoders = "Samsung Hardware Multi-Format Video Decoder";
                }

                // 3. Audio Subsystem & Hardware DSP
                if (File.Exists("/proc/asound/cards"))
                {
                    string cardsContent = File.ReadAllText("/proc/asound/cards");
                    var cardList = new List<string>();
                    if (cardsContent.IndexOf("sdpaudio", StringComparison.OrdinalIgnoreCase) >= 0) cardList.Add("Samsung SDP Audio DSP (sdpaudio)");
                    if (cardsContent.IndexOf("AMP", StringComparison.OrdinalIgnoreCase) >= 0) cardList.Add("Hardware Audio AMP");
                    if (cardsContent.IndexOf("sdpcard3", StringComparison.OrdinalIgnoreCase) >= 0) cardList.Add("HDMI eARC/ARC Interface");
                    if (cardsContent.IndexOf("sdpsif", StringComparison.OrdinalIgnoreCase) >= 0) cardList.Add("SIF Broadcast Sound Decoder");

                    if (cardList.Count > 0)
                    {
                        info.AudioHardware = string.Join(" • ", cardList);
                    }
                }
            }
            catch { }
        }

        private static void DetectCpuUsage(TvInfoModel info)
        {
            double? usage = SampleCpuUsagePercent();
            if (usage.HasValue)
            {
                info.CpuUsagePercent = string.Format(CultureInfo.InvariantCulture, "{0:F1}%", usage.Value);
            }
            else if (File.Exists("/proc/stat"))
            {
                info.CpuUsagePercent = "Measuring...";
            }
        }

        private static void DetectRamInfo(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/meminfo"))
                {
                    long totalKb = 0, freeKb = 0, availKb = 0, cachedKb = 0, buffersKb = 0, shmemKb = 0, activeKb = 0;
                    long swapTotalKb = 0, swapFreeKb = 0, dirtyKb = 0, wbKb = 0, anonKb = 0, mappedKb = 0, slabKb = 0, sRecKb = 0;

                    foreach (var line in File.ReadLines("/proc/meminfo"))
                    {
                        if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) totalKb = ParseKb(line);
                        else if (line.StartsWith("MemFree:", StringComparison.Ordinal)) freeKb = ParseKb(line);
                        else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) availKb = ParseKb(line);
                        else if (line.StartsWith("Cached:", StringComparison.Ordinal)) cachedKb = ParseKb(line);
                        else if (line.StartsWith("Buffers:", StringComparison.Ordinal)) buffersKb = ParseKb(line);
                        else if (line.StartsWith("Shmem:", StringComparison.Ordinal)) shmemKb = ParseKb(line);
                        else if (line.StartsWith("Active:", StringComparison.Ordinal)) activeKb = ParseKb(line);
                        else if (line.StartsWith("SwapTotal:", StringComparison.Ordinal)) swapTotalKb = ParseKb(line);
                        else if (line.StartsWith("SwapFree:", StringComparison.Ordinal)) swapFreeKb = ParseKb(line);
                        else if (line.StartsWith("Dirty:", StringComparison.Ordinal)) dirtyKb = ParseKb(line);
                        else if (line.StartsWith("Writeback:", StringComparison.Ordinal)) wbKb = ParseKb(line);
                        else if (line.StartsWith("AnonPages:", StringComparison.Ordinal)) anonKb = ParseKb(line);
                        else if (line.StartsWith("Mapped:", StringComparison.Ordinal)) mappedKb = ParseKb(line);
                        else if (line.StartsWith("Slab:", StringComparison.Ordinal)) slabKb = ParseKb(line);
                        else if (line.StartsWith("SReclaimable:", StringComparison.Ordinal)) sRecKb = ParseKb(line);
                    }

                    if (totalKb > 0)
                    {
                        long effectiveFreeKb = availKb > 0 ? availKb : Math.Min(totalKb, freeKb + cachedKb + buffersKb);
                        long usedKb = Math.Max(0, totalKb - effectiveFreeKb);

                        info.TotalRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", totalKb / 1024);
                        info.FreeRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", freeKb / 1024);
                        info.AvailableRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", effectiveFreeKb / 1024);
                        info.CachedRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", cachedKb / 1024);
                        info.BuffersRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", buffersKb / 1024);
                        info.SharedRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", shmemKb / 1024);
                        info.ActiveRamMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", activeKb / 1024);

                        info.RamUsedPercent = (int)Math.Max(0, Math.Min(100, Math.Round((double)usedKb / totalKb * 100.0)));

                        info.SwapInfo = swapTotalKb > 0
                            ? string.Format(CultureInfo.InvariantCulture, "{0} MB total / {1} MB free", swapTotalKb / 1024, swapFreeKb / 1024)
                            : "Disabled / No Swap";

                        info.MemDirtyAndWriteback = string.Format(CultureInfo.InvariantCulture, "Dirty: {0:F1} MB / Writeback: {1:F1} MB", dirtyKb / 1024.0, wbKb / 1024.0);
                        info.MemAnonAndMapped = string.Format(CultureInfo.InvariantCulture, "Anonymous: {0} MB / Mapped: {1} MB", anonKb / 1024, mappedKb / 1024);
                        info.MemKernelSlab = string.Format(CultureInfo.InvariantCulture, "Kernel Slab: {0} MB (Reclaimable: {1} MB)", slabKb / 1024, sRecKb / 1024);
                    }
                }
            }
            catch { }
        }

        private static void DetectSystemStats(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/uptime"))
                {
                    string upStr = File.ReadAllText("/proc/uptime").Split(' ')[0];
                    if (double.TryParse(upStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double upSecs))
                    {
                        var ts = TimeSpan.FromSeconds(upSecs);
                        info.Uptime = string.Format(CultureInfo.InvariantCulture, "{0}h {1}m {2}s", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
                    }
                }

                if (File.Exists("/proc/loadavg"))
                {
                    string[] parts = File.ReadAllText("/proc/loadavg").Trim().Split(' ');
                    if (parts.Length >= 3)
                    {
                        info.LoadAverages = $"{parts[0]} (1m), {parts[1]} (5m), {parts[2]} (15m)";
                    }
                    if (parts.Length >= 5)
                    {
                        info.ProcessScheduleStats = $"{parts[3]} (active/total threads), last PID: {parts[4]}";
                    }
                }

                info.SystemTime = Formatting.FormatUtcTimestamp(DateTime.UtcNow);
                info.TimeZone = TimeZoneInfo.Local.DisplayName;
            }
            catch { }
        }

        private static void DetectAppProcessStats(TvInfoModel info)
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                info.AppPid = proc.Id;
                info.AppThreads = ReadProcessThreadCount(proc);
                info.AppMemoryMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", proc.WorkingSet64 / (1024 * 1024));

                var appUptime = AppUptimeStopwatch.Elapsed;
                info.AppUptime = string.Format(CultureInfo.InvariantCulture, "{0}h {1}m {2}s", (int)appUptime.TotalHours, appUptime.Minutes, appUptime.Seconds);

                // GC stats
                long gcMem = GC.GetTotalMemory(false);
                info.AppGcMemoryMb = string.Format(CultureInfo.InvariantCulture, "{0} MB", gcMem / (1024 * 1024));
                info.AppGcCollections = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} (Gen0) / {1} (Gen1) / {2} (Gen2)",
                    GC.CollectionCount(0),
                    GC.CollectionCount(1),
                    GC.CollectionCount(2));

                // ThreadPool stats
                ThreadPool.GetAvailableThreads(out int workerAvailable, out _);
                ThreadPool.GetMaxThreads(out int workerMax, out _);
                info.AppThreadPool = string.Format(CultureInfo.InvariantCulture, "{0}/{1} worker threads ({0} available)", workerAvailable, workerMax);

                // SMACK Security Label
                if (File.Exists("/proc/self/attr/current"))
                {
                    string smack = File.ReadAllText("/proc/self/attr/current").Trim('\0', ' ', '\r', '\n');
                    if (!string.IsNullOrEmpty(smack))
                    {
                        info.AppSecurityLabel = $"SMACK Label: {smack}";
                    }
                }

                // OOM Score & oom_score_adj (Linux 0=protected .. 1000=kill first)
                if (File.Exists("/proc/self/oom_score"))
                {
                    string rawScore = File.ReadAllText("/proc/self/oom_score").Trim();
                    string adjSuffix = "";
                    if (File.Exists("/proc/self/oom_score_adj"))
                    {
                        string adj = File.ReadAllText("/proc/self/oom_score_adj").Trim();
                        if (!string.IsNullOrEmpty(adj)) adjSuffix = $", adj {adj}";
                    }
                    string label = FormatOomScoreLabel(rawScore);
                    info.AppOomScore = $"OOM Score: {rawScore} ({label}{adjSuffix})";
                }
            }
            catch { }
        }

        internal static string FormatOomScoreLabel(string rawScore)
        {
            if (!int.TryParse(rawScore, NumberStyles.Integer, CultureInfo.InvariantCulture, out int score))
                return "Unknown";
            if (score <= 100) return "Protected / System";
            if (score <= 400) return "Foreground / Normal";
            if (score <= 700) return "Background";
            return "High Kill Priority (Background Service)";
        }

        internal static void DetectThermalZones(TvInfoModel info)
        {
            try
            {
                const string thermalRoot = "/sys/class/thermal";
                if (!Directory.Exists(thermalRoot)) return;

                var readings = new List<string>();
                foreach (var zoneDir in Directory.EnumerateDirectories(thermalRoot, "thermal_zone*"))
                {
                    if (readings.Count >= 4) break;
                    try
                    {
                        string tempPath = Path.Combine(zoneDir, "temp");
                        if (!File.Exists(tempPath)) continue;
                        string raw = File.ReadAllText(tempPath).Trim();
                        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val))
                            continue;
                        double celsius = Math.Abs(val) > 200 ? val / 1000.0 : val;
                        if (celsius < -20 || celsius > 140) continue;

                        string typePath = Path.Combine(zoneDir, "type");
                        string label = File.Exists(typePath) ? File.ReadAllText(typePath).Trim() : Path.GetFileName(zoneDir);
                        if (string.IsNullOrEmpty(label)) label = Path.GetFileName(zoneDir);
                        readings.Add($"{label}: {celsius.ToString("0.0", CultureInfo.InvariantCulture)}°C");
                    }
                    catch { }
                }

                if (readings.Count > 0)
                {
                    info.ThermalStatus = string.Join(" • ", readings);
                }
            }
            catch { }
        }

        internal static void DetectAppCertificate(TvInfoModel info)
        {
            try
            {
                string? sigPath = FindOwnAuthorSignaturePath();
                if (string.IsNullOrEmpty(sigPath)) return;
                string xml = File.ReadAllText(sigPath!);
                info.AppCertInfo = ParseAuthorSignatureCertificate(xml);
            }
            catch { }
        }

        internal static string ParseAuthorSignatureCertificate(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return string.Empty;
            var match = Regex.Match(xml, @"<X509Certificate>\s*([A-Za-z0-9+/=\r\n\s]+?)\s*</X509Certificate>", RegexOptions.IgnoreCase);
            if (!match.Success) return string.Empty;
            try
            {
                string b64 = Regex.Replace(match.Groups[1].Value, @"\s+", "");
                byte[] raw = Convert.FromBase64String(b64);
                using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(raw);
                string subject = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
                if (string.IsNullOrWhiteSpace(subject)) subject = cert.Subject;
                DateTime expiryUtc = cert.NotAfter.ToUniversalTime();
                int daysLeft = (int)Math.Floor((expiryUtc - DateTime.UtcNow).TotalDays);
                string status = daysLeft < 0 ? "EXPIRED" : $"{daysLeft}d left";
                return $"{subject} • Valid until {expiryUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ({status})";
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string? FindOwnAuthorSignaturePath()
        {
            try
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
                {
                    string cand = Path.Combine(dir.FullName, "author-signature.xml");
                    if (File.Exists(cand)) return cand;
                }
            }
            catch { }
            return null;
        }

        private static int ReadProcessThreadCount(Process proc)
        {
            try
            {
                if (File.Exists("/proc/self/status"))
                {
                    foreach (var line in File.ReadLines("/proc/self/status"))
                    {
                        if (line.StartsWith("Threads:", StringComparison.Ordinal))
                        {
                            long parsed = ParseKb(line);
                            if (parsed > 0 && parsed <= int.MaxValue)
                                return (int)parsed;
                            break;
                        }
                    }
                }
            }
            catch { }

            try { return proc.Threads.Count; }
            catch { return 0; }
        }

        private static long ParseKb(string line)
        {
            if (string.IsNullOrEmpty(line)) return 0;
            long value = 0;
            bool inDigits = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c >= '0' && c <= '9')
                {
                    inDigits = true;
                    value = (value * 10) + (c - '0');
                }
                else if (inDigits)
                {
                    break;
                }
            }
            return value;
        }
    }
}

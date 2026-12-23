using System;
using System.Globalization;
using System.Text;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Server
{
    public static class TvInfoJsonBuilder
    {
        public static string SanitizeFilename(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var sb = new StringBuilder(name!.Length);
            foreach (char c in name)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.')
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
                else if (c == ' ')
                {
                    sb.Append('_');
                }
            }
            return sb.ToString().Trim('.', '_');
        }

        public static string EscapeJson(string? s)
        {
            return JsonObjectBuilder.Escape(s);
        }

        public static string BuildTvInfoSummaryJson(TvInfoModel info)
        {
            var ss = info.SystemSettings;
            string systemSettingsJson = new JsonObjectBuilder(128)
                .Field("serialNumber", ss.SerialNumber)
                .Field("firmwareVersion", ss.FirmwareVersion)
                .ToString();

            return new JsonObjectBuilder(384)
                .Field("modelName", info.ModelName)
                .Field("exactModelName", info.ExactModelName)
                .Field("displayDiagonal", info.DisplayDiagonal)
                .Field("firmwareVersion", info.FirmwareVersion)
                .Field("platformVersion", info.PlatformVersion)
                .Field("activeIps", info.ActiveIps)
                .RawField("systemSettings", systemSettingsJson)
                .ToString();
        }

        public static string BuildTvInfoJson(TvInfoModel info)
        {
            var ss = info.SystemSettings;
            string systemSettingsJson = new JsonObjectBuilder(384)
                .Field("modelName", ss.ModelName)
                .Field("productionDate", ss.ProductionDate)
                .Field("serialNumber", ss.SerialNumber)
                .Field("firmwareVersion", ss.FirmwareVersion)
                .Field("firmwareCode", ss.FirmwareCode)
                .Field("modelInfo", ss.ModelInfo)
                .Field("locationSet", ss.LocationSet)
                .Field("macAddress", ss.MacAddress)
                .Field("ampPeqVersion", ss.AmpPeqVersion)
                .Field("factoryDataVersion", ss.FactoryDataVersion)
                .Field("tconDataVersion", ss.TconDataVersion)
                .ToString();

            var drivesSb = new StringBuilder("[");
            for (int i = 0; i < info.StorageDrives.Count; i++)
            {
                if (i > 0) drivesSb.Append(',');
                var d = info.StorageDrives[i];
                drivesSb.Append(new JsonObjectBuilder(192)
                    .Field("name", d.Name)
                    .Field("mountPoint", d.MountPoint)
                    .Field("fileSystemType", d.FileSystemType)
                    .Field("totalSpace", d.TotalSpace)
                    .Field("freeSpace", d.FreeSpace)
                    .Field("usedPercent", d.UsedPercent)
                    .Field("isExternal", d.IsExternal)
                    .ToString());
            }
            drivesSb.Append(']');

            var nicsSb = new StringBuilder("[");
            for (int i = 0; i < info.NetworkInterfaces.Count; i++)
            {
                if (i > 0) nicsSb.Append(',');
                var ni = info.NetworkInterfaces[i];
                nicsSb.Append(new JsonObjectBuilder(256)
                    .Field("name", ni.Name)
                    .Field("interfaceType", ni.InterfaceType)
                    .Field("vendor", ni.Vendor)
                    .Field("hardwareModel", ni.HardwareModel)
                    .Field("driver", ni.Driver)
                    .Field("macAddress", ni.MacAddress)
                    .Field("macOui", ni.MacOui)
                    .Field("ipAddress", ni.IpAddress)
                    .Field("status", ni.Status)
                    .Field("speed", ni.Speed)
                    .Field("duplex", ni.Duplex)
                    .Field("mtu", ni.Mtu)
                    .Field("rxTraffic", ni.RxTraffic)
                    .Field("txTraffic", ni.TxTraffic)
                    .ToString());
            }
            nicsSb.Append(']');

            var arpSb = new StringBuilder("[");
            for (int i = 0; i < info.ArpNeighbors.Count; i++)
            {
                if (i > 0) arpSb.Append(',');
                var a = info.ArpNeighbors[i];
                arpSb.Append(new JsonObjectBuilder(96)
                    .Field("ip", a.IpAddress)
                    .Field("mac", a.MacAddress)
                    .Field("iface", a.InterfaceName)
                    .ToString());
            }
            arpSb.Append(']');

            var devsSb = new StringBuilder("[");
            for (int i = 0; i < info.ConnectedDevices.Count; i++)
            {
                if (i > 0) devsSb.Append(',');
                var dev = info.ConnectedDevices[i];
                devsSb.Append(new JsonObjectBuilder(160)
                    .Field("category", dev.Category)
                    .Field("portOrId", dev.PortOrId)
                    .Field("name", dev.Name)
                    .Field("status", dev.Status)
                    .Field("details", dev.Details)
                    .ToString());
            }
            devsSb.Append(']');

            var appDetailsSb = new StringBuilder("[");
            for (int i = 0; i < info.InstalledAppDetails.Count; i++)
            {
                if (i > 0) appDetailsSb.Append(',');
                var app = info.InstalledAppDetails[i];
                appDetailsSb.Append(new JsonObjectBuilder(192)
                    .Field("packageId", app.PackageId)
                    .Field("displayName", app.DisplayName)
                    .Field("version", app.Version)
                    .Field("appType", app.AppType)
                    .Field("category", app.Category)
                    .Field("size", app.Size)
                    .Field("installDate", app.InstallDate)
                    .ToString());
            }
            appDetailsSb.Append(']');

            return new JsonObjectBuilder(2048)
                .Field("modelName", info.ModelName)
                .Field("exactModelName", info.ExactModelName)
                .Field("deviceFriendlyName", info.DeviceFriendlyName)
                .Field("displayDiagonal", info.DisplayDiagonal)
                .Field("displayResolution", info.DisplayResolution)
                .Field("countryCode", info.CountryCode)
                .Field("regionName", info.RegionName)
                .Field("language", info.Language)
                .Field("tizenId", info.TizenId)
                .Field("soCPlatform", info.SoCPlatform)
                .Field("developerMode", info.DeveloperMode)
                .Field("networkType", info.NetworkType)
                .Field("wifiSsid", info.WifiSsid)
                .Field("wifiMac", info.WifiMac)
                .Field("wifiBand", info.WifiBand)
                .Field("wifiChannel", info.WifiChannel)
                .Field("wifiStandard", info.WifiStandard)
                .Field("wifiChannelWidth", info.WifiChannelWidth)
                .Field("wifiCapabilities", info.WifiCapabilities)
                .Field("wifiSignalRssi", info.WifiSignalRssi)
                .Field("wifiNoiseFloor", info.WifiNoiseFloor)
                .Field("wifiMimoStreams", info.WifiMimoStreams)
                .Field("wifiBssid", info.WifiBssid)
                .Field("arpNeighborsCount", info.ArpNeighborsCount)
                .Field("smartHubAgreement", info.SmartHubAgreement)
                .Field("supportedFeatures", info.SupportedFeatures)
                .Field("firmwareVersion", info.FirmwareVersion)
                .Field("firmwareBuild", info.FirmwareBuild)
                .RawField("systemSettings", systemSettingsJson)
                .Field("platformVersion", info.PlatformVersion)
                .Field("osDescription", info.OsDescription)
                .Field("kernelVersion", info.KernelVersion)
                .Field("frameworkDescription", info.FrameworkDescription)
                .Field("architecture", info.Architecture)
                .Field("processorCount", info.ProcessorCount)
                .Field("cpuHardware", info.CpuHardware)
                .Field("gpuHardware", info.GpuHardware)
                .Field("videoDecoders", info.VideoDecoders)
                .Field("audioHardware", info.AudioHardware)
                .Field("cpuBogoMips", info.CpuBogoMips)
                .Field("cpuFeatures", info.CpuFeatures)
                .Field("cpuFrequency", info.CpuFrequency)
                .Field("loadAverages", info.LoadAverages)
                .Field("totalRamMb", info.TotalRamMb)
                .Field("freeRamMb", info.FreeRamMb)
                .Field("availableRamMb", info.AvailableRamMb)
                .Field("cachedRamMb", info.CachedRamMb)
                .Field("buffersRamMb", info.BuffersRamMb)
                .Field("sharedRamMb", info.SharedRamMb)
                .Field("activeRamMb", info.ActiveRamMb)
                .Field("swapInfo", info.SwapInfo)
                .Field("ramUsedPercent", info.RamUsedPercent)
                .Field("uptime", info.Uptime)
                .Field("systemTime", info.SystemTime)
                .Field("timeZone", info.TimeZone)
                .Field("hostname", info.Hostname)
                .Field("activeIps", info.ActiveIps)
                .Field("gateway", info.Gateway)
                .Field("dnsServers", info.DnsServers)
                .Field("appMemoryMb", info.AppMemoryMb)
                .Field("appGcMemoryMb", info.AppGcMemoryMb)
                .Field("appGcCollections", info.AppGcCollections)
                .Field("appThreadPool", info.AppThreadPool)
                .Field("appPid", info.AppPid)
                .Field("appThreads", info.AppThreads)
                .Field("appUptime", info.AppUptime)
                .Field("drmStatus", info.DrmStatus)
                .Field("screenResolution", info.ScreenResolution)
                .Field("cpuUsagePercent", info.CpuUsagePercent)
                .Field("cpuGovernor", info.CpuGovernor)
                .Field("thermalStatus", info.ThermalStatus)
                .Field("processScheduleStats", info.ProcessScheduleStats)
                .Field("memDirtyAndWriteback", info.MemDirtyAndWriteback)
                .Field("memAnonAndMapped", info.MemAnonAndMapped)
                .Field("memKernelSlab", info.MemKernelSlab)
                .Field("socketStats", info.SocketStats)
                .Field("appOomScore", info.AppOomScore)
                .Field("appSecurityLabel", info.AppSecurityLabel)
                .Field("appCertInfo", info.AppCertInfo)
                .Field("emmcModel", info.EmmcModel)
                .Field("emmcVendor", info.EmmcVendor)
                .Field("emmcDate", info.EmmcDate)
                .Field("emmcWear", info.EmmcWear)
                .Field("emmcHealth", info.EmmcHealth)
                .Field("micomController", info.MicomController)
                .Field("panelLinkStatus", info.PanelLinkStatus)
                .Field("port", info.Port)
                .RawField("storageDrives", drivesSb.ToString())
                .RawField("networkInterfaces", nicsSb.ToString())
                .RawField("arpNeighbors", arpSb.ToString())
                .RawField("connectedDevices", devsSb.ToString())
                .RawField("installedAppDetails", appDetailsSb.ToString())
                .ToString();
        }

        public static string BuildTvInfoTextReport(TvInfoModel info)
        {
            var ss = info.SystemSettings;
            var sb = new StringBuilder();
            string marketRegion = !string.IsNullOrEmpty(info.RegionName) ? info.RegionName : info.CountryCode;

            sb.AppendLine("================================================================================");
            sb.AppendLine("              SAMSUNG SMART TV HARDWARE & PLATFORM DIAGNOSTICS REPORT           ");
            sb.AppendLine("================================================================================");
            sb.AppendLine($"Timestamp : {Formatting.FormatUtcTimestamp(DateTime.UtcNow)}");
            sb.AppendLine($"Device    : {info.ExactModelName} ({info.DeviceFriendlyName})");
            sb.AppendLine($"Engine    : {AppConstants.AppName} v{AppConstants.AppVersion}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[1] ABOUT THIS TV & SYSTEM SETTINGS TELEMETRY (HARDWARE CODES)");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  MN (Model Name)       : {ss.ModelName}");
            sb.AppendLine($"  PD (Production Date)  : {ss.ProductionDate}");
            sb.AppendLine($"  SN (Serial Number)    : {ss.SerialNumber}");
            sb.AppendLine($"  FW (Firmware Version) : {ss.FirmwareVersion}");
            sb.AppendLine($"  FC (Firmware Code)    : {ss.FirmwareCode}");
            sb.AppendLine($"  MI (Model/Micom Info) : {ss.ModelInfo}");
            sb.AppendLine($"  LS (Location Set)     : {ss.LocationSet}");
            sb.AppendLine($"  MA (Wired MAC Address): {ss.MacAddress}");
            if (!string.IsNullOrEmpty(ss.AmpPeqVersion))
                sb.AppendLine($"  AMP PEQ Version       : {ss.AmpPeqVersion}");
            if (!string.IsNullOrEmpty(ss.FactoryDataVersion))
                sb.AppendLine($"  Factory Data Version  : {ss.FactoryDataVersion}");
            if (!string.IsNullOrEmpty(ss.TconDataVersion))
                sb.AppendLine($"  T-CON Data Version    : {ss.TconDataVersion}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[2] HARDWARE SPECIFICATIONS & DISPLAY PANEL");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Exact Commercial Model: {info.ExactModelName}");
            sb.AppendLine($"  Friendly TV Name      : {info.DeviceFriendlyName}");
            sb.AppendLine($"  Screen Diagonal / Size: {info.DisplayDiagonal}");
            sb.AppendLine($"  Panel Resolution      : {info.DisplayResolution}");
            if (!string.IsNullOrEmpty(info.PanelLinkStatus))
                sb.AppendLine($"  Panel Link Status     : {info.PanelLinkStatus}");
            sb.AppendLine($"  SoC Platform          : {info.SoCPlatform}");
            sb.AppendLine($"  Market Region         : {marketRegion}");
            sb.AppendLine($"  System Language       : {info.Language}");
            if (!string.IsNullOrEmpty(info.TizenId))
                sb.AppendLine($"  Tizen OS ID           : {info.TizenId}");
            sb.AppendLine($"  Developer Mode        : {info.DeveloperMode}");
            sb.AppendLine($"  SmartHub Agreement    : {info.SmartHubAgreement}");
            sb.AppendLine($"  Supported Features    : {info.SupportedFeatures}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[3] CPU & COMPUTING ENGINE");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  Processor Cores       : {0} Cores ({1})", info.ProcessorCount, info.Architecture));
            sb.AppendLine($"  Hardware Platform     : {info.CpuHardware}");
            if (!string.IsNullOrEmpty(info.GpuHardware))
                sb.AppendLine($"  GPU Hardware          : {info.GpuHardware}");
            if (!string.IsNullOrEmpty(info.VideoDecoders))
                sb.AppendLine($"  Video Decoders        : {info.VideoDecoders}");
            if (!string.IsNullOrEmpty(info.AudioHardware))
                sb.AppendLine($"  Audio Hardware        : {info.AudioHardware}");
            sb.AppendLine($"  CPU Frequency         : {info.CpuFrequency}");
            sb.AppendLine($"  Frequency Governor    : {info.CpuGovernor}");
            sb.AppendLine($"  Real-Time CPU Usage   : {info.CpuUsagePercent}");
            sb.AppendLine($"  BogoMIPS              : {info.CpuBogoMips}");
            sb.AppendLine($"  CPU Features / ISA    : {info.CpuFeatures}");
            sb.AppendLine($"  Load Averages (1/5/15): {info.LoadAverages}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[4] RAM & VIRTUAL MEMORY");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Total Physical RAM    : {info.TotalRamMb}");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  Available RAM         : {0} ({1}% Used)", info.AvailableRamMb, info.RamUsedPercent));
            sb.AppendLine($"  Free RAM              : {info.FreeRamMb}");
            sb.AppendLine($"  Cached RAM            : {info.CachedRamMb}");
            sb.AppendLine($"  Kernel Slab Memory    : {info.MemKernelSlab}");
            sb.AppendLine($"  Dirty / Writeback     : {info.MemDirtyAndWriteback}");
            sb.AppendLine($"  Anonymous / Mapped    : {info.MemAnonAndMapped}");
            sb.AppendLine($"  Swap Space            : {info.SwapInfo}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[5] NETWORK INTERFACES & WI-FI DIAGNOSTICS");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Active Network Type   : {info.NetworkType}");
            sb.AppendLine($"  Primary IP Address    : {info.ActiveIps}");
            sb.AppendLine($"  Gateway Address       : {info.Gateway}");
            sb.AppendLine($"  DNS Servers           : {info.DnsServers}");
            sb.AppendLine($"  Wi-Fi SSID            : {info.WifiSsid}");
            sb.AppendLine($"  Wi-Fi MAC Address     : {info.WifiMac}");
            sb.AppendLine($"  Wi-Fi Frequency Band  : {info.WifiBand}");
            sb.AppendLine($"  Wi-Fi Channel         : {info.WifiChannel}");
            sb.AppendLine($"  Wi-Fi Signal (RSSI)   : {info.WifiSignalRssi}");
            sb.AppendLine($"  Noise Floor           : {info.WifiNoiseFloor}");
            sb.AppendLine($"  MIMO Spatial Streams  : {info.WifiMimoStreams}");
            sb.AppendLine($"  Connected AP BSSID    : {info.WifiBssid}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[6] SYSTEM KERNEL & PLATFORM INTERNALS");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Platform Version      : {info.PlatformVersion}");
            sb.AppendLine($"  OS Description        : {info.OsDescription}");
            sb.AppendLine($"  Linux Kernel          : {info.KernelVersion}");
            sb.AppendLine($"  System Framework      : {info.FrameworkDescription}");
            sb.AppendLine($"  Hardware DRM Status   : {info.DrmStatus}");
            sb.AppendLine($"  Screen Resolution     : {info.ScreenResolution}");
            sb.AppendLine($"  System Hostname       : {info.Hostname}");
            sb.AppendLine($"  System Uptime         : {info.Uptime}");
            sb.AppendLine($"  System Date & Time    : {info.SystemTime}");
            sb.AppendLine($"  Timezone              : {info.TimeZone}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[7] ADVANCED LINUX SUBSYSTEM & STORAGE HEALTH");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Process / Sched Stats : {info.ProcessScheduleStats}");
            sb.AppendLine($"  Network Sockets (IPv4): {info.SocketStats}");
            if (!string.IsNullOrEmpty(info.EmmcModel) || !string.IsNullOrEmpty(info.EmmcHealth))
            {
                sb.AppendLine($"  eMMC Flash            : {info.EmmcVendor} {info.EmmcModel} (Date: {info.EmmcDate})");
                sb.AppendLine($"  eMMC Wear / Health    : {info.EmmcWear} | {info.EmmcHealth}");
            }
            if (!string.IsNullOrEmpty(info.MicomController))
                sb.AppendLine($"  MICOM Controller      : {info.MicomController}");
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[8] SPM APPLICATION RUNTIME & PROCESS METRICS");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  Process ID (PID)      : {0}", info.AppPid));
            sb.AppendLine($"  Managed Working Set   : {info.AppMemoryMb}");
            sb.AppendLine($"  Managed GC Heap       : {info.AppGcMemoryMb}");
            sb.AppendLine($"  GC Collections (0/1/2): {info.AppGcCollections}");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  Active OS Threads     : {0}", info.AppThreads));
            sb.AppendLine($"  Thread Pool Status    : {info.AppThreadPool}");
            sb.AppendLine($"  OOM Killer Score      : {info.AppOomScore}");
            sb.AppendLine($"  Security Smack Context: {info.AppSecurityLabel}");
            sb.AppendLine($"  App Uptime            : {info.AppUptime}");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  Embedded HTTP Server  : Port {0}", info.Port));
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[9] MOUNTED STORAGE DRIVES");
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var d in info.StorageDrives)
            {
                sb.AppendLine($"  * {d.Name} ({d.MountPoint})");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "      Type: {0} | External: {1} | Total: {2} | Free: {3} ({4}% used)", d.FileSystemType, d.IsExternal, d.TotalSpace, d.FreeSpace, d.UsedPercent));
            }
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[10] NETWORK ADAPTERS HARDWARE SPECS");
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var ni in info.NetworkInterfaces)
            {
                sb.AppendLine($"  * {ni.Name} ({ni.InterfaceType}) - {ni.Status}");
                sb.AppendLine($"      Vendor: {ni.Vendor} | Model: {ni.HardwareModel} | Driver: {ni.Driver}");
                sb.AppendLine($"      MAC: {ni.MacAddress} (OUI: {ni.MacOui}) | IP: {ni.IpAddress}");
                sb.AppendLine($"      Link: {ni.Speed} | Duplex: {ni.Duplex} | MTU: {ni.Mtu}");
                sb.AppendLine($"      Traffic: RX: {ni.RxTraffic} | TX: {ni.TxTraffic}");
            }
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("[11] CONNECTED PHYSICAL HARDWARE DEVICES");
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var dev in info.ConnectedDevices)
            {
                sb.AppendLine($"  * [{dev.Category}] {dev.Name} ({dev.PortOrId}) - {dev.Status} - {dev.Details}");
            }
            sb.AppendLine();

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "[12] INSTALLED TV APPLICATIONS ({0})", info.InstalledAppDetails.Count));
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var app in info.InstalledAppDetails)
            {
                sb.AppendLine($"  * {app.DisplayName} ({app.PackageId})");
                sb.AppendLine($"      Type: {app.AppType} | Category: {app.Category} | Version: {app.Version} | Size: {app.Size} | Date: {app.InstallDate}");
            }

            return sb.ToString();
        }
    }
}

using System;
using System.Collections.Generic;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Models
{
    public class TvStorageDriveInfo
    {
        public string Name { get; set; } = string.Empty;
        public string MountPoint { get; set; } = string.Empty;
        public string FileSystemType { get; set; } = string.Empty;
        public string TotalSpace { get; set; } = string.Empty;
        public string FreeSpace { get; set; } = string.Empty;
        public int UsedPercent { get; set; }
        public bool IsExternal { get; set; }
    }

    public class TvNetworkInterfaceInfo
    {
        public string Name { get; set; } = string.Empty;
        public string InterfaceType { get; set; } = string.Empty;
        public string Vendor { get; set; } = string.Empty;
        public string HardwareModel { get; set; } = string.Empty;
        public string Driver { get; set; } = string.Empty;
        public string MacAddress { get; set; } = string.Empty;
        public string MacOui { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Speed { get; set; } = string.Empty;
        public string Duplex { get; set; } = string.Empty;
        public string Mtu { get; set; } = string.Empty;
        public string RxTraffic { get; set; } = string.Empty;
        public string TxTraffic { get; set; } = string.Empty;
    }

    public class TvArpNeighborInfo
    {
        public string IpAddress { get; set; } = string.Empty;
        public string MacAddress { get; set; } = string.Empty;
        public string InterfaceName { get; set; } = string.Empty;
    }

    public class TvConnectedDeviceInfo
    {
        public string Category { get; set; } = string.Empty; // "HDMI", "USB", "Bluetooth", "Tuner", "Audio"
        public string PortOrId { get; set; } = string.Empty;   // "HDMI 1", "HDMI 2 (eARC)", "USB Port 1", "DVB Frontend"
        public string Name { get; set; } = string.Empty;       // "Kingston DataTraveler 3.0", "Smart Control", "Terrestrial TV"
        public string Status { get; set; } = string.Empty;     // "Connected", "Active (eARC)", "Disconnected", "Paired"
        public string Details { get; set; } = string.Empty;    // "480 Mbps • 7.2 GB", "Bluetooth LE Input", "DVB-T2/C/S2"
    }

    public class TvAppInfo
    {
        public string PackageId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string AppType { get; set; } = string.Empty;   // "Web App (WGT)", ".NET Core", "Native Tizen (C++)"
        public string Category { get; set; } = string.Empty;  // "User Installed", "Samsung System Service"
        public string Size { get; set; } = string.Empty;
        public string InstallDate { get; set; } = string.Empty;
    }

    public class TvSystemSettingsInfo
    {
        public string ModelName { get; set; } = string.Empty;          // MN : Model Name
        public string ProductionDate { get; set; } = string.Empty;     // PD : Production Date (M/D/YYYY)
        public string SerialNumber { get; set; } = string.Empty;       // SN : Hardware Serial Number
        public string FirmwareVersion { get; set; } = string.Empty;    // FW : Firmware Version
        public string FirmwareCode { get; set; } = string.Empty;       // FC : Full Service Firmware Code
        public string ModelInfo { get; set; } = string.Empty;          // MI : Hardware Platform Identifier
        public string LocationSet { get; set; } = string.Empty;        // LS : Location / Regional Profile
        public string MacAddress { get; set; } = string.Empty;         // MA : Factory Wired MAC Address
        public string AmpPeqVersion { get; set; } = string.Empty;      // /factory_peq/amp/PEQ_VERSION
        public string FactoryDataVersion { get; set; } = string.Empty; // /factory_peq/factory-data/factory_ver.txt
        public string TconDataVersion { get; set; } = string.Empty;    // /factory_peq/tcon_data/tcon_version.txt
    }

    public class TvInfoModel
    {
        // 1. Hardware & Platform
        public string ModelName { get; set; } = string.Empty;
        public string ExactModelName { get; set; } = string.Empty;
        public string DeviceFriendlyName { get; set; } = string.Empty;
        public string DisplayDiagonal { get; set; } = string.Empty;
        public string DisplayResolution { get; set; } = string.Empty;
        public string CountryCode { get; set; } = string.Empty;
        public string RegionName { get; set; } = string.Empty;
        public string Language { get; set; } = string.Empty;
        public string TizenId { get; set; } = string.Empty;
        public string SoCPlatform { get; set; } = string.Empty;
        public string DeveloperMode { get; set; } = string.Empty;
        public string NetworkType { get; set; } = string.Empty;
        public string WifiSsid { get; set; } = string.Empty;
        public string WifiMac { get; set; } = string.Empty;
        public string WifiBand { get; set; } = string.Empty;         // "5 GHz" or "2.4 GHz"
        public string WifiChannel { get; set; } = string.Empty;      // "Channel 58 (5290 MHz)"
        public string WifiStandard { get; set; } = string.Empty;     // "802.11ac (VHT)"
        public string WifiChannelWidth { get; set; } = string.Empty; // "80 MHz"
        public string WifiCapabilities { get; set; } = string.Empty; // "LDPC • STBC • MU-MIMO • WoW"
        public string WifiSignalRssi { get; set; } = string.Empty;   // "-49 dBm (Excellent • 88%)"
        public string WifiNoiseFloor { get; set; } = string.Empty;   // "-94 dBm"
        public string WifiMimoStreams { get; set; } = string.Empty;  // "2x2 MIMO (2 Spatial Streams)"
        public string WifiBssid { get; set; } = string.Empty;        // BSSID
        public string ArpNeighborsCount { get; set; } = string.Empty;
        public string SmartHubAgreement { get; set; } = string.Empty;
        public string SupportedFeatures { get; set; } = string.Empty;
        public List<TvAppInfo> InstalledAppDetails { get; set; } = new List<TvAppInfo>();
        public List<TvConnectedDeviceInfo> ConnectedDevices { get; set; } = new List<TvConnectedDeviceInfo>();
        public TvSystemSettingsInfo SystemSettings { get; set; } = new TvSystemSettingsInfo();

        public string FirmwareVersion { get; set; } = string.Empty;
        public string FirmwareBuild { get; set; } = string.Empty;
        public string PlatformVersion { get; set; } = "Tizen";
        public string OsDescription { get; set; } = string.Empty;
        public string KernelVersion { get; set; } = string.Empty;
        public string Architecture { get; set; } = string.Empty;
        public int ProcessorCount { get; set; }
        public string CpuHardware { get; set; } = string.Empty;
        public string GpuHardware { get; set; } = string.Empty;
        public string VideoDecoders { get; set; } = string.Empty;
        public string AudioHardware { get; set; } = string.Empty;
        public string CpuBogoMips { get; set; } = string.Empty;
        public string CpuFeatures { get; set; } = string.Empty;
        public string CpuFrequency { get; set; } = string.Empty;
        public string CpuUsagePercent { get; set; } = string.Empty;
        public string CpuGovernor { get; set; } = string.Empty;
        public string ThermalStatus { get; set; } = string.Empty;
        public string LoadAverages { get; set; } = string.Empty;
        public string ProcessScheduleStats { get; set; } = string.Empty;

        // 2. RAM & Virtual Memory
        public string TotalRamMb { get; set; } = string.Empty;
        public string FreeRamMb { get; set; } = string.Empty;
        public string AvailableRamMb { get; set; } = string.Empty;
        public string CachedRamMb { get; set; } = string.Empty;
        public string BuffersRamMb { get; set; } = string.Empty;
        public string SharedRamMb { get; set; } = string.Empty;
        public string ActiveRamMb { get; set; } = string.Empty;
        public string SwapInfo { get; set; } = string.Empty;
        public int RamUsedPercent { get; set; }
        public string MemDirtyAndWriteback { get; set; } = string.Empty;
        public string MemAnonAndMapped { get; set; } = string.Empty;
        public string MemKernelSlab { get; set; } = string.Empty;

        // 3. System & Time
        public string Uptime { get; set; } = string.Empty;
        public string SystemTime { get; set; } = string.Empty;
        public string TimeZone { get; set; } = string.Empty;
        public string Hostname { get; set; } = string.Empty;
        public string ActiveIps { get; set; } = string.Empty;
        public string Gateway { get; set; } = string.Empty;
        public string DnsServers { get; set; } = string.Empty;
        public string SocketStats { get; set; } = string.Empty;

        // 4. App & DRM Process Runtime
        public string AppMemoryMb { get; set; } = string.Empty;
        public string AppGcMemoryMb { get; set; } = string.Empty;
        public string AppGcCollections { get; set; } = string.Empty;
        public string AppThreadPool { get; set; } = string.Empty;
        public string FrameworkDescription { get; set; } = string.Empty;
        public int AppPid { get; set; }
        public int AppThreads { get; set; }
        public string AppUptime { get; set; } = string.Empty;
        public string AppOomScore { get; set; } = string.Empty;
        public string AppSecurityLabel { get; set; } = string.Empty;
        public string AppCertInfo { get; set; } = string.Empty;
        public string DrmStatus { get; set; } = string.Empty;
        public string ScreenResolution { get; set; } = string.Empty;
        public int Port { get; set; } = AppConstants.DefaultHttpPort;

        // 5. Hardware Storage Health & Panel Link
        public string EmmcModel { get; set; } = string.Empty;
        public string EmmcVendor { get; set; } = string.Empty;
        public string EmmcDate { get; set; } = string.Empty;
        public string EmmcWear { get; set; } = string.Empty;
        public string EmmcHealth { get; set; } = string.Empty;
        public string MicomController { get; set; } = string.Empty;
        public string PanelLinkStatus { get; set; } = string.Empty;

        // 6. Diagnostics Collections
        public List<TvStorageDriveInfo> StorageDrives { get; set; } = new List<TvStorageDriveInfo>();
        public List<TvNetworkInterfaceInfo> NetworkInterfaces { get; set; } = new List<TvNetworkInterfaceInfo>();
        public List<TvArpNeighborInfo> ArpNeighbors { get; set; } = new List<TvArpNeighborInfo>();
    }
}

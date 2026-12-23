using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Tizen.Applications;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Engine;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Server;
using decrypt_spm.Core.Services;
using decrypt_spm.Core.Services.Detectors;

namespace decrypt_spm.Service
{
    /// <summary>
    /// Headless Tizen background service that hosts the HTTP Web UI server (:8088),
    /// hardware DRM decryption engine, and persistent rolling crash log.
    /// Auto-starts on TV boot when packaged inside a signed WGT.
    /// </summary>
    internal sealed class ServiceProgram : ServiceApplication
    {
        private readonly IDrmService _drmService = new NativeDrmService();
        private readonly ZipArchiveService _archiveService = new ZipArchiveService();
        private readonly IStorageScannerService _scannerService = new StorageScannerService();
        private DecryptionEngine? _decryptionEngine;
        private TvHttpServer? _httpServer;
        private LogFile? _fileLog;
        private AutostartService? _autostartService;
        private SynchronizationContext? _mainSyncContext;
        private bool _runtimeStarted;
        private int _shutdownRequested;
        private static int _telemetryCollecting;
        private static int _lowMemoryGcRunning;

        /// <summary>
        /// Initializes persistent logging, autostart configuration, and global exception handling.
        /// HTTP runtime startup is deferred to OnAppControlReceived so disabled autostart boots exit immediately.
        /// </summary>
        protected override void OnCreate()
        {
            base.OnCreate();
            _mainSyncContext = SynchronizationContext.Current;

            string dataDir;
            try { dataDir = Current?.DirectoryInfo?.Data ?? Path.GetTempPath(); }
            catch { dataDir = Path.GetTempPath(); }

            AppConstants.ConfigureDataDirectory(dataDir);

            _fileLog = new LogFile(dataDir);
            _autostartService = new AutostartService(dataDir);

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                try
                {
                    var ex = args.ExceptionObject as Exception;
                    _fileLog?.MarkCrash(ex);
                    if (ex != null)
                        ShowTvToast($"Tizen SPM Kit crashed: {ex.Message}");
                }
                catch { }
            };
        }

        /// <summary>
        /// Handles wake-up / AppControl requests (e.g., from the WGT launcher or boot event),
        /// enforces the Autostart: OFF launch gate, and starts or refreshes the HTTP runtime.
        /// </summary>
        protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
        {
            base.OnAppControlReceived(e);

            var ctrl = e?.ReceivedAppControl;
            string? op = ctrl?.Operation;
            string? uri = ctrl?.Uri;
            string? caller = ctrl?.CallerApplicationId;
            string? launchSource = TryGetExtraData(ctrl, AutostartService.LaunchSourceExtraKey);
            bool autostartEnabled = _autostartService?.IsEnabled ?? true;

            bool isUiLaunch =
                string.Equals(caller?.Trim(), AutostartService.UiApplicationId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(launchSource?.Trim(), AutostartService.UiLaunchSourceValue, StringComparison.OrdinalIgnoreCase);
            string trigger = isUiLaunch ? "ui" : "boot";

            if (!AutostartService.ShouldAllowLaunch(autostartEnabled, _runtimeStarted, op, uri, caller, launchSource))
            {
                string diag =
                    $"op={op ?? "<null>"}, uri={uri ?? "<null>"}, caller={caller ?? "<null>"}, source={launchSource ?? "<null>"}, autostart={autostartEnabled}";
                try
                {
                    _fileLog?.Add($"[Autostart] Blocked cold boot launch (Autostart is OFF): {diag}");
                    _fileLog?.MarkCleanStop();
                    _fileLog?.Dispose();
                    _fileLog = null;
                }
                catch { }

                try { Exit(); } catch { }
                return;
            }

            if (!_runtimeStarted)
            {
                StartRuntime(autostartEnabled, trigger);
                return;
            }

            var server = _httpServer;
            server?.Log($"[Service] Wake signal received (trigger: {trigger})");
            Task.Run(async () =>
            {
                if (server != null)
                {
                    await server.EnsureListeningAsync().ConfigureAwait(false);
                }
                await CollectNativeTelemetryAsync().ConfigureAwait(false);
            });
        }

        private void StartRuntime(bool autostartEnabled, string trigger)
        {
            _runtimeStarted = true;
            _decryptionEngine = new DecryptionEngine(_drmService, _archiveService);
            _httpServer = new TvHttpServer(
                _drmService,
                _archiveService,
                _scannerService,
                _decryptionEngine,
                AppConstants.DefaultHttpPort,
                historyService: null,
                fileLog: _fileLog,
                autostart: _autostartService,
                shutdownCallback: RequestGracefulShutdown);
            _httpServer.NotificationEmitted += text => ShowTvToast(text);

            try
            {
                _httpServer.Start(logStartup: false);
                string ip = LocalNetworkInfo.GetPrimaryIpAddress();
                _httpServer.Log(
                    $"[Service] Tizen SPM Kit v{BuildInfo.Version} started on http://{ip}:{AppConstants.DefaultHttpPort} (Autostart: {(autostartEnabled ? "ON" : "OFF")}, trigger: {trigger})");
            }
            catch (Exception ex)
            {
                _httpServer.Log($"[Service Error] Failed to start HTTP server: {ex.Message}");
                ShowTvToast($"Tizen SPM Kit failed to start: {ex.Message}");
            }

            if (_fileLog != null)
            {
                if (_fileLog.PreviousRun == "crashed")
                {
                    _httpServer.Log("[Recovery] Previous session ended with unhandled crash");
                    ShowTvToast("Tizen SPM Kit recovered after unhandled crash");
                }
                else if (_fileLog.PreviousRun == "killed")
                {
                    _httpServer.Log("[Recovery] Previous session ended without clean stop (TV reboot / power off)");
                }
            }

            Task.Run(() => CollectNativeTelemetryAsync());
        }

        private void RequestGracefulShutdown()
        {
            if (Interlocked.Exchange(ref _shutdownRequested, 1) != 0) return;

            var ctx = _mainSyncContext;
            if (ctx != null)
            {
                try
                {
                    ctx.Post(_ =>
                    {
                        try { Exit(); } catch { }
                    }, null);
                    return;
                }
                catch { }
            }

            try { Exit(); } catch { }
        }

        private static string? TryGetExtraData(ReceivedAppControl? ctrl, string key)
        {
            if (ctrl == null) return null;
            try
            {
                if (ctrl.ExtraData.TryGet(key, out string single) && !string.IsNullOrWhiteSpace(single))
                    return single;
            }
            catch { }

            try
            {
                if (ctrl.ExtraData.TryGet(key, out IEnumerable<string> multi) && multi != null)
                {
                    foreach (string item in multi)
                    {
                        if (!string.IsNullOrWhiteSpace(item))
                            return item;
                    }
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Responds to system low-memory pressure by offloading GC and log flush off the Tizen main loop.
        /// </summary>
        protected override void OnLowMemory(LowMemoryEventArgs e)
        {
            base.OnLowMemory(e);
            if (e.LowMemoryStatus == LowMemoryStatus.HardWarning &&
                Interlocked.CompareExchange(ref _lowMemoryGcRunning, 1, 0) == 0)
            {
                var server = _httpServer;
                var fileLog = _fileLog;
                server?.Log("[Service Memory] LowMemory HardWarning — scheduling background GC...");
                Task.Run(() =>
                {
                    try
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        fileLog?.Flush();
                    }
                    catch { }
                    finally
                    {
                        Interlocked.Exchange(ref _lowMemoryGcRunning, 0);
                    }
                });
            }
        }

        protected override void OnTerminate()
        {
            try
            {
                var server = _httpServer;
                _httpServer = null;
                server?.Stop();
                server?.Dispose();

                var log = _fileLog;
                _fileLog = null;
                log?.MarkCleanStop();
                log?.Dispose();
            }
            catch { }
            base.OnTerminate();
        }

        private static async Task CollectNativeTelemetryAsync()
        {
            if (Interlocked.CompareExchange(ref _telemetryCollecting, 1, 0) != 0)
            {
                return;
            }

            try
            {
                TryReadNativeTizenSerial();
                TryReadNativeWifiEssid();
                TryReadNativeBluetoothDevices();

                if (string.IsNullOrEmpty(SerialNumberResolver.GetCachedOrSavedSerial()))
                {
                    // Single fast best-effort UPnP probe for older Tizen 4.0/5.0 TVs (Tizen 6.0+ returns 401 to self)
                    TvInformationService.TryRefreshSerialFromUpnp(ignoreCooldown: false);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _telemetryCollecting, 0);
            }
        }

        private static void TryReadNativeTizenSerial()
        {
            try
            {
                string[] keys =
                {
                    "http://tizen.org/system/platform.communication_info.serial_number",
                    "http://tizen.org/system/serial_number"
                };
                foreach (var k in keys)
                {
                    if (Tizen.System.Information.TryGetValue(k, out string val) &&
                        !string.IsNullOrWhiteSpace(val) &&
                        !val.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        SerialNumberResolver.SetCachedSerial(val.Trim());
                        return;
                    }
                }
            }
            catch { }
        }

        private static void TryReadNativeWifiEssid()
        {
            try
            {
                using var ap = Tizen.Network.WiFi.WiFiManager.GetConnectedAP();
                if (ap != null && ap.NetworkInformation != null && !string.IsNullOrWhiteSpace(ap.NetworkInformation.Essid))
                {
                    WifiDiagnosticsDetector.SetDetectedEssid(ap.NetworkInformation.Essid);
                }
                else
                {
                    WifiDiagnosticsDetector.SetDetectedEssid(null);
                }
            }
            catch
            {
                WifiDiagnosticsDetector.SetDetectedEssid(null);
            }
        }

        private static void TryReadNativeBluetoothDevices()
        {
            try
            {
                if (!Tizen.Network.Bluetooth.BluetoothAdapter.IsBluetoothEnabled) return;
                var devices = Tizen.Network.Bluetooth.BluetoothAdapter.GetBondedDevices();
                if (devices == null) return;

                string btVer = "";
                try
                {
                    if (Tizen.System.Information.TryGetValue("http://tizen.org/feature/network.bluetooth.le.5_0", out bool le50) && le50)
                        btVer = " (BT 5.0+ LE)";
                }
                catch { }

                var list = new List<TvConnectedDeviceInfo>();
                foreach (var dev in devices)
                {
                    if (dev == null) continue;
                    string name = !string.IsNullOrWhiteSpace(dev.Name) ? dev.Name : (dev.Address ?? "Bluetooth Device");
                    string majorClass = dev.Class?.MajorDeviceClassType.ToString() ?? "Bluetooth";
                    string category = majorClass.IndexOf("AudioVideo", StringComparison.OrdinalIgnoreCase) >= 0 ? "Bluetooth Audio" : "Bluetooth";
                    list.Add(new TvConnectedDeviceInfo
                    {
                        Category = category,
                        PortOrId = category,
                        Name = name,
                        Status = dev.IsConnected ? "Connected" : "Paired",
                        Details = $"{majorClass}{btVer} • MAC: {dev.Address}"
                    });
                }
                ConnectedDevicesDetector.SetDetectedBluetoothDevices(list);
            }
            catch { }
        }

        private static void ShowTvToast(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                var appCtrl = new AppControl { ApplicationId = "org.tizen.alert-syspopup" };
                appCtrl.ExtraData.Add("text", text);
                AppControl.SendLaunchRequest(appCtrl);
            }
            catch { }
        }

        private static void Main(string[] args)
        {
            var app = new ServiceProgram();
            app.Run(args);
        }
    }
}

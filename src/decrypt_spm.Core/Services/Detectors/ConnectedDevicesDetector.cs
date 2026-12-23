using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class ConnectedDevicesDetector
    {
        private static readonly Regex HdmiCableRegex = new Regex(@"^H(\d+)_c=([01])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HdmiSignalRegex = new Regex(@"^HDMI(\d+)=([01])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex InputNameRegex = new Regex(@"N:\s*Name=""([^""]+)""", RegexOptions.Compiled);
        private static readonly Regex InputBusRegex = new Regex(@"I:\s*Bus=([0-9a-fA-F]+)", RegexOptions.Compiled);

        private static readonly List<TvConnectedDeviceInfo> _nativeBtDevices = new List<TvConnectedDeviceInfo>();
        private static readonly object _btLock = new object();

        public static void SetDetectedBluetoothDevices(IEnumerable<TvConnectedDeviceInfo> btDevices)
        {
            lock (_btLock)
            {
                _nativeBtDevices.Clear();
                if (btDevices != null)
                {
                    _nativeBtDevices.AddRange(btDevices);
                }
            }
        }

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;

            var devices = new List<TvConnectedDeviceInfo>();

            // 1. Scan HDMI and Audio Jacks via /sys/class/extcon/
            DetectExtconDevices(devices);

            // 2. Scan USB Connected Devices via /sys/bus/usb/devices/
            DetectUsbDevices(devices);

            // 3. Scan Input Devices & Bluetooth Remotes via /proc/bus/input/devices + native BT API
            DetectInputDevices(devices);
            lock (_btLock)
            {
                foreach (var bt in _nativeBtDevices)
                {
                    bool duplicate = devices.Exists(d =>
                        d.Name.Equals(bt.Name, StringComparison.OrdinalIgnoreCase) ||
                        (bt.Name.IndexOf("Smart Control", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         d.Name.IndexOf("Smart Control", StringComparison.OrdinalIgnoreCase) >= 0));
                    if (!duplicate)
                    {
                        devices.Add(bt);
                    }
                }
            }

            // 4. Scan DVB Tuner via /sys/class/dvb/
            DetectDvbTuner(devices);

            info.ConnectedDevices = devices;
        }

        private static void DetectExtconDevices(List<TvConnectedDeviceInfo> devices)
        {
            try
            {
                if (!Directory.Exists("/sys/class/extcon")) return;

                foreach (var dir in Directory.GetDirectories("/sys/class/extcon"))
                {
                    try
                    {
                        string nameFile = Path.Combine(dir, "name");
                        string stateFile = Path.Combine(dir, "state");

                        if (!File.Exists(nameFile) || !File.Exists(stateFile)) continue;

                        string extconName = File.ReadAllText(nameFile).Trim();
                        string[] stateLines = File.ReadAllLines(stateFile);

                        if (extconName.Equals("tztv_hdmi_sw", StringComparison.OrdinalIgnoreCase) ||
                            extconName.IndexOf("hdmi", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            ParseHdmiStates(stateLines, devices);
                        }
                        else if (extconName.Equals("tztv_jackident", StringComparison.OrdinalIgnoreCase) ||
                                 extconName.IndexOf("jack", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            ParseJackStates(stateLines, devices);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void ParseHdmiStates(string[] lines, List<TvConnectedDeviceInfo> devices)
        {
            bool arc = false;
            bool earc = false;

            // Determine physical HDMI port count from device-tree (chassis ground truth)
            int maxPhysicalPorts = 0;
            try
            {
                if (Directory.Exists("/proc/device-tree/hdmi_sw"))
                {
                    var cableEntries = Directory.GetFileSystemEntries("/proc/device-tree/hdmi_sw", "*hdmi*-cable");
                    if (cableEntries.Length > 0)
                    {
                        maxPhysicalPorts = cableEntries.Length;
                    }
                }
            }
            catch { }

            // Check ARC / EARC and physical cable detect flags (Hx_c)
            // Note: On Samsung extcon, unrouted ports idle at 1 (active-LOW HPD: 0 = cable connected, 1 = empty).
            var cableFlag = new Dictionary<int, int>();
            int idleLevel = 1;
            foreach (var line in lines)
            {
                if (line.StartsWith("ARC=1", StringComparison.OrdinalIgnoreCase)) arc = true;
                if (line.StartsWith("EARC=1", StringComparison.OrdinalIgnoreCase)) earc = true;
                var cableMatch = HdmiCableRegex.Match(line);
                if (cableMatch.Success)
                {
                    int p = int.Parse(cableMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                    int v = int.Parse(cableMatch.Groups[2].Value, CultureInfo.InvariantCulture);
                    cableFlag[p] = v;
                    if (maxPhysicalPorts > 0 && p > maxPhysicalPorts)
                    {
                        idleLevel = v;
                    }
                }
            }

            var hdmiPorts = new List<(int portNum, bool isActiveSignal, bool hasCable)>();
            foreach (var line in lines)
            {
                var match = HdmiSignalRegex.Match(line);
                if (match.Success)
                {
                    int portNum = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (maxPhysicalPorts > 0 && portNum > maxPhysicalPorts) continue; // Filter unrouted SoC silicon lanes

                    bool isActiveSignal = match.Groups[2].Value == "1";
                    bool hasCable = cableFlag.TryGetValue(portNum, out int cVal) && cVal != idleLevel;
                    hdmiPorts.Add((portNum, isActiveSignal, hasCable));
                }
            }

            // If ARC/eARC is active and exactly one HDMI port is connected, attach the capability directly to that port
            int connectedCount = 0;
            foreach (var hp in hdmiPorts)
            {
                if (hp.isActiveSignal || hp.hasCable) connectedCount++;
            }
            bool attachArcToSingleConnected = (earc || arc) && connectedCount == 1;

            foreach (var hp in hdmiPorts)
            {
                bool isConnected = hp.isActiveSignal || hp.hasCable;
                bool hasArcTag = attachArcToSingleConnected && isConnected;
                string arcLabel = earc ? "eARC" : "ARC";

                string portTitle = hasArcTag ? $"HDMI {hp.portNum} ({arcLabel})" : $"HDMI {hp.portNum}";
                string status = hp.isActiveSignal
                    ? (hasArcTag ? $"Active ({arcLabel})" : "Active")
                    : (hp.hasCable ? (hasArcTag ? $"Connected ({arcLabel} • Standby)" : "Connected (Standby)") : "Disconnected");
                string details = hp.isActiveSignal
                    ? (hasArcTag ? $"Active Video/Audio Signal + {arcLabel}" : "Active Video/Audio Signal")
                    : (hp.hasCable ? (hasArcTag ? $"Physical Cable Connected ({arcLabel} Audio Return Active)" : "Physical Cable Connected (Input Standby)") : "No Cable / Signal");

                devices.Add(new TvConnectedDeviceInfo
                {
                    Category = "HDMI",
                    PortOrId = portTitle,
                    Name = $"HDMI Input {hp.portNum}",
                    Status = status,
                    Details = details
                });
            }
        }

        private static void ParseJackStates(string[] lines, List<TvConnectedDeviceInfo> devices)
        {
            // Inspect device tree to verify physical jack routing on this chassis
            bool hasHeadphoneJack = false;
            try
            {
                if (Directory.Exists("/proc/device-tree/tztv_jackident"))
                {
                    var entries = Directory.GetFileSystemEntries("/proc/device-tree/tztv_jackident");
                    foreach (var entry in entries)
                    {
                        string fn = Path.GetFileName(entry).ToLowerInvariant();
                        if (fn.Contains("hp") || fn.Contains("headphone"))
                        {
                            hasHeadphoneJack = true;
                            break;
                        }
                    }
                }
            }
            catch { }

            foreach (var line in lines)
            {
                var parts = line.Split('=');
                if (parts.Length != 2) continue;

                string key = parts[0].Trim();
                bool isActive = parts[1].Trim() == "1";

                if (key.Equals("Headphone", StringComparison.OrdinalIgnoreCase))
                {
                    if (hasHeadphoneJack)
                    {
                        devices.Add(new TvConnectedDeviceInfo
                        {
                            Category = "Audio",
                            PortOrId = "Headphone Jack",
                            Name = "3.5mm Analog Audio Out",
                            Status = isActive ? "Connected" : "Disconnected",
                            Details = isActive ? "Headphones / AUX cable plugged in" : "No device plugged in"
                        });
                    }
                }
                else if (key.Equals("SPDIF", StringComparison.OrdinalIgnoreCase))
                {
                    devices.Add(new TvConnectedDeviceInfo
                    {
                        Category = "Audio",
                        PortOrId = "Optical SPDIF",
                        Name = "Optical Digital Audio Out (TOSLink)",
                        Status = isActive ? "Connected" : "Standby",
                        Details = isActive ? "Optical Audio Active" : "TOSLink Digital Audio Port"
                    });
                }
                else if (key.Equals("TUNER1", StringComparison.OrdinalIgnoreCase))
                {
                    devices.Add(new TvConnectedDeviceInfo
                    {
                        Category = "Tuner",
                        PortOrId = "ANT IN 1 (Air/Cable)",
                        Name = "Terrestrial / Cable RF Input",
                        Status = isActive ? "Connected (Signal)" : "No Signal / Cable",
                        Details = "DVB-T/T2/C RF 75 Ohm Coaxial"
                    });
                }
                else if (key.Equals("TUNER2", StringComparison.OrdinalIgnoreCase))
                {
                    devices.Add(new TvConnectedDeviceInfo
                    {
                        Category = "Tuner",
                        PortOrId = "ANT IN 2 (Satellite)",
                        Name = "Satellite LNB F-Connector",
                        Status = isActive ? "Connected (LNB)" : "No Cable",
                        Details = "DVB-S/S2 Satellite IF 13/18V"
                    });
                }
            }
        }

        private static void DetectUsbDevices(List<TvConnectedDeviceInfo> devices)
        {
            try
            {
                if (!Directory.Exists("/sys/bus/usb/devices")) return;

                foreach (var dir in Directory.GetDirectories("/sys/bus/usb/devices"))
                {
                    try
                    {
                        string dirName = Path.GetFileName(dir);
                        // Filter out USB root hubs (usb1, usb2...) and interface endpoints (1-1:1.0)
                        if (dirName.StartsWith("usb", StringComparison.OrdinalIgnoreCase) || dirName.Contains(":")) continue;

                        string prodFile = Path.Combine(dir, "product");
                        string mfgFile = Path.Combine(dir, "manufacturer");
                        string speedFile = Path.Combine(dir, "speed");
                        string vidFile = Path.Combine(dir, "idVendor");
                        string pidFile = Path.Combine(dir, "idProduct");
                        string removableFile = Path.Combine(dir, "removable");

                        if (!File.Exists(prodFile) && !File.Exists(mfgFile)) continue;

                        string product = File.Exists(prodFile) ? File.ReadAllText(prodFile).Trim() : "";
                        string manufacturer = File.Exists(mfgFile) ? File.ReadAllText(mfgFile).Trim() : "";
                        string speed = File.Exists(speedFile) ? File.ReadAllText(speedFile).Trim() : "";
                        string vid = File.Exists(vidFile) ? File.ReadAllText(vidFile).Trim() : "";
                        string pid = File.Exists(pidFile) ? File.ReadAllText(pidFile).Trim() : "";
                        string removable = File.Exists(removableFile) ? File.ReadAllText(removableFile).Trim() : "";

                        // Skip internal soldered Wi-Fi/BT module USB bridge (e.g. MediaTek Wireless_Device),
                        // without hiding removable USB wireless mouse/keyboard receivers.
                        bool isInternalRadio =
                            product.Equals("Wireless_Device", StringComparison.OrdinalIgnoreCase) ||
                            (removable.Equals("fixed", StringComparison.OrdinalIgnoreCase) &&
                             (product.IndexOf("Wireless", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              product.IndexOf("WLAN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              product.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0));
                        if (isInternalRadio)
                        {
                            continue;
                        }

                        string fullName = !string.IsNullOrEmpty(manufacturer) && !string.IsNullOrEmpty(product)
                            ? $"{manufacturer} {product}"
                            : (!string.IsNullOrEmpty(product) ? product : manufacturer);

                        if (string.IsNullOrEmpty(fullName)) fullName = $"USB Device ({dirName})";

                        string speedDesc = speed switch
                        {
                            "5000" => "5 Gbps (SuperSpeed USB 3.0)",
                            "480" => "480 Mbps (High-Speed USB 2.0)",
                            "12" => "12 Mbps (Full-Speed USB 1.1)",
                            "1.5" => "1.5 Mbps (Low-Speed)",
                            _ => !string.IsNullOrEmpty(speed) ? $"{speed} Mbps" : "USB"
                        };

                        devices.Add(new TvConnectedDeviceInfo
                        {
                            Category = "USB",
                            PortOrId = $"USB Port ({dirName})",
                            Name = fullName,
                            Status = "Connected",
                            Details = $"{speedDesc} • VID: {vid} / PID: {pid}"
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void DetectInputDevices(List<TvConnectedDeviceInfo> devices)
        {
            try
            {
                if (!File.Exists("/proc/bus/input/devices")) return;

                string content = File.ReadAllText("/proc/bus/input/devices");
                string[] blocks = content.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
                var seenInputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var block in blocks)
                {
                    string name = "";
                    string bus = "";

                    var nameMatch = InputNameRegex.Match(block);
                    if (nameMatch.Success) name = nameMatch.Groups[1].Value;

                    var busMatch = InputBusRegex.Match(block);
                    if (busMatch.Success) bus = busMatch.Groups[1].Value;

                    if (string.IsNullOrEmpty(name)) continue;

                    if (name.Equals("Smart Control", StringComparison.OrdinalIgnoreCase))
                    {
                        if (seenInputNames.Add("SolarRemote"))
                        {
                            devices.Add(new TvConnectedDeviceInfo
                            {
                                Category = "Bluetooth",
                                PortOrId = "Bluetooth LE",
                                Name = "Samsung Smart Control (Solar Remote)",
                                Status = "Paired & Connected",
                                Details = "Bluetooth Low Energy Voice & Motion Remote Control"
                            });
                        }
                    }
                    else if (name.IndexOf("wt61p807 rc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             name.IndexOf("sdp-mcirb", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (seenInputNames.Add("IrReceiver"))
                        {
                            devices.Add(new TvConnectedDeviceInfo
                            {
                                Category = "IR Remote",
                                PortOrId = "IR Receiver",
                                Name = "Infrared (IR) Remote Receiver",
                                Status = "Active",
                                Details = "Samsung Hardware IR Sensor (38 kHz)"
                            });
                        }
                    }
                    else if (name.IndexOf("panel key", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (seenInputNames.Add("PanelKey"))
                        {
                            devices.Add(new TvConnectedDeviceInfo
                            {
                                Category = "Chassis Controls",
                                PortOrId = "TV Panel",
                                Name = "TV Hardware Jog Button / Keypad",
                                Status = "Active",
                                Details = "Built-in Physical Chassis Power / Input Button"
                            });
                        }
                    }
                    else if (bus.Equals("0005", StringComparison.OrdinalIgnoreCase) ||
                             name.IndexOf("gamepad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             name.IndexOf("controller", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             name.IndexOf("keyboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             name.IndexOf("headset", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (IsVirtualOrSystemInputDevice(block, bus, name))
                            continue;

                        if (seenInputNames.Add(name))
                        {
                            devices.Add(new TvConnectedDeviceInfo
                            {
                                Category = "Bluetooth / HID",
                                PortOrId = "Bluetooth / USB HID",
                                Name = name,
                                Status = "Connected",
                                Details = "External Controller / Peripheral"
                            });
                        }
                    }
                }
            }
            catch { }
        }

        internal static bool IsVirtualOrSystemInputDevice(string block, string bus, string name)
        {
            if (bus.Equals("0006", StringComparison.OrdinalIgnoreCase)) return true; // BUS_VIRTUAL (uinput)
            if (block.IndexOf("/devices/virtual/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.StartsWith("Smart Control 2016", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Virtual Gamepad", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("gamepad-service", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("voice_app_keyboard", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("bt_headset", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Remote-Input", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static void DetectDvbTuner(List<TvConnectedDeviceInfo> devices)
        {
            try
            {
                if (Directory.Exists("/sys/class/dvb") || Directory.Exists("/dev/dvb"))
                {
                    bool hasFrontend = Directory.Exists("/sys/class/dvb") &&
                        Directory.GetFileSystemEntries("/sys/class/dvb", "*frontend*").Length > 0;

                    if (hasFrontend)
                    {
                        devices.Add(new TvConnectedDeviceInfo
                        {
                            Category = "Tuner",
                            PortOrId = "DVB Frontend (dvb0)",
                            Name = "Integrated Digital TV Broadcast Tuner",
                            Status = "Ready",
                            Details = "Hardware Multi-Standard Demodulator (DVB-T2 / DVB-C / DVB-S2)"
                        });
                    }
                }
            }
            catch { }
        }
    }
}

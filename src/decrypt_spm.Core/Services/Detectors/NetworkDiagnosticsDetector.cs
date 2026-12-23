using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class NetworkDiagnosticsDetector
    {
        private static readonly Regex TcpInUseRegex = new Regex(@"TCP:\s+inuse\s+(\d+)", RegexOptions.Compiled);
        private static readonly Regex UdpInUseRegex = new Regex(@"UDP:\s+inuse\s+(\d+)", RegexOptions.Compiled);
        private static readonly Regex SocketsUsedRegex = new Regex(@"sockets:\s+used\s+(\d+)", RegexOptions.Compiled);

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;

            var ifaces = new List<TvNetworkInterfaceInfo>();
            var ips = new List<string>();

            // 1. Enumerate Network Interfaces via .NET NetworkInterface (per-NIC error isolation)
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                            continue;

                        var iface = new TvNetworkInterfaceInfo
                        {
                            Name = ni.Name,
                            Status = ni.OperationalStatus.ToString()
                        };

                        try
                        {
                            var bytes = ni.GetPhysicalAddress().GetAddressBytes();
                            if (bytes.Length > 0)
                            {
                                iface.MacAddress = string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
                            }
                        }
                        catch { }

                        try
                        {
                            var ipProps = ni.GetIPProperties();
                            foreach (var addr in ipProps.UnicastAddresses)
                            {
                                if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(addr.Address))
                                {
                                    string ipStr = addr.Address.ToString();
                                    iface.IpAddress = ipStr;
                                    if (!ipStr.StartsWith("169.254.", StringComparison.Ordinal) && !ips.Contains(ipStr))
                                    {
                                        ips.Add(ipStr);
                                    }
                                }
                            }
                        }
                        catch { }

                        try
                        {
                            var stats = ni.GetIPv4Statistics();
                            iface.RxTraffic = Formatting.FormatBytes(stats.BytesReceived);
                            iface.TxTraffic = Formatting.FormatBytes(stats.BytesSent);
                        }
                        catch { }

                        ifaces.Add(iface);
                    }
                    catch { }
                }
            }
            catch { }

            // Fallback scan via /sys/class/net if .NET returned empty or missing interfaces
            if (Directory.Exists("/sys/class/net"))
            {
                try
                {
                    foreach (var path in Directory.GetDirectories("/sys/class/net"))
                    {
                        string name = Path.GetFileName(path);
                        if (name == "lo" || ifaces.Any(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        ifaces.Add(new TvNetworkInterfaceInfo
                        {
                            Name = name,
                            Status = "Unknown"
                        });
                    }
                }
                catch { }
            }

            // 2. Gateway from /proc/net/route
            DetectGateway(info);

            // 3. DNS Servers from /etc/resolv.conf
            DetectDns(info);

            // 4. Socket Statistics from /proc/net/sockstat
            DetectSocketStats(info);

            // 5. ARP Neighbors from /proc/net/arp
            DetectArpNeighbors(info);

            info.ActiveIps = ips.Count > 0 ? string.Join(", ", ips) : "Dynamic / Auto";
            if (string.IsNullOrEmpty(info.Gateway)) info.Gateway = "N/A";
            if (string.IsNullOrEmpty(info.DnsServers)) info.DnsServers = "Auto / System";

            // Enrich all detected network interfaces with sysfs, driver, chipset & vendor metadata
            foreach (var iface in ifaces)
            {
                EnrichNetworkInterface(iface);
            }

            info.NetworkInterfaces = ifaces;
        }

        private static void EnrichNetworkInterface(TvNetworkInterfaceInfo iface)
        {
            string name = iface.Name;
            string sysPath = $"/sys/class/net/{name}";

            // 1. MAC address from sysfs if missing
            if ((string.IsNullOrEmpty(iface.MacAddress) || iface.MacAddress == "N/A") && File.Exists($"{sysPath}/address"))
            {
                try
                {
                    string m = File.ReadAllText($"{sysPath}/address").Trim();
                    if (!string.IsNullOrEmpty(m)) iface.MacAddress = m;
                }
                catch { }
            }

            // 2. Operstate
            if (File.Exists($"{sysPath}/operstate"))
            {
                try
                {
                    string st = File.ReadAllText($"{sysPath}/operstate").Trim();
                    if (!string.IsNullOrEmpty(st))
                    {
                        iface.Status = st.Equals("up", StringComparison.OrdinalIgnoreCase) ? "Up" : st;
                    }
                }
                catch { }
            }

            // 3. Duplex
            if (File.Exists($"{sysPath}/duplex"))
            {
                try
                {
                    string d = File.ReadAllText($"{sysPath}/duplex").Trim();
                    if (d.Equals("full", StringComparison.OrdinalIgnoreCase)) iface.Duplex = "Full Duplex";
                    else if (d.Equals("half", StringComparison.OrdinalIgnoreCase)) iface.Duplex = "Half Duplex";
                }
                catch { }
            }

            // 4. MTU
            if (File.Exists($"{sysPath}/mtu"))
            {
                try
                {
                    string mtuStr = File.ReadAllText($"{sysPath}/mtu").Trim();
                    if (!string.IsNullOrEmpty(mtuStr)) iface.Mtu = $"{mtuStr} bytes";
                }
                catch { }
            }

            // 5. Speed from sysfs
            if (File.Exists($"{sysPath}/speed"))
            {
                try
                {
                    string sp = File.ReadAllText($"{sysPath}/speed").Trim();
                    if (int.TryParse(sp, NumberStyles.Integer, CultureInfo.InvariantCulture, out int spVal) && spVal > 0)
                    {
                        iface.Speed = string.Format(CultureInfo.InvariantCulture, "{0} Mbps", spVal);
                    }
                }
                catch { }
            }

            // 6 & 7. Read device/uevent ONCE plus manufacturer/product from sysfs device
            string driver = string.Empty;
            string sysManufacturer = "";
            string sysProduct = "";
            try
            {
                if (File.Exists($"{sysPath}/device/manufacturer"))
                {
                    sysManufacturer = File.ReadAllText($"{sysPath}/device/manufacturer").Trim();
                }
                if (File.Exists($"{sysPath}/device/product"))
                {
                    sysProduct = File.ReadAllText($"{sysPath}/device/product").Trim();
                }

                string ueventPath = $"{sysPath}/device/uevent";
                if (File.Exists(ueventPath))
                {
                    string uevent = File.ReadAllText(ueventPath);
                    using (var sr = new StringReader(uevent))
                    {
                        string? line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.StartsWith("DRIVER=", StringComparison.Ordinal))
                            {
                                driver = line.Substring(7).Trim();
                                break;
                            }
                        }
                    }

                    if (uevent.IndexOf("4e8/20ce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        uevent.IndexOf("04e8:20ce", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (string.IsNullOrEmpty(sysManufacturer)) sysManufacturer = "Samsung Electronics Co., Ltd.";
                        if (string.IsNullOrEmpty(sysProduct)) sysProduct = "Samsung WCK730B (802.11ac Wi-Fi + BT 5.2)";
                    }
                    else if (uevent.IndexOf("sdp-gmac", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             uevent.IndexOf("sdp-mac", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (string.IsNullOrEmpty(sysManufacturer)) sysManufacturer = "Samsung Electronics Co., Ltd.";
                        if (string.IsNullOrEmpty(sysProduct)) sysProduct = "Samsung SDP Integrated Gigabit MAC";
                        if (string.IsNullOrEmpty(driver)) driver = "sdp-gmac";
                    }
                }
            }
            catch { }

            // 8. OUI resolution
            string cleanMac = (iface.MacAddress ?? "").Replace("-", ":").ToUpperInvariant();
            string oui = cleanMac.Length >= 8 ? cleanMac.Substring(0, 8) : "";
            string ouiVendor = ResolveOuiVendor(oui);

            string finalVendor = !string.IsNullOrEmpty(sysManufacturer) ? sysManufacturer : ouiVendor;
            iface.Vendor = finalVendor;
            iface.MacOui = !string.IsNullOrEmpty(oui) ? $"{oui} ({finalVendor})" : finalVendor;

            // 9. Classify type & dynamic hardware model
            bool isWireless = Directory.Exists($"{sysPath}/wireless") || Directory.Exists($"{sysPath}/phy80211") ||
                              name.StartsWith("wlan", StringComparison.OrdinalIgnoreCase) ||
                              name.StartsWith("p2p", StringComparison.OrdinalIgnoreCase);

            if (name.StartsWith("p2p", StringComparison.OrdinalIgnoreCase))
            {
                iface.InterfaceType = "Wi-Fi Direct (P2P Virtual Adapter)";
                iface.HardwareModel = !string.IsNullOrEmpty(sysProduct) ? $"{sysProduct} (Wi-Fi Direct)" : "";
                iface.Driver = driver;
            }
            else if (isWireless || name.StartsWith("wlan", StringComparison.OrdinalIgnoreCase))
            {
                iface.InterfaceType = "Wireless Wi-Fi Adapter";
                iface.HardwareModel = sysProduct;
                iface.Driver = driver;
            }
            else if (name.StartsWith("eth", StringComparison.OrdinalIgnoreCase))
            {
                iface.InterfaceType = "Wired Ethernet (LAN)";
                iface.HardwareModel = sysProduct;
                iface.Driver = driver;
            }
            else
            {
                iface.InterfaceType = "Network Device";
                iface.HardwareModel = sysProduct;
                iface.Driver = driver;
            }
        }

        private static string ResolveOuiVendor(string oui)
        {
            if (string.IsNullOrEmpty(oui)) return "Network Interface Controller";

            if (oui.StartsWith("00:E0:4C", StringComparison.Ordinal) || oui.StartsWith("00:0A:CD", StringComparison.Ordinal) ||
                oui.StartsWith("52:54:00", StringComparison.Ordinal) || oui.StartsWith("00:1E:10", StringComparison.Ordinal))
                return "Realtek Semiconductor Corp.";
            if (oui.StartsWith("00:10:18", StringComparison.Ordinal) || oui.StartsWith("00:90:4C", StringComparison.Ordinal) ||
                oui.StartsWith("B8:27:EB", StringComparison.Ordinal))
                return "Broadcom Corp.";
            if (oui.StartsWith("00:0C:E7", StringComparison.Ordinal) || oui.StartsWith("00:08:22", StringComparison.Ordinal))
                return "MediaTek Inc.";
            if (oui.StartsWith("D0:C2:4E", StringComparison.Ordinal) || oui.StartsWith("D2:C2:4E", StringComparison.Ordinal) ||
                oui.StartsWith("F4:7B:5E", StringComparison.Ordinal) || oui.StartsWith("CC:6E:A4", StringComparison.Ordinal) ||
                oui.StartsWith("BC:D1:77", StringComparison.Ordinal) || oui.StartsWith("AC:5F:3E", StringComparison.Ordinal) ||
                oui.StartsWith("70:2C:1F", StringComparison.Ordinal))
                return "Samsung Electronics Co., Ltd.";

            return "Network Interface Controller";
        }

        private static void DetectGateway(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/net/route"))
                {
                    foreach (var line in File.ReadAllLines("/proc/net/route"))
                    {
                        var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3 && parts[1] == "00000000" && parts[2] != "00000000")
                        {
                            uint gwHex = Convert.ToUInt32(parts[2], 16);
                            byte b1 = (byte)(gwHex & 0xFF);
                            byte b2 = (byte)((gwHex >> 8) & 0xFF);
                            byte b3 = (byte)((gwHex >> 16) & 0xFF);
                            byte b4 = (byte)((gwHex >> 24) & 0xFF);
                            info.Gateway = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", b1, b2, b3, b4);
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        private static void DetectDns(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/etc/resolv.conf"))
                {
                    var dnsList = new List<string>();
                    foreach (var line in File.ReadAllLines("/etc/resolv.conf"))
                    {
                        if (line.Trim().StartsWith("nameserver", StringComparison.OrdinalIgnoreCase))
                        {
                            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 && !dnsList.Contains(parts[1]))
                            {
                                dnsList.Add(parts[1]);
                            }
                        }
                    }
                    if (dnsList.Count > 0)
                    {
                        info.DnsServers = string.Join(", ", dnsList);
                    }
                }
            }
            catch { }
        }

        private static void DetectSocketStats(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/net/sockstat"))
                {
                    string content = File.ReadAllText("/proc/net/sockstat");
                    var tcpMatch = TcpInUseRegex.Match(content);
                    var udpMatch = UdpInUseRegex.Match(content);
                    var sockMatch = SocketsUsedRegex.Match(content);
                    string tcp = tcpMatch.Success ? tcpMatch.Groups[1].Value : "0";
                    string udp = udpMatch.Success ? udpMatch.Groups[1].Value : "0";
                    string totalSocks = sockMatch.Success ? sockMatch.Groups[1].Value : "N/A";
                    info.SocketStats = $"TCP: {tcp} in use | UDP: {udp} in use | Total Sockets: {totalSocks}";
                }
            }
            catch { }
            if (string.IsNullOrEmpty(info.SocketStats)) info.SocketStats = "TCP / UDP Active";
        }

        private static void DetectArpNeighbors(TvInfoModel info)
        {
            try
            {
                if (File.Exists("/proc/net/arp"))
                {
                    var list = new List<TvArpNeighborInfo>();
                    foreach (var line in File.ReadAllLines("/proc/net/arp"))
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("IP address", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (line.Contains("00:00:00:00:00:00"))
                            continue;
                        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 6)
                        {
                            list.Add(new TvArpNeighborInfo
                            {
                                IpAddress = parts[0],
                                MacAddress = parts[3].ToUpperInvariant(),
                                InterfaceName = parts[5]
                            });
                        }
                    }
                    info.ArpNeighbors = list;
                    if (list.Count > 0)
                    {
                        info.ArpNeighborsCount = string.Format(CultureInfo.InvariantCulture, "{0} active LAN neighbors", list.Count);
                    }
                }
            }
            catch { }
        }
    }
}

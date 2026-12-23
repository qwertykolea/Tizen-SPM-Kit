using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Resolves the device's active non-loopback LAN IPv4 address for TV UI/QR and UPnP probes.
    /// </summary>
    public static class LocalNetworkInfo
    {
        public static string GetPrimaryIpAddress()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                            continue;
                        if (ni.OperationalStatus != OperationalStatus.Up && ni.OperationalStatus != OperationalStatus.Unknown)
                            continue;

                        var props = ni.GetIPProperties();
                        foreach (var addr in props.UnicastAddresses)
                        {
                            if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                            {
                                string ipStr = addr.Address.ToString();
                                if (!ipStr.StartsWith("169.254.", StringComparison.Ordinal) &&
                                    !ipStr.StartsWith("127.", StringComparison.Ordinal))
                                {
                                    return ipStr;
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            string? json = LocalHttpClient.GetString("http://127.0.0.1:8001/api/v2/", 600);
            if (!string.IsNullOrEmpty(json))
            {
                string ip = JsonReader.ExtractJsonValue(json!, "ip");
                if (!string.IsNullOrEmpty(ip) &&
                    !ip.StartsWith("127.", StringComparison.Ordinal) &&
                    !ip.StartsWith("169.254.", StringComparison.Ordinal))
                {
                    return ip;
                }
            }

            return "127.0.0.1";
        }
    }
}

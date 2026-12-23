using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class WifiDiagnosticsDetector
    {
        private static readonly Regex MacAddressRegex = new Regex(@"^([0-9A-Fa-f]{2}[:\-]){5}[0-9A-Fa-f]{2}$", RegexOptions.Compiled);
        private static readonly Regex TxPwrChannelRegex = new Regex(@"(?:siso|mimo|cdd),\s*(\d+),", RegexOptions.Compiled);
        private static readonly Regex NssRegex = new Regex(@"Nss\|(?:0x)?(\d+)", RegexOptions.Compiled);
        private static readonly Regex Bw5gRegex = new Regex(@"(?:D:)?Sta5gBw\|(?:0x)?([0-9a-fA-F]+)", RegexOptions.Compiled);
        private static readonly Regex Bw2gRegex = new Regex(@"(?:D:)?Sta2gBw\|(?:0x)?([0-9a-fA-F]+)", RegexOptions.Compiled);
        private static readonly Regex StaVhtRegex = new Regex(@"D:StaVHT\|0x1", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex StaHtRegex = new Regex(@"D:StaHT\|0x1", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CapLdpcRegex = new Regex(@"D:LdpcTx\|0x1", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CapStbcRegex = new Regex(@"D:StbcTx\|0x1", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CapMuMimoRegex = new Regex(@"D:StaVHTMuBfee\|0x1", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CapWowRegex = new Regex(@"(?:D:)?Wow\|(?:0x)?1\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static volatile string _detectedEssid = string.Empty;

        public static void SetDetectedEssid(string? essid)
        {
            _detectedEssid = string.IsNullOrWhiteSpace(essid) ? string.Empty : essid!.Trim();
        }

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;

            // Samsung /api/v2/ sometimes puts the AP BSSID into the "ssid" JSON field.
            // Only populate WifiBssid when the raw value is actually MAC-shaped.
            if (!string.IsNullOrEmpty(info.WifiSsid) && MacAddressRegex.IsMatch(info.WifiSsid.Trim()))
            {
                info.WifiBssid = info.WifiSsid.Trim();
            }

            string currentEssid = _detectedEssid;
            if (!string.IsNullOrEmpty(currentEssid))
            {
                info.WifiSsid = currentEssid;
            }

            int activeChannel = 0;
            string band = "";
            int nss = 0;

            // 1. Read /proc/net/wlan/get_txpwr_tbl for active operating channel
            try
            {
                if (File.Exists("/proc/net/wlan/get_txpwr_tbl"))
                {
                    string content = File.ReadAllText("/proc/net/wlan/get_txpwr_tbl");
                    var match = TxPwrChannelRegex.Match(content);
                    if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ch))
                    {
                        activeChannel = ch;
                    }
                }
            }
            catch { }

            // 2. Read /proc/net/wlan/cfg for Sta5gBw / Sta2gBw / Nss / Capabilities
            string bw5gHex = "";
            string bw2gHex = "";
            bool staVht = false;
            bool staHt = false;
            bool capLdpc = false, capStbc = false, capMuMimo = false, capWow = false;
            try
            {
                if (File.Exists("/proc/net/wlan/cfg"))
                {
                    string cfg = File.ReadAllText("/proc/net/wlan/cfg");
                    var nssMatch = NssRegex.Match(cfg);
                    if (nssMatch.Success && int.TryParse(nssMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                    {
                        nss = n;
                    }

                    var bw5g = Bw5gRegex.Match(cfg);
                    if (bw5g.Success) bw5gHex = bw5g.Groups[1].Value;

                    var bw2g = Bw2gRegex.Match(cfg);
                    if (bw2g.Success) bw2gHex = bw2g.Groups[1].Value;

                    staVht = StaVhtRegex.IsMatch(cfg);
                    staHt = StaHtRegex.IsMatch(cfg);
                    capLdpc = CapLdpcRegex.IsMatch(cfg);
                    capStbc = CapStbcRegex.IsMatch(cfg);
                    capMuMimo = CapMuMimoRegex.IsMatch(cfg);
                    capWow = CapWowRegex.IsMatch(cfg);
                }
            }
            catch { }

            // 3. Classify Band from actual active channel (never guess 5 GHz solely from static Sta5gBw capability)
            if (activeChannel > 0)
            {
                if (activeChannel >= 36)
                {
                    band = "5 GHz";
                    int freq = 5000 + (activeChannel * 5);
                    info.WifiChannel = string.Format(CultureInfo.InvariantCulture, "Channel {0} ({1} MHz • 5 GHz Band)", activeChannel, freq);
                }
                else if (activeChannel >= 1 && activeChannel <= 14)
                {
                    band = "2.4 GHz";
                    int freq = activeChannel == 14 ? 2484 : 2407 + (activeChannel * 5);
                    info.WifiChannel = string.Format(CultureInfo.InvariantCulture, "Channel {0} ({1} MHz • 2.4 GHz Band)", activeChannel, freq);
                }
                else
                {
                    info.WifiChannel = string.Format(CultureInfo.InvariantCulture, "Channel {0}", activeChannel);
                }
            }

            info.WifiBand = band;
            if (!string.IsNullOrEmpty(band))
            {
                bool is5Ghz = band.IndexOf("5", StringComparison.Ordinal) >= 0;
                string rawBw = is5Ghz ? bw5gHex : bw2gHex;
                if (!string.IsNullOrEmpty(rawBw) &&
                    int.TryParse(rawBw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int bwCode))
                {
                    string? widthText = bwCode switch
                    {
                        0 => "20 MHz",
                        1 => "40 MHz",
                        2 => "80 MHz",
                        3 => "160 MHz",
                        _ => null
                    };
                    if (!string.IsNullOrEmpty(widthText)) info.WifiChannelWidth = widthText!;
                }

                // 802.11ac (VHT) and MU-MIMO only operate on 5 GHz; 2.4 GHz uses 802.11n (HT)
                if (is5Ghz && staVht) info.WifiStandard = "802.11ac (VHT)";
                else if (staHt) info.WifiStandard = "802.11n (HT)";

                var caps = new List<string>();
                if (capLdpc) caps.Add("LDPC");
                if (capStbc) caps.Add("STBC");
                if (is5Ghz && capMuMimo) caps.Add("MU-MIMO");
                if (capWow) caps.Add("WoW");
                if (caps.Count > 0) info.WifiCapabilities = string.Join(" • ", caps);
            }

            if (nss > 0)
            {
                info.WifiMimoStreams = string.Format(CultureInfo.InvariantCulture, "{0}x{0} MIMO ({0} Spatial Streams)", nss);
            }

            // 4. Read /proc/net/wireless for RSSI and Link Quality (prefer wlan* over virtual/p2p interfaces)
            try
            {
                if (File.Exists("/proc/net/wireless"))
                {
                    string[] lines = File.ReadAllLines("/proc/net/wireless");
                    string? selectedLine = null;
                    string? fallbackLine = null;

                    foreach (var line in lines)
                    {
                        if (line.IndexOf(':') < 0 || line.IndexOf('|') >= 0) continue;
                        string trimmed = line.TrimStart();
                        if (trimmed.StartsWith("wlan", StringComparison.OrdinalIgnoreCase))
                        {
                            selectedLine = trimmed;
                            break;
                        }
                        if (fallbackLine == null)
                        {
                            fallbackLine = trimmed;
                        }
                    }

                    string? targetLine = selectedLine ?? fallbackLine;
                    if (!string.IsNullOrEmpty(targetLine))
                    {
                        var parts = targetLine!.Split(new[] { ' ', '\t', ':' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4)
                        {
                            string levelStr = parts[3].TrimEnd('.');
                            string noiseStr = parts.Length > 4 ? parts[4].TrimEnd('.') : "";

                            if (int.TryParse(levelStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawLevel) && rawLevel != 0)
                            {
                                // Linux wireless extensions reports level as (dBm + 256) when > 100
                                int dbm = rawLevel > 100 ? (rawLevel - 256) : rawLevel;
                                int qualityPct = Math.Max(0, Math.Min(100, 2 * (dbm + 100)));
                                string qualDesc = qualityPct >= 75 ? "Excellent" : qualityPct >= 50 ? "Good" : qualityPct >= 30 ? "Fair" : "Weak";
                                info.WifiSignalRssi = string.Format(CultureInfo.InvariantCulture, "{0} dBm ({1} • {2}%)", dbm, qualDesc, qualityPct);
                            }

                            if (int.TryParse(noiseStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawNoise) && rawNoise != 0)
                            {
                                int noiseDbm = rawNoise > 100 ? (rawNoise - 256) : rawNoise;
                                info.WifiNoiseFloor = string.Format(CultureInfo.InvariantCulture, "{0} dBm", noiseDbm);
                            }
                        }
                    }
                }
            }
            catch { }
        }
    }
}

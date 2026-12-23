using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class SamsungApiDetector
    {
        private static readonly Regex ModelDiagonalRegex = new Regex(@"(?:[A-Z]{1,3})(\d{2})[A-Z]", RegexOptions.Compiled);
        private static readonly Regex NameDiagonalRegex = new Regex(@"(\d{2})[\s""]*TV", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;

            string? json = LocalHttpClient.GetString("http://127.0.0.1:8001/api/v2/", 1200);
            if (!string.IsNullOrEmpty(json))
            {
                ParseSamsungApiResponse(info, json!);
            }
        }

        public static void ParseSamsungApiResponse(TvInfoModel info, string json)
        {
            if (info == null || string.IsNullOrEmpty(json)) return;

            string modelName = JsonReader.ExtractJsonValue(json, "modelName");
            string friendlyName = JsonReader.ExtractJsonValue(json, "name");
            string socModel = JsonReader.ExtractJsonValue(json, "model");
            string resolution = JsonReader.ExtractJsonValue(json, "resolution");
            string countryCode = JsonReader.ExtractJsonValue(json, "countryCode");
            string language = JsonReader.ExtractJsonValue(json, "Language");
            string developerIp = JsonReader.ExtractJsonValue(json, "developerIP");
            string developerMode = JsonReader.ExtractJsonValue(json, "developerMode");
            string networkType = JsonReader.ExtractJsonValue(json, "networkType");
            string ssid = JsonReader.ExtractJsonValue(json, "ssid");
            string wifiMac = JsonReader.ExtractJsonValue(json, "wifiMac");
            string agreement = JsonReader.ExtractJsonValue(json, "smartHubAgreement");

            if (!string.IsNullOrEmpty(modelName))
            {
                info.ExactModelName = modelName;
                info.ModelName = !string.IsNullOrEmpty(friendlyName) ? $"{modelName} ({friendlyName})" : modelName;
            }

            if (!string.IsNullOrEmpty(friendlyName))
            {
                info.DeviceFriendlyName = friendlyName;
            }

            if (!string.IsNullOrEmpty(socModel))
            {
                info.SoCPlatform = socModel;
            }

            // Resolution from device JSON
            if (!string.IsNullOrEmpty(resolution))
            {
                info.DisplayResolution = resolution;
                info.ScreenResolution = resolution;
            }

            // Diagonal extraction from model name or friendly name
            var diagMatch = ModelDiagonalRegex.Match(modelName);
            if (diagMatch.Success)
            {
                string inches = diagMatch.Groups[1].Value;
                if (int.TryParse(inches, NumberStyles.Integer, CultureInfo.InvariantCulture, out int inchVal))
                {
                    int cm = (int)Math.Round(inchVal * 2.54);
                    info.DisplayDiagonal = string.Format(CultureInfo.InvariantCulture, "{0}\" ({1} cm)", inches, cm);
                }
            }
            else if (!string.IsNullOrEmpty(friendlyName))
            {
                var nameDiag = NameDiagonalRegex.Match(friendlyName);
                if (nameDiag.Success)
                {
                    string inches = nameDiag.Groups[1].Value;
                    if (int.TryParse(inches, NumberStyles.Integer, CultureInfo.InvariantCulture, out int inchVal))
                    {
                        int cm = (int)Math.Round(inchVal * 2.54);
                        info.DisplayDiagonal = string.Format(CultureInfo.InvariantCulture, "{0}\" ({1} cm)", inches, cm);
                    }
                }
            }

            // Region & Country (resolved dynamically via .NET RegionInfo without hardcoded countries)
            if (!string.IsNullOrEmpty(countryCode))
            {
                info.CountryCode = countryCode;
                info.RegionName = MapCountryCode(countryCode);
            }

            if (!string.IsNullOrEmpty(language))
            {
                info.Language = language;
            }

            // Developer Mode
            if (developerMode == "1")
            {
                info.DeveloperMode = !string.IsNullOrEmpty(developerIp)
                    ? $"Active (Host: {developerIp})"
                    : "Active";
            }
            else if (!string.IsNullOrEmpty(developerMode))
            {
                info.DeveloperMode = "Disabled";
            }

            // Network Type
            if (networkType.Equals("wireless", StringComparison.OrdinalIgnoreCase))
            {
                info.NetworkType = "Wireless Wi-Fi";
            }
            else if (networkType.Equals("wired", StringComparison.OrdinalIgnoreCase))
            {
                info.NetworkType = "Wired Ethernet (LAN)";
            }
            else if (!string.IsNullOrEmpty(networkType))
            {
                info.NetworkType = networkType;
            }

            if (!string.IsNullOrEmpty(ssid)) info.WifiSsid = ssid;
            if (!string.IsNullOrEmpty(wifiMac)) info.WifiMac = wifiMac;
            if (!string.IsNullOrEmpty(agreement))
            {
                info.SmartHubAgreement = agreement.Equals("true", StringComparison.OrdinalIgnoreCase) ? "Agreed (Active)" : "Pending";
            }

            // Features from isSupport (Samsung returns isSupport as an escaped JSON string; fall back to top-level json)
            string supportJson = JsonReader.ExtractJsonValue(json, "isSupport");
            string featureSource = !string.IsNullOrEmpty(supportJson) ? supportJson : json;

            var features = new List<string>();
            if (IsFeatureEnabled(featureSource, "EDEN_available")) features.Add("EDEN SmartHub OS");
            if (IsFeatureEnabled(featureSource, "remote_voiceControl")) features.Add("Voice Remote (Bixby)");
            if (IsFeatureEnabled(featureSource, "remote_touchPad")) features.Add("TouchPad Remote");
            if (IsFeatureEnabled(featureSource, "remote_fourDirections")) features.Add("D-Pad Remote");
            if (IsFeatureEnabled(featureSource, "GamePadSupport") || IsFeatureEnabled(json, "GamePadSupport")) features.Add("Bluetooth Gamepad");
            if (IsFeatureEnabled(featureSource, "ImeSyncedSupport")) features.Add("IME Synced Input");
            if (IsFeatureEnabled(featureSource, "TokenAuthSupport")) features.Add("Token Authentication");
            if (IsFeatureEnabled(featureSource, "DMP_available")) features.Add("DMP Media Player");

            if (features.Count > 0)
            {
                info.SupportedFeatures = string.Join(", ", features);
            }
        }

        private static bool IsFeatureEnabled(string json, string key)
        {
            return JsonReader.ExtractJsonValue(json, key).Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly Dictionary<string, string> IsoCountryFallback = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AU"] = "Australia", ["AT"] = "Austria", ["BE"] = "Belgium", ["BG"] = "Bulgaria",
            ["BR"] = "Brazil", ["BY"] = "Belarus", ["CA"] = "Canada", ["CH"] = "Switzerland",
            ["CN"] = "China", ["CZ"] = "Czechia", ["DE"] = "Germany", ["DK"] = "Denmark",
            ["EE"] = "Estonia", ["ES"] = "Spain", ["FI"] = "Finland", ["FR"] = "France",
            ["GB"] = "United Kingdom", ["GE"] = "Georgia", ["GR"] = "Greece", ["HR"] = "Croatia",
            ["HU"] = "Hungary", ["IE"] = "Ireland", ["IL"] = "Israel", ["IN"] = "India",
            ["IT"] = "Italy", ["JP"] = "Japan", ["KR"] = "South Korea", ["KZ"] = "Kazakhstan",
            ["LT"] = "Lithuania", ["LV"] = "Latvia", ["MD"] = "Moldova", ["MX"] = "Mexico",
            ["NL"] = "Netherlands", ["NO"] = "Norway", ["NZ"] = "New Zealand", ["PL"] = "Poland",
            ["PT"] = "Portugal", ["RO"] = "Romania", ["RS"] = "Serbia", ["RU"] = "Russia",
            ["SE"] = "Sweden", ["SG"] = "Singapore", ["SI"] = "Slovenia", ["SK"] = "Slovakia",
            ["TR"] = "Turkey", ["UA"] = "Ukraine", ["UK"] = "United Kingdom", ["US"] = "United States",
            ["UZ"] = "Uzbekistan"
        };

        internal static string MapCountryCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return string.Empty;
            string upper = code.Trim().ToUpperInvariant();
            try
            {
                var region = new RegionInfo(upper);
                if (!string.IsNullOrWhiteSpace(region.EnglishName))
                    return $"{upper} ({region.EnglishName})";
            }
            catch { }

            if (IsoCountryFallback.TryGetValue(upper, out string? name))
            {
                return $"{upper} ({name})";
            }

            return upper;
        }
    }
}

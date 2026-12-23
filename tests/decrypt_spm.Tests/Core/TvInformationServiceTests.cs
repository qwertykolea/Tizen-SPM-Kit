using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Server;
using decrypt_spm.Core.Services;
using decrypt_spm.Core.Services.Detectors;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class TvInformationServiceTests
    {
        [Fact]
        public void GetTvInformation_ReturnsPopulatedModelWithDefaultsAndDrmStatus()
        {
            var service = new TvInformationService();
            var info = service.GetTvInformation(AppConstants.DefaultHttpPort);

            Assert.NotNull(info);
            Assert.Equal(AppConstants.DefaultHttpPort, info.Port);
            Assert.True(info.ProcessorCount > 0);
            Assert.False(string.IsNullOrWhiteSpace(info.Architecture));
            Assert.False(string.IsNullOrWhiteSpace(info.DrmStatus));
            Assert.NotNull(info.StorageDrives);
            Assert.NotNull(info.NetworkInterfaces);
        }

        [Fact]
        public void TvInfoModel_DoesNotContainHardcodedUserIps()
        {
            var service = new TvInformationService();
            var info = service.GetTvInformation();

            Assert.DoesNotContain("192.168.1.120", info.ActiveIps);
            Assert.DoesNotContain("192.168.1.120", info.Gateway);
        }

        [Theory]
        [InlineData("simple", "simple")]
        [InlineData("hello \"world\"", "hello \\\"world\\\"")]
        [InlineData("line1\nline2\r\n", "line1\\nline2\\r\\n")]
        [InlineData("C:\\path\\to\\file", "C:\\\\path\\\\to\\\\file")]
        [InlineData("tab\there", "tab\\there")]
        public void EscapeJson_CorrectlyEscapesControlCharacters(string input, string expected)
        {
            string escaped = TvHttpServer.EscapeJson(input);
            Assert.Equal(expected, escaped);
        }

        [Fact]
        public void JsonObjectBuilder_HandlesNonFiniteDoublesAndCommaDecimalCulture()
        {
            var prev = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("uk-UA");
                string json = new JsonObjectBuilder()
                    .Field("nan", double.NaN)
                    .Field("inf", double.PositiveInfinity)
                    .Field("val", 12.5)
                    .ToString();

                Assert.Equal("{\"nan\":null,\"inf\":null,\"val\":12.5}", json);
                Assert.Equal("1.5 MB", Formatting.FormatBytes(1572864));
                Assert.Equal("1.50 MB", Formatting.FormatMegabytesTwoDecimals(1572864));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prev;
            }
        }

        [Fact]
        public void GetPrimaryIpAddress_ReturnsValidNonEmptyIp()
        {
            string ip = LocalNetworkInfo.GetPrimaryIpAddress();
            Assert.False(string.IsNullOrWhiteSpace(ip));
            Assert.True(System.Net.IPAddress.TryParse(ip, out _));
        }

        [Fact]
        public void GetTvInformation_PopulatesHardwareAndApps()
        {
            var service = new TvInformationService();
            var info = service.GetTvInformation();

            Assert.NotNull(info.DisplayResolution);
            Assert.NotNull(info.InstalledAppDetails);
            Assert.Contains(info.InstalledAppDetails, a => a.PackageId == AppConstants.AppId);

            var summary = service.GetTvSummaryInformation();
            string summaryJson = decrypt_spm.Core.Server.TvInfoJsonBuilder.BuildTvInfoSummaryJson(summary);
            Assert.Contains("platformVersion", summaryJson);
            Assert.Contains("activeIps", summaryJson);
            Assert.DoesNotContain("installedAppDetails", summaryJson);
        }

        [Fact]
        public void AppConstants_AllowedScanRoots_ContainsStandardTvMounts()
        {
            Assert.Contains("/opt/media", AppConstants.AllowedScanRoots);
            Assert.Contains("/opt/usr/home/owner/content", AppConstants.AllowedScanRoots);
            Assert.Contains("/mnt", AppConstants.AllowedScanRoots);
            Assert.DoesNotContain("/opt/usr", AppConstants.AllowedScanRoots);
            Assert.DoesNotContain("/tmp", AppConstants.AllowedScanRoots);
            Assert.DoesNotContain("/", AppConstants.AllowedScanRoots);
            Assert.DoesNotContain("/etc", AppConstants.AllowedScanRoots);
        }

        [Fact]
        public void SamsungApiDetector_ParseSamsungApiResponse_ParsesEscapedIsSupportAndHandlesNull()
        {
            var info = new TvInfoModel();
            string mockJson = "{\"device\":{\"modelName\":\"QE55Q70TATXUA\",\"name\":\"Samsung \\\"Q70\\\" 55 TV\",\"model\":\"20_NIKEL_UHD\",\"resolution\":\"3840x2160\",\"countryCode\":\"UA\",\"Language\":\"uk_UA\",\"duid\":\"uuid:test-123\",\"developerMode\":\"1\",\"developerIP\":\"192.168.1.50\",\"networkType\":\"wireless\",\"ssid\":\"MyHomeWifi\",\"wifiMac\":\"AA:BB:CC:DD:EE:FF\",\"smartHubAgreement\":\"true\",\"emptyField\":null,\"isSupport\":\"{\\\"EDEN_available\\\":\\\"true\\\",\\\"remote_voiceControl\\\":\\\"true\\\"}\"}}";

            SamsungApiDetector.ParseSamsungApiResponse(info, mockJson);

            Assert.Equal("QE55Q70TATXUA", info.ExactModelName);
            Assert.Equal("Samsung \"Q70\" 55 TV", info.DeviceFriendlyName);
            Assert.Equal("55\" (140 cm)", info.DisplayDiagonal);
            Assert.Contains("3840x2160", info.DisplayResolution);
            Assert.Equal("UA", info.CountryCode);
            Assert.Contains("Ukraine", info.RegionName);
            Assert.Equal("uk_UA", info.Language);
            Assert.Contains("192.168.1.50", info.DeveloperMode);
            Assert.Contains("EDEN SmartHub OS", info.SupportedFeatures);
            Assert.Contains("Voice Remote (Bixby)", info.SupportedFeatures);
            Assert.Equal(string.Empty, JsonReader.ExtractJsonValue(mockJson, "emptyField"));
        }

        [Fact]
        public void InstalledAppsDetector_InspectAppDirectory_DoesNotMatchXmlDeclarationVersion()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "spm_appxml_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string tpkDir = Path.Combine(tempDir, "com.example.tpk");
                Directory.CreateDirectory(tpkDir);
                File.WriteAllText(
                    Path.Combine(tpkDir, "tizen-manifest.xml"),
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<manifest package=\"com.example.tpk\" version=\"2.4.7\" api-version=\"4.0\"><ui-application type=\"dotnet\"><label xml:lang=\"en-us\">My TPK App</label></ui-application></manifest>");

                var tpkInfo = InstalledAppsDetector.InspectAppDirectory(tpkDir, "com.example.tpk", null);
                Assert.Equal("2.4.7", tpkInfo.Version);
                Assert.Equal("My TPK App", tpkInfo.DisplayName);
                Assert.Equal(".NET Core (Tizen)", tpkInfo.AppType);

                string wgtDir = Path.Combine(tempDir, "com.example.wgt");
                Directory.CreateDirectory(wgtDir);
                File.WriteAllText(
                    Path.Combine(wgtDir, "config.xml"),
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<widget id=\"http://example/app\" version=\"3.9.1\"><name>My WGT App</name></widget>");

                var wgtInfo = InstalledAppsDetector.InspectAppDirectory(wgtDir, "com.example.wgt", null);
                Assert.Equal("3.9.1", wgtInfo.Version);
                Assert.Equal("My WGT App", wgtInfo.DisplayName);
                Assert.Equal("Web App (WGT)", wgtInfo.AppType);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SamsungSystemDetector_Detect_PopulatesSystemSettings()
        {
            var info = new TvInfoModel();
            SamsungSystemDetector.Detect(info);

            Assert.NotNull(info.SystemSettings);
            Assert.NotNull(info.SystemSettings.ModelInfo);
            Assert.NotNull(info.SystemSettings.LocationSet);
        }

        [Fact]
        public void InstalledAppsDetector_Detect_PopulatesAppDetailsList()
        {
            var info = new TvInfoModel();
            InstalledAppsDetector.Detect(info);

            Assert.NotNull(info.InstalledAppDetails);
            Assert.Contains(info.InstalledAppDetails, a => a.PackageId == AppConstants.AppId);
            var spmApp = info.InstalledAppDetails.First(a => a.PackageId == AppConstants.AppId);
            Assert.Equal(AppConstants.AppName, spmApp.DisplayName);
            Assert.Equal(AppConstants.AppVersion, spmApp.Version);
        }

        [Fact]
        public void ConnectedDevicesDetector_Detect_PopulatesConnectedDevicesList()
        {
            var info = new TvInfoModel();
            ConnectedDevicesDetector.Detect(info);

            Assert.NotNull(info.ConnectedDevices);
        }

        [Theory]
        [InlineData("0Z9Y8X7W6V5U4T3", true)]
        [InlineData("0ABCRCR1234567", true)]
        [InlineData("0987654321RCR", false)]
        [InlineData("uuid:12345678-1234", false)]
        [InlineData("Unknown", false)]
        [InlineData("0000000000", false)]
        [InlineData("1234567", false)]
        [InlineData("", false)]
        public void SerialNumberResolver_IsValidSerial_AcceptsValidAndRejectsPlaceholders(string candidate, bool expected)
        {
            Assert.Equal(expected, SerialNumberResolver.IsValidSerial(candidate));
        }

        [Fact]
        public void TvInformationService_CachedSummary_SurfacesNewlyCachedSerialWithinTier3Ttl()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "spm_sn_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                AppConstants.ConfigureDataDirectory(tempDir);
                var service = new TvInformationService();
                _ = service.GetTvInformation();

                const string expectedSn = "0TESTSN12345678";
                SerialNumberResolver.SetCachedSerial(expectedSn);

                var summary = service.GetTvSummaryInformation();
                Assert.Equal(expectedSn, summary.SystemSettings.SerialNumber);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SerialNumberResolver_ExtractSearchableText_RecoversSerialFromNullPaddedBuffer()
        {
            byte[] buf = System.Text.Encoding.ASCII.GetBytes("\0\0MODEL=TEST\0SN:0Z9Y8X7W6V5U4T3\0\0");
            string text = SerialNumberResolver.ExtractSearchableText(buf);
            Assert.Contains("SN:0Z9Y8X7W6V5U4T3", text);
        }
    }
}

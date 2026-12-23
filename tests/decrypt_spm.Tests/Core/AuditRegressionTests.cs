using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Server;
using decrypt_spm.Core.Services;
using decrypt_spm.Core.Services.Detectors;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    [Collection("StoragePolicy")]
    public class AuditRegressionTests : IDisposable
    {
        private readonly string _tempDir;

        public AuditRegressionTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "spm_audit_reg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, true); } catch { }
            }
        }

        [Fact]
        public void UnescapeProcMountPath_DecodesUtf8OctalSequencesProperly()
        {
            // "Флешка 1" in UTF-8 octal escapes: Ф=\320\244, space=\040
            string escaped = @"/opt/media/\320\244\320\273\320\265\321\210\320\272\320\260\0401";
            string decoded = StorageScannerService.UnescapeProcMountPath(escaped);
            Assert.Equal("/opt/media/Флешка 1", decoded);
        }

        [Theory]
        [InlineData("/opt/media/USBDriveA1", true)]
        [InlineData("/opt/usr/home/owner/content", true)]
        [InlineData("/", false)]
        [InlineData("/opt", false)]
        [InlineData("/opt/GAIA", false)]
        [InlineData("/opt/systemrw", false)]
        [InlineData("/emps/something", false)]
        public void IsScannableStorageMount_ExcludesNonScannableSystemMounts(string mountPath, bool expected)
        {
            Assert.Equal(expected, StorageScannerService.IsScannableStorageMount(mountPath));
        }

        [Theory]
        [InlineData("localhost:8088", true)]
        [InlineData("127.0.0.1:8088", true)]
        [InlineData("192.168.1.50:8088", true)]
        [InlineData("[::1]:8088", true)]
        [InlineData("smarttv.local:8088", true)]
        [InlineData("evil.example.com:8088", false)]
        [InlineData("attacker.io", false)]
        public void IsAllowedHostHeader_BlocksExternalDnsRebindingHosts(string host, bool expected)
        {
            Assert.Equal(expected, StorageAccessPolicy.IsAllowedHostHeader(host));
        }

        [Fact]
        public void IsSquashFsArchive_RecognizesBothLittleAndBigEndianMagic()
        {
            var svc = new ZipArchiveService();
            Assert.True(svc.IsSquashFsArchive(new byte[] { (byte)'h', (byte)'s', (byte)'q', (byte)'s' }));
            Assert.True(svc.IsSquashFsArchive(new byte[] { (byte)'s', (byte)'q', (byte)'s', (byte)'h' }));
            Assert.False(svc.IsSquashFsArchive(new byte[] { 0x50, 0x4B, 0x03, 0x04 }));
        }

        [Theory]
        [InlineData("0", "Protected / System")]
        [InlineData("250", "Foreground / Normal")]
        [InlineData("600", "Background")]
        [InlineData("804", "High Kill Priority (Background Service)")]
        public void FormatOomScoreLabel_MapsLinuxScoreRangesAccurately(string raw, string expected)
        {
            Assert.Equal(expected, CpuAndMemoryDetector.FormatOomScoreLabel(raw));
        }

        [Fact]
        public void MultipartParser_NonFilePartExceeding256KB_ThrowsPayloadTooLarge()
        {
            string boundary = "----NonFileCap";
            string hugeField = new string('X', MultipartParser.MaxNonFilePartBytes + 1024);
            string body = $"--{boundary}\r\nContent-Disposition: form-data; name=\"paths\"\r\n\r\n{hugeField}\r\n--{boundary}--\r\n";
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(body));
            Assert.Throws<PayloadTooLargeException>(() => MultipartParser.Parse(ms, boundary));
        }

        [Fact]
        public void InspectArchiveWithManifest_ReturnsEntriesAndManifestInSinglePass()
        {
            string zipPath = Path.Combine(_tempDir, "sample.wgt");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var cfg = zip.CreateEntry("config.xml");
                using (var w = new StreamWriter(cfg.Open())) w.Write("<widget id=\"demo\"/>");
                var js = zip.CreateEntry("js/app.js");
                using (var w = new StreamWriter(js.Open())) w.Write("console.log('ok');");
            }

            var svc = new ZipArchiveService();
            var (entries, manifest) = svc.InspectArchiveWithManifest(zipPath);
            Assert.Equal(2, entries.Count);
            Assert.Contains("demo", manifest);
        }

        [Fact]
        public void ParseAuthorSignatureCertificate_ExtractsSubjectAndExpiry()
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=TizenTestAuthor", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
            string b64 = Convert.ToBase64String(cert.Export(X509ContentType.Cert));
            string xml = $"<Signature><KeyInfo><X509Data><X509Certificate>{b64}</X509Certificate></X509Data></KeyInfo></Signature>";

            string parsed = CpuAndMemoryDetector.ParseAuthorSignatureCertificate(xml);
            Assert.Contains("TizenTestAuthor", parsed);
            Assert.Contains("Valid until", parsed);
        }
    }
}

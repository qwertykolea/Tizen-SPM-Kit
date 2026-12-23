using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using decrypt_spm.Core.Engine;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Tests.Core
{
    public class MockDrmService : IDrmService
    {
        public Func<string, (int ReturnCode, IntPtr Handle)> OnLoadLicense { get; set; } = _ => (0, new IntPtr(1));
        public Func<IntPtr, string, (int ReturnCode, byte[] Data)> OnDecryptSpm { get; set; } = (_, __) => (0, Encoding.UTF8.GetBytes("decrypted_content"));
        public int LoadCalls { get; private set; }
        public int CloseCalls { get; private set; }

        public int LoadLicense(string licensePath, out IntPtr licenseHandle)
        {
            LoadCalls++;
            var (ret, handle) = OnLoadLicense(licensePath);
            licenseHandle = handle;
            return ret;
        }

        public int DecryptSpmToFile(IntPtr licenseHandle, string encryptedFilePath, string outputFilePath)
        {
            var (ret, data) = OnDecryptSpm(licenseHandle, encryptedFilePath);
            if (ret == 0 && data != null && data.Length > 0)
            {
                string? dir = Path.GetDirectoryName(outputFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(outputFilePath, data);
            }
            return ret;
        }

        public void CloseLicense(IntPtr licenseHandle)
        {
            CloseCalls++;
        }
    }

    public class DecryptionEngineTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly MockDrmService _mockDrm;
        private readonly ZipArchiveService _archiveService;
        private readonly DecryptionEngine _engine;

        public DecryptionEngineTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "spm_engine_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _mockDrm = new MockDrmService();
            _archiveService = new ZipArchiveService();
            _engine = new DecryptionEngine(_mockDrm, _archiveService);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
            {
                try { Directory.Delete(_tempDir, true); } catch { }
            }
        }

        private byte[] CreateSampleZip(params (string Name, string Content)[] files)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                foreach (var (name, content) in files)
                {
                    var entry = zip.CreateEntry(name);
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write(content);
                }
            }
            return ms.ToArray();
        }

        [Fact]
        public async Task DecryptSinglePackageAsync_NonZipPayload_SavesDecryptedFile()
        {
            string spm = Path.Combine(_tempDir, "app.js.spm");
            string lic = Path.Combine(_tempDir, "widget.license");
            File.WriteAllText(spm, "encrypted_js");
            File.WriteAllText(lic, "lic");

            var res = await _engine.DecryptSinglePackageAsync(spm, lic, _tempDir, targetFormat: "wgt");

            Assert.True(res.Success);
            Assert.NotNull(res.OutputPath);
            Assert.Equal("app.js", Path.GetFileName(res.OutputPath));
            Assert.Equal("decrypted_content", File.ReadAllText(res.OutputPath!));
            Assert.Equal(1, _mockDrm.LoadCalls);
            Assert.Equal(1, _mockDrm.CloseCalls);
        }

        [Fact]
        public async Task DecryptSinglePackageAsync_WhenLicenseFails_ReturnsFailure()
        {
            _mockDrm.OnLoadLicense = _ => (-1, IntPtr.Zero);

            string spm = Path.Combine(_tempDir, "bad.spm");
            string lic = Path.Combine(_tempDir, "bad.license");
            File.WriteAllText(spm, "dummy");
            File.WriteAllText(lic, "lic");

            var res = await _engine.DecryptSinglePackageAsync(spm, lic, _tempDir);

            Assert.False(res.Success);
            Assert.Contains("Failed to load license", res.ErrorMessage);
        }

        [Fact]
        public async Task DecryptSinglePackageAsync_ExistingLicenseHandle_DoesNotLoadOrClose()
        {
            string spm = Path.Combine(_tempDir, "cached.js.spm");
            File.WriteAllText(spm, "dummy");

            var res = await _engine.DecryptSinglePackageAsync(spm, "", _tempDir, existingLicenseHandle: new IntPtr(42));

            Assert.True(res.Success);
            Assert.Equal(0, _mockDrm.LoadCalls);
            Assert.Equal(0, _mockDrm.CloseCalls);
        }

        [Fact]
        public async Task DecryptSinglePackageAsync_DirectoryNameCollision_AppendsExtension()
        {
            string spm = Path.Combine(_tempDir, "assets.spm");
            string lic = Path.Combine(_tempDir, "widget.license");
            File.WriteAllText(spm, "dummy");
            File.WriteAllText(lic, "lic");
            Directory.CreateDirectory(Path.Combine(_tempDir, "assets"));

            var res = await _engine.DecryptSinglePackageAsync(spm, lic, _tempDir, targetFormat: "bin");

            Assert.True(res.Success);
            Assert.Equal("assets.bin", Path.GetFileName(res.OutputPath));
            Assert.True(File.Exists(res.OutputPath));
        }

        [Fact]
        public async Task DecryptSinglePackageAsync_ZipPayload_StripsLicensesCleanly()
        {
            string spm = Path.Combine(_tempDir, "single.spm");
            string lic = Path.Combine(_tempDir, "single.license");
            File.WriteAllText(spm, "encrypted_dummy");
            File.WriteAllText(lic, "lic_dummy");

            byte[] zipData = CreateSampleZip(("index.html", "<h1>App</h1>"), ("widget.license", "secret_license_data"));
            _mockDrm.OnDecryptSpm = (h, f) => (0, zipData);

            var res = await _engine.DecryptSinglePackageAsync(spm, lic, _tempDir, targetFormat: "wgt", stripLicenses: true);

            Assert.True(res.Success);
            Assert.NotNull(res.OutputPath);
            Assert.True(File.Exists(res.OutputPath));
            Assert.Equal("single.wgt", Path.GetFileName(res.OutputPath));

            using var archive = ZipFile.OpenRead(res.OutputPath!);
            Assert.Null(archive.GetEntry("widget.license"));
            Assert.NotNull(archive.GetEntry("index.html"));
        }
    }
}

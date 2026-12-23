using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Tests.Core
{
    public class StorageScannerTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly IStorageScannerService _scanner;

        public StorageScannerTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "spm_scanner_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
            _scanner = new StorageScannerService();
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
            {
                try { Directory.Delete(_tempRoot, true); } catch { }
            }
        }

        [Fact]
        public async Task ScanStorageAsync_EmptyDirectory_ReturnsZeroItems()
        {
            var result = await _scanner.ScanStorageAsync(_tempRoot);

            Assert.Empty(result.Packages);
            Assert.Empty(result.Licenses);
            Assert.Empty(result.Archives);
        }

        [Fact]
        public async Task ScanStorageAsync_DiscoversAndPairsFilesAcrossSubfolders()
        {
            // Subfolder 1: Exact pair
            string sub1 = Path.Combine(_tempRoot, "folder1");
            Directory.CreateDirectory(sub1);
            File.WriteAllText(Path.Combine(sub1, "youtube.spm"), "dummy spm");
            File.WriteAllText(Path.Combine(sub1, "youtube.license"), "dummy lic");

            // Subfolder 2: Deep nested with .wgt and .tmg
            string sub2 = Path.Combine(_tempRoot, "folder2", "nested");
            Directory.CreateDirectory(sub2);
            File.WriteAllText(Path.Combine(sub2, "netflix.spm"), "dummy spm");
            File.WriteAllText(Path.Combine(sub2, "widget.wgt"), "dummy wgt");
            File.WriteAllText(Path.Combine(sub2, "skin.tmg"), "dummy tmg");

            var result = await _scanner.ScanStorageAsync(_tempRoot);

            Assert.Equal(3, result.Packages.Count);
            Assert.Single(result.Licenses);
            Assert.Single(result.Archives);

            var youtubePkg = result.Packages.First(p => p.FileName == "youtube.spm");
            Assert.NotNull(youtubePkg.MatchedLicense);
            Assert.Equal("youtube.license", youtubePkg.MatchedLicense.FileName);

            var netflixPkg = result.Packages.First(p => p.FileName == "netflix.spm");
            // Since there is only one license in the scan, it auto-pairs as fallback
            Assert.NotNull(netflixPkg.MatchedLicense);
            Assert.Equal("youtube.license", netflixPkg.MatchedLicense.FileName);
        }

        [Fact]
        public async Task ScanStorageAsync_WhenMultipleUnmatchedLicensesExist_LeavesUnmatchedPackageLicenseNull()
        {
            // Directory with 1 SPM and 2 different non-matching licenses
            string sub = Path.Combine(_tempRoot, "multi_lic");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "game.spm"), "dummy spm");
            File.WriteAllText(Path.Combine(sub, "lic_alpha.license"), "dummy lic A");
            File.WriteAllText(Path.Combine(sub, "lic_beta.license"), "dummy lic B");

            var result = await _scanner.ScanStorageAsync(_tempRoot);

            var gamePkg = result.Packages.First(p => p.FileName == "game.spm");
            // Should NOT arbitrarily bind lic_alpha; must be null so missing license is alerted
            Assert.Null(gamePkg.MatchedLicense);
        }

        [Fact]
        public async Task ScanStorageAsync_InheritsLicenseFromParentDirectory()
        {
            // Root has a general license
            File.WriteAllText(Path.Combine(_tempRoot, "common.license"), "lic");

            // Subfolder has multiple SPM packages without local license
            string subFolder = Path.Combine(_tempRoot, "media", "games", "retro");
            Directory.CreateDirectory(subFolder);
            File.WriteAllText(Path.Combine(subFolder, "mario.spm"), "spm1");
            File.WriteAllText(Path.Combine(subFolder, "sonic.spm"), "spm2");

            var result = await _scanner.ScanStorageAsync(_tempRoot);

            Assert.Equal(2, result.Packages.Count);
            foreach (var pkg in result.Packages)
            {
                Assert.NotNull(pkg.MatchedLicense);
                Assert.Equal("common.license", pkg.MatchedLicense.FileName);
                Assert.Contains("media", pkg.RelativeDirectory);
                Assert.Contains("retro", pkg.RelativeDirectory);
            }
        }

        [Fact]
        public async Task ScanStorageAsync_Cancellation_AbortsEarly()
        {
            for (int i = 0; i < 50; i++)
            {
                string dir = Path.Combine(_tempRoot, "dir" + i);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"file{i}.spm"), "data");
            }

            using var cts = new CancellationTokenSource();
            cts.Cancel(); // cancel immediately

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _scanner.ScanStorageAsync(_tempRoot, null, cts.Token)
            );
        }
        [Fact]
        public async Task ScanStorageAsync_DiscoversTmgWithWidgetLicense()
        {
            string userwidget = Path.Combine(_tempRoot, "userwidget");
            Directory.CreateDirectory(userwidget);
            File.WriteAllText(Path.Combine(userwidget, "emby.tmg"), "dummy tmg");
            File.WriteAllText(Path.Combine(userwidget, "widget.license"), "dummy lic");

            var result = await _scanner.ScanStorageAsync(_tempRoot);

            Assert.Single(result.Packages);
            Assert.Equal("emby.tmg", result.Packages[0].FileName);
            Assert.Equal("userwidget", result.Packages[0].RelativeDirectory);
            Assert.NotNull(result.Packages[0].MatchedLicense);
            Assert.Equal("widget.license", result.Packages[0].MatchedLicense!.FileName);
        }
    }
}

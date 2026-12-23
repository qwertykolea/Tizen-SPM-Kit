using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Tests.Core
{
    public class ArchiveServiceTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly ZipArchiveService _archiveService;

        public ArchiveServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "spm_archive_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _archiveService = new ZipArchiveService();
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
        public void IsZipArchive_IdentifiesZipHeader()
        {
            byte[] zipBytes = CreateSampleZip(("test.txt", "hello"));
            byte[] randomBytes = new byte[] { 0x12, 0x34, 0x56, 0x78 };

            Assert.True(_archiveService.IsZipArchive(zipBytes));
            Assert.False(_archiveService.IsZipArchive(randomBytes));
            Assert.False(_archiveService.IsZipArchive(Array.Empty<byte>()));
        }

        [Fact]
        public void IsSquashFsArchive_IdentifiesHeader()
        {
            byte[] squashHeader = new byte[] { 0x68, 0x73, 0x71, 0x73 };
            byte[] randomBytes = new byte[] { 0x12, 0x34, 0x56, 0x78 };

            Assert.True(_archiveService.IsSquashFsArchive(squashHeader));
            Assert.False(_archiveService.IsSquashFsArchive(randomBytes));
            Assert.True(_archiveService.IsSupportedArchive(squashHeader));
        }

        [Fact]
        public void InspectArchive_ReturnsAccurateEntries()
        {
            byte[] zipBytes = CreateSampleZip(
                ("config.xml", "<widget></widget>"),
                ("index.html", "<html><body>Hello</body></html>"),
                ("res/icon.png", "fake_png_data")
            );

            using var ms = new MemoryStream(zipBytes);
            var entries = _archiveService.InspectArchive(ms);

            Assert.Equal(3, entries.Count);
            Assert.Contains(entries, e => e.FullName == "config.xml" && !e.IsDirectory);
            Assert.Contains(entries, e => e.FullName == "index.html" && !e.IsDirectory);
            Assert.Contains(entries, e => e.FullName == "res/icon.png" && !e.IsDirectory);
        }

        [Fact]
        public void ExtractArchive_ExtractsAllFilesSuccessfully()
        {
            string zipPath = Path.Combine(_tempDir, "sample.zip");
            File.WriteAllBytes(zipPath, CreateSampleZip(
                ("config.xml", "<widget></widget>"),
                ("sub/content.txt", "nested content")
            ));

            string dest = Path.Combine(_tempDir, "extracted");
            int progressEvents = 0;

            _archiveService.ExtractArchive(zipPath, dest, (curr, total, name) =>
            {
                progressEvents++;
            });

            Assert.True(File.Exists(Path.Combine(dest, "config.xml")));
            Assert.True(File.Exists(Path.Combine(dest, "sub", "content.txt")));
            Assert.Equal("nested content", File.ReadAllText(Path.Combine(dest, "sub", "content.txt")));
            Assert.True(progressEvents >= 2);
        }

        [Fact]
        public void CreateArchiveFromDirectory_AndExtract_RoundTripSucceeds()
        {
            string sourceDir = Path.Combine(_tempDir, "source");
            Directory.CreateDirectory(sourceDir);
            File.WriteAllText(Path.Combine(sourceDir, "file1.txt"), "Content 1");
            string subDir = Path.Combine(sourceDir, "sub");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(subDir, "file2.txt"), "Content 2");

            string zipPath = Path.Combine(_tempDir, "out.wgt");
            _archiveService.CreateArchiveFromDirectory(sourceDir, zipPath);

            Assert.True(File.Exists(zipPath));
            var entries = _archiveService.InspectArchive(zipPath);
            Assert.Contains(entries, e => e.FullName.Replace('\\', '/') == "file1.txt");
            Assert.Contains(entries, e => e.FullName.Replace('\\', '/') == "sub/file2.txt");

            string extractDir = Path.Combine(_tempDir, "extracted");
            _archiveService.ExtractArchive(zipPath, extractDir);

            Assert.Equal("Content 1", File.ReadAllText(Path.Combine(extractDir, "file1.txt")));
            Assert.Equal("Content 2", File.ReadAllText(Path.Combine(extractDir, "sub", "file2.txt")));
        }

        [Fact]
        public void StripLicenseEntries_RemovesLicenseAndSpmFilesFromArchive()
        {
            byte[] zipBytes = CreateSampleZip(
                ("config.xml", "<widget></widget>"),
                ("widget.license", "LIC-DATA-12345"),
                ("sub/extra.license", "INNER-LIC"),
                ("nested/test.spm", "ENCRYPTED-SPM-DATA"),
                ("index.html", "<h1>Hello</h1>")
            );

            string zipPath = Path.Combine(_tempDir, "test_strip.zip");
            File.WriteAllBytes(zipPath, zipBytes);
            _archiveService.StripLicenseEntriesFromArchive(zipPath);

            var fileEntries = _archiveService.InspectArchive(zipPath);
            Assert.Equal(2, fileEntries.Count);
            Assert.Contains(fileEntries, e => e.FullName == "config.xml");
            Assert.Contains(fileEntries, e => e.FullName == "index.html");
            Assert.DoesNotContain(fileEntries, e => e.FullName.Contains("license"));
            Assert.DoesNotContain(fileEntries, e => e.FullName.Contains(".spm"));
        }

        [Fact]
        public void ExtractArchive_ZipSlipTraversal_ThrowsInvalidOperationException()
        {
            string zipPath = Path.Combine(_tempDir, "evil.zip");
            File.WriteAllBytes(zipPath, CreateSampleZip(("../evil.txt", "pwned")));
            string dest = Path.Combine(_tempDir, "safe_out");
            Assert.Throws<InvalidOperationException>(() => _archiveService.ExtractArchive(zipPath, dest));
            Assert.False(File.Exists(Path.Combine(_tempDir, "evil.txt")));
        }

        [Fact]
        public void EnsureSafeDestinationPath_OrdinalComparison_BlocksCaseMismatchEscape()
        {
            string lowerDest = ZipArchiveService.NormalizeDestinationRoot(Path.Combine(_tempDir, "lower_dir"));
            string escapedRel = "../LOWER_DIR/evil.txt";
            Assert.Throws<InvalidOperationException>(() =>
                ZipArchiveService.EnsureSafeDestinationPath(lowerDest, escapedRel, StringComparison.Ordinal));
        }

        [Fact]
        public void ExtractArchive_ExceedingSharedExtractionBudget_ThrowsInvalidOperationException()
        {
            string zipPath = Path.Combine(_tempDir, "budget.zip");
            File.WriteAllBytes(zipPath, CreateSampleZip(
                ("a.txt", new string('A', 2000)),
                ("b.txt", new string('B', 2000))
            ));

            var tightBudget = new ExtractionBudget(maxTotalBytes: 2500, maxTotalEntries: 10);
            string dest = Path.Combine(_tempDir, "budget_out");
            Assert.Throws<InvalidOperationException>(() => _archiveService.ExtractArchive(zipPath, dest, tightBudget));
        }

        [Fact]
        public void ExtractArchive_SquashFs_ExtractsAndInvokesProgress()
        {
            var builder = new DiscUtils.SquashFs.SquashFileSystemBuilder();
            using (var ms1 = new MemoryStream(Encoding.UTF8.GetBytes("<widget/>")))
            using (var ms2 = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
            {
                builder.AddFile("config.xml", ms1);
                builder.AddFile("sub/index.html", ms2);
                string tmgPath = Path.Combine(_tempDir, "test_squash.tmg");
                builder.Build(tmgPath);

                string outDir = Path.Combine(_tempDir, "squash_out");
                int progressCalls = 0;
                _archiveService.ExtractArchive(tmgPath, outDir, (cur, tot, name) =>
                {
                    progressCalls++;
                });

                Assert.Equal(2, progressCalls);
                Assert.True(File.Exists(Path.Combine(outDir, "config.xml")));
                Assert.True(File.Exists(Path.Combine(outDir, "sub", "index.html")));
            }
        }
    }
}

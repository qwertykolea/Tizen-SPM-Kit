using System;
using System.IO;
using System.Text;
using decrypt_spm.Core.Services;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class LogFileTests : IDisposable
    {
        private readonly string _tempDir;

        public LogFileTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "spm_logfile_tests_" + Guid.NewGuid().ToString("N"));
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
        public void CleanStop_RotatesLogAndReportsStoppedWithoutUtf8Bom()
        {
            using (var log1 = new LogFile(_tempDir))
            {
                Assert.Null(log1.PreviousRun);
                log1.Add("Line 1 startup");
                log1.Add("Line 2 ready");
                log1.MarkCleanStop();
            }

            // Verify UTF-8 without BOM on log/current.log
            byte[] rawBytes = File.ReadAllBytes(Path.Combine(_tempDir, "log", "current.log"));
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

            using (var log2 = new LogFile(_tempDir))
            {
                Assert.Equal("stopped", log2.PreviousRun);
                string prev = log2.ReadPreviousLog();
                Assert.Contains("Line 1 startup", prev);
                Assert.Contains("Line 2 ready", prev);
                Assert.Contains(LogFile.StopLine, prev);
                log2.MarkCleanStop();
            }
        }

        [Fact]
        public void UncleanExit_NextSessionReportsKilled()
        {
            using (var log1 = new LogFile(_tempDir))
            {
                log1.Add("Working before OOM kill");
                log1.Flush();
                // Intentionally do NOT call MarkCleanStop()
            }

            using (var log2 = new LogFile(_tempDir))
            {
                Assert.Equal("killed", log2.PreviousRun);
                Assert.Contains("Working before OOM kill", log2.ReadPreviousLog());
                log2.MarkCleanStop();
            }
        }

        [Fact]
        public void MarkCrash_NextSessionReportsCrashedAndReason()
        {
            using (var log1 = new LogFile(_tempDir))
            {
                log1.Add("About to fail");
                log1.MarkCrash(new InvalidOperationException("Simulated native fault"));
            }

            using (var log2 = new LogFile(_tempDir))
            {
                Assert.Equal("crashed", log2.PreviousRun);
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$", log2.PreviousLast ?? string.Empty);
                string prev = log2.ReadPreviousLog();
                Assert.Contains(LogFile.CrashMarker, prev);
                Assert.Contains("Simulated native fault", prev);
                log2.MarkCleanStop();
            }
        }

        [Fact]
        public void ReadTail_MidFileSlice_TrimsLeadingPartialLine()
        {
            using (var log1 = new LogFile(_tempDir))
            {
                for (int i = 0; i < 40; i++)
                {
                    log1.Add($"ENTRY_{i:D3}_" + new string('X', 80));
                }
                log1.MarkCleanStop();
            }

            using (var log2 = new LogFile(_tempDir))
            {
                string tail = log2.ReadPreviousLog(maxBytes: 512);
                Assert.False(string.IsNullOrEmpty(tail));
                // First line of trimmed tail should start at a complete YYYY-MM-DD HH:mm:ss timestamp
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} ENTRY_", tail);
                log2.MarkCleanStop();
            }
        }

        [Fact]
        public void DismissRecovery_MarksBannerDismissedForCurrentSession()
        {
            using (var log = new LogFile(_tempDir))
            {
                Assert.False(log.RecoveryDismissed);
                log.DismissRecovery();
                Assert.True(log.RecoveryDismissed);
            }
        }
    }
}

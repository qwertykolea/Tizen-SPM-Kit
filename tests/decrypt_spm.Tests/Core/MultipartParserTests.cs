using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using decrypt_spm.Core.Server;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class MultipartParserTests
    {
        [Fact]
        public void ExtractBoundary_ValidContentType_ReturnsBoundary()
        {
            string contentType = "multipart/form-data; boundary=---------------------------123456789";
            string? boundary = MultipartParser.ExtractBoundary(contentType);

            Assert.Equal("---------------------------123456789", boundary);
        }

        [Fact]
        public void ExtractBoundary_WithTrailingCharset_StripsExtraParameters()
        {
            string contentType = "multipart/form-data; boundary=\"----Test987\"; charset=utf-8";
            Assert.Equal("----Test987", MultipartParser.ExtractBoundary(contentType));
        }

        [Fact]
        public void ExtractBoundary_OverRfcLimitOrControlChars_ReturnsNull()
        {
            string tooLong = "multipart/form-data; boundary=" + new string('a', 71);
            Assert.Null(MultipartParser.ExtractBoundary(tooLong));
            Assert.Null(MultipartParser.ExtractBoundary("multipart/form-data; boundary=abc\r\ndef"));
        }

        [Fact]
        public void Parse_TwoFilesAndEpilogue_ExtractsExactPartsAndDistinguishesFilenameVsName()
        {
            string boundary = "----TestBoundary123";
            var body = new StringBuilder();

            body.Append($"--{boundary}\r\n");
            // Intentionally put filename= BEFORE name= to verify strict token-boundary parameter matching
            body.Append("Content-Disposition: form-data; filename=\"test_app.spm\"; name=\"spmFile\"\r\n");
            body.Append("Content-Type: application/octet-stream\r\n\r\n");
            body.Append("SPM_BINARY_PAYLOAD_HERE");
            body.Append($"\r\n--{boundary}\r\n");
            body.Append("Content-Disposition: form-data; name=\"licenseFile\"; filename=\"test_app.license\"\r\n");
            body.Append("Content-Type: text/plain\r\n\r\n");
            body.Append("LICENSE_PAYLOAD_HERE");
            body.Append($"\r\n--{boundary}--\r\n");
            // Epilogue after closing boundary must be ignored
            body.Append($"Ignored epilogue --{boundary}\r\nContent-Disposition: form-data; name=\"ghost\"\r\n\r\nGHOST\r\n--{boundary}--\r\n");

            byte[] bodyBytes = Encoding.UTF8.GetBytes(body.ToString());
            using (var stream = new MemoryStream(bodyBytes))
            {
                var files = MultipartParser.Parse(stream, boundary);

                Assert.Equal(2, files.Count);

                Assert.Equal("spmFile", files[0].Name);
                Assert.Equal("test_app.spm", files[0].FileName);
                Assert.Equal("SPM_BINARY_PAYLOAD_HERE", Encoding.UTF8.GetString(files[0].Data));

                Assert.Equal("licenseFile", files[1].Name);
                Assert.Equal("test_app.license", files[1].FileName);
                Assert.Equal("LICENSE_PAYLOAD_HERE", Encoding.UTF8.GetString(files[1].Data));
            }
        }

        [Fact]
        public void Parse_ExceedingMaxBodyLimit_ThrowsPayloadTooLarge()
        {
            string boundary = "----TestBoundaryLimit";
            var body = new StringBuilder();
            body.Append($"--{boundary}\r\n");
            body.Append("Content-Disposition: form-data; name=\"file\"; filename=\"big.bin\"\r\n\r\n");
            body.Append(new string('A', 4096));
            body.Append($"\r\n--{boundary}--\r\n");

            byte[] bytes = Encoding.UTF8.GetBytes(body.ToString());
            using var nonSeekable = new NonSeekableMemoryStream(bytes);
            Assert.Throws<PayloadTooLargeException>(() => MultipartParser.Parse(nonSeekable, boundary, 1024));
        }

        [Fact]
        public void Parse_SpooledStreamPath_ReadsHeaderBytesMovesAndDisposesTempFiles()
        {
            int originalThreshold = MultipartParser.LargeBodyThreshold;
            MultipartParser.LargeBodyThreshold = 2048; // exercise spooling without allocating 16 MB
            List<MultipartFile>? files = null;
            try
            {
                string boundary = "----LargeSpoolBoundary";
                byte[] headerBytes = Encoding.UTF8.GetBytes(
                    $"--{boundary}\r\nContent-Disposition: form-data; name=\"archiveFile\"; filename=\"big.tmg\"\r\nContent-Type: application/octet-stream\r\n\r\n");
                byte[] footerBytes = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");

                int payloadLen = 96 * 1024; // > 64 KB so it spools to spm_part_* temp file
                byte[] full = new byte[headerBytes.Length + payloadLen + footerBytes.Length];
                Buffer.BlockCopy(headerBytes, 0, full, 0, headerBytes.Length);
                full[headerBytes.Length] = 0x68;
                full[headerBytes.Length + 1] = 0x73;
                full[headerBytes.Length + 2] = 0x71;
                full[headerBytes.Length + 3] = 0x73;
                Buffer.BlockCopy(footerBytes, 0, full, headerBytes.Length + payloadLen, footerBytes.Length);

                using (var ms = new MemoryStream(full))
                {
                    files = MultipartParser.Parse(ms, boundary);
                }

                Assert.Single(files);
                var f = files[0];
                Assert.True(File.Exists(f.TempFilePath));
                Assert.Equal(payloadLen, f.ContentLength);
                Assert.Equal(new byte[] { 0x68, 0x73, 0x71, 0x73 }, f.ReadHeaderBytes(4));
            }
            finally
            {
                MultipartParser.LargeBodyThreshold = originalThreshold;
                string? tempPath = files != null && files.Count > 0 ? files[0].TempFilePath : null;
                MultipartParser.DisposeAll(files);
                if (!string.IsNullOrEmpty(tempPath))
                {
                    Assert.False(File.Exists(tempPath));
                }
            }
        }

        private sealed class NonSeekableMemoryStream : MemoryStream
        {
            public NonSeekableMemoryStream(byte[] buffer) : base(buffer) { }
            public override bool CanSeek => false;
        }
    }
}

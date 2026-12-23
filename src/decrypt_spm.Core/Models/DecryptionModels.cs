using System;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Models
{
    public class SingleDecryptionResult
    {
        public bool Success { get; set; }
        public string? OutputPath { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class OperationRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Timestamp { get; set; } = Formatting.FormatUtcTimestamp(DateTime.UtcNow);
        public string PackageName { get; set; } = string.Empty;
        public string TargetFormat { get; set; } = "zip";
        public long DurationMs { get; set; }
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public string OutputSize { get; set; } = string.Empty;
    }
}

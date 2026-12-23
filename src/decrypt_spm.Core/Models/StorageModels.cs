using System.Collections.Generic;
using System.IO;

namespace decrypt_spm.Core.Models
{
    public enum StorageDeviceType
    {
        Internal,
        UsbExternal
    }

    public enum PackageStatus
    {
        Pending = 0,
        Decrypting = 1,
        Unpacking = 2,
        Completed = 3,
        Failed = 4
    }

    public class DiscoveredStorage
    {
        public string RootPath { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public StorageDeviceType DeviceType { get; set; }
        public long TotalSizeBytes { get; set; }
        public long AvailableSizeBytes { get; set; }

        public override string ToString() => $"{DisplayName} ({RootPath})";
    }

    public class LicenseFile
    {
        public string FilePath { get; set; }
        public string FileName => Path.GetFileName(FilePath);

        public LicenseFile(string filePath)
        {
            FilePath = filePath;
        }

        public override string ToString() => FileName;
    }

    public class SpmPackage
    {
        public string FilePath { get; set; }
        public string FileName => Path.GetFileName(FilePath);
        public string RelativeDirectory { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public PackageStatus Status { get; set; }
        public bool IsSelected { get; set; }
        public bool IsArchiveContainer { get; set; }
        public LicenseFile? MatchedLicense { get; set; }
        public string? ErrorMessage { get; set; }
        public string? OutputPath { get; set; }

        public SpmPackage(string filePath, long sizeBytes = 0)
        {
            FilePath = filePath;
            SizeBytes = sizeBytes;
            Status = PackageStatus.Pending;
            IsSelected = false;
        }

        public override string ToString() => $"{FileName} ({SizeBytes} bytes)";
    }

    public class ArchiveEntryInfo
    {
        public string FullName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public long CompressedLength { get; set; }
        public long Length { get; set; }
        public bool IsDirectory { get; set; }

        public override string ToString() => $"{FullName} ({Length} bytes)";
    }

    public class DiscoveredArchive
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Extension { get; set; } = string.Empty;
    }

    public class DiscoveredFile
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Extension { get; set; } = string.Empty;
    }

    public class ScanResult
    {
        public string RootPath { get; set; } = string.Empty;
        public List<SpmPackage> Packages { get; set; } = new List<SpmPackage>();
        public List<LicenseFile> Licenses { get; set; } = new List<LicenseFile>();
        public List<DiscoveredArchive> Archives { get; set; } = new List<DiscoveredArchive>();
        public List<DiscoveredFile> OtherFiles { get; set; } = new List<DiscoveredFile>();
        public bool OtherFilesTruncated { get; set; }
        public int TotalFilesScanned { get; set; }
    }
}

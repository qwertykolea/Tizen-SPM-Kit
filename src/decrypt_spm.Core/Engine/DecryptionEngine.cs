using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Core.Engine
{
    public class DecryptionEngine
    {
        private readonly IDrmService _drmService;
        private readonly ZipArchiveService _archiveService;

        public DecryptionEngine(IDrmService drmService, ZipArchiveService archiveService)
        {
            _drmService = drmService ?? throw new ArgumentNullException(nameof(drmService));
            _archiveService = archiveService ?? throw new ArgumentNullException(nameof(archiveService));
        }

        public async Task<SingleDecryptionResult> DecryptSinglePackageAsync(
            string packagePath,
            string licensePath,
            string outputDirectory,
            string? targetFormat = null,
            bool stripLicenses = true,
            CancellationToken ct = default,
            IntPtr existingLicenseHandle = default)
        {
            if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath))
            {
                return new SingleDecryptionResult
                {
                    Success = false,
                    ErrorMessage = $"Package file not found: {packagePath}"
                };
            }

            if (existingLicenseHandle == IntPtr.Zero && (string.IsNullOrEmpty(licensePath) || !File.Exists(licensePath)))
            {
                return new SingleDecryptionResult
                {
                    Success = false,
                    ErrorMessage = $"License file not found: {licensePath}"
                };
            }

            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                IntPtr licenseHandle = existingLicenseHandle;
                bool ownHandle = false;

                if (licenseHandle == IntPtr.Zero)
                {
                    int licRes = _drmService.LoadLicense(licensePath, out licenseHandle);
                    if (licRes != 0 || licenseHandle == IntPtr.Zero)
                    {
                        return new SingleDecryptionResult
                        {
                            Success = false,
                            ErrorMessage = $"Failed to load license (code: {licRes})"
                        };
                    }
                    ownHandle = true;
                }

                string? tempDecPath = null;
                try
                {
                    ct.ThrowIfCancellationRequested();

                    Directory.CreateDirectory(outputDirectory);
                    tempDecPath = Path.Combine(outputDirectory, $".dec_{Guid.NewGuid():N}.tmp");

                    int decRes = _drmService.DecryptSpmToFile(licenseHandle, packagePath, tempDecPath);
                    if (decRes != 0 || !File.Exists(tempDecPath) || new FileInfo(tempDecPath).Length == 0)
                    {
                        return new SingleDecryptionResult
                        {
                            Success = false,
                            ErrorMessage = $"Decryption failed (code: {decRes})"
                        };
                    }

                    byte[] header = ReadHeaderBytes(tempDecPath, 4);
                    bool isZip = _archiveService.IsZipArchive(header);

                    if (isZip && stripLicenses)
                    {
                        _archiveService.StripLicenseEntriesFromArchive(tempDecPath);
                    }

                    string baseName = Path.GetFileNameWithoutExtension(packagePath);
                    string ext = !string.IsNullOrEmpty(targetFormat) ? targetFormat!.TrimStart('.') : (isZip ? "wgt" : "bin");

                    string outName = isZip ? $"{baseName}.{ext}" : baseName;
                    string outPath = Path.Combine(outputDirectory, outName);

                    // Avoid colliding with an existing subdirectory sharing the same name as a non-ZIP payload
                    if (Directory.Exists(outPath))
                    {
                        outName = $"{baseName}.{ext}";
                        outPath = Path.Combine(outputDirectory, outName);
                    }

                    MoveOverwrite(tempDecPath, outPath);
                    tempDecPath = null;

                    return new SingleDecryptionResult
                    {
                        Success = true,
                        OutputPath = outPath
                    };
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempDecPath))
                    {
                        try { if (File.Exists(tempDecPath)) File.Delete(tempDecPath); } catch { }
                    }

                    if (ownHandle && licenseHandle != IntPtr.Zero)
                    {
                        _drmService.CloseLicense(licenseHandle);
                    }
                }
            }, ct).ConfigureAwait(false);
        }

        private static byte[] ReadHeaderBytes(string filePath, int count)
        {
            byte[] buf = new byte[count];
            using var fs = File.OpenRead(filePath);
            int read = fs.Read(buf, 0, count);
            if (read == count) return buf;
            byte[] trimmed = new byte[read];
            Array.Copy(buf, trimmed, read);
            return trimmed;
        }

        private static void MoveOverwrite(string sourcePath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }
            File.Move(sourcePath, destinationPath);
        }
    }
}

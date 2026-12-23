using System;

namespace decrypt_spm.Core.Services
{
    public interface IDrmService
    {
        int LoadLicense(string licensePath, out IntPtr licenseHandle);
        int DecryptSpmToFile(IntPtr licenseHandle, string encryptedFilePath, string outputFilePath);
        void CloseLicense(IntPtr licenseHandle);
    }
}

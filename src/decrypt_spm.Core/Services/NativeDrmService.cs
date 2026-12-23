using System;
using System.IO;
using System.Runtime.InteropServices;

namespace decrypt_spm.Core.Services
{
    public class NativeDrmService : IDrmService
    {
        private const string AppDrmLib = "libappdrm.so.0";

        [DllImport(AppDrmLib, CallingConvention = CallingConvention.Cdecl)]
        private unsafe static extern int appdrm_load_license([MarshalAs(UnmanagedType.LPStr)] string license_file, void* license_handle);

        [DllImport(AppDrmLib, CallingConvention = CallingConvention.Cdecl)]
        private unsafe static extern int appdrm_decrypt_spm(void* license_handle, [MarshalAs(UnmanagedType.LPStr)] string encrypted_file, byte** decrypted_file, int* decrypted_len);

        [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
        private unsafe static extern void free(void* ptr);

        private static unsafe void SafeNativeFree(void* ptr)
        {
            if (ptr == null) return;
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    free(ptr);
                }
            }
            catch { }
        }

        public unsafe int LoadLicense(string licensePath, out IntPtr licenseHandle)
        {
            licenseHandle = IntPtr.Zero;
            try
            {
                IntPtr rawHandle = IntPtr.Zero;
                int ret = appdrm_load_license(licensePath, &rawHandle);
                if (ret == 0)
                {
                    licenseHandle = rawHandle;
                }
                return ret;
            }
            catch (DllNotFoundException)
            {
                // In non-TV environments (e.g. desktop testing), libappdrm.so.0 is absent
                return -1001;
            }
            catch (Exception)
            {
                return -1002;
            }
        }

        /// <summary>
        /// Hardware-decrypts an SPM/TMG file and streams the native output buffer directly to disk
        /// in 64 KB chunks without allocating a full-file managed LOH byte[].
        /// </summary>
        public unsafe int DecryptSpmToFile(IntPtr licenseHandle, string encryptedFilePath, string outputFilePath)
        {
            byte* outputBuffer = null;
            try
            {
                IntPtr handleVal = licenseHandle;
                int outputLen = 0;

                int ret = appdrm_decrypt_spm(&handleVal, encryptedFilePath, &outputBuffer, &outputLen);
                if (ret == 0 && outputLen > 0 && outputBuffer != null)
                {
                    string? dir = Path.GetDirectoryName(outputFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    using var nativeStream = new UnmanagedMemoryStream(outputBuffer, outputLen, outputLen, FileAccess.Read);
                    using var fs = new FileStream(outputFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
                    byte[] chunk = new byte[65536];
                    int read;
                    while ((read = nativeStream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        fs.Write(chunk, 0, read);
                    }
                }
                return ret;
            }
            catch (DllNotFoundException)
            {
                TryDeleteQuietly(outputFilePath);
                return -1001;
            }
            catch (Exception)
            {
                TryDeleteQuietly(outputFilePath);
                return -1002;
            }
            finally
            {
                if (outputBuffer != null)
                {
                    SafeNativeFree(outputBuffer);
                }
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>
        /// libappdrm.so.0 manages license lifetime internally or via integer handle descriptor.
        /// </summary>
        public void CloseLicense(IntPtr licenseHandle)
        {
            // libappdrm.so.0 does not export an explicit free method.
        }
    }
}

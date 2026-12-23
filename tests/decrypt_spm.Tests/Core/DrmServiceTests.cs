using System;
using Xunit;
using decrypt_spm.Core.Models;
using decrypt_spm.Core.Services;

namespace decrypt_spm.Tests.Core
{
    public class DrmServiceTests
    {
        [Fact]
        public void SpmPackage_InitializesCorrectly_WithDefaultState()
        {
            var package = new SpmPackage("/media/usb/test.spm", 1024);

            Assert.Equal("/media/usb/test.spm", package.FilePath);
            Assert.Equal("test.spm", package.FileName);
            Assert.Equal(1024, package.SizeBytes);
            Assert.Equal(PackageStatus.Pending, package.Status);
            Assert.False(package.IsSelected);
            Assert.Null(package.MatchedLicense);
        }

        [Fact]
        public void SpmPackage_CanMatchWithLicense()
        {
            var package = new SpmPackage("/media/usb/test.spm", 1024);
            var license = new LicenseFile("/media/usb/test.license");

            package.MatchedLicense = license;

            Assert.NotNull(package.MatchedLicense);
            Assert.Equal("/media/usb/test.license", package.MatchedLicense.FilePath);
        }
    }
}

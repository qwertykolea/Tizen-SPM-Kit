using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services
{
    public interface IStorageScannerService
    {
        Task<IReadOnlyList<DiscoveredStorage>> GetAvailableStoragesAsync();
        Task<ScanResult> ScanStorageAsync(string rootPath, IProgress<string>? progress = null, CancellationToken ct = default, bool includeAllFiles = false);
    }
}

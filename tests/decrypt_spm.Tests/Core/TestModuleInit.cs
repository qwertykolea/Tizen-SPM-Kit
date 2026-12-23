using System.Runtime.CompilerServices;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Tests.Core
{
    internal static class TestModuleInit
    {
        [ModuleInitializer]
        internal static void Init()
        {
            // Skip live closed-port localhost/UPnP HTTP probes in unit tests (cuts test time from ~40s to ~1-2s)
            LocalHttpClient.DisableLocalNetworkProbes = true;
        }
    }
}

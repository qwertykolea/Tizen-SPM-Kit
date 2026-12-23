using System;
using System.IO;
using System.Net;
using System.Text;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Bounded local HTTP helper for TV loopback / local API probes.
    /// Always sets both Timeout and ReadWriteTimeout so stalled local services cannot hang threads.
    /// </summary>
    internal static class LocalHttpClient
    {
        /// <summary>
        /// Set to true in unit tests to skip live closed-port localhost/UPnP probing.
        /// </summary>
        internal static volatile bool DisableLocalNetworkProbes;

        public static string? GetString(string url, int timeoutMs = 1200, int maxResponseBytes = 256 * 1024)
        {
            if (DisableLocalNetworkProbes || string.IsNullOrWhiteSpace(url))
                return null;

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;

                using var resp = (HttpWebResponse)req.GetResponse();
                using var stream = resp.GetResponseStream();
                if (stream == null) return null;

                byte[] buf = new byte[Math.Min(maxResponseBytes, 8192)];
                using var ms = new MemoryStream();
                int total = 0;
                int read;
                while ((read = stream.Read(buf, 0, Math.Min(buf.Length, maxResponseBytes - total))) > 0)
                {
                    ms.Write(buf, 0, read);
                    total += read;
                    if (total >= maxResponseBytes) break;
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
            catch
            {
                return null;
            }
        }
    }
}

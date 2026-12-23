using System;
using System.Globalization;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Culture-invariant formatting helpers shared across detectors, services, and HTTP responses.
    /// </summary>
    public static class Formatting
    {
        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes >= 1024L * 1024 * 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:F1} GB", bytes / (1024.0 * 1024 * 1024));
            if (bytes >= 1024L * 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytes / (1024.0 * 1024));
            if (bytes >= 1024)
                return string.Format(CultureInfo.InvariantCulture, "{0:F1} KB", bytes / 1024.0);
            return string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);
        }

        public static string FormatMegabytesTwoDecimals(long bytes)
        {
            if (bytes < 0) bytes = 0;
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} MB", bytes / (1024.0 * 1024.0));
        }

        public static string FormatUtcTimestamp(DateTime utc)
        {
            return utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        }
    }
}

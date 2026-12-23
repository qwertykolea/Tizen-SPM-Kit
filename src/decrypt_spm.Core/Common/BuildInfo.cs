using System;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Provides application version and build timestamp from assembly metadata
    /// without mutating source files during build.
    /// </summary>
    public static class BuildInfo
    {
        private static readonly Regex TrailingGitShaRegex = new Regex(@"\.[0-9a-fA-F]{40}$", RegexOptions.Compiled);

        private static readonly Lazy<(string Version, string TimestampUtc)> Info = new Lazy<(string, string)>(() =>
        {
            try
            {
                var attr = typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (attr != null && !string.IsNullOrWhiteSpace(attr.InformationalVersion))
                {
                    var parts = attr.InformationalVersion.Split(new[] { '+' }, 2);
                    string ver = parts[0].Trim();
                    string ts = parts.Length > 1
                        ? TrailingGitShaRegex.Replace(parts[1].Trim(), string.Empty)
                        : DateTime.UtcNow.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
                    return (ver, ts);
                }
            }
            catch { }

            var now = DateTime.UtcNow;
            return (
                now.ToString("yy.MM.dd", CultureInfo.InvariantCulture),
                now.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture) + " UTC");
        });

        public static string Version => Info.Value.Version;
        public static string BuildTimestampUtc => Info.Value.TimestampUtc;
    }
}

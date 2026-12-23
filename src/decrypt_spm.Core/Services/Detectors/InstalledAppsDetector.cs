using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class InstalledAppsDetector
    {
        private static readonly ConcurrentDictionary<string, (string Size, long ExpiresTicks)> DirectorySizeCache
            = new ConcurrentDictionary<string, (string Size, long ExpiresTicks)>(StringComparer.OrdinalIgnoreCase);
        private static readonly long SizeCacheTtlTicks = Stopwatch.Frequency * 300; // 5 minutes

        private static readonly Regex ManifestVersionRegex = new Regex(@"<manifest\b[^>]*?\sversion=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex WidgetVersionRegex = new Regex(@"<widget\b[^>]*?\sversion=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex AppTypeElementRegex = new Regex(@"<(?:ui|service|widget)-application\b[^>]*?\stype=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex FallbackTypeRegex = new Regex(@"(?:^|\s)type=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LabelTagRegex = new Regex(@"<label(?:\s+([^>]*))?>([^<]+)</label>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NameTagRegex = new Regex(@"<name(?:\s+([^>]*))?>([^<]+)</name>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static void Detect(TvInfoModel info)
        {
            if (info == null) return;

            var apps = new List<TvAppInfo>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dbMetadata = TizenSqliteHelper.GetPackageMetadata();

            string[] scanPaths = new[]
            {
                "/opt/usr/apps",
                "/usr/apps"
            };

            foreach (var basePath in scanPaths)
            {
                try
                {
                    if (!Directory.Exists(basePath)) continue;

                    foreach (var appDir in Directory.EnumerateDirectories(basePath))
                    {
                        try
                        {
                            string pkgId = Path.GetFileName(appDir);
                            if (string.IsNullOrEmpty(pkgId) || pkgId.StartsWith(".", StringComparison.Ordinal) || seenIds.Contains(pkgId))
                                continue;

                            // Skip media/content dirs if misplaced
                            if (pkgId.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                                pkgId.Equals("shared", StringComparison.OrdinalIgnoreCase) ||
                                pkgId.Equals("res", StringComparison.OrdinalIgnoreCase) ||
                                pkgId.Equals("tmp", StringComparison.OrdinalIgnoreCase))
                                continue;

                            bool inDb = dbMetadata != null && dbMetadata.ContainsKey(pkgId);
                            bool hasManifest = File.Exists(Path.Combine(appDir, "tizen-manifest.xml")) ||
                                               File.Exists(Path.Combine(appDir, "config.xml")) ||
                                               File.Exists(Path.Combine(appDir, "res", "wgt", "config.xml"));
                            if (!inDb && !hasManifest)
                                continue;

                            seenIds.Add(pkgId);

                            var appInfo = InspectAppDirectory(appDir, pkgId, dbMetadata, basePath.Equals("/usr/apps", StringComparison.OrdinalIgnoreCase));
                            apps.Add(appInfo);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            // Include any packages registered in .pkgmgr_parser.db that were not in scan dirs
            if (dbMetadata != null)
            foreach (var kvp in dbMetadata)
            {
                string pkgId = kvp.Key;
                if (string.IsNullOrEmpty(pkgId) || seenIds.Contains(pkgId)) continue;
                seenIds.Add(pkgId);

                var meta = kvp.Value;
                bool isSystem = meta.IsSystem || IsSystemPackageId(pkgId);

                string label = !string.IsNullOrEmpty(meta.Label) ? meta.Label : FormatFriendlyPackageName(pkgId);
                string type = !string.IsNullOrEmpty(meta.Type) ? meta.Type : "System App";
                string size = !string.IsNullOrEmpty(meta.Size) ? meta.Size : "System";

                apps.Add(new TvAppInfo
                {
                    PackageId = pkgId,
                    DisplayName = label,
                    Version = !string.IsNullOrEmpty(meta.Version) ? meta.Version : "System Built-in",
                    AppType = type,
                    Category = isSystem ? "Samsung System Service" : "User Installed App",
                    Size = size,
                    InstallDate = meta.InstallTime
                });
            }

            // Always ensure Tizen SPM Kit itself is represented
            if (!seenIds.Contains(AppConstants.AppId))
            {
                string selfSize = "-";
                string selfDate = "-";
                try
                {
                    string? baseDir = AppContext.BaseDirectory;
                    if (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
                    {
                        string computed = CalculateDirectorySize(baseDir);
                        if (!string.IsNullOrEmpty(computed)) selfSize = computed;
                        DateTime dt = Directory.GetCreationTimeUtc(baseDir);
                        if (dt.Year >= 2000) selfDate = dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
                catch { }

                apps.Add(new TvAppInfo
                {
                    PackageId = AppConstants.AppId,
                    DisplayName = AppConstants.AppName,
                    Version = AppConstants.AppVersion,
                    AppType = ".NET Core (Tizen)",
                    Category = "User Installed App",
                    Size = selfSize,
                    InstallDate = selfDate
                });
            }

            // Sort: User Installed Apps first (alphabetically), then System Services
            info.InstalledAppDetails = apps
                .OrderBy(a => a.Category == "User Installed App" ? 0 : 1)
                .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool IsSystemPackageId(string pkgId)
        {
            return pkgId.StartsWith("com.samsung.", StringComparison.OrdinalIgnoreCase) ||
                   pkgId.StartsWith("org.tizen.", StringComparison.OrdinalIgnoreCase) ||
                   pkgId.StartsWith("tvs-", StringComparison.OrdinalIgnoreCase) ||
                   pkgId.StartsWith("sec_", StringComparison.OrdinalIgnoreCase) ||
                   pkgId.EndsWith("-service", StringComparison.OrdinalIgnoreCase) ||
                   pkgId.EndsWith("daemon", StringComparison.OrdinalIgnoreCase);
        }

        internal static TvAppInfo InspectAppDirectory(
            string dirPath,
            string pkgId,
            Dictionary<string, (string Version, string Label, string Type, string Size, string InstallTime, bool IsSystem)>? dbMetadata,
            bool isFirmwareReadOnlyDir = false)
        {
            string displayName = "";
            string version = "";
            string appType = "";
            string dbSize = "";
            string installDate = "";
            bool dbIsSystem = false;

            if (dbMetadata != null && dbMetadata.TryGetValue(pkgId, out var meta))
            {
                if (!string.IsNullOrEmpty(meta.Version)) version = meta.Version;
                if (!string.IsNullOrEmpty(meta.Label)) displayName = meta.Label;
                if (!string.IsNullOrEmpty(meta.Type)) appType = meta.Type;
                if (!string.IsNullOrEmpty(meta.Size)) dbSize = meta.Size;
                if (!string.IsNullOrEmpty(meta.InstallTime)) installDate = meta.InstallTime;
                dbIsSystem = meta.IsSystem;
            }

            // 1. Determine Category (firmware /usr/apps, Protected/System size, SQLite flag, and naming heuristics)
            bool isSystem = isFirmwareReadOnlyDir || dbIsSystem || IsSystemPackageId(pkgId) ||
                            dbSize.Equals("Protected / System", StringComparison.OrdinalIgnoreCase);
            string category = isSystem ? "Samsung System Service" : "User Installed App";

            // 2. Check shared/res/<pkgId>.<DisplayName>.png only if SQLite didn't provide a label
            if (string.IsNullOrEmpty(displayName))
            {
                try
                {
                    string sharedRes = Path.Combine(dirPath, "shared", "res");
                    if (Directory.Exists(sharedRes))
                    {
                        foreach (var file in Directory.GetFiles(sharedRes, "*.png"))
                        {
                            string fileName = Path.GetFileNameWithoutExtension(file);
                            if (fileName.StartsWith(pkgId + ".", StringComparison.OrdinalIgnoreCase))
                            {
                                string candidate = fileName.Substring(pkgId.Length + 1);
                                if (!candidate.Equals("service", StringComparison.OrdinalIgnoreCase) &&
                                    !candidate.Equals("empty", StringComparison.OrdinalIgnoreCase))
                                {
                                    displayName = candidate;
                                    break;
                                }
                                else if (string.IsNullOrEmpty(displayName))
                                {
                                    displayName = candidate;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            // 3. Check tizen-manifest.xml (match <manifest version="...">, never <?xml version="1.0"?>)
            try
            {
                string manifestPath = Path.Combine(dirPath, "tizen-manifest.xml");
                if (File.Exists(manifestPath))
                {
                    string xml = File.ReadAllText(manifestPath);

                    if (string.IsNullOrEmpty(version))
                    {
                        var verMatch = ManifestVersionRegex.Match(xml);
                        if (verMatch.Success) version = verMatch.Groups[1].Value.Trim();
                    }

                    if (string.IsNullOrEmpty(displayName))
                    {
                        string extractedLabel = ExtractPreferredXmlText(xml, LabelTagRegex);
                        if (!string.IsNullOrEmpty(extractedLabel)) displayName = extractedLabel;
                    }

                    if (string.IsNullOrEmpty(appType) || appType.Equals("Application", StringComparison.OrdinalIgnoreCase))
                    {
                        var typeMatch = AppTypeElementRegex.Match(xml);
                        if (!typeMatch.Success) typeMatch = FallbackTypeRegex.Match(xml);
                        if (typeMatch.Success)
                        {
                            string t = typeMatch.Groups[1].Value;
                            if (t.IndexOf("dotnet", StringComparison.OrdinalIgnoreCase) >= 0) appType = ".NET Core (Tizen)";
                            else if (t.IndexOf("cplusplus", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("native", StringComparison.OrdinalIgnoreCase) >= 0) appType = "Native Tizen (C++)";
                            else appType = t;
                        }
                    }
                }
            }
            catch { }

            // 4. Check config.xml (Web Apps / WGT — match <widget version="...">, never <?xml version="1.0"?>)
            try
            {
                string configPath = Path.Combine(dirPath, "config.xml");
                if (File.Exists(configPath))
                {
                    string xml = File.ReadAllText(configPath);
                    if (string.IsNullOrEmpty(version))
                    {
                        var verMatch = WidgetVersionRegex.Match(xml);
                        if (verMatch.Success) version = verMatch.Groups[1].Value.Trim();
                    }
                    if (string.IsNullOrEmpty(displayName))
                    {
                        string extractedName = ExtractPreferredXmlText(xml, NameTagRegex);
                        if (!string.IsNullOrEmpty(extractedName)) displayName = extractedName;
                    }
                    if (string.IsNullOrEmpty(appType) || appType.Equals("Application", StringComparison.OrdinalIgnoreCase))
                    {
                        appType = "Web App (WGT)";
                    }
                }
            }
            catch { }

            // 5. Fallback type & display name
            if (string.IsNullOrEmpty(appType))
            {
                try
                {
                    string binDir = Path.Combine(dirPath, "bin");
                    if (Directory.Exists(binDir))
                    {
                        bool hasDll = Directory.EnumerateFiles(binDir, "*.dll").Any();
                        appType = hasDll ? ".NET Core App" : "Native / Web App";
                    }
                    else
                    {
                        appType = "Web App (WGT)";
                    }
                }
                catch
                {
                    appType = "Application";
                }
            }

            if (string.IsNullOrEmpty(displayName))
            {
                displayName = FormatFriendlyPackageName(pkgId);
            }

            // 6. Directory Size & Install Date (prefer non-empty SQLite size to avoid walking protected/huge trees)
            string sizeStr = !string.IsNullOrEmpty(dbSize) ? dbSize : CalculateDirectorySize(dirPath);
            if (string.IsNullOrEmpty(installDate))
            {
                try
                {
                    installDate = Directory.GetLastWriteTime(dirPath).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                }
                catch { }
            }

            return new TvAppInfo
            {
                PackageId = pkgId,
                DisplayName = displayName,
                Version = !string.IsNullOrEmpty(version) ? version : "System Built-in",
                AppType = appType,
                Category = category,
                Size = sizeStr,
                InstallDate = installDate
            };
        }

        private static string ExtractPreferredXmlText(string xml, Regex tagRegex)
        {
            string fallback = string.Empty;
            foreach (Match m in tagRegex.Matches(xml))
            {
                string text = m.Groups[2].Value.Trim();
                if (string.IsNullOrEmpty(text)) continue;

                string attrs = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(attrs))
                {
                    return text; // unlocalized default label/name wins immediately
                }

                if (attrs.IndexOf("en-us", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    attrs.IndexOf("en_us", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    attrs.IndexOf("\"en\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return text;
                }

                if (string.IsNullOrEmpty(fallback))
                {
                    fallback = text;
                }
            }
            return fallback;
        }

        private static string FormatFriendlyPackageName(string pkgId)
        {
            if (pkgId.StartsWith("com.samsung.tv.", StringComparison.OrdinalIgnoreCase))
            {
                string shortName = pkgId.Substring("com.samsung.tv.".Length);
                return ToTitleCase(shortName.Replace("-", " ").Replace("_", " "));
            }
            if (pkgId.StartsWith("com.samsung.tizen.", StringComparison.OrdinalIgnoreCase))
            {
                string shortName = pkgId.Substring("com.samsung.tizen.".Length);
                return ToTitleCase(shortName.Replace("-", " ").Replace("_", " "));
            }
            if (pkgId.StartsWith("org.tizen.", StringComparison.OrdinalIgnoreCase))
            {
                string shortName = pkgId.Substring("org.tizen.".Length);
                return ToTitleCase(shortName.Replace("-", " ").Replace("_", " "));
            }
            return pkgId;
        }

        private static string ToTitleCase(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var words = input.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                if (words[i].Length > 0)
                {
                    words[i] = char.ToUpperInvariant(words[i][0]) + words[i].Substring(1);
                }
            }
            return string.Join(" ", words);
        }

        private static string CalculateDirectorySize(string path)
        {
            long now = Stopwatch.GetTimestamp();
            if (DirectorySizeCache.TryGetValue(path, out var cached) && now < cached.ExpiresTicks)
            {
                return cached.Size;
            }

            long totalBytes = 0;
            int countedFiles = 0;
            bool encounteredAccessError = false;

            try
            {
                var stack = new Stack<(string Dir, int Depth)>();
                stack.Push((path, 0));

                while (stack.Count > 0)
                {
                    var (currentDir, depth) = stack.Pop();
                    if (depth > 20) continue;

                    DirectoryInfo di;
                    try
                    {
                        di = new DirectoryInfo(currentDir);
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                    }
                    catch
                    {
                        encounteredAccessError = true;
                        continue;
                    }

                    try
                    {
                        foreach (var file in di.EnumerateFiles())
                        {
                            try
                            {
                                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                                totalBytes += file.Length;
                                countedFiles++;
                            }
                            catch { encounteredAccessError = true; }
                        }
                    }
                    catch { encounteredAccessError = true; }

                    try
                    {
                        foreach (var sub in di.EnumerateDirectories())
                        {
                            try
                            {
                                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                                stack.Push((sub.FullName, depth + 1));
                            }
                            catch { encounteredAccessError = true; }
                        }
                    }
                    catch { encounteredAccessError = true; }
                }
            }
            catch
            {
                encounteredAccessError = true;
            }

            string formatted = (countedFiles == 0 && encounteredAccessError)
                ? "Protected / System"
                : Formatting.FormatBytes(totalBytes);

            DirectorySizeCache[path] = (formatted, now + SizeCacheTtlTicks);
            return formatted;
        }
    }
}

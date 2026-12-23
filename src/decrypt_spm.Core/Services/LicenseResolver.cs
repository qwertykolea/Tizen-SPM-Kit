using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services
{
    /// <summary>
    /// Shared, deterministic license resolution used identically by StorageScannerService and TvHttpServer.
    /// Never walks above the owning storage root boundary.
    /// </summary>
    public static class LicenseResolver
    {
        private static readonly StringComparison PathComparison =
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

        /// <summary>
        /// Pre-indexed O(P + L) license lookup table built once per storage scan.
        /// </summary>
        public sealed class LicenseIndex
        {
            private readonly string _normRoot;
            private readonly IReadOnlyList<LicenseFile> _all;
            private readonly Dictionary<string, List<LicenseFile>> _byDir;
            private readonly Dictionary<string, LicenseFile> _globalByBase;
            private readonly LicenseFile? _shallowestWidgetLic;

            internal LicenseIndex(string rootPath, IReadOnlyList<LicenseFile> licenseFiles)
            {
                _normRoot = NormalizeDir(rootPath);
                _all = licenseFiles ?? Array.Empty<LicenseFile>();
                var dirComparer = PathComparison == StringComparison.Ordinal
                    ? StringComparer.Ordinal
                    : StringComparer.OrdinalIgnoreCase;
                _byDir = new Dictionary<string, List<LicenseFile>>(dirComparer);
                _globalByBase = new Dictionary<string, LicenseFile>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < _all.Count; i++)
                {
                    var l = _all[i];
                    string lDir = NormalizeDir(Path.GetDirectoryName(l.FilePath));
                    if (!_byDir.TryGetValue(lDir, out var list))
                    {
                        list = new List<LicenseFile>(2);
                        _byDir[lDir] = list;
                    }
                    list.Add(l);

                    string lBase = Path.GetFileNameWithoutExtension(l.FilePath);
                    if (!string.IsNullOrEmpty(lBase) && !_globalByBase.ContainsKey(lBase))
                    {
                        _globalByBase[lBase] = l;
                    }

                    if (string.Equals(l.FileName, "widget.license", StringComparison.OrdinalIgnoreCase) &&
                        (_shallowestWidgetLic == null || l.FilePath.Length < _shallowestWidgetLic.FilePath.Length))
                    {
                        _shallowestWidgetLic = l;
                    }
                }
            }

            public LicenseFile? Resolve(string packagePath, Action<string>? log = null)
            {
                if (string.IsNullOrEmpty(packagePath) || _all.Count == 0)
                    return null;

                string baseName = Path.GetFileNameWithoutExtension(packagePath);
                string fileDir = NormalizeDir(Path.GetDirectoryName(packagePath));

                LicenseFile? MatchInDir(string dir, bool warnAmbiguous)
                {
                    if (!_byDir.TryGetValue(dir, out var list) || list.Count == 0)
                        return null;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (string.Equals(Path.GetFileNameWithoutExtension(list[i].FilePath), baseName, StringComparison.OrdinalIgnoreCase))
                            return list[i];
                    }
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (string.Equals(list[i].FileName, "widget.license", StringComparison.OrdinalIgnoreCase))
                            return list[i];
                    }
                    if (list.Count == 1) return list[0];
                    if (warnAmbiguous)
                    {
                        log?.Invoke($"[LicenseResolver] Ambiguous licenses ({list.Count}) in '{dir}' for '{Path.GetFileName(packagePath)}'; requires exact name or widget.license.");
                    }
                    return null;
                }

                var matched = MatchInDir(fileDir, warnAmbiguous: true);

                if (matched == null && !string.IsNullOrEmpty(fileDir))
                {
                    var curDir = Directory.GetParent(fileDir);
                    int levels = 0;
                    while (curDir != null && levels++ < 32 && IsWithinRoot(curDir.FullName, _normRoot))
                    {
                        string curNorm = NormalizeDir(curDir.FullName);
                        matched = MatchInDir(curNorm, warnAmbiguous: false);
                        if (matched != null) break;
                        if (string.Equals(curNorm, _normRoot, PathComparison)) break;
                        curDir = curDir.Parent;
                    }
                }

                if (matched == null && !string.IsNullOrEmpty(baseName))
                {
                    _globalByBase.TryGetValue(baseName, out matched);
                }
                if (matched == null)
                {
                    matched = _shallowestWidgetLic;
                }
                if (matched == null && _all.Count == 1)
                {
                    matched = _all[0];
                }

                return matched;
            }
        }

        public static LicenseIndex BuildIndex(string rootPath, IReadOnlyList<LicenseFile> licenseFiles)
        {
            return new LicenseIndex(rootPath, licenseFiles);
        }

        /// <summary>
        /// Resolves the best matching license from an already-scanned list of license files under <paramref name="rootPath"/>.
        /// </summary>
        public static LicenseFile? ResolveFromList(
            string packagePath,
            string rootPath,
            IReadOnlyList<LicenseFile> licenseFiles,
            Action<string>? log = null)
        {
            if (string.IsNullOrEmpty(packagePath) || licenseFiles == null || licenseFiles.Count == 0)
                return null;

            return BuildIndex(rootPath, licenseFiles).Resolve(packagePath, log);
        }

        /// <summary>
        /// Resolves the best matching license file on disk for <paramref name="packagePath"/>,
        /// walking upward only within the owning storage root boundary (never escaping to "/").
        /// </summary>
        public static string? ResolveOnDisk(string packagePath, string? boundaryRoot = null, Action<string>? log = null)
        {
            if (string.IsNullOrWhiteSpace(packagePath)) return null;

            string fullPkg;
            try { fullPkg = Path.GetFullPath(packagePath); }
            catch { return null; }

            string? pkgDir = Path.GetDirectoryName(fullPkg);
            if (string.IsNullOrEmpty(pkgDir) || !Directory.Exists(pkgDir)) return null;

            string baseName = Path.GetFileNameWithoutExtension(fullPkg);
            string effectiveRoot = NormalizeDir(string.IsNullOrWhiteSpace(boundaryRoot)
                ? InferStorageBoundary(fullPkg)
                : boundaryRoot);

            // Walk upward from package directory up to effectiveRoot
            string? cur = NormalizeDir(pkgDir);
            for (int depth = 0; depth < 16 && !string.IsNullOrEmpty(cur) && IsWithinRoot(cur!, effectiveRoot); depth++)
            {
                string? hit = MatchInSingleDirectory(cur!, baseName, depth == 0 ? log : null);
                if (!string.IsNullOrEmpty(hit))
                    return hit;

                if (string.Equals(cur, effectiveRoot, PathComparison))
                    break;

                cur = NormalizeDir(Directory.GetParent(cur!)?.FullName);
            }

            // Fallback: check immediate child directories of pkgDir (e.g. extracted sub-folders)
            try
            {
                foreach (var childDir in Directory.EnumerateDirectories(pkgDir))
                {
                    if ((new DirectoryInfo(childDir).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string? hit = MatchInSingleDirectory(childDir, baseName, null);
                    if (!string.IsNullOrEmpty(hit)) return hit;
                }
            }
            catch { }

            // Fallback: check immediate sibling directories strictly inside effectiveRoot
            try
            {
                var parent = Directory.GetParent(pkgDir);
                if (parent != null && IsWithinRoot(parent.FullName, effectiveRoot))
                {
                    string normPkgDir = NormalizeDir(pkgDir);
                    foreach (var sibling in Directory.EnumerateDirectories(parent.FullName))
                    {
                        if (string.Equals(NormalizeDir(sibling), normPkgDir, PathComparison)) continue;
                        if ((new DirectoryInfo(sibling).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        string? hit = MatchInSingleDirectory(sibling, baseName, null);
                        if (!string.IsNullOrEmpty(hit)) return hit;
                    }
                }
            }
            catch { }

            return null;
        }

        private static string? MatchInSingleDirectory(string dir, string baseName, Action<string>? log)
        {
            try
            {
                string exact = Path.Combine(dir, baseName + ".license");
                if (File.Exists(exact)) return exact;

                string widget = Path.Combine(dir, "widget.license");
                if (File.Exists(widget)) return widget;

                var all = Directory.GetFiles(dir, "*.license");
                if (all.Length == 1) return all[0];

                // Case-insensitive exact match on case-sensitive Linux filesystems
                foreach (var f in all)
                {
                    string fn = Path.GetFileName(f);
                    if (string.Equals(Path.GetFileNameWithoutExtension(fn), baseName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fn, "widget.license", StringComparison.OrdinalIgnoreCase))
                    {
                        return f;
                    }
                }

                if (all.Length > 1)
                {
                    log?.Invoke($"[LicenseResolver] Ambiguous licenses ({all.Length}) in '{dir}' for '{baseName}'; skipped arbitrary fallback.");
                }
            }
            catch { }

            return null;
        }

        internal static string InferStorageBoundary(string fullPath)
        {
            string norm = fullPath.Replace('\\', '/');

            // External USB mounts: stop at the specific USB mount folder (e.g. /opt/media/USBDriveA1), NOT /opt/media or /
            string[] mountContainers = new[] { "/opt/media/", "/media/", "/mnt/media_rw/", "/mnt/" };
            foreach (var prefix in mountContainers)
            {
                if (norm.StartsWith(prefix, PathComparison))
                {
                    int nextSlash = norm.IndexOf('/', prefix.Length);
                    if (nextSlash > prefix.Length)
                    {
                        return norm.Substring(0, nextSlash);
                    }
                    return prefix.TrimEnd('/');
                }
            }

            // Match longest allowed scan root if applicable
            string? bestRoot = null;
            foreach (var root in AppConstants.AllowedScanRoots)
            {
                string r = NormalizeDir(root);
                if (IsWithinRoot(fullPath, r) && (bestRoot == null || r.Length > bestRoot.Length))
                {
                    bestRoot = r;
                }
            }
            if (!string.IsNullOrEmpty(bestRoot))
            {
                return bestRoot!;
            }

            // Default: keep boundary at the immediate parent of the package directory (never walk to filesystem root)
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                var parent = Directory.GetParent(dir);
                return parent != null ? parent.FullName : dir!;
            }

            return Path.GetPathRoot(fullPath) ?? string.Empty;
        }

        internal static string NormalizeDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                string full = Path.GetFullPath(path);
                if (full.Length > 1)
                {
                    string root = Path.GetPathRoot(full) ?? string.Empty;
                    if (!string.Equals(full, root, PathComparison))
                    {
                        full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    }
                }
                return full;
            }
            catch
            {
                return path!.TrimEnd('/', '\\');
            }
        }

        internal static bool IsWithinRoot(string candidatePath, string normalizedRoot)
        {
            if (string.IsNullOrEmpty(normalizedRoot)) return false;
            string cand = NormalizeDir(candidatePath);
            if (string.Equals(cand, normalizedRoot, PathComparison)) return true;

            if (normalizedRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
                normalizedRoot.EndsWith("/", StringComparison.Ordinal))
            {
                return cand.StartsWith(normalizedRoot, PathComparison);
            }

            return cand.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, PathComparison) ||
                   cand.StartsWith(normalizedRoot + "/", PathComparison);
        }
    }
}

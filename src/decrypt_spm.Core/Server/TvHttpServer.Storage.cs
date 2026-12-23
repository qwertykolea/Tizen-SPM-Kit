using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Server
{
    public partial class TvHttpServer
    {
        private async Task HandleStorageDirsAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Method Not Allowed. Use GET.\"}", 405).ConfigureAwait(false);
                return;
            }

            string? rawPath = request.QueryString["path"];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Missing path query parameter.\"}", 400).ConfigureAwait(false);
                return;
            }

            string candidate = rawPath!.Trim();
            if (!StorageAccessPolicy.IsStorageWriteDirAllowed(candidate))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: folder browsing for upload is restricted to removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            if (!Directory.Exists(candidate))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Target folder does not exist.\"}", 404).ConfigureAwait(false);
                return;
            }

            string? resolved = TryResolveRealPathLinux(candidate);
            if (string.IsNullOrEmpty(resolved) || !StorageAccessPolicy.IsStorageWriteDirAllowed(resolved))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: resolved folder escapes removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            string normResolved = NormalizeDirPath(resolved!);
            string? rawRoot = request.QueryString["root"]?.Trim();
            string normRoot = normResolved;
            if (!string.IsNullOrEmpty(rawRoot) && StorageAccessPolicy.IsStorageWriteDirAllowed(rawRoot))
            {
                string? resolvedRoot = TryResolveRealPathLinux(rawRoot!);
                if (!string.IsNullOrEmpty(resolvedRoot))
                {
                    normRoot = NormalizeDirPath(resolvedRoot!);
                }
            }

            if (!IsSameOrDescendantPath(normResolved, normRoot))
            {
                normRoot = normResolved;
            }

            string? parentPath = null;
            if (!string.Equals(normResolved, normRoot, StringComparison.OrdinalIgnoreCase))
            {
                string? parentRaw = Path.GetDirectoryName(normResolved);
                if (!string.IsNullOrEmpty(parentRaw))
                {
                    string parentNorm = NormalizeDirPath(parentRaw!);
                    if (StorageAccessPolicy.IsStorageWriteDirAllowed(parentNorm) &&
                        IsSameOrDescendantPath(parentNorm, normRoot))
                    {
                        parentPath = parentNorm;
                    }
                }
            }

            var dirs = new List<(string Name, string FullPath)>();
            try
            {
                foreach (string sub in Directory.GetDirectories(normResolved))
                {
                    try
                    {
                        var di = new DirectoryInfo(sub);
                        if (di.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        dirs.Add((di.Name, NormalizeDirPath(di.FullName)));
                    }
                    catch { }
                }
                dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 500).ConfigureAwait(false);
                return;
            }

            long freeBytes = -1;
            long totalBytes = -1;
            try
            {
                string? driveTarget = RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? normResolved : Path.GetPathRoot(normResolved);
                if (!string.IsNullOrEmpty(driveTarget))
                {
                    var drive = new DriveInfo(driveTarget!);
                    if (drive.IsReady && drive.TotalSize > 0)
                    {
                        freeBytes = drive.AvailableFreeSpace;
                        totalBytes = drive.TotalSize;
                    }
                }
            }
            catch { }

            var dirsSb = new StringBuilder("[");
            for (int i = 0; i < dirs.Count; i++)
            {
                if (i > 0) dirsSb.Append(',');
                dirsSb.Append(new JsonObjectBuilder(160)
                    .Field("name", dirs[i].Name)
                    .Field("path", dirs[i].FullPath)
                    .ToString());
            }
            dirsSb.Append(']');

            string json = new JsonObjectBuilder(512)
                .Field("currentPath", normResolved)
                .Field("rootPath", normRoot)
                .Field("parentPath", parentPath)
                .Field("freeBytes", freeBytes)
                .Field("totalBytes", totalBytes)
                .RawField("directories", dirsSb.ToString())
                .ToString();

            await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
        }

        private async Task HandleStorageMkdirAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Method Not Allowed. Use POST.\"}", 405).ConfigureAwait(false);
                return;
            }

            string body;
            try
            {
                body = await ReadBoundedBodyAsync(request, 8192).ConfigureAwait(false);
            }
            catch (PayloadTooLargeException ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 413).ConfigureAwait(false);
                return;
            }

            string parentPath = JsonReader.ExtractJsonValue(body, "parentPath");
            string rawName = JsonReader.ExtractJsonValue(body, "name");

            if (string.IsNullOrWhiteSpace(parentPath) || !StorageAccessPolicy.IsStorageWriteDirAllowed(parentPath))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: folders may only be created inside removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            string? validName = StorageAccessPolicy.ValidateNewFolderName(rawName);
            if (validName == null)
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Invalid folder name.\"}", 400).ConfigureAwait(false);
                return;
            }

            if (!Directory.Exists(parentPath))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Parent folder does not exist.\"}", 404).ConfigureAwait(false);
                return;
            }

            string? resolvedParent = TryResolveRealPathLinux(parentPath);
            if (string.IsNullOrEmpty(resolvedParent) || !StorageAccessPolicy.IsStorageWriteDirAllowed(resolvedParent))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: resolved parent escapes removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            try
            {
                string target = Path.Combine(resolvedParent!, validName);
                Directory.CreateDirectory(target);
                string normTarget = NormalizeDirPath(target);
                Log($"[Web API] Created USB folder: {normTarget}");

                string json = new JsonObjectBuilder(160)
                    .Field("created", true)
                    .Field("name", validName)
                    .Field("path", normTarget)
                    .ToString();
                await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied creating folder (read-only storage or insufficient permissions).\"}", 403).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 500).ConfigureAwait(false);
            }
        }

        private async Task HandleStorageUploadAsync(HttpListenerRequest request, HttpListenerResponse response)
        {
            if (!request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Method Not Allowed. Use POST.\"}", 405).ConfigureAwait(false);
                return;
            }

            string? rawTarget = request.QueryString["path"];
            if (string.IsNullOrWhiteSpace(rawTarget))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Missing target path query parameter.\"}", 400).ConfigureAwait(false);
                return;
            }

            string candidateDir = rawTarget!.Trim();
            if (!StorageAccessPolicy.IsStorageWriteDirAllowed(candidateDir))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: files may only be uploaded to removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            if (!Directory.Exists(candidateDir))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Target USB directory does not exist.\"}", 404).ConfigureAwait(false);
                return;
            }

            string? resolvedTargetDir = TryResolveRealPathLinux(candidateDir);
            if (string.IsNullOrEmpty(resolvedTargetDir) || !StorageAccessPolicy.IsStorageWriteDirAllowed(resolvedTargetDir))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: resolved target escapes removable USB storage.\"}", 403).ConfigureAwait(false);
                return;
            }

            if (request.ContentLength64 > MultipartParser.DefaultMaxBodyBytes)
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Payload Too Large: Maximum allowed upload is 400 MB.\"}", 413).ConfigureAwait(false);
                return;
            }

            if (request.ContentLength64 > 0)
            {
                var (okPre, preErr) = StorageAccessPolicy.CheckFreeDiskSpace(resolvedTargetDir!, request.ContentLength64, "USB drive");
                if (!okPre)
                {
                    await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", preErr).ToString(), 507).ConfigureAwait(false);
                    return;
                }
            }

            string? boundary = MultipartParser.ExtractBoundary(request.ContentType);
            if (string.IsNullOrEmpty(boundary))
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Invalid Content-Type or missing boundary for multipart/form-data.\"}", 400).ConfigureAwait(false);
                return;
            }

            bool overwrite = request.QueryString["overwrite"] != "0" &&
                             !string.Equals(request.QueryString["overwrite"], "false", StringComparison.OrdinalIgnoreCase);

            List<MultipartFile>? parsedParts = null;
            try
            {
                try
                {
                    var (acquired, parsed) = await ParseMultipartBoundedAsync(request, response, boundary!, MultipartParser.DefaultMaxBodyBytes, jsonError: true).ConfigureAwait(false);
                    if (!acquired) return;
                    parsedParts = parsed!;
                }
                catch (PayloadTooLargeException ex)
                {
                    await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 413).ConfigureAwait(false);
                    return;
                }

                var fileParts = new List<MultipartFile>();
                List<string>? relPaths = null;
                foreach (var part in parsedParts)
                {
                    if (!string.IsNullOrEmpty(part.FileName))
                    {
                        fileParts.Add(part);
                    }
                    else if (string.Equals(part.Name, "paths", StringComparison.OrdinalIgnoreCase))
                    {
                        string rawJson = part.TempFilePath != null && File.Exists(part.TempFilePath)
                            ? File.ReadAllText(part.TempFilePath, Utf8NoBom)
                            : Utf8NoBom.GetString(part.Data);
                        relPaths = JsonReader.ExtractJsonStringArray(rawJson);
                    }
                }

                if (fileParts.Count == 0)
                {
                    await WriteJsonResponseAsync(response, "{\"error\":\"No files received in multipart upload.\"}", 400).ConfigureAwait(false);
                    return;
                }

                long totalBytes = 0;
                foreach (var fp in fileParts)
                {
                    totalBytes += fp.ContentLength;
                }

                var (okSpace, spaceErr) = StorageAccessPolicy.CheckFreeDiskSpace(resolvedTargetDir!, totalBytes, "USB drive");
                if (!okSpace)
                {
                    await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", spaceErr).ToString(), 507).ConfigureAwait(false);
                    return;
                }

                if (!await TryAcquireHeavyOpAsync(response, jsonError: true).ConfigureAwait(false))
                {
                    return;
                }

                var uploadedPaths = new List<string>(fileParts.Count);
                try
                {
                    for (int i = 0; i < fileParts.Count; i++)
                    {
                        var fp = fileParts[i];
                        string rawRel = (relPaths != null && i < relPaths.Count && !string.IsNullOrWhiteSpace(relPaths[i]))
                            ? relPaths[i]
                            : fp.FileName;

                        string? destPath = StorageAccessPolicy.ResolveSafeUploadTargetPath(resolvedTargetDir!, rawRel, out string? pathErr);
                        if (destPath == null)
                        {
                            await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", pathErr ?? "Invalid upload path.").ToString(), 400).ConfigureAwait(false);
                            return;
                        }

                        string? destDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
                        {
                            Directory.CreateDirectory(destDir!);
                        }

                        // Re-verify realpath on the created/existing subdirectory to block symlink traversal out of USB sandbox
                        if (!string.IsNullOrEmpty(destDir))
                        {
                            string? resolvedDestDir = TryResolveRealPathLinux(destDir!);
                            if (string.IsNullOrEmpty(resolvedDestDir) || !StorageAccessPolicy.IsStorageWriteDirAllowed(resolvedDestDir))
                            {
                                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: upload destination escapes removable USB sandbox.\"}", 403).ConfigureAwait(false);
                                return;
                            }
                        }

                        if (!overwrite && File.Exists(destPath))
                        {
                            destPath = ResolveUniqueFilePath(destPath);
                        }

                        if (File.Exists(destPath))
                        {
                            try
                            {
                                if ((File.GetAttributes(destPath) & FileAttributes.ReparsePoint) != 0)
                                {
                                    await WriteJsonResponseAsync(response, "{\"error\":\"Access denied: refusing to overwrite symbolic link.\"}", 403).ConfigureAwait(false);
                                    return;
                                }
                            }
                            catch { }
                        }

                        fp.MoveOrCopyToFile(destPath);
                        uploadedPaths.Add(destPath.Replace('\\', '/'));
                    }
                }
                finally
                {
                    _heavyOpLock.Release();
                }

                string normTarget = NormalizeDirPath(resolvedTargetDir!);
                Log($"[Web API] Uploaded {uploadedPaths.Count} file(s) ({Formatting.FormatBytes(totalBytes)}) to USB: {normTarget}");

                var arrSb = new StringBuilder("[");
                for (int i = 0; i < uploadedPaths.Count; i++)
                {
                    if (i > 0) arrSb.Append(',');
                    arrSb.Append('"').Append(EscapeJson(uploadedPaths[i])).Append('"');
                }
                arrSb.Append(']');

                string json = new JsonObjectBuilder(256)
                    .Field("count", uploadedPaths.Count)
                    .Field("totalBytes", totalBytes)
                    .Field("targetDir", normTarget)
                    .RawField("uploaded", arrSb.ToString())
                    .ToString();
                await WriteJsonResponseAsync(response, json).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                await WriteJsonResponseAsync(response, "{\"error\":\"Access denied writing to USB storage (read-only filesystem or permissions).\"}", 403).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonResponseAsync(response, new JsonObjectBuilder().Field("error", ex.Message).ToString(), 500).ConfigureAwait(false);
            }
            finally
            {
                MultipartParser.DisposeAll(parsedParts);
            }
        }

        private static string NormalizeDirPath(string path)
        {
            string norm = Path.GetFullPath(path).Replace('\\', '/');
            return norm.Length > 1 ? norm.TrimEnd('/') : norm;
        }

        private static bool IsSameOrDescendantPath(string candidate, string root)
        {
            if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string prefix = root.EndsWith("/", StringComparison.Ordinal) ? root : root + "/";
            return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveUniqueFilePath(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int n = 1; n <= 9999; n++)
            {
                string candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}{ext}");
        }
    }
}

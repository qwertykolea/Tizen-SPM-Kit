using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace decrypt_spm.Core.Server
{
    public sealed class PayloadTooLargeException : IOException
    {
        public PayloadTooLargeException(string message) : base(message) { }
    }

    public class MultipartFile : IDisposable
    {
        public string Name { get; internal set; } = string.Empty;
        public string FileName { get; internal set; } = string.Empty;
        public string ContentType { get; internal set; } = string.Empty;
        public byte[] Data { get; internal set; } = Array.Empty<byte>();
        public string? TempFilePath { get; internal set; }

        public long ContentLength
        {
            get
            {
                if (!string.IsNullOrEmpty(TempFilePath) && File.Exists(TempFilePath))
                {
                    return new FileInfo(TempFilePath!).Length;
                }
                return Data.Length;
            }
        }

        public byte[] ReadHeaderBytes(int maxBytes = 16)
        {
            if (maxBytes <= 0) return Array.Empty<byte>();
            if (!string.IsNullOrEmpty(TempFilePath) && File.Exists(TempFilePath))
            {
                byte[] buf = new byte[maxBytes];
                using var fs = File.OpenRead(TempFilePath!);
                int read = fs.Read(buf, 0, maxBytes);
                if (read == maxBytes) return buf;
                byte[] trimmed = new byte[read];
                Buffer.BlockCopy(buf, 0, trimmed, 0, read);
                return trimmed;
            }

            int take = Math.Min(maxBytes, Data.Length);
            if (take == 0) return Array.Empty<byte>();
            byte[] slice = new byte[take];
            Buffer.BlockCopy(Data, 0, slice, 0, take);
            return slice;
        }

        /// <summary>
        /// Moves a spooled temp part directly into <paramref name="destinationPath"/> to avoid
        /// duplicating large files in tmpfs, falling back to copy+delete across filesystems.
        /// </summary>
        public void MoveOrCopyToFile(string destinationPath)
        {
            if (!string.IsNullOrEmpty(TempFilePath) && File.Exists(TempFilePath))
            {
                string src = TempFilePath!;
                try
                {
                    if (File.Exists(destinationPath)) File.Delete(destinationPath);
                    File.Move(src, destinationPath);
                    TempFilePath = null;
                    return;
                }
                catch
                {
                    File.Copy(src, destinationPath, true);
                    try { File.Delete(src); } catch { }
                    TempFilePath = null;
                    return;
                }
            }

            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            File.WriteAllBytes(destinationPath, Data);
        }

        public void Dispose()
        {
            if (!string.IsNullOrEmpty(TempFilePath))
            {
                try
                {
                    if (File.Exists(TempFilePath))
                    {
                        File.Delete(TempFilePath);
                    }
                }
                catch { }
                TempFilePath = null;
            }
        }
    }

    public static class MultipartParser
    {
        public const long DefaultMaxBodyBytes = 400L * 1024 * 1024; // 400 MB
        public const int MaxNonFilePartBytes = 256 * 1024; // 256 KB cap on in-memory form fields
        public const int MaxBoundaryLength = 70; // RFC 2046 section 5.1.1
        internal static int LargeBodyThreshold = 15 * 1024 * 1024; // 15 MB (overridable in unit tests)

        public static string? ExtractBoundary(string? contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType)) return null;

            // Split Content-Type parameters on ';' so trailing parameters (e.g. "; charset=utf-8") are never appended to boundary
            var segments = contentType!.Split(';');
            foreach (var rawSeg in segments)
            {
                string seg = rawSeg.Trim();
                if (!seg.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))
                    continue;

                string boundary = seg.Substring("boundary=".Length).Trim();
                if (boundary.StartsWith("\"", StringComparison.Ordinal) &&
                    boundary.EndsWith("\"", StringComparison.Ordinal) &&
                    boundary.Length >= 2)
                {
                    boundary = boundary.Substring(1, boundary.Length - 2);
                }

                if (boundary.Length == 0 || boundary.Length > MaxBoundaryLength)
                    return null;

                for (int i = 0; i < boundary.Length; i++)
                {
                    char c = boundary[i];
                    if (c == '\r' || c == '\n' || c == '\0')
                        return null;
                }

                return boundary;
            }

            return null;
        }

        public static void DisposeAll(IEnumerable<MultipartFile>? files)
        {
            if (files == null) return;
            foreach (var f in files)
            {
                try { f?.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// Single-pass streaming multipart/form-data parser. Spills large file parts directly to
        /// spm_part_* temp files without ever creating a full-request spm_spool_* copy.
        /// </summary>
        public static List<MultipartFile> Parse(Stream stream, string boundary, long maxBodyBytes = DefaultMaxBodyBytes)
        {
            var files = new List<MultipartFile>();
            if (stream == null || string.IsNullOrEmpty(boundary)) return files;
            if (boundary.Length > MaxBoundaryLength)
                throw new ArgumentException($"Multipart boundary exceeds RFC 2046 limit of {MaxBoundaryLength} characters.", nameof(boundary));

            if (stream.CanSeek && maxBodyBytes > 0 && stream.Length > maxBodyBytes)
            {
                throw new PayloadTooLargeException($"Upload exceeds maximum allowed size of {maxBodyBytes / (1024 * 1024)} MB.");
            }

            byte[] dashBoundary = Encoding.ASCII.GetBytes("--" + boundary);
            byte[] crlfBoundary = Encoding.ASCII.GetBytes("\r\n--" + boundary);
            byte[] headerEndSep = new byte[] { (byte)'\r', (byte)'\n', (byte)'\r', (byte)'\n' };
            int spillThreshold = Math.Max(1024, Math.Min(LargeBodyThreshold, 64 * 1024));

            byte[] buf = new byte[64 * 1024];
            int bufStart = 0;
            int bufEnd = 0;
            bool eof = false;
            long totalRead = 0;

            void FillBuffer()
            {
                if (eof) return;
                if (bufStart > 0)
                {
                    int remaining = bufEnd - bufStart;
                    if (remaining > 0)
                        Buffer.BlockCopy(buf, bufStart, buf, 0, remaining);
                    bufStart = 0;
                    bufEnd = remaining;
                }

                while (bufEnd < buf.Length)
                {
                    int r = stream.Read(buf, bufEnd, buf.Length - bufEnd);
                    if (r <= 0)
                    {
                        eof = true;
                        break;
                    }
                    totalRead += r;
                    if (maxBodyBytes > 0 && totalRead > maxBodyBytes)
                    {
                        throw new PayloadTooLargeException($"Upload exceeds maximum allowed size of {maxBodyBytes / (1024 * 1024)} MB.");
                    }
                    bufEnd += r;
                }
            }

            string? activeTempPath = null;
            FileStream? activeFs = null;

            try
            {
                // 1. Locate initial "--<boundary>"
                while (true)
                {
                    FillBuffer();
                    int idx = IndexOfSequence(buf, bufStart, bufEnd, dashBoundary);
                    if (idx >= 0)
                    {
                        bufStart = idx + dashBoundary.Length;
                        break;
                    }
                    if (eof) return files;
                    int keep = Math.Min(bufEnd - bufStart, dashBoundary.Length - 1);
                    bufStart = bufEnd - keep;
                }

                // 2. Parse parts in a single streaming pass
                while (true)
                {
                    if (bufEnd - bufStart < 2 && !eof) FillBuffer();
                    if (bufEnd - bufStart >= 2 && buf[bufStart] == '-' && buf[bufStart + 1] == '-')
                    {
                        break; // Closing "--<boundary>--" reached; ignore epilogue
                    }
                    if (bufEnd - bufStart >= 2 && buf[bufStart] == '\r' && buf[bufStart + 1] == '\n')
                    {
                        bufStart += 2;
                    }
                    else if (bufEnd - bufStart >= 1 && buf[bufStart] == '\n')
                    {
                        bufStart += 1;
                    }

                    // Read part headers (capped at 16 KB)
                    int headerEnd = -1;
                    while (true)
                    {
                        if (bufEnd - bufStart < 4 && !eof) FillBuffer();
                        headerEnd = IndexOfSequence(buf, bufStart, bufEnd, headerEndSep);
                        if (headerEnd >= 0) break;
                        if (eof || (bufEnd - bufStart) >= 16 * 1024) break;
                        FillBuffer();
                    }
                    if (headerEnd < 0) break;

                    string headerText = Encoding.UTF8.GetString(buf, bufStart, headerEnd - bufStart);
                    bufStart = headerEnd + 4;
                    var part = ParseHeader(headerText);
                    bool canSpill = !string.IsNullOrEmpty(part.FileName);

                    using var partMem = new MemoryStream();
                    long partBytes = 0;

                    void WritePartBytes(int offset, int count)
                    {
                        if (count <= 0) return;
                        partBytes += count;
                        if (!canSpill && partBytes > MaxNonFilePartBytes)
                        {
                            throw new PayloadTooLargeException($"Form field exceeds maximum allowed size of {MaxNonFilePartBytes / 1024} KB.");
                        }
                        if (activeFs == null && canSpill && partBytes > spillThreshold)
                        {
                            activeTempPath = Path.Combine(Path.GetTempPath(), "spm_part_" + Guid.NewGuid().ToString("N"));
                            activeFs = File.Create(activeTempPath);
                            if (partMem.Length > 0)
                            {
                                partMem.Position = 0;
                                partMem.CopyTo(activeFs);
                                partMem.SetLength(0);
                            }
                        }

                        if (activeFs != null)
                        {
                            activeFs.Write(buf, offset, count);
                        }
                        else
                        {
                            partMem.Write(buf, offset, count);
                        }
                    }

                    // Stream part payload until "\r\n--<boundary>" (or "--<boundary>" if empty body)
                    bool foundNextBoundary = false;
                    while (true)
                    {
                        if (bufEnd - bufStart < crlfBoundary.Length + 2 && !eof) FillBuffer();

                        if (partBytes == 0 && StartsWithSequence(buf, bufStart, bufEnd, dashBoundary))
                        {
                            bufStart += dashBoundary.Length;
                            foundNextBoundary = true;
                            break;
                        }

                        int bIdx = IndexOfSequence(buf, bufStart, bufEnd, crlfBoundary);
                        if (bIdx >= 0)
                        {
                            WritePartBytes(bufStart, bIdx - bufStart);
                            bufStart = bIdx + crlfBoundary.Length;
                            foundNextBoundary = true;
                            break;
                        }

                        if (eof)
                        {
                            WritePartBytes(bufStart, bufEnd - bufStart);
                            bufStart = bufEnd;
                            break;
                        }

                        int avail = bufEnd - bufStart;
                        int safeLen = avail - (crlfBoundary.Length - 1);
                        if (safeLen > 0)
                        {
                            WritePartBytes(bufStart, safeLen);
                            bufStart += safeLen;
                        }
                        else
                        {
                            FillBuffer();
                        }
                    }

                    if (activeFs != null)
                    {
                        activeFs.Dispose();
                        activeFs = null;
                        part.TempFilePath = activeTempPath;
                        activeTempPath = null;
                    }
                    else
                    {
                        part.Data = partMem.ToArray();
                    }

                    files.Add(part);
                    if (!foundNextBoundary) break;
                }

                return files;
            }
            catch
            {
                try { activeFs?.Dispose(); } catch { }
                if (!string.IsNullOrEmpty(activeTempPath) && File.Exists(activeTempPath))
                {
                    try { File.Delete(activeTempPath); } catch { }
                }
                DisposeAll(files);
                throw;
            }
        }

        private static bool StartsWithSequence(byte[] buf, int start, int end, byte[] pattern)
        {
            if (end - start < pattern.Length) return false;
            for (int i = 0; i < pattern.Length; i++)
            {
                if (buf[start + i] != pattern[i]) return false;
            }
            return true;
        }

        private static int IndexOfSequence(byte[] buf, int start, int end, byte[] pattern)
        {
            int limit = end - pattern.Length;
            if (limit < start || pattern.Length == 0) return -1;
            byte first = pattern[0];
            for (int i = start; i <= limit; i++)
            {
                if (buf[i] != first) continue;
                bool match = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    if (buf[i + j] != pattern[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        private static MultipartFile ParseHeader(string headerText)
        {
            var file = new MultipartFile();
            var lines = headerText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var line in lines)
            {
                if (line.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase))
                {
                    file.Name = ExtractParameter(line, "name");
                    file.FileName = ExtractParameter(line, "filename");
                }
                else if (line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))
                {
                    file.ContentType = line.Substring("Content-Type:".Length).Trim();
                }
            }

            return file;
        }

        /// <summary>
        /// Extracts a header parameter strictly on a semicolon/whitespace token boundary
        /// so "name=" never erroneously matches the suffix of "filename=".
        /// </summary>
        private static string ExtractParameter(string header, string paramName)
        {
            int len = header.Length;
            int i = 0;

            while (i < len)
            {
                int semi = header.IndexOf(';', i);
                if (semi < 0) return string.Empty;
                i = semi + 1;

                while (i < len && (header[i] == ' ' || header[i] == '\t')) i++;
                int keyStart = i;
                while (i < len && header[i] != '=' && header[i] != ';') i++;

                if (i >= len || header[i] != '=') continue;
                string key = header.Substring(keyStart, i - keyStart).Trim();
                i++; // consume '='

                while (i < len && (header[i] == ' ' || header[i] == '\t')) i++;
                if (i >= len) return string.Empty;

                string value;
                if (header[i] == '"')
                {
                    i++; // opening quote
                    var sb = new StringBuilder();
                    while (i < len)
                    {
                        char c = header[i++];
                        if (c == '\\' && i < len)
                        {
                            sb.Append(header[i++]);
                        }
                        else if (c == '"')
                        {
                            break;
                        }
                        else
                        {
                            sb.Append(c);
                        }
                    }
                    value = sb.ToString();
                }
                else
                {
                    int valStart = i;
                    while (i < len && header[i] != ';' && header[i] != '\r' && header[i] != '\n') i++;
                    value = header.Substring(valStart, i - valStart).Trim();
                }

                if (string.Equals(key, paramName, StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }

            return string.Empty;
        }
    }
}

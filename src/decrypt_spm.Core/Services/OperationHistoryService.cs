using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using decrypt_spm.Core.Common;
using decrypt_spm.Core.Models;

namespace decrypt_spm.Core.Services
{
    public class OperationHistoryService
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly string _filePath;
        private readonly Action<string>? _log;
        private readonly List<OperationRecord> _history = new List<OperationRecord>();
        private readonly object _lock = new object();

        public OperationHistoryService(string? filePath = null, Action<string>? log = null)
        {
            _filePath = filePath ?? AppConstants.HistoryFilePath;
            _log = log;
            LoadHistory();
        }

        public void RecordOperation(OperationRecord record)
        {
            if (record == null) return;
            lock (_lock)
            {
                _history.Insert(0, record);
                if (_history.Count > 100)
                {
                    _history.RemoveAt(_history.Count - 1);
                }
                SaveHistory();
            }
        }

        public IReadOnlyList<OperationRecord> GetHistory(int limit = 50)
        {
            if (limit <= 0) return Array.Empty<OperationRecord>();
            lock (_lock)
            {
                int count = Math.Min(limit, _history.Count);
                return _history.GetRange(0, count);
            }
        }

        public void ClearHistory()
        {
            lock (_lock)
            {
                _history.Clear();
                try
                {
                    if (File.Exists(_filePath))
                    {
                        File.Delete(_filePath);
                    }
                }
                catch { }
            }
        }

        private void LoadHistory()
        {
            lock (_lock)
            {
                _history.Clear();
                try
                {
                    if (!File.Exists(_filePath)) return;
                    string content = File.ReadAllText(_filePath, Utf8NoBom);
                    if (string.IsNullOrWhiteSpace(content)) return;

                    var objects = ParseJsonObjectArray(content);
                    foreach (var obj in objects)
                    {
                        var rec = new OperationRecord
                        {
                            Id = GetString(obj, "id"),
                            Timestamp = GetString(obj, "timestamp"),
                            PackageName = GetString(obj, "packageName"),
                            TargetFormat = GetString(obj, "targetFormat", "zip"),
                            DurationMs = GetLong(obj, "durationMs"),
                            Success = GetBool(obj, "success"),
                            ErrorMessage = obj.TryGetValue("errorMessage", out var err) ? err as string : null,
                            OutputSize = GetString(obj, "outputSize")
                        };
                        if (!string.IsNullOrEmpty(rec.PackageName))
                        {
                            _history.Add(rec);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"[History] Failed to load history: {ex.Message}");
                }
            }
        }

        private void SaveHistory()
        {
            string tempPath = _filePath + ".tmp";
            try
            {
                var sb = new StringBuilder();
                sb.Append("[\n");
                for (int i = 0; i < _history.Count; i++)
                {
                    var r = _history[i];
                    sb.Append("  ");
                    sb.Append(new JsonObjectBuilder(192)
                        .Field("id", r.Id ?? string.Empty)
                        .Field("timestamp", r.Timestamp ?? string.Empty)
                        .Field("packageName", r.PackageName ?? string.Empty)
                        .Field("targetFormat", r.TargetFormat ?? "zip")
                        .Field("durationMs", r.DurationMs)
                        .Field("success", r.Success)
                        .Field("errorMessage", r.ErrorMessage)
                        .Field("outputSize", r.OutputSize ?? string.Empty)
                        .ToString());
                    if (i < _history.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append("]\n");

                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(tempPath, sb.ToString(), Utf8NoBom);
                if (File.Exists(_filePath))
                {
                    try
                    {
                        File.Replace(tempPath, _filePath, null);
                    }
                    catch
                    {
                        // Atomic fallback: write via backup rename rather than truncating _filePath directly
                        string backupPath = _filePath + ".bak";
                        try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
                        File.Move(_filePath, backupPath);
                        try
                        {
                            File.Move(tempPath, _filePath);
                            try { File.Delete(backupPath); } catch { }
                        }
                        catch
                        {
                            try { if (!File.Exists(_filePath) && File.Exists(backupPath)) File.Move(backupPath, _filePath); } catch { }
                            throw;
                        }
                    }
                }
                else
                {
                    File.Move(tempPath, _filePath);
                }
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                _log?.Invoke($"[History] Failed to save history: {ex.Message}");
            }
        }

        private static string GetString(Dictionary<string, object?> map, string key, string def = "")
        {
            return map.TryGetValue(key, out var val) && val is string s ? s : def;
        }

        private static long GetLong(Dictionary<string, object?> map, string key)
        {
            if (map.TryGetValue(key, out var val) && val is long l) return l;
            return 0;
        }

        private static bool GetBool(Dictionary<string, object?> map, string key)
        {
            if (map.TryGetValue(key, out var val) && val is bool b) return b;
            return false;
        }

        private static List<Dictionary<string, object?>> ParseJsonObjectArray(string json)
        {
            var result = new List<Dictionary<string, object?>>();
            int i = 0;
            int n = json.Length;

            void SkipWs()
            {
                while (i < n && char.IsWhiteSpace(json[i])) i++;
            }

            string ReadString()
            {
                i++; // skip opening quote
                var sb = new StringBuilder();
                while (i < n)
                {
                    char c = json[i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && i < n)
                    {
                        char esc = json[i++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 4 <= n && int.TryParse(json.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                                break;
                            default: sb.Append(esc); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            void SkipNestedContainer(char openChar, char closeChar)
            {
                int depth = 0;
                while (i < n)
                {
                    char c = json[i];
                    if (c == '"')
                    {
                        ReadString();
                        continue;
                    }
                    i++;
                    if (c == openChar) depth++;
                    else if (c == closeChar)
                    {
                        depth--;
                        if (depth <= 0) return;
                    }
                }
            }

            object? ReadValue()
            {
                SkipWs();
                if (i >= n) return null;
                char c = json[i];
                if (c == '"') return ReadString();
                if (c == '{') { SkipNestedContainer('{', '}'); return null; }
                if (c == '[') { SkipNestedContainer('[', ']'); return null; }
                if (c == 't' && i + 4 <= n && json.Substring(i, 4) == "true") { i += 4; return true; }
                if (c == 'f' && i + 5 <= n && json.Substring(i, 5) == "false") { i += 5; return false; }
                if (c == 'n' && i + 4 <= n && json.Substring(i, 4) == "null") { i += 4; return null; }

                int start = i;
                while (i < n && json[i] != ',' && json[i] != '}' && json[i] != ']' && !char.IsWhiteSpace(json[i])) i++;
                string token = json.Substring(start, i - start);
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
                return token;
            }

            SkipWs();
            if (i >= n || json[i] != '[') return result;
            i++;

            while (i < n)
            {
                SkipWs();
                if (i >= n || json[i] == ']') break;
                if (json[i] == ',') { i++; continue; }
                if (json[i] != '{') { i++; continue; }

                i++; // '{'
                var obj = new Dictionary<string, object?>(StringComparer.Ordinal);
                while (i < n)
                {
                    SkipWs();
                    if (i >= n) break;
                    if (json[i] == '}') { i++; break; }
                    if (json[i] == ',') { i++; continue; }
                    if (json[i] != '"') { i++; continue; }

                    string key = ReadString();
                    SkipWs();
                    if (i < n && json[i] == ':') i++;
                    object? val = ReadValue();
                    obj[key] = val;
                }
                result.Add(obj);
            }

            return result;
        }
    }
}

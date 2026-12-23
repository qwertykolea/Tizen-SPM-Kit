using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using decrypt_spm.Core.Common;

namespace decrypt_spm.Core.Services.Detectors
{
    public static class TizenSqliteHelper
    {
        private const string LibName = "libsqlite3.so.0";
        private const int SQLITE_OK = 0;
        private const int SQLITE_ROW = 100;
        private const int SQLITE_OPEN_READONLY = 0x00000001;

        [DllImport(LibName, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(string filename, out IntPtr ppDb, int flags, IntPtr zVfs);

        [DllImport(LibName, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

        [DllImport(LibName, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, string zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

        [DllImport(LibName, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr pStmt);

        [DllImport(LibName, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr pStmt, int iCol);

        [DllImport(LibName, EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_count(IntPtr pStmt);

        [DllImport(LibName, EntryPoint = "sqlite3_column_name", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_name(IntPtr pStmt, int iCol);

        [DllImport(LibName, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr pStmt);

        [DllImport(LibName, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        private static string Utf8StringFromPtr(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return string.Empty;
            byte[] buffer = new byte[len];
            Marshal.Copy(ptr, buffer, 0, len);
            return Encoding.UTF8.GetString(buffer);
        }

        private static bool TryExecuteQuery(IntPtr db, string sql, List<Dictionary<string, string>> results)
        {
            if (sqlite3_prepare_v2(db, sql, -1, out IntPtr stmt, IntPtr.Zero) != SQLITE_OK)
            {
                return false;
            }

            try
            {
                int colCount = sqlite3_column_count(stmt);
                var colNames = new string[colCount];
                for (int i = 0; i < colCount; i++)
                {
                    colNames[i] = Utf8StringFromPtr(sqlite3_column_name(stmt, i));
                    if (string.IsNullOrEmpty(colNames[i]))
                    {
                        colNames[i] = $"col_{i}";
                    }
                }

                while (sqlite3_step(stmt) == SQLITE_ROW)
                {
                    var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < colCount; i++)
                    {
                        IntPtr textPtr = sqlite3_column_text(stmt, i);
                        row[colNames[i]] = Utf8StringFromPtr(textPtr);
                    }
                    results.Add(row);
                }

                return true;
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }

        public static Dictionary<string, (string Version, string Label, string Type, string Size, string InstallTime, bool IsSystem)> GetPackageMetadata(string dbPath = "/opt/dbspace/.pkgmgr_parser.db")
        {
            var map = new Dictionary<string, (string Version, string Label, string Type, string Size, string InstallTime, bool IsSystem)>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(dbPath)) return map;

            var rows = new List<Dictionary<string, string>>();
            IntPtr db = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(dbPath, out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK)
                {
                    return map;
                }

                sqlite3_busy_timeout(db, 1000);

                // Single-pass query preferring en-us / No Locale localized labels, falling back if package_locale column differs across Tizen versions.
                const string localePrioritizedSql =
                    "SELECT p.package, p.package_version, p.package_type, p.package_size, p.installed_time, p.package_system, " +
                    "COALESCE((SELECT l.package_label FROM package_localized_info l " +
                    "WHERE l.package = p.package AND l.package_label IS NOT NULL AND l.package_label != '' " +
                    "ORDER BY CASE LOWER(l.package_locale) WHEN 'en-us' THEN 0 WHEN 'no locale' THEN 1 WHEN 'en_us' THEN 2 ELSE 3 END LIMIT 1), '') AS package_label " +
                    "FROM package_info p;";

                const string fallbackJoinSql =
                    "SELECT p.package, p.package_version, p.package_type, p.package_size, p.installed_time, p.package_system, " +
                    "COALESCE((SELECT l.package_label FROM package_localized_info l " +
                    "WHERE l.package = p.package AND l.package_label IS NOT NULL AND l.package_label != '' LIMIT 1), '') AS package_label " +
                    "FROM package_info p;";

                if (!TryExecuteQuery(db, localePrioritizedSql, rows))
                {
                    rows.Clear();
                    if (!TryExecuteQuery(db, fallbackJoinSql, rows))
                    {
                        rows.Clear();
                        TryExecuteQuery(db, "SELECT package, package_version, package_type, package_size, installed_time, package_system FROM package_info;", rows);
                    }
                }
            }
            catch
            {
                // LibSqlite not present on host or access denied
            }
            finally
            {
                if (db != IntPtr.Zero)
                {
                    try { sqlite3_close(db); } catch { }
                }
            }

            foreach (var row in rows)
            {
                row.TryGetValue("package", out string? pkgId);
                if (string.IsNullOrEmpty(pkgId)) continue;

                row.TryGetValue("package_version", out string? ver);
                row.TryGetValue("package_type", out string? type);
                row.TryGetValue("package_size", out string? size);
                row.TryGetValue("installed_time", out string? installTime);
                row.TryGetValue("package_system", out string? sysStr);
                row.TryGetValue("package_label", out string? label);

                string formattedType = type?.ToLowerInvariant() switch
                {
                    "tpk" => ".NET / Native (TPK)",
                    "wgt" => "Web App (WGT)",
                    "capp" => "Native C++ (CApp)",
                    _ => !string.IsNullOrEmpty(type) ? type! : "Application"
                };

                string formattedSize = string.Empty;
                if (long.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sizeBytes) && sizeBytes > 0)
                {
                    formattedSize = Formatting.FormatBytes(sizeBytes);
                }

                string formattedDate = installTime ?? string.Empty;
                if (long.TryParse(installTime, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixSec) && unixSec > 1000000000)
                {
                    var dt = DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime();
                    formattedDate = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                }

                bool isSystem = string.Equals(sysStr, "true", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(sysStr, "1", StringComparison.Ordinal);

                map[pkgId!] = (ver ?? string.Empty, label ?? string.Empty, formattedType, formattedSize, formattedDate, isSystem);
            }

            return map;
        }
    }
}

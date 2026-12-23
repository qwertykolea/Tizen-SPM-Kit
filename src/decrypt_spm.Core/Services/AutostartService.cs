using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace decrypt_spm.Core.Services
{
    /// <summary>
    /// Manages the user-configurable boot autostart preference persisted in autostart.json.
    /// </summary>
    public sealed class AutostartService
    {
        public const string UiApplicationId = "tizenspmkt.SpmServiceUi";
        public const string LaunchSourceExtraKey = "spm_launch_source";
        public const string UiLaunchSourceValue = "ui";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Regex EnabledJsonRegex = new Regex(@"""enabled""\s*:\s*(true|false)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly string _settingsPath;
        private readonly object _lock = new object();
        private bool _enabled = true;

        public bool IsEnabled
        {
            get { lock (_lock) return _enabled; }
        }

        /// <summary>
        /// Decides whether a service AppControl launch should keep the background service running.
        /// When autostart is disabled, cold boot/system launches are rejected unless initiated by the TV UI.
        /// </summary>
        public static bool ShouldAllowLaunch(
            bool autostartEnabled,
            bool runtimeAlreadyStarted,
            string? operation,
            string? uri,
            string? callerAppId,
            string? launchSource)
        {
            if (runtimeAlreadyStarted) return true;
            if (autostartEnabled) return true;

            if (!string.IsNullOrEmpty(operation) &&
                operation!.IndexOf("launch_on_event", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(uri) &&
                uri!.IndexOf("firstscreen_done", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            return string.Equals(callerAppId?.Trim(), UiApplicationId, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(launchSource?.Trim(), UiLaunchSourceValue, StringComparison.OrdinalIgnoreCase);
        }

        public AutostartService(string dataDir)
        {
            try { Directory.CreateDirectory(dataDir); } catch { }
            _settingsPath = Path.Combine(dataDir, "autostart.json");
            Load();
        }

        public void SetEnabled(bool enabled)
        {
            lock (_lock)
            {
                bool unchanged = _enabled == enabled && File.Exists(_settingsPath);
                _enabled = enabled;
                if (unchanged) return;

                try
                {
                    string? dir = Path.GetDirectoryName(_settingsPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string payload = $"{{\"enabled\":{(enabled ? "true" : "false")}}}";
                    string tempPath = _settingsPath + ".tmp";
                    File.WriteAllText(tempPath, payload, Utf8NoBom);
                    if (File.Exists(_settingsPath))
                    {
                        try { File.Replace(tempPath, _settingsPath, null); }
                        catch
                        {
                            File.Copy(tempPath, _settingsPath, overwrite: true);
                            try { File.Delete(tempPath); } catch { }
                        }
                    }
                    else
                    {
                        File.Move(tempPath, _settingsPath);
                    }
                }
                catch { }
            }
        }

        private void Load()
        {
            lock (_lock)
            {
                try
                {
                    if (!File.Exists(_settingsPath))
                    {
                        _enabled = true;
                        return;
                    }
                    string raw = File.ReadAllText(_settingsPath, Utf8NoBom);
                    var m = EnabledJsonRegex.Match(raw);
                    _enabled = m.Success ? m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : true;
                }
                catch
                {
                    _enabled = true;
                }
            }
        }
    }
}

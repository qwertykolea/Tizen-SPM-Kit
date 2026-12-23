using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace decrypt_spm.Core.Services
{
    /// <summary>
    /// Persistent rolling log file that survives crashes, OOM kills, and restarts.
    /// Batches disk writes every 2000 ms to protect TV eMMC flash wear, while flushing
    /// immediately on unhandled exceptions or clean shutdown.
    /// </summary>
    public sealed class LogFile : IDisposable
    {
        public const long MaxBytes = 1L << 20; // 1 MB
        private const int FlushMs = 2000;
        public const string StopLine = "Tizen SPM Kit stopped cleanly";
        public const string CrashMarker = "[FATAL UNHANDLED EXCEPTION]";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly Regex TimestampLineRegex = new Regex(
            @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\s",
            RegexOptions.Compiled);

        private readonly string _current;
        private readonly string _currentOld;
        private readonly string _previous;
        private readonly string _previousOld;
        private readonly StringBuilder _pending = new StringBuilder();
        private readonly object _writeLock = new object();
        private Timer? _timer;
        private volatile bool _broken;
        private volatile bool _disposed;
        private volatile bool _recoveryDismissed;

        /// <summary>
        /// How the previous run ended:
        /// null (first run / no previous log), "stopped", "crashed", or "killed" (OOM / power loss).
        /// </summary>
        public string? PreviousRun { get; private set; }

        /// <summary>Timestamp of the last log line from the previous run, if available.</summary>
        public string? PreviousLast { get; private set; }

        /// <summary>True once the user has dismissed the recovery banner for this session.</summary>
        public bool RecoveryDismissed => _recoveryDismissed;

        /// <summary>Marks the recovery banner as dismissed for the remainder of this run.</summary>
        public void DismissRecovery() => _recoveryDismissed = true;

        public LogFile(string dataDir)
        {
            string dir = Path.Combine(dataDir, "log");
            _current = Path.Combine(dir, "current.log");
            _currentOld = Path.Combine(dir, "current.1.log");
            _previous = Path.Combine(dir, "previous.log");
            _previousOld = Path.Combine(dir, "previous.1.log");

            try
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(_current) || File.Exists(_currentOld))
                {
                    Replace(_current, _previous);
                    Replace(_currentOld, _previousOld);
                }
                InspectPreviousRun();
            }
            catch
            {
                _broken = true;
            }

            if (!_broken)
            {
                _timer = new Timer(_ => Flush(), null, FlushMs, FlushMs);
            }
        }

        private static void Replace(string from, string to)
        {
            if (File.Exists(to)) File.Delete(to);
            if (File.Exists(from)) File.Move(from, to);
        }

        private void InspectPreviousRun()
        {
            string? path = File.Exists(_previous) ? _previous : (File.Exists(_previousOld) ? _previousOld : null);
            if (path == null) return;

            string tail = ReadTail(path, 16384);
            var lines = tail.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;

            string last = lines[lines.Length - 1].TrimEnd('\r');
            for (int i = lines.Length - 1; i >= 0 && PreviousLast == null; i--)
            {
                string trimmed = lines[i].TrimEnd('\r').TrimStart('\uFEFF');
                if (TimestampLineRegex.IsMatch(trimmed))
                {
                    PreviousLast = trimmed.Substring(0, 19);
                }
            }

            if (last.Contains(StopLine))
                PreviousRun = "stopped";
            else if (tail.Contains(CrashMarker))
                PreviousRun = "crashed";
            else
                PreviousRun = "killed";
        }

        private static string ReadTail(string path, int bytes)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long len = f.Length;
                long from = Math.Max(0, len - bytes);
                f.Seek(from, SeekOrigin.Begin);
                var buf = new byte[len - from];
                int n = 0;
                int r;
                while (n < buf.Length && (r = f.Read(buf, n, buf.Length - n)) > 0)
                {
                    n += r;
                }
                string text = Utf8NoBom.GetString(buf, 0, n);
                if (from > 0)
                {
                    int firstNl = text.IndexOf('\n');
                    if (firstNl >= 0 && firstNl + 1 < text.Length)
                    {
                        text = text.Substring(firstNl + 1);
                    }
                }
                return text.TrimStart('\uFEFF');
            }
        }

        public string ReadCurrentLog(int maxBytes = (int)MaxBytes)
        {
            Flush();
            lock (_writeLock)
            {
                try { return ReadTail(_current, maxBytes); }
                catch { return string.Empty; }
            }
        }

        public void Add(string line)
        {
            if (_broken || _disposed) return;

            string stamped = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {line}";
            lock (_pending)
            {
                if (_pending.Length > MaxBytes) return;
                _pending.AppendLine(stamped);
            }
        }

        public void Flush()
        {
            if (_broken) return;

            // Acquire _writeLock before draining _pending so concurrent timer and shutdown flushes
            // always hit disk strictly in chronological order.
            lock (_writeLock)
            {
                if (_broken) return;

                string chunk;
                lock (_pending)
                {
                    if (_pending.Length == 0) return;
                    chunk = _pending.ToString();
                    _pending.Clear();
                }

                try
                {
                    if (File.Exists(_current) && new FileInfo(_current).Length >= MaxBytes)
                    {
                        Replace(_current, _currentOld);
                    }
                    File.AppendAllText(_current, chunk, Utf8NoBom);
                }
                catch
                {
                    _broken = true;
                }
            }
        }

        public string ReadPreviousLog(int maxBytes = 65536)
        {
            string? path = File.Exists(_previous) ? _previous : (File.Exists(_previousOld) ? _previousOld : null);
            if (path == null) return string.Empty;

            try
            {
                return ReadTail(path, maxBytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        public void MarkCleanStop()
        {
            Add(StopLine);
            Flush();
        }

        public void MarkCrash(Exception? ex)
        {
            Add($"{CrashMarker} {ex}");
            Flush();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _timer?.Dispose();
                _timer = null;
            }
            catch { }
            Flush();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Toolbox.Extension.LogInspector.Core;

/// <summary>
/// Incremental live-tail log file reader using <c>FileShare.ReadWrite | FileShare.Delete</c>
/// so active writers are never blocked. Combines <see cref="FileSystemWatcher"/> with a safe
/// periodic polling timer (handling NTFS metadata-flush delays) and automatic truncation/rotation
/// detection. Fully thread-safe and cleanly <see cref="IDisposable"/>.
/// </summary>
public sealed class LiveFileTailer : IDisposable
{
    private readonly string _filePath;
    private readonly LogParserService _parser;
    private readonly TimeSpan _pollInterval;
    private readonly object _sync = new();

    private FileSystemWatcher? _watcher;
    private Timer? _pollTimer;
    private long _offset;
    private int _nextLineNumber = 1;
    private bool _isRunning;
    private bool _disposed;

    public LiveFileTailer(
        string filePath,
        LogParserService? parser = null,
        TimeSpan? pollInterval = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path is required.", nameof(filePath));
        }

        _filePath = Path.GetFullPath(filePath);
        _parser = parser ?? new LogParserService();
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(750);
    }

    public string FilePath => _filePath;

    public long CurrentOffset
    {
        get
        {
            lock (_sync)
            {
                return _offset;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _isRunning && !_disposed;
            }
        }
    }

    /// <summary>Fired when newly appended log entries are parsed from the tailed file.</summary>
    public event Action<IReadOnlyList<LogEntry>>? EntriesAppended;

    /// <summary>Fired when the tailed file shrinks (log rotation/truncation) and is re-read from offset 0.</summary>
    public event Action<IReadOnlyList<LogEntry>>? FileReset;

    /// <summary>Fired when a non-fatal read or watcher error occurs.</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>
    /// Reads the entire file from byte offset 0 and advances the internal offset to EOF.
    /// Useful for initial load before calling <see cref="Start"/> or deterministic testing.
    /// </summary>
    public IReadOnlyList<LogEntry> ReadInitial()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _offset = 0;
            _nextLineNumber = 1;
            return ReadDeltaLocked(out _);
        }
    }

    /// <summary>
    /// Initializes the offset to the current EOF without emitting existing lines,
    /// using the specified next line number for future appended lines.
    /// </summary>
    public void SeekToEnd(int nextLineNumber)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _nextLineNumber = Math.Max(1, nextLineNumber);
            try
            {
                if (File.Exists(_filePath))
                {
                    using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    _offset = fs.Length;
                }
            }
            catch
            {
                _offset = 0;
            }
        }
    }

    /// <summary>
    /// Synchronously checks for newly appended bytes (or file truncation) and returns parsed entries.
    /// Also triggers <see cref="EntriesAppended"/> or <see cref="FileReset"/> when changes are found.
    /// </summary>
    public IReadOnlyList<LogEntry> PollNow()
    {
        IReadOnlyList<LogEntry> entries;
        bool wasReset;
        string? error = null;

        lock (_sync)
        {
            if (_disposed)
            {
                return Array.Empty<LogEntry>();
            }

            try
            {
                entries = ReadDeltaLocked(out wasReset);
            }
            catch (Exception ex)
            {
                entries = Array.Empty<LogEntry>();
                wasReset = false;
                error = ex.Message;
            }
        }

        if (error is not null)
        {
            ErrorOccurred?.Invoke(error);
            return Array.Empty<LogEntry>();
        }

        if (wasReset)
        {
            FileReset?.Invoke(entries);
        }
        else if (entries.Count > 0)
        {
            EntriesAppended?.Invoke(entries);
        }

        return entries;
    }

    /// <summary>Starts watching and polling the target file for live appends.</summary>
    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning)
            {
                return;
            }

            _isRunning = true;

            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                string fileName = Path.GetFileName(_filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    var fsw = new FileSystemWatcher(dir, fileName)
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                        IncludeSubdirectories = false
                    };
                    fsw.Changed += OnWatcherEvent;
                    fsw.Created += OnWatcherEvent;
                    fsw.Renamed += OnWatcherRenamed;
                    fsw.EnableRaisingEvents = true;
                    _watcher = fsw;
                }
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke($"File watcher fallback to polling: {ex.Message}");
            }

            _pollTimer = new Timer(_ => PollNow(), null, _pollInterval, _pollInterval);
        }
    }

    /// <summary>Stops watching and polling without disposing the instance permanently.</summary>
    public void Stop()
    {
        FileSystemWatcher? watcherToDispose;
        Timer? timerToDispose;

        lock (_sync)
        {
            _isRunning = false;
            watcherToDispose = _watcher;
            _watcher = null;
            timerToDispose = _pollTimer;
            _pollTimer = null;
        }

        DisposeResources(watcherToDispose, timerToDispose);
    }

    public void Dispose()
    {
        FileSystemWatcher? watcherToDispose;
        Timer? timerToDispose;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isRunning = false;
            watcherToDispose = _watcher;
            _watcher = null;
            timerToDispose = _pollTimer;
            _pollTimer = null;
        }

        DisposeResources(watcherToDispose, timerToDispose);
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (IsRunning)
        {
            PollNow();
        }
    }

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsRunning)
        {
            PollNow();
        }
    }

    private IReadOnlyList<LogEntry> ReadDeltaLocked(out bool wasReset)
    {
        wasReset = false;
        if (!File.Exists(_filePath))
        {
            return Array.Empty<LogEntry>();
        }

        using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = fs.Length;

        if (length < _offset)
        {
            // File was truncated or rotated
            _offset = 0;
            _nextLineNumber = 1;
            wasReset = true;
        }

        if (length == _offset)
        {
            return Array.Empty<LogEntry>();
        }

        fs.Seek(_offset, SeekOrigin.Begin);
        long bytesToRead = length - _offset;

        // Guard against single-poll massive bursts (> 8 MB) by chunking cleanly
        int readLen = (int)Math.Min(bytesToRead, 8 * 1024 * 1024);
        byte[] buffer = new byte[readLen];
        int totalRead = 0;
        while (totalRead < readLen)
        {
            int n = fs.Read(buffer, totalRead, readLen - totalRead);
            if (n <= 0)
            {
                break;
            }
            totalRead += n;
        }

        if (totalRead == 0)
        {
            return Array.Empty<LogEntry>();
        }

        // Strip UTF-8 BOM on offset 0 if present
        int startIndex = 0;
        if (_offset == 0 && totalRead >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
        {
            startIndex = 3;
        }

        _offset += totalRead;
        string chunk = Encoding.UTF8.GetString(buffer, startIndex, totalRead - startIndex);

        // Count physical raw lines so line numbers remain accurate across polls
        string normalized = chunk.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');

        // Exclude trailing empty split produced by a final newline
        int lineCount = rawLines.Length;
        if (lineCount > 0 && rawLines[lineCount - 1].Length == 0)
        {
            lineCount--;
        }

        if (lineCount <= 0)
        {
            return Array.Empty<LogEntry>();
        }

        var slice = new string[lineCount];
        Array.Copy(rawLines, 0, slice, 0, lineCount);

        List<LogEntry> parsed = _parser.ParseLines(slice, _nextLineNumber);
        _nextLineNumber += lineCount;
        return parsed;
    }

    private static void DisposeResources(FileSystemWatcher? watcher, Timer? timer)
    {
        if (watcher is not null)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch
            {
                // Ignore watcher disposal errors.
            }
        }

        if (timer is not null)
        {
            try
            {
                timer.Dispose();
            }
            catch
            {
                // Ignore timer disposal errors.
            }
        }
    }
}

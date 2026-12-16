using Toolbox.Contracts;

namespace Toolbox.App.Services;

public enum LogLevel
{
    Info,
    Warning,
    Error
}

public sealed record LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Source,
    string Message,
    string? ExceptionDetails = null)
{
    public string FormattedLine =>
        ExceptionDetails is null
            ? $"[{Timestamp:HH:mm:ss}] [{Level,-7}] [{Source}] {Message}"
            : $"[{Timestamp:HH:mm:ss}] [{Level,-7}] [{Source}] {Message}{Environment.NewLine}{ExceptionDetails}";
}

public sealed class ExtensionLogger : IExtensionLogger
{
    private readonly object _sync = new();
    private readonly List<LogEntry> _entries = new();
    private const int MaxEntries = 2000;

    public event Action<LogEntry>? EntryLogged;

    public IReadOnlyList<LogEntry> GetEntries()
    {
        lock (_sync)
        {
            return _entries.ToList();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    public void Info(string source, string message) => Write(LogLevel.Info, source, message, null);

    public void Warning(string source, string message) => Write(LogLevel.Warning, source, message, null);

    public void Error(string source, string message, Exception? ex = null) =>
        Write(LogLevel.Error, source, message, ex?.ToString());

    private void Write(LogLevel level, string source, string message, string? exceptionDetails)
    {
        var entry = new LogEntry(
            DateTimeOffset.Now,
            level,
            string.IsNullOrWhiteSpace(source) ? "Host" : source,
            message,
            exceptionDetails);

        lock (_sync)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }
        }

        try
        {
            EntryLogged?.Invoke(entry);
        }
        catch
        {
            // Never let a log subscriber crash the caller.
        }
    }
}

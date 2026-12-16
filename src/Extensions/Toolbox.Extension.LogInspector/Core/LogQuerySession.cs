namespace Toolbox.Extension.LogInspector.Core;

/// <summary>
/// Owns a tab's entries. Filter and histogram changes can reuse the overall statistics
/// until a load, live append, or pin change modifies the underlying data.
/// </summary>
public sealed class LogQuerySession
{
    private readonly LogQueryEngine _engine = new();
    private readonly List<LogEntry> _entries = new();
    private LogSummaryStats? _overall;

    public int Count => _entries.Count;
    public int NextLineNumber => Count == 0 ? 1 : _entries[^1].LineNumber + 1;

    public void Replace(IEnumerable<LogEntry> entries)
    {
        _entries.Clear();
        Append(entries);
    }

    public void Append(IEnumerable<LogEntry> entries)
    {
        _overall = null;
        _entries.AddRange(entries);
    }

    public void TogglePin(LogEntry entry)
    {
        entry.IsPinned = !entry.IsPinned;
        _overall = null;
    }

    public LogQueryResult Execute(LogFilterOptions filter, int histogramBucketCount = 24)
    {
        _overall ??= _engine.ComputeStats(_entries);
        return _engine.Execute(_entries, filter, histogramBucketCount, _overall);
    }
}

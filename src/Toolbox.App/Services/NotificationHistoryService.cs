using Toolbox.Contracts;

namespace Toolbox.App.Services;

public sealed record NotificationRecord(
    DateTimeOffset Timestamp,
    string Title,
    string Message,
    NotificationLevel Level,
    string Source);

public sealed class NotificationHistoryService
{
    private const int MaxEntries = 500;
    private readonly object _sync = new();
    private readonly List<NotificationRecord> _records = new();

    public event Action<NotificationRecord>? NotificationRecorded;
    public event Action? Cleared;

    public void Record(string title, string message, NotificationLevel level, string source = "Workbench")
    {
        var record = new NotificationRecord(
            DateTimeOffset.Now,
            title ?? string.Empty,
            message ?? string.Empty,
            level,
            string.IsNullOrWhiteSpace(source) ? "Workbench" : source);

        lock (_sync)
        {
            _records.Add(record);
            if (_records.Count > MaxEntries)
            {
                _records.RemoveAt(0);
            }
        }

        NotificationRecorded?.Invoke(record);
    }

    public IReadOnlyList<NotificationRecord> GetRecords()
    {
        lock (_sync)
        {
            return _records.ToList();
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _records.Count;
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _records.Clear();
        }

        Cleared?.Invoke();
    }
}

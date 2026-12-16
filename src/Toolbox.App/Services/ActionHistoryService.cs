namespace Toolbox.App.Services;

public enum ActionExecutionStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2
}

public sealed record ActionHistoryEntry(
    Guid EntryId,
    DateTimeOffset Timestamp,
    string CommandId,
    string Title,
    string Category,
    string? ArgumentPreview,
    object? RawArgument,
    ActionExecutionStatus Status,
    double ElapsedMs,
    string? ErrorMessage = null);

/// <summary>
/// Thread-safe 500-entry ring buffer tracking every command execution across
/// Command Palette, UI triggers, and Action Console with timing and re-run support.
/// </summary>
public sealed class ActionHistoryService
{
    public const int MaxEntries = 500;

    private readonly object _sync = new();
    private readonly List<ActionHistoryEntry> _entries = new();

    public event Action<ActionHistoryEntry>? EntryRecorded;
    public event Action? HistoryCleared;

    public int Count
    {
        get { lock (_sync) { return _entries.Count; } }
    }

    public IReadOnlyList<ActionHistoryEntry> GetEntries()
    {
        lock (_sync)
        {
            return _entries.ToList();
        }
    }

    public ActionHistoryEntry RecordStart(string commandId, string title, string category, object? argument)
    {
        var entry = new ActionHistoryEntry(
            Guid.NewGuid(),
            DateTimeOffset.Now,
            commandId,
            title,
            category,
            FormatArgumentPreview(argument),
            argument,
            ActionExecutionStatus.Pending,
            0);

        lock (_sync)
        {
            _entries.Add(entry);
            while (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }
        }

        EntryRecorded?.Invoke(entry);
        return entry;
    }

    public ActionHistoryEntry RecordCompletion(Guid entryId, ActionExecutionStatus status, double elapsedMs, string? errorMessage = null)
    {
        ActionHistoryEntry updated;
        lock (_sync)
        {
            var idx = _entries.FindIndex(e => e.EntryId == entryId);
            if (idx >= 0)
            {
                updated = _entries[idx] with
                {
                    Status = status,
                    ElapsedMs = Math.Round(elapsedMs, 2),
                    ErrorMessage = errorMessage
                };
                _entries[idx] = updated;
            }
            else
            {
                updated = new ActionHistoryEntry(
                    entryId,
                    DateTimeOffset.Now,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    null,
                    null,
                    status,
                    Math.Round(elapsedMs, 2),
                    errorMessage);
            }
        }

        EntryRecorded?.Invoke(updated);
        return updated;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }

        HistoryCleared?.Invoke();
    }

    public static string? FormatArgumentPreview(object? argument)
    {
        if (argument is null)
        {
            return null;
        }

        var text = argument switch
        {
            string s => s,
            IEnumerable<string> list => "[" + string.Join(", ", list.Take(5)) + "]",
            _ => argument.ToString() ?? argument.GetType().Name
        };

        text = text.Replace("\r", "").Replace("\n", " ");
        return text.Length > 120 ? text[..117] + "..." : text;
    }
}

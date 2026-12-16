using Toolbox.Contracts;

namespace Toolbox.App.Services;

public sealed class CommandRegistry : ICommandRegistry
{
    private const int MaxRecentCommands = 15;
    private readonly object _sync = new();
    private readonly Dictionary<string, RegisteredCommand> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recentCommandIds = new();
    private readonly IExtensionLogger? _logger;
    private readonly ActionHistoryService? _actionHistory;

    public CommandRegistry(IExtensionLogger? logger = null, ActionHistoryService? actionHistory = null)
    {
        _logger = logger;
        _actionHistory = actionHistory;
    }

    public event Action? CommandsChanged;

    public IReadOnlyList<string> RecentCommandIds
    {
        get
        {
            lock (_sync)
            {
                return _recentCommandIds.ToList();
            }
        }
    }

    public void RegisterCommand(CommandContribution command, Func<object?, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Id);
        ArgumentNullException.ThrowIfNull(handler);

        lock (_sync)
        {
            _commands[command.Id] = new RegisteredCommand(command, handler);
        }

        _logger?.Info("Commands", $"Registered command '{command.Id}' ({command.Category}: {command.Title}).");
        CommandsChanged?.Invoke();
    }

    public bool UnregisterCommand(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return false;
        }

        bool removed;
        lock (_sync)
        {
            removed = _commands.Remove(commandId);
            _recentCommandIds.RemoveAll(id => string.Equals(id, commandId, StringComparison.OrdinalIgnoreCase));
        }

        if (removed)
        {
            CommandsChanged?.Invoke();
        }

        return removed;
    }

    public int UnregisterByExtension(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            return 0;
        }

        var removed = 0;
        lock (_sync)
        {
            var keys = _commands
                .Where(kvp => string.Equals(kvp.Value.Contribution.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase))
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in keys)
            {
                _commands.Remove(key);
                _recentCommandIds.RemoveAll(id => string.Equals(id, key, StringComparison.OrdinalIgnoreCase));
                removed++;
            }
        }

        if (removed > 0)
        {
            _logger?.Info("Commands", $"Unregistered {removed} command(s) for extension '{extensionId}'.");
            CommandsChanged?.Invoke();
        }

        return removed;
    }

    public async Task ExecuteCommandAsync(string commandId, object? argument = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);

        RegisteredCommand? entry;
        lock (_sync)
        {
            _commands.TryGetValue(commandId, out entry);
        }

        if (entry is null)
        {
            _logger?.Warning("Commands", $"Command '{commandId}' is not registered.");
            return;
        }

        RecordRecentCommand(entry.Contribution.Id);
        var historyEntry = _actionHistory?.RecordStart(
            entry.Contribution.Id,
            entry.Contribution.Title,
            entry.Contribution.Category,
            argument);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            await entry.Handler(argument);
            sw.Stop();
            if (historyEntry is not null)
            {
                _actionHistory?.RecordCompletion(historyEntry.EntryId, ActionExecutionStatus.Succeeded, sw.Elapsed.TotalMilliseconds);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            if (historyEntry is not null)
            {
                _actionHistory?.RecordCompletion(historyEntry.EntryId, ActionExecutionStatus.Failed, sw.Elapsed.TotalMilliseconds, ex.Message);
            }
            _logger?.Error("Commands", $"Command '{commandId}' failed.", ex);
            throw;
        }
    }

    public IReadOnlyList<CommandContribution> GetCommands()
    {
        lock (_sync)
        {
            return _commands.Values
                .Select(c => c.Contribution)
                .OrderBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public bool HasCommand(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return false;
        }

        lock (_sync)
        {
            return _commands.ContainsKey(commandId);
        }
    }

    /// <summary>
    /// Fuzzy-matches commands against a user query (VS Code Command Palette style).
    /// When query is empty, returns all commands sorted by Category then Title.
    /// </summary>
    public IReadOnlyList<CommandContribution> Search(string? query) => Search(query, null);

    private IReadOnlyList<CommandContribution> Search(string? query, Dictionary<string, int>? recentRank)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return GetCommands();
        }

        // Only the matches need sorting. Score this snapshot outside the registry lock.
        CommandContribution[] all;
        lock (_sync)
        {
            all = _commands.Values.Select(entry => entry.Contribution).ToArray();
        }

        var trimmed = query.Trim();
        var scored = new List<(CommandContribution Cmd, int Score)>();

        foreach (var cmd in all)
        {
            var display = string.IsNullOrWhiteSpace(cmd.Category)
                ? cmd.Title
                : $"{cmd.Category}: {cmd.Title}";

            var score = ComputeFuzzyScore(display, trimmed);
            var idScore = ComputeFuzzyScore(cmd.Id, trimmed);
            var best = Math.Max(score, idScore);

            if (best > 0)
            {
                scored.Add((cmd, best));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => recentRank?.GetValueOrDefault(x.Cmd.Id, int.MaxValue) ?? int.MaxValue)
            .ThenBy(x => x.Cmd.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Cmd.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Cmd)
            .ToList();
    }

    /// <summary>
    /// Returns commands prioritized with recently executed commands at the top when query is empty,
    /// or fuzzy-scored with recent commands first among equally strong matches.
    /// </summary>
    public IReadOnlyList<(CommandContribution Command, bool IsRecent)> SearchWithRecents(string? query)
    {
        var recents = RecentCommandIds;
        var recentRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < recents.Count; i++)
        {
            recentRank[recents[i]] = i;
        }

        var matched = Search(query, recentRank);
        if (string.IsNullOrWhiteSpace(query))
        {
            var recentList = new List<(CommandContribution, bool)>();
            var restList = new List<(CommandContribution, bool)>();

            var byId = matched.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var recentId in recents)
            {
                if (byId.TryGetValue(recentId, out var cmd))
                {
                    recentList.Add((cmd, true));
                }
            }

            foreach (var cmd in matched)
            {
                if (!recentRank.ContainsKey(cmd.Id))
                {
                    restList.Add((cmd, false));
                }
            }

            recentList.AddRange(restList);
            return recentList;
        }

        return matched
            .Select(c => (c, recentRank.ContainsKey(c.Id)))
            .ToList();
    }

    public static int ComputeFuzzyScore(string target, string query)
    {
        if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(query))
        {
            return 0;
        }

        var idx = target.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var bonus = idx == 0 ? 200 : (target[idx - 1] is ' ' or ':' or '.' or '-' ? 150 : 100);
            return bonus + Math.Max(0, 50 - idx);
        }

        var qi = 0;
        var score = 0;
        var consecutive = 0;
        for (var ti = 0; ti < target.Length && qi < query.Length; ti++)
        {
            if (char.ToUpperInvariant(target[ti]) == char.ToUpperInvariant(query[qi]))
            {
                consecutive++;
                var boundaryBonus = (ti == 0 || target[ti - 1] is ' ' or ':' or '.' or '-' or '_') ? 15 : 0;
                score += 10 + (consecutive * 4) + boundaryBonus;
                qi++;
            }
            else
            {
                consecutive = 0;
            }
        }

        return qi == query.Length ? score : 0;
    }

    private void RecordRecentCommand(string commandId)
    {
        lock (_sync)
        {
            _recentCommandIds.RemoveAll(id => string.Equals(id, commandId, StringComparison.OrdinalIgnoreCase));
            _recentCommandIds.Insert(0, commandId);
            if (_recentCommandIds.Count > MaxRecentCommands)
            {
                _recentCommandIds.RemoveAt(_recentCommandIds.Count - 1);
            }
        }
    }

    private sealed record RegisteredCommand(CommandContribution Contribution, Func<object?, Task> Handler);
}

/// <summary>
/// Wraps the host <see cref="ICommandRegistry"/> to tag and track commands contributed by a single extension.
/// </summary>
internal sealed class ScopedCommandRegistry : ICommandRegistry
{
    private readonly ICommandRegistry _inner;
    private readonly string _extensionId;
    private readonly List<string> _contributedIds = new();

    public ScopedCommandRegistry(ICommandRegistry inner, string extensionId)
    {
        _inner = inner;
        _extensionId = extensionId;
    }

    public IReadOnlyList<string> ContributedCommandIds => _contributedIds;

    public void RegisterCommand(CommandContribution command, Func<object?, Task> handler)
    {
        command.ExtensionId ??= _extensionId;
        _inner.RegisterCommand(command, handler);
        if (!string.IsNullOrWhiteSpace(command.Id) &&
            !_contributedIds.Contains(command.Id, StringComparer.OrdinalIgnoreCase))
        {
            _contributedIds.Add(command.Id);
        }
    }

    public Task ExecuteCommandAsync(string commandId, object? argument = null) =>
        _inner.ExecuteCommandAsync(commandId, argument);

    public IReadOnlyList<CommandContribution> GetCommands() => _inner.GetCommands();

    public bool HasCommand(string commandId) => _inner.HasCommand(commandId);
}

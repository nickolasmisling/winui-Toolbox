using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Toolbox.Extension.SqliteStudio.Core;

/// <summary>
/// Persists recent SQLite databases and recent SQL query history using host-supplied
/// settings delegates so the core layer stays 100% free of Toolbox.Contracts or WinUI references.
/// </summary>
public sealed class SqliteStateStore
{
    private const string SettingRecentDatabases = "recentDatabasesJson";
    private const string SettingQueryHistory = "queryHistoryJson";
    private const int MaxRecentDatabases = 10;
    private const int MaxHistoryEntries = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly Func<string, string?> _loadSetting;
    private readonly Action<string, string> _saveSetting;

    private readonly List<string> _recentDatabases = new();
    private readonly List<SqliteHistoryEntry> _queryHistory = new();

    public SqliteStateStore(Func<string, string?> loadSetting, Action<string, string> saveSetting)
    {
        _loadSetting = loadSetting ?? throw new ArgumentNullException(nameof(loadSetting));
        _saveSetting = saveSetting ?? throw new ArgumentNullException(nameof(saveSetting));
        Load();
    }

    public event Action? StateChanged;

    public IReadOnlyList<string> RecentDatabases => _recentDatabases;

    public IReadOnlyList<SqliteHistoryEntry> QueryHistory => _queryHistory;

    public void RecordDatabaseOpened(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            return;
        }

        string fullPath = Path.GetFullPath(dbPath);
        _recentDatabases.RemoveAll(p => string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
        _recentDatabases.Insert(0, fullPath);

        if (_recentDatabases.Count > MaxRecentDatabases)
        {
            _recentDatabases.RemoveRange(MaxRecentDatabases, _recentDatabases.Count - MaxRecentDatabases);
        }

        PersistRecentDatabases();
        StateChanged?.Invoke();
    }

    public void RemoveRecentDatabase(string dbPath)
    {
        int removed = _recentDatabases.RemoveAll(p => string.Equals(p, dbPath, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            PersistRecentDatabases();
            StateChanged?.Invoke();
        }
    }

    public void RecordQueryExecution(string databaseName, SqlQueryResult result)
    {
        if (result is null || string.IsNullOrWhiteSpace(result.ExecutedSql))
        {
            return;
        }

        string normalizedSql = result.ExecutedSql.Trim();
        _queryHistory.RemoveAll(h => string.Equals(h.Sql.Trim(), normalizedSql, StringComparison.Ordinal));
        _queryHistory.Insert(0, new SqliteHistoryEntry
        {
            Sql = normalizedSql,
            DatabaseName = databaseName,
            ExecutedAtUtc = DateTime.UtcNow,
            RowCount = result.IsSelectResult ? result.Rows.Count : result.RowsAffected,
            ElapsedMs = result.ElapsedMs,
            Succeeded = result.IsSuccess
        });

        if (_queryHistory.Count > MaxHistoryEntries)
        {
            _queryHistory.RemoveRange(MaxHistoryEntries, _queryHistory.Count - MaxHistoryEntries);
        }

        PersistQueryHistory();
        StateChanged?.Invoke();
    }

    public void ClearQueryHistory()
    {
        if (_queryHistory.Count == 0)
        {
            return;
        }

        _queryHistory.Clear();
        PersistQueryHistory();
        StateChanged?.Invoke();
    }

    private void Load()
    {
        try
        {
            string? recentJson = _loadSetting(SettingRecentDatabases);
            if (!string.IsNullOrWhiteSpace(recentJson))
            {
                List<string>? parsed = JsonSerializer.Deserialize<List<string>>(recentJson, JsonOptions);
                if (parsed is not null)
                {
                    _recentDatabases.Clear();
                    foreach (string p in parsed.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRecentDatabases))
                    {
                        _recentDatabases.Add(p);
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed persisted settings.
        }

        try
        {
            string? historyJson = _loadSetting(SettingQueryHistory);
            if (!string.IsNullOrWhiteSpace(historyJson))
            {
                List<SqliteHistoryEntry>? parsed = JsonSerializer.Deserialize<List<SqliteHistoryEntry>>(historyJson, JsonOptions);
                if (parsed is not null)
                {
                    _queryHistory.Clear();
                    _queryHistory.AddRange(parsed.Where(h => !string.IsNullOrWhiteSpace(h.Sql)).Take(MaxHistoryEntries));
                }
            }
        }
        catch
        {
            // Ignore malformed persisted settings.
        }
    }

    private void PersistRecentDatabases()
    {
        try
        {
            _saveSetting(SettingRecentDatabases, JsonSerializer.Serialize(_recentDatabases, JsonOptions));
        }
        catch
        {
            // Ignore persistence failures.
        }
    }

    private void PersistQueryHistory()
    {
        try
        {
            _saveSetting(SettingQueryHistory, JsonSerializer.Serialize(_queryHistory, JsonOptions));
        }
        catch
        {
            // Ignore persistence failures.
        }
    }
}

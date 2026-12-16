using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.SqliteStudio.Core;

public enum SqlExportFormat
{
    Json = 0,
    Csv = 1,
    Markdown = 2
}

public sealed class SqliteDatabaseInfo
{
    public string FilePath { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public long FileSizeBytes { get; set; }

    public string SqliteVersion { get; set; } = string.Empty;

    public IReadOnlyList<SqliteTableInfo> Tables { get; set; } = Array.Empty<SqliteTableInfo>();

    public IReadOnlyList<SqliteTableInfo> Views { get; set; } = Array.Empty<SqliteTableInfo>();

    public IReadOnlyList<SqliteIndexInfo> Indexes { get; set; } = Array.Empty<SqliteIndexInfo>();

    public IReadOnlyList<SqliteTriggerInfo> Triggers { get; set; } = Array.Empty<SqliteTriggerInfo>();

    public int TotalObjectCount => Tables.Count + Views.Count + Indexes.Count + Triggers.Count;
}

public sealed class SqliteTableInfo
{
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// SQLite object type: <c>"table"</c> or <c>"view"</c>.
    /// </summary>
    public string Type { get; set; } = "table";

    /// <summary>
    /// Row count returned by <c>SELECT COUNT(*)</c>, or <c>-1</c> if unavailable (e.g. broken view).
    /// </summary>
    public long RowCount { get; set; }

    public IReadOnlyList<SqliteColumnInfo> Columns { get; set; } = Array.Empty<SqliteColumnInfo>();

    public string? Sql { get; set; }
}

public sealed class SqliteColumnInfo
{
    public int Cid { get; set; }

    public string Name { get; set; } = string.Empty;

    public string DataType { get; set; } = string.Empty;

    public bool NotNull { get; set; }

    public bool IsPrimaryKey { get; set; }

    public int PrimaryKeyOrdinal { get; set; }

    public string? DefaultValue { get; set; }
}

public sealed class SqliteIndexInfo
{
    public string Name { get; set; } = string.Empty;

    public string TableName { get; set; } = string.Empty;

    public bool IsUnique { get; set; }

    public string? Sql { get; set; }
}

public sealed class SqliteTriggerInfo
{
    public string Name { get; set; } = string.Empty;

    public string TableName { get; set; } = string.Empty;

    public string? Sql { get; set; }
}

public sealed class SqlQueryResult
{
    public IReadOnlyList<string> Columns { get; set; } = Array.Empty<string>();

    public IReadOnlyList<IReadOnlyList<object?>> Rows { get; set; } = Array.Empty<IReadOnlyList<object?>>();

    public int RowsAffected { get; set; }

    public long ElapsedMs { get; set; }

    public bool IsSelectResult { get; set; }

    public bool WasTruncated { get; set; }

    public int MaxRowsLimit { get; set; } = 1000;

    public string? ErrorMessage { get; set; }

    public string ExecutedSql { get; set; } = string.Empty;

    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);

    public string SummaryText
    {
        get
        {
            if (!IsSuccess)
            {
                return $"Error ({ElapsedMs} ms)";
            }

            if (IsSelectResult)
            {
                string rowLabel = Rows.Count == 1 ? "1 row" : $"{Rows.Count:N0} rows";
                return WasTruncated
                    ? $"{rowLabel} (truncated at {MaxRowsLimit:N0}) · {ElapsedMs} ms"
                    : $"{rowLabel} · {ElapsedMs} ms";
            }

            string affectedLabel = RowsAffected == 1 ? "1 row affected" : $"{RowsAffected:N0} rows affected";
            return $"Executed ({affectedLabel}) · {ElapsedMs} ms";
        }
    }
}

public sealed class SqlSnippet
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Sql { get; set; } = string.Empty;
}

public sealed class CsvImportResult
{
    public string DatabasePath { get; set; } = string.Empty;

    public string TableName { get; set; } = string.Empty;

    public int RowsImported { get; set; }

    public int ColumnCount { get; set; }

    public IReadOnlyList<SqliteColumnInfo> InferredColumns { get; set; } = Array.Empty<SqliteColumnInfo>();

    public long ElapsedMs { get; set; }
}

public sealed class SqliteHistoryEntry
{
    [JsonPropertyName("sql")]
    public string Sql { get; set; } = string.Empty;

    [JsonPropertyName("databaseName")]
    public string DatabaseName { get; set; } = string.Empty;

    [JsonPropertyName("executedAtUtc")]
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("rowCount")]
    public int RowCount { get; set; }

    [JsonPropertyName("elapsedMs")]
    public long ElapsedMs { get; set; }

    [JsonPropertyName("succeeded")]
    public bool Succeeded { get; set; }
}

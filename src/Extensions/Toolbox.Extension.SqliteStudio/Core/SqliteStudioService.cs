using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Toolbox.Extension.SqliteStudio.Core;

/// <summary>
/// Pure-C# SQLite studio service (zero WinUI or Toolbox.Contracts dependencies).
/// Handles schema inspection, multi-statement SQL execution, instant demo database generation,
/// RFC-4180 CSV-to-SQLite import with type inference, and JSON/CSV/Markdown exporting.
/// </summary>
public sealed class SqliteStudioService
{
    public const int DefaultMaxRows = 1000;

    private static readonly object InitLock = new();
    private static bool _sqliteInitialized;

    public SqliteStudioService()
    {
        EnsureSqliteInitialized();
    }

    public static void EnsureSqliteInitialized()
    {
        if (_sqliteInitialized)
        {
            return;
        }

        lock (InitLock)
        {
            if (!_sqliteInitialized)
            {
                SQLitePCL.Batteries_V2.Init();
                _sqliteInitialized = true;
            }
        }
    }

    public static string GetDefaultDemoDatabasePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, "WinUIToolbox", "demo_workspace.db");
    }

    public static string QuoteIdentifier(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        return "\"" + identifier.Replace("\"", "\"\"") + "\"";
    }

    public static string FormatCellValue(object? value)
    {
        if (value is null || value is DBNull)
        {
            return "NULL";
        }

        return value switch
        {
            byte[] bytes => $"BLOB ({bytes.Length:N0} B)",
            double d => d.ToString("G15", CultureInfo.InvariantCulture),
            float f => f.ToString("G7", CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    /// <summary>
    /// Creates an instant, realistic populated SQLite playground database with
    /// <c>users</c>, <c>projects</c>, <c>tasks</c>, and <c>audit_events</c> tables,
    /// a view (<c>v_active_task_board</c>), and indexes.
    /// </summary>
    public string CreateDemoDatabase(string? path = null, bool overwrite = true)
    {
        EnsureSqliteInitialized();

        string dbPath = string.IsNullOrWhiteSpace(path) ? GetDefaultDemoDatabasePath() : Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(dbPath))
        {
            if (!overwrite)
            {
                return dbPath;
            }

            File.Delete(dbPath);
            TryDeleteSidecarFile(dbPath + "-wal");
            TryDeleteSidecarFile(dbPath + "-shm");
        }

        using var conn = OpenConnection(dbPath, SqliteOpenMode.ReadWriteCreate);
        using var tx = conn.BeginTransaction();

        const string schemaAndSeedSql = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE users (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                full_name TEXT NOT NULL,
                email TEXT NOT NULL UNIQUE,
                role TEXT NOT NULL,
                department TEXT NOT NULL,
                is_active INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL
            );

            CREATE TABLE projects (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                code TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                owner_id INTEGER NOT NULL REFERENCES users(id),
                status TEXT NOT NULL,
                budget_usd REAL NOT NULL,
                started_at TEXT NOT NULL,
                target_release TEXT
            );

            CREATE TABLE tasks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                project_id INTEGER NOT NULL REFERENCES projects(id),
                assignee_id INTEGER REFERENCES users(id),
                title TEXT NOT NULL,
                priority TEXT NOT NULL,
                status TEXT NOT NULL,
                estimate_hours REAL,
                completed_at TEXT
            );

            CREATE TABLE audit_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                actor_id INTEGER REFERENCES users(id),
                entity_type TEXT NOT NULL,
                entity_id INTEGER NOT NULL,
                action TEXT NOT NULL,
                details TEXT,
                occurred_at TEXT NOT NULL
            );

            INSERT INTO users (id, full_name, email, role, department, is_active, created_at) VALUES
                (1, 'Elena Vance',     'elena.vance@winuitoolbox.dev',     'Principal Architect', 'Platform',  1, '2025-01-10T09:15:00Z'),
                (2, 'Marcus Chen',     'marcus.chen@winuitoolbox.dev',     'Staff Engineer',      'Core UI',   1, '2025-01-14T11:30:00Z'),
                (3, 'Priya Nair',      'priya.nair@winuitoolbox.dev',      'Data Engineer',       'Data',      1, '2025-02-02T08:45:00Z'),
                (4, 'Liam O''Connor',  'liam.oconnor@winuitoolbox.dev',    'Senior Engineer',     'Extensions',1, '2025-02-19T14:20:00Z'),
                (5, 'Sofia Alvarez',   'sofia.alvarez@winuitoolbox.dev',   'Product Designer',    'Design',    1, '2025-03-01T10:00:00Z'),
                (6, 'Noah Takahashi',  'noah.takahashi@winuitoolbox.dev',  'QA Lead',             'Quality',   1, '2025-03-11T16:10:00Z'),
                (7, 'Amara Okafor',    'amara.okafor@winuitoolbox.dev',    'Security Engineer',   'Security',  1, '2025-04-05T13:05:00Z'),
                (8, 'Daniel Brooks',   'daniel.brooks@winuitoolbox.dev',   'Release Manager',     'Platform',  0, '2024-11-22T09:00:00Z');

            INSERT INTO projects (id, code, name, owner_id, status, budget_usd, started_at, target_release) VALUES
                (1, 'CORE-UI',   'Workbench Shell v3',         1, 'Active',    145000.00, '2025-01-15', 'v3.0.0'),
                (2, 'SQL-ST',    'SQLite & Data Studio',       3, 'Active',     82500.50, '2025-02-10', 'v3.0.0'),
                (3, 'API-CLI',   'REST & HTTP API Studio',     4, 'Shipped',    64000.00, '2024-10-01', 'v2.0.0'),
                (4, 'SCHEMA-X',  'JSON Schema Builder Pro',    2, 'Shipped',    58200.00, '2024-09-12', 'v2.0.0'),
                (5, 'RND-SYNC',  'Cloud Workspace Sync Lab',   7, 'Discovery',  31000.00, '2025-05-01', NULL);

            INSERT INTO tasks (id, project_id, assignee_id, title, priority, status, estimate_hours, completed_at) VALUES
                (1,  1, 2,    'Implement scrollable Activity Bar for 9+ plugins', 'High',     'Done',        6.5,  '2025-05-08T17:20:00Z'),
                (2,  1, 1,    'Add native DLL resolution in ExtensionLoadContext','Critical', 'In Progress', 8.0,  NULL),
                (3,  1, 5,    'Design Zen Mode focus chrome & exit pill',         'Medium',   'In Progress', 4.5,  NULL),
                (4,  1, 6,    'Verify Light & High Contrast theme parity',        'High',     'Todo',        5.0,  NULL),
                (5,  2, 3,    'Build RFC-4180 CSV importer with type inference',  'High',     'Done',        7.5,  '2025-05-10T15:40:00Z'),
                (6,  2, 3,    'Add JSON, CSV & Markdown query result exporters',  'High',     'Done',        5.0,  '2025-05-11T12:15:00Z'),
                (7,  2, 4,    'Wire Generate JSON Schema cross-extension flow',   'Medium',   'In Progress', 3.5,  NULL),
                (8,  2, NULL, 'Benchmark 100k row CSV bulk insert throughput',    'Low',      'Backlog',     NULL, NULL),
                (9,  3, 4,    'Support .http file multi-request parsing',         'High',     'Done',        9.0,  '2025-03-19T18:05:00Z'),
                (10, 3, 2,    'Add {{variable}} environment interpolation',       'High',     'Done',        6.0,  '2025-03-24T11:50:00Z'),
                (11, 4, 2,    'Generate C#, TypeScript, Zod & Pydantic models',   'High',     'Done',       11.5,  '2025-03-28T16:30:00Z'),
                (12, 4, 6,    'Add breaking-change schema diff test suite',       'Medium',   'Done',        4.0,  '2025-04-01T14:00:00Z'),
                (13, 5, 7,    'Evaluate zero-knowledge encryption key storage',   'High',     'In Progress', 10.0, NULL),
                (14, 5, NULL, 'Draft conflict resolution spec for settings JSON', 'Medium',   'Backlog',     NULL, NULL);

            INSERT INTO audit_events (id, actor_id, entity_type, entity_id, action, details, occurred_at) VALUES
                (1,  1, 'project', 1, 'created',        'Initialized Workbench Shell v3 roadmap',        '2025-01-15T09:00:00Z'),
                (2,  3, 'project', 2, 'created',        'Started SQLite & Data Studio extension',        '2025-02-10T10:15:00Z'),
                (3,  4, 'task',    9, 'completed',      'Shipped .http parser with environment vars',    '2025-03-19T18:05:00Z'),
                (4,  2, 'task',   11, 'completed',      'Added 4-language JSON Schema codegen',          '2025-03-28T16:30:00Z'),
                (5,  6, 'task',   12, 'verified',       'All 54 unit tests passing across extensions',   '2025-04-01T14:15:00Z'),
                (6,  7, 'project', 5, 'created',        'Opened Cloud Workspace Sync discovery lab',     '2025-05-01T11:00:00Z'),
                (7,  2, 'task',    1, 'completed',      'Activity Bar now scrolls smoothly at 9+ items', '2025-05-08T17:20:00Z'),
                (8,  3, 'task',    5, 'completed',      'CSV importer infers INTEGER, REAL and TEXT',    '2025-05-10T15:40:00Z'),
                (9,  3, 'task',    6, 'completed',      'Added JSON, CSV and Markdown export formats',   '2025-05-11T12:15:00Z'),
                (10, NULL, 'system', 0, 'health_check', NULL,                                            '2025-05-12T00:00:00Z');

            CREATE VIEW v_active_task_board AS
            SELECT
                t.id AS task_id,
                p.code AS project_code,
                p.name AS project_name,
                t.title,
                COALESCE(u.full_name, 'Unassigned') AS assignee,
                t.priority,
                t.status,
                t.estimate_hours
            FROM tasks t
            INNER JOIN projects p ON p.id = t.project_id
            LEFT JOIN users u ON u.id = t.assignee_id
            WHERE t.status <> 'Done';

            CREATE INDEX idx_tasks_project_status ON tasks(project_id, status);
            CREATE INDEX idx_audit_occurred_at ON audit_events(occurred_at DESC);
            """;

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = schemaAndSeedSql;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return dbPath;
    }

    public SqliteDatabaseInfo InspectDatabase(string dbPath)
    {
        return InspectDatabaseAsync(dbPath, CancellationToken.None).GetAwaiter().GetResult();
    }

    public async Task<SqliteDatabaseInfo> InspectDatabaseAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        EnsureSqliteInitialized();

        if (string.IsNullOrWhiteSpace(dbPath))
        {
            throw new ArgumentException("Database path cannot be empty.", nameof(dbPath));
        }

        string fullPath = Path.GetFullPath(dbPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"SQLite database file not found: {fullPath}", fullPath);
        }

        var fileInfo = new FileInfo(fullPath);
        using var conn = OpenForInspection(fullPath);

        string sqliteVersion = string.Empty;
        using (var verCmd = conn.CreateCommand())
        {
            verCmd.CommandText = "SELECT sqlite_version();";
            object? ver = await verCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            sqliteVersion = ver?.ToString() ?? string.Empty;
        }

        var tables = new List<SqliteTableInfo>();
        var views = new List<SqliteTableInfo>();
        var indexes = new List<SqliteIndexInfo>();
        var triggers = new List<SqliteTriggerInfo>();

        using (var masterCmd = conn.CreateCommand())
        {
            masterCmd.CommandText =
                "SELECT type, name, tbl_name, sql FROM sqlite_master " +
                "WHERE name NOT LIKE 'sqlite_%' " +
                "ORDER BY CASE type WHEN 'table' THEN 0 WHEN 'view' THEN 1 WHEN 'index' THEN 2 ELSE 3 END, name COLLATE NOCASE;";

            using var reader = await masterCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string type = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                string name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                string tblName = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                string? sql = reader.IsDBNull(3) ? null : reader.GetString(3);

                if (string.Equals(type, "table", StringComparison.OrdinalIgnoreCase))
                {
                    tables.Add(new SqliteTableInfo
                    {
                        Name = name,
                        Type = "table",
                        Sql = sql
                    });
                }
                else if (string.Equals(type, "view", StringComparison.OrdinalIgnoreCase))
                {
                    views.Add(new SqliteTableInfo
                    {
                        Name = name,
                        Type = "view",
                        Sql = sql
                    });
                }
                else if (string.Equals(type, "index", StringComparison.OrdinalIgnoreCase))
                {
                    bool isUnique = !string.IsNullOrWhiteSpace(sql) &&
                                    sql.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase);
                    indexes.Add(new SqliteIndexInfo
                    {
                        Name = name,
                        TableName = tblName,
                        IsUnique = isUnique,
                        Sql = sql
                    });
                }
                else if (string.Equals(type, "trigger", StringComparison.OrdinalIgnoreCase))
                {
                    triggers.Add(new SqliteTriggerInfo
                    {
                        Name = name,
                        TableName = tblName,
                        Sql = sql
                    });
                }
            }
        }

        foreach (SqliteTableInfo table in tables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            table.Columns = await ReadTableColumnsAsync(conn, table.Name, cancellationToken).ConfigureAwait(false);
            table.RowCount = await ReadRowCountSafeAsync(conn, table.Name, cancellationToken).ConfigureAwait(false);
        }

        foreach (SqliteTableInfo view in views)
        {
            cancellationToken.ThrowIfCancellationRequested();
            view.Columns = await ReadTableColumnsAsync(conn, view.Name, cancellationToken).ConfigureAwait(false);
            view.RowCount = await ReadRowCountSafeAsync(conn, view.Name, cancellationToken).ConfigureAwait(false);
        }

        return new SqliteDatabaseInfo
        {
            FilePath = fullPath,
            FileName = fileInfo.Name,
            FileSizeBytes = fileInfo.Length,
            SqliteVersion = sqliteVersion,
            Tables = tables,
            Views = views,
            Indexes = indexes,
            Triggers = triggers
        };
    }

    public SqlQueryResult ExecuteQuery(string dbPath, string sql, int maxRows = DefaultMaxRows)
    {
        return ExecuteQueryAsync(dbPath, sql, maxRows, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Executes single or multi-statement SQL safely with cancellation, accurate Stopwatch timing,
    /// NULL preservation, and preview row capping with truncation detection.
    /// </summary>
    public async Task<SqlQueryResult> ExecuteQueryAsync(
        string dbPath,
        string sql,
        int maxRows = DefaultMaxRows,
        CancellationToken cancellationToken = default)
    {
        EnsureSqliteInitialized();

        int effectiveLimit = Math.Clamp(maxRows, 1, 50_000);
        string executedSql = sql ?? string.Empty;
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(dbPath))
        {
            sw.Stop();
            return new SqlQueryResult
            {
                ExecutedSql = executedSql,
                ElapsedMs = sw.ElapsedMilliseconds,
                MaxRowsLimit = effectiveLimit,
                ErrorMessage = "No SQLite database is selected."
            };
        }

        if (string.IsNullOrWhiteSpace(executedSql))
        {
            sw.Stop();
            return new SqlQueryResult
            {
                ExecutedSql = executedSql,
                ElapsedMs = sw.ElapsedMilliseconds,
                MaxRowsLimit = effectiveLimit,
                ErrorMessage = "SQL query cannot be empty."
            };
        }

        string fullPath = Path.GetFullPath(dbPath);
        if (!File.Exists(fullPath))
        {
            sw.Stop();
            return new SqlQueryResult
            {
                ExecutedSql = executedSql,
                ElapsedMs = sw.ElapsedMilliseconds,
                MaxRowsLimit = effectiveLimit,
                ErrorMessage = $"Database file not found: {fullPath}"
            };
        }

        try
        {
            using var conn = OpenForQuery(fullPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = executedSql;

            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            List<string>? finalColumns = null;
            List<IReadOnlyList<object?>>? finalRows = null;
            bool finalTruncated = false;
            bool sawSelectResult = false;
            int totalRowsAffected = 0;

            do
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.FieldCount > 0)
                {
                    sawSelectResult = true;
                    var cols = new List<string>(reader.FieldCount);
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        cols.Add(reader.GetName(i));
                    }

                    var rows = new List<IReadOnlyList<object?>>();
                    bool truncated = false;

                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (rows.Count >= effectiveLimit)
                        {
                            truncated = true;
                            break;
                        }

                        var rowValues = new object?[reader.FieldCount];
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            rowValues[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        }
                        rows.Add(rowValues);
                    }

                    finalColumns = cols;
                    finalRows = rows;
                    finalTruncated = truncated;
                }
                else if (reader.RecordsAffected > 0)
                {
                    totalRowsAffected += reader.RecordsAffected;
                }
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

            if (!sawSelectResult && reader.RecordsAffected > 0 && totalRowsAffected == 0)
            {
                totalRowsAffected = reader.RecordsAffected;
            }

            sw.Stop();
            return new SqlQueryResult
            {
                Columns = finalColumns ?? (IReadOnlyList<string>)Array.Empty<string>(),
                Rows = finalRows ?? (IReadOnlyList<IReadOnlyList<object?>>)Array.Empty<IReadOnlyList<object?>>(),
                RowsAffected = totalRowsAffected,
                ElapsedMs = sw.ElapsedMilliseconds,
                IsSelectResult = sawSelectResult,
                WasTruncated = finalTruncated,
                MaxRowsLimit = effectiveLimit,
                ExecutedSql = executedSql
            };
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new SqlQueryResult
            {
                ExecutedSql = executedSql,
                ElapsedMs = sw.ElapsedMilliseconds,
                MaxRowsLimit = effectiveLimit,
                ErrorMessage = "Query cancelled."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new SqlQueryResult
            {
                ExecutedSql = executedSql,
                ElapsedMs = sw.ElapsedMilliseconds,
                MaxRowsLimit = effectiveLimit,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <summary>
    /// Reads a CSV file from disk, infers SQLite column types, creates a table, and bulk-inserts rows inside a transaction.
    /// </summary>
    public async Task<CsvImportResult> ImportCsvToTableAsync(
        string dbPath,
        string csvPath,
        string? tableName = null,
        bool overwriteExisting = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(csvPath))
        {
            throw new ArgumentException("CSV file path cannot be empty.", nameof(csvPath));
        }

        string fullCsvPath = Path.GetFullPath(csvPath);
        if (!File.Exists(fullCsvPath))
        {
            throw new FileNotFoundException($"CSV file not found: {fullCsvPath}", fullCsvPath);
        }

        string csvText = await File.ReadAllTextAsync(fullCsvPath, cancellationToken).ConfigureAwait(false);
        string resolvedName = string.IsNullOrWhiteSpace(tableName)
            ? Path.GetFileNameWithoutExtension(fullCsvPath)
            : tableName;

        return await Task.Run(
            () => ImportCsvTextToTable(dbPath, csvText, resolvedName, overwriteExisting, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Parses RFC-4180 CSV text, infers column types (<c>INTEGER</c>/<c>REAL</c>/<c>TEXT</c>), creates the target table,
    /// and bulk-inserts all rows inside a single SQLite transaction.
    /// </summary>
    public CsvImportResult ImportCsvTextToTable(
        string dbPath,
        string csvText,
        string? tableName = null,
        bool overwriteExisting = false,
        CancellationToken cancellationToken = default)
    {
        EnsureSqliteInitialized();

        if (string.IsNullOrWhiteSpace(dbPath))
        {
            throw new ArgumentException("Database path cannot be empty.", nameof(dbPath));
        }

        var sw = Stopwatch.StartNew();
        ParsedCsvTable parsed = CsvParser.Parse(csvText);
        if (parsed.Headers.Count == 0)
        {
            throw new InvalidOperationException("CSV input does not contain a header row.");
        }

        string fullDbPath = Path.GetFullPath(dbPath);
        string? dbDir = Path.GetDirectoryName(fullDbPath);
        if (!string.IsNullOrWhiteSpace(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        string baseTableName = CsvParser.SanitizeIdentifier(tableName, "imported_csv");

        using var conn = OpenConnection(fullDbPath, SqliteOpenMode.ReadWriteCreate);
        using var tx = conn.BeginTransaction();

        string finalTableName = ResolveTargetTableName(conn, tx, baseTableName, overwriteExisting);
        string quotedTable = QuoteIdentifier(finalTableName);

        if (overwriteExisting)
        {
            using var dropCmd = conn.CreateCommand();
            dropCmd.Transaction = tx;
            dropCmd.CommandText = $"DROP TABLE IF EXISTS {quotedTable};";
            dropCmd.ExecuteNonQuery();
        }

        string columnDefs = string.Join(
            ", ",
            parsed.InferredColumns.Select(c => $"{QuoteIdentifier(c.Name)} {c.DataType}"));

        using (var createCmd = conn.CreateCommand())
        {
            createCmd.Transaction = tx;
            createCmd.CommandText = $"CREATE TABLE {quotedTable} ({columnDefs});";
            createCmd.ExecuteNonQuery();
        }

        string columnList = string.Join(", ", parsed.InferredColumns.Select(c => QuoteIdentifier(c.Name)));
        string paramList = string.Join(", ", parsed.InferredColumns.Select((_, idx) => $"$p{idx}"));

        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = $"INSERT INTO {quotedTable} ({columnList}) VALUES ({paramList});";

            var parameters = new SqliteParameter[parsed.InferredColumns.Count];
            for (int i = 0; i < parsed.InferredColumns.Count; i++)
            {
                var p = insertCmd.CreateParameter();
                p.ParameterName = $"$p{i}";
                insertCmd.Parameters.Add(p);
                parameters[i] = p;
            }

            foreach (IReadOnlyList<string?> row in parsed.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int c = 0; c < parsed.InferredColumns.Count; c++)
                {
                    string? rawVal = c < row.Count ? row[c] : null;
                    parameters[c].Value = CsvParser.ConvertCellForSqlite(rawVal, parsed.InferredColumns[c].DataType) ?? DBNull.Value;
                }
                insertCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        sw.Stop();

        return new CsvImportResult
        {
            DatabasePath = fullDbPath,
            TableName = finalTableName,
            RowsImported = parsed.Rows.Count,
            ColumnCount = parsed.InferredColumns.Count,
            InferredColumns = parsed.InferredColumns,
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    public static string ExportResults(SqlQueryResult result, SqlExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(result);
        return format switch
        {
            SqlExportFormat.Json => ExportToJson(result, indented: true),
            SqlExportFormat.Csv => ExportToCsv(result),
            SqlExportFormat.Markdown => ExportToMarkdown(result),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported export format.")
        };
    }

    public static string ExportToJson(SqlQueryResult result, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(result);

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            writer.WriteStartArray();
            foreach (IReadOnlyList<object?> row in result.Rows)
            {
                WriteRowObject(writer, result.Columns, row);
            }
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string ExportRowToJson(IReadOnlyList<string> columns, IReadOnlyList<object?> row, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(row);

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            WriteRowObject(writer, columns, row);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string ExportToCsv(SqlQueryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Columns.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", result.Columns.Select(EscapeCsvField)));

        foreach (IReadOnlyList<object?> row in result.Rows)
        {
            var cells = new string[result.Columns.Count];
            for (int c = 0; c < result.Columns.Count; c++)
            {
                object? val = c < row.Count ? row[c] : null;
                if (val is null || val is DBNull)
                {
                    cells[c] = string.Empty;
                }
                else if (val is byte[] bytes)
                {
                    cells[c] = EscapeCsvField(Convert.ToBase64String(bytes));
                }
                else
                {
                    cells[c] = EscapeCsvField(FormatCellValue(val));
                }
            }
            sb.AppendLine(string.Join(",", cells));
        }

        return sb.ToString();
    }

    public static string ExportToMarkdown(SqlQueryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Columns.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append("| ");
        sb.Append(string.Join(" | ", result.Columns.Select(EscapeMarkdownCell)));
        sb.AppendLine(" |");

        sb.Append("| ");
        sb.Append(string.Join(" | ", result.Columns.Select(_ => "---")));
        sb.AppendLine(" |");

        foreach (IReadOnlyList<object?> row in result.Rows)
        {
            var cells = new string[result.Columns.Count];
            for (int c = 0; c < result.Columns.Count; c++)
            {
                object? val = c < row.Count ? row[c] : null;
                cells[c] = val is null || val is DBNull
                    ? "*NULL*"
                    : EscapeMarkdownCell(FormatCellValue(val));
            }

            sb.Append("| ");
            sb.Append(string.Join(" | ", cells));
            sb.AppendLine(" |");
        }

        return sb.ToString();
    }

    public static IReadOnlyList<SqlSnippet> GetBuiltInSnippets(SqliteDatabaseInfo? dbInfo = null)
    {
        string firstTable = dbInfo?.Tables.FirstOrDefault()?.Name ?? "tasks";
        string quotedFirst = QuoteIdentifier(firstTable);
        bool looksLikeDemo = dbInfo?.Tables.Any(t => string.Equals(t.Name, "tasks", StringComparison.OrdinalIgnoreCase)) == true &&
                             dbInfo.Tables.Any(t => string.Equals(t.Name, "projects", StringComparison.OrdinalIgnoreCase));

        var snippets = new List<SqlSnippet>
        {
            new()
            {
                Id = "select-all",
                Name = $"SELECT * FROM {firstTable}",
                Description = "Preview the first 100 rows from the selected table.",
                Sql = $"SELECT *\nFROM {quotedFirst}\nLIMIT 100;"
            },
            new()
            {
                Id = "explain-plan",
                Name = "EXPLAIN QUERY PLAN",
                Description = "Inspect SQLite's index and scan strategy for a query.",
                Sql = looksLikeDemo
                    ? "EXPLAIN QUERY PLAN\nSELECT t.id, t.title, t.status\nFROM tasks t\nWHERE t.project_id = 1 AND t.status = 'In Progress';"
                    : $"EXPLAIN QUERY PLAN\nSELECT *\nFROM {quotedFirst}\nLIMIT 50;"
            },
            new()
            {
                Id = "tables-summary",
                Name = "Tables Summary",
                Description = "List all tables, views, indexes, and DDL statements in sqlite_master.",
                Sql = "SELECT type, name, tbl_name AS target_table, sql\nFROM sqlite_master\nWHERE name NOT LIKE 'sqlite_%'\nORDER BY type, name;"
            },
            new()
            {
                Id = "join-tasks-projects",
                Name = "JOIN Tasks + Projects",
                Description = "Join tasks, projects, and assignees (ideal for demo_workspace.db).",
                Sql = "SELECT\n    t.id,\n    p.code AS project,\n    t.title,\n    u.full_name AS assignee,\n    t.priority,\n    t.status,\n    t.estimate_hours,\n    t.completed_at\nFROM tasks t\nINNER JOIN projects p ON p.id = t.project_id\nLEFT JOIN users u ON u.id = t.assignee_id\nORDER BY t.id\nLIMIT 100;"
            },
            new()
            {
                Id = "project-rollups",
                Name = "Aggregate Project Summary",
                Description = "Group task counts and estimated hours by project.",
                Sql = "SELECT\n    p.code,\n    p.name AS project,\n    p.status,\n    COUNT(t.id) AS total_tasks,\n    SUM(CASE WHEN t.status = 'Done' THEN 1 ELSE 0 END) AS done_tasks,\n    ROUND(COALESCE(SUM(t.estimate_hours), 0), 1) AS total_hours,\n    p.budget_usd\nFROM projects p\nLEFT JOIN tasks t ON t.project_id = p.id\nGROUP BY p.id\nORDER BY total_tasks DESC;"
            }
        };

        return snippets;
    }

    private static SqliteConnection OpenConnection(string fullPath, SqliteOpenMode mode)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 5
        };

        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    private static SqliteConnection OpenForInspection(string fullPath)
    {
        try
        {
            return OpenConnection(fullPath, SqliteOpenMode.ReadOnly);
        }
        catch (SqliteException)
        {
            return OpenConnection(fullPath, SqliteOpenMode.ReadWrite);
        }
    }

    private static SqliteConnection OpenForQuery(string fullPath)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(fullPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                return OpenConnection(fullPath, SqliteOpenMode.ReadOnly);
            }

            return OpenConnection(fullPath, SqliteOpenMode.ReadWrite);
        }
        catch (SqliteException)
        {
            return OpenConnection(fullPath, SqliteOpenMode.ReadOnly);
        }
    }

    private static async Task<IReadOnlyList<SqliteColumnInfo>> ReadTableColumnsAsync(
        SqliteConnection conn,
        string tableName,
        CancellationToken cancellationToken)
    {
        var columns = new List<SqliteColumnInfo>();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info({QuoteIdentifier(tableName)});";
            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                int cid = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                string colName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                string dataType = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                bool notNull = !reader.IsDBNull(3) && reader.GetInt32(3) != 0;
                string? defaultVal = reader.IsDBNull(4) ? null : reader.GetValue(4)?.ToString();
                int pkOrdinal = reader.IsDBNull(5) ? 0 : reader.GetInt32(5);

                columns.Add(new SqliteColumnInfo
                {
                    Cid = cid,
                    Name = colName,
                    DataType = string.IsNullOrWhiteSpace(dataType) ? "ANY" : dataType,
                    NotNull = notNull,
                    DefaultValue = defaultVal,
                    IsPrimaryKey = pkOrdinal > 0,
                    PrimaryKeyOrdinal = pkOrdinal
                });
            }
        }
        catch
        {
            // Ignore PRAGMA errors on broken views.
        }

        return columns;
    }

    private static async Task<long> ReadRowCountSafeAsync(
        SqliteConnection conn,
        string tableName,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {QuoteIdentifier(tableName)};";
            object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return scalar is null || scalar is DBNull ? 0 : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }
        catch
        {
            return -1;
        }
    }

    private static string ResolveTargetTableName(
        SqliteConnection conn,
        SqliteTransaction tx,
        string baseName,
        bool overwriteExisting)
    {
        if (overwriteExisting)
        {
            return baseName;
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    existing.Add(reader.GetString(0));
                }
            }
        }

        string candidate = baseName;
        int suffix = 2;
        while (existing.Contains(candidate))
        {
            candidate = $"{baseName}_{suffix}";
            suffix++;
        }

        return candidate;
    }

    private static void WriteRowObject(Utf8JsonWriter writer, IReadOnlyList<string> columns, IReadOnlyList<object?> row)
    {
        writer.WriteStartObject();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        for (int c = 0; c < columns.Count; c++)
        {
            string baseProp = string.IsNullOrEmpty(columns[c]) ? $"col_{c + 1}" : columns[c];
            string propName = baseProp;
            int dup = 2;
            while (!usedNames.Add(propName))
            {
                propName = $"{baseProp}_{dup}";
                dup++;
            }

            object? val = c < row.Count ? row[c] : null;
            writer.WritePropertyName(propName);
            WriteJsonValue(writer, val);
        }
        writer.WriteEndObject();
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        if (value is null || value is DBNull)
        {
            writer.WriteNullValue();
            return;
        }

        switch (value)
        {
            case long l:
                writer.WriteNumberValue(l);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case short s:
                writer.WriteNumberValue(s);
                break;
            case byte b:
                writer.WriteNumberValue(b);
                break;
            case double d when double.IsFinite(d):
                writer.WriteNumberValue(d);
                break;
            case float f when float.IsFinite(f):
                writer.WriteNumberValue(f);
                break;
            case decimal m:
                writer.WriteNumberValue(m);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case byte[] bytes:
                writer.WriteStringValue(Convert.ToBase64String(bytes));
                break;
            default:
                writer.WriteStringValue(value.ToString() ?? string.Empty);
                break;
        }
    }

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string EscapeMarkdownCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value
            .Replace("\r\n", " ")
            .Replace("\n", " ")
            .Replace("\r", " ")
            .Replace("|", "\\|");
    }

    private static void TryDeleteSidecarFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore locked or missing sidecar files.
        }
    }
}

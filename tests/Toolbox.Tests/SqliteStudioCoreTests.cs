using System.Text.Json;
using Toolbox.Extension.SqliteStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class SqliteStudioCoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteStudioService _service = new();

    public SqliteStudioCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_SqliteTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup races.
        }
    }

    [Fact]
    public async Task CreateDemoDatabase_AndInspectDatabase_PopulatesTablesViewsIndexesAndColumns()
    {
        var dbPath = Path.Combine(_tempDir, "demo.db");
        var created = _service.CreateDemoDatabase(dbPath, overwrite: true);
        Assert.Equal(Path.GetFullPath(dbPath), created);
        Assert.True(File.Exists(created));

        var info = await _service.InspectDatabaseAsync(created);
        Assert.False(string.IsNullOrWhiteSpace(info.SqliteVersion));
        Assert.Equal(4, info.Tables.Count);
        Assert.Contains(info.Tables, t => t.Name == "users" && t.RowCount == 8);
        Assert.Contains(info.Tables, t => t.Name == "projects" && t.RowCount == 5);
        Assert.Contains(info.Tables, t => t.Name == "tasks" && t.RowCount == 14);
        Assert.Contains(info.Tables, t => t.Name == "audit_events" && t.RowCount == 10);

        var tasksTable = info.Tables.Single(t => t.Name == "tasks");
        Assert.Contains(tasksTable.Columns, c => c.Name == "id" && c.IsPrimaryKey);
        Assert.Contains(tasksTable.Columns, c => c.Name == "estimate_hours" && c.DataType.Contains("REAL", StringComparison.OrdinalIgnoreCase));

        Assert.Single(info.Views);
        Assert.Equal("v_active_task_board", info.Views[0].Name);
        Assert.True(info.Views[0].RowCount > 0);
        Assert.Equal(2, info.Indexes.Count);
    }

    [Fact]
    public async Task ExecuteQueryAsync_HandlesJoinsNullsMultiStatementTruncationAndErrors()
    {
        var dbPath = _service.CreateDemoDatabase(Path.Combine(_tempDir, "query.db"));

        // JOIN query returning NULL cells & truncation cap
        var capped = await _service.ExecuteQueryAsync(
            dbPath,
            "SELECT id, title, assignee_id, completed_at FROM tasks ORDER BY id;",
            maxRows: 5);
        Assert.True(capped.IsSuccess);
        Assert.True(capped.IsSelectResult);
        Assert.True(capped.WasTruncated);
        Assert.Equal(5, capped.Rows.Count);
        Assert.Equal(["id", "title", "assignee_id", "completed_at"], capped.Columns);

        // NULL preservation check
        var unassigned = await _service.ExecuteQueryAsync(
            dbPath,
            "SELECT id, assignee_id, completed_at FROM tasks WHERE assignee_id IS NULL ORDER BY id;");
        Assert.True(unassigned.IsSuccess);
        Assert.NotEmpty(unassigned.Rows);
        Assert.Null(unassigned.Rows[0][1]);
        Assert.Null(unassigned.Rows[0][2]);

        // Multi-statement DDL + DML + SELECT
        var multi = await _service.ExecuteQueryAsync(
            dbPath,
            """
            CREATE TABLE scratch_items (id INTEGER PRIMARY KEY, label TEXT, score REAL);
            INSERT INTO scratch_items (label, score) VALUES ('alpha', 9.5), ('beta', NULL);
            SELECT label, score FROM scratch_items ORDER BY id;
            """);
        Assert.True(multi.IsSuccess);
        Assert.True(multi.IsSelectResult);
        Assert.Equal(2, multi.Rows.Count);
        Assert.Equal("alpha", multi.Rows[0][0]);
        Assert.Equal(9.5, Convert.ToDouble(multi.Rows[0][1]));
        Assert.Null(multi.Rows[1][1]);

        // SQL syntax error returns clean error message without throwing
        var bad = await _service.ExecuteQueryAsync(dbPath, "SELECT * FROM nonexistent_table_xyz;");
        Assert.False(bad.IsSuccess);
        Assert.Contains("no such table", bad.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Built-in snippets adapt to demo DB
        var info = await _service.InspectDatabaseAsync(dbPath);
        var snippets = SqliteStudioService.GetBuiltInSnippets(info);
        Assert.NotEmpty(snippets);
    }

    [Fact]
    public async Task CsvImportAndExporters_InferTypesPreserveLeadingZerosAndExportJsonCsvMarkdown()
    {
        var dbPath = Path.Combine(_tempDir, "csv-import.db");
        var csv = """"
            "Item ID","Zip Code","Unit Price","Notes"
            101,00425,19.95,"Contains, comma and ""quotes"""
            102,09120,42.50,
            103,10001,7,Line with | pipe
            """";

        var csvPath = Path.Combine(_tempDir, "inventory.csv");
        await File.WriteAllTextAsync(csvPath, csv);

        var imported = await _service.ImportCsvToTableAsync(dbPath, csvPath);
        Assert.Equal("inventory", imported.TableName);
        Assert.Equal(3, imported.RowsImported);
        Assert.Equal(4, imported.ColumnCount);

        // Verify inferred SQLite types: INTEGER, TEXT (leading zero preserved!), REAL, TEXT
        Assert.Equal("INTEGER", imported.InferredColumns.Single(c => c.Name == "Item_ID").DataType);
        Assert.Equal("TEXT", imported.InferredColumns.Single(c => c.Name == "Zip_Code").DataType);
        Assert.Equal("REAL", imported.InferredColumns.Single(c => c.Name == "Unit_Price").DataType);
        Assert.Equal("TEXT", imported.InferredColumns.Single(c => c.Name == "Notes").DataType);

        var query = await _service.ExecuteQueryAsync(dbPath, "SELECT * FROM inventory ORDER BY Item_ID;");
        Assert.True(query.IsSuccess);
        Assert.Equal(3, query.Rows.Count);
        Assert.Equal("00425", query.Rows[0][1]);
        Assert.Equal("Contains, comma and \"quotes\"", query.Rows[0][3]);
        Assert.Null(query.Rows[1][3]);

        // JSON export preserves native numeric & null JSON types
        var json = SqliteStudioService.ExportResults(query, SqlExportFormat.Json);
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
            Assert.Equal(3, doc.RootElement.GetArrayLength());
            Assert.Equal(101, doc.RootElement[0].GetProperty("Item_ID").GetInt64());
            Assert.Equal("00425", doc.RootElement[0].GetProperty("Zip_Code").GetString());
            Assert.Equal(JsonValueKind.Null, doc.RootElement[1].GetProperty("Notes").ValueKind);
        }

        // CSV export properly re-escapes quotes and commas
        var exportedCsv = SqliteStudioService.ExportResults(query, SqlExportFormat.Csv);
        Assert.Contains("\"Contains, comma and \"\"quotes\"\"\"", exportedCsv);

        // Markdown export escapes pipes and renders NULL cleanly
        var md = SqliteStudioService.ExportResults(query, SqlExportFormat.Markdown);
        Assert.Contains("| Item_ID | Zip_Code | Unit_Price | Notes |", md);
        Assert.Contains("*NULL*", md);
        Assert.Contains(@"Line with \| pipe", md);
    }
}

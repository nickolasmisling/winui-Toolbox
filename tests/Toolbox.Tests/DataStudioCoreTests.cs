using System.Text.Json.Nodes;
using Toolbox.Extension.DataStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class DataStudioCoreTests
{
    [Fact]
    public void UniversalDataConverter_AutoDetectsAndRoundTripsAllFiveFormatsAndPresets()
    {
        // Auto-detection from filename and content
        Assert.Equal(DataFormat.Yaml, DataFormatDetector.Detect("name: app\nport: 8080", "config.yml"));
        Assert.Equal(DataFormat.Xml, DataFormatDetector.Detect("<root><item id=\"1\">Hello</item></root>"));
        Assert.Equal(DataFormat.Toml, DataFormatDetector.Detect("[server]\nhost = \"localhost\"\nport = 5000"));
        Assert.Equal(DataFormat.Csv, DataFormatDetector.Detect("id,name,score\n1,Alice,95.5\n2,Bob,88.0"));
        Assert.Equal(DataFormat.Json, DataFormatDetector.Detect("""{"ok": true}"""));

        // Every starter preset converts cleanly to ALL 5 target formats
        Assert.Equal(5, DataStudioPresets.All.Count);
        foreach (var preset in DataStudioPresets.All)
        {
            foreach (DataFormat target in Enum.GetValues<DataFormat>())
            {
                var res = UniversalDataConverter.Convert(
                    preset.SampleContent,
                    preset.SourceFormat,
                    target,
                    new ConversionOptions { SortKeys = true });

                Assert.True(res.Success, $"Preset '{preset.Id}' ({preset.SourceFormat} -> {target}) failed: {res.ErrorMessage}");
                Assert.False(string.IsNullOrWhiteSpace(res.Output));
                Assert.NotNull(res.CanonicalNode);
                Assert.True(res.NodeCount > 0);
            }
        }

        // JSON SortKeys + Minify
        var minified = UniversalDataConverter.Convert(
            """{"z": 1, "a": {"d": 2, "b": 3}}""",
            DataFormat.Json,
            DataFormat.Json,
            new ConversionOptions { SortKeys = true, Minify = true });
        Assert.True(minified.Success);
        Assert.Equal("""{"a":{"b":3,"d":2},"z":1}""", minified.Output);

        // XML attributes (@id) and text (#text) round-trip
        var xmlToJson = UniversalDataConverter.Convert(
            """<catalog><book id="b1">WinUI 3</book><book id="b2">SQLite</book></catalog>""",
            DataFormat.Xml,
            DataFormat.Json);
        Assert.True(xmlToJson.Success);
        Assert.Contains("\"@id\"", xmlToJson.Output);
        Assert.Contains("WinUI 3", xmlToJson.Output);

        // TOML [section] and [[array_of_tables]]
        var tomlInput = """
            title = "Toolbox"
            [server]
            port = 8080
            enabled = true
            [[plugins]]
            name = "data-studio"
            order = 90
            """;
        var tomlToJson = UniversalDataConverter.Convert(tomlInput, DataFormat.Toml, DataFormat.Json);
        Assert.True(tomlToJson.Success);
        var tomlNode = tomlToJson.CanonicalNode!;
        Assert.Equal("Toolbox", tomlNode["title"]!.GetValue<string>());
        Assert.Equal(8080, tomlNode["server"]!["port"]!.GetValue<long>());
        Assert.Equal("data-studio", tomlNode["plugins"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void JsonPathEvaluator_SupportsWildcardsSlicesRecursiveDescentFiltersAndTreeBuilder()
    {
        const string json = """
            {
              "store": {
                "items": [
                  { "id": 1, "name": "Keyboard", "price": 89.5, "active": true, "tag": "hardware" },
                  { "id": 2, "name": "Cable",    "price": 12.0, "active": true },
                  { "id": 3, "name": "Monitor",  "price": 320.0, "active": false, "tag": "display" }
                ]
              }
            }
            """;

        var root = JsonNode.Parse(json)!;

        // Wildcard & property projection
        var names = JsonPathEvaluator.Evaluate(root, "$.store.items[*].name");
        Assert.True(names.Success);
        Assert.Equal(3, names.MatchCount);
        Assert.Equal("Keyboard", names.Matches[0].Value!.GetValue<string>());

        // Negative index & slicing
        var last = JsonPathEvaluator.Evaluate(root, "$.store.items[-1].name");
        Assert.True(last.Success);
        Assert.Single(last.Matches);
        Assert.Equal("Monitor", last.Matches[0].Value!.GetValue<string>());

        var firstTwo = JsonPathEvaluator.Evaluate(root, "$.store.items[0:2].id");
        Assert.True(firstTwo.Success);
        Assert.Equal(2, firstTwo.MatchCount);

        // Recursive descent
        var allIds = JsonPathEvaluator.Evaluate(root, "$..id");
        Assert.True(allIds.Success);
        Assert.Equal(3, allIds.MatchCount);

        // Filter predicates: numeric comparison, boolean equality, compound &&, existence check
        var cheap = JsonPathEvaluator.Evaluate(root, "$.store.items[?(@.price < 20)].name");
        Assert.True(cheap.Success);
        Assert.Single(cheap.Matches);
        Assert.Equal("Cable", cheap.Matches[0].Value!.GetValue<string>());

        var activeTagged = JsonPathEvaluator.Evaluate(root, "$.store.items[?(@.active == true && @.tag)].name");
        Assert.True(activeTagged.Success);
        Assert.Single(activeTagged.Matches);
        Assert.Equal("Keyboard", activeTagged.Matches[0].Value!.GetValue<string>());

        // Tree builder generates canonical JSONPaths
        var tree = JsonPathEvaluator.BuildTreeEntries(root);
        Assert.Contains(tree, e => e.Path == "$.store.items[0].name");

        // Invalid syntax returns clean error
        var bad = JsonPathEvaluator.Evaluate(root, "invalid_no_dollar");
        Assert.False(bad.Success);
        Assert.NotNull(bad.ErrorMessage);
    }

    [Fact]
    public void TabularDataService_ExtractsProfilesFiltersAndExportsSqlMarkdownCsvJson()
    {
        const string json = """
            {
              "orders": [
                { "id": 1, "customer": { "name": "Alice" }, "total": 45.50, "paid": true, "note": "O'Reilly" },
                { "id": 2, "customer": { "name": "Bob" },   "total": 120.00, "paid": false, "note": null },
                { "id": 3, "customer": { "name": "Carol" }, "total": 19.95, "paid": true, "note": "Fast | Ship" }
              ]
            }
            """;

        var root = JsonNode.Parse(json)!;
        var table = TabularDataService.ExtractTable(root);

        Assert.Equal("$.orders", table.SourcePath);
        Assert.Equal("orders", table.SuggestedTableName);
        Assert.Equal(3, table.Rows.Count);
        Assert.Contains("customer.name", table.Columns);

        // Column profiling
        var noteProfile = table.Profiles.Single(p => p.Name == "note");
        Assert.Equal(2, noteProfile.NonNullCount);
        Assert.Equal(1, noteProfile.NullCount);
        var idProfile = table.Profiles.Single(p => p.Name == "id");
        Assert.Equal("integer", idProfile.InferredType);
        Assert.Equal("1", idProfile.MinValue);
        Assert.Equal("3", idProfile.MaxValue);

        // Targeted column filtering
        var paidOnly = TabularDataService.FilterRows(table, "paid:true");
        Assert.Equal(2, paidOnly.Rows.Count);

        // SQL INSERT export properly escapes single quotes and emits CREATE TABLE + INSERTs
        var sql = TabularDataService.ExportSqlInsert(paidOnly, "orders", includeCreateTable: true);
        Assert.Contains("CREATE TABLE IF NOT EXISTS orders", sql);
        Assert.Contains("INSERT INTO orders", sql);
        Assert.Contains("'O''Reilly'", sql);
        Assert.DoesNotContain("'Bob'", sql);

        // Markdown, CSV, and JSON exports
        var md = TabularDataService.ExportMarkdownTable(paidOnly);
        Assert.Contains("| id | customer.name |", md);
        Assert.Contains(@"Fast \| Ship", md);

        var csv = TabularDataService.ExportCsv(paidOnly);
        Assert.Contains("customer.name", csv);
        Assert.Contains("Alice", csv);

        var exportedJson = TabularDataService.ExportJson(paidOnly);
        var reparsed = JsonNode.Parse(exportedJson)!.AsArray();
        Assert.Equal(2, reparsed.Count);
    }
}

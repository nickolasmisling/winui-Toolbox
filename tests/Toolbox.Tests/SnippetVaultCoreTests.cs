using Toolbox.Extension.SnippetVault.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class SnippetVaultCoreTests
{
    [Fact]
    public void SnippetPlaceholderEngine_ExtractsDeduplicatesAndExpandsWithDefaultsAndOverrides()
    {
        const string template = "curl -H 'Authorization: Bearer {{token}}' {{url:https://api.example.com:8443/v1}} --retry {{retries:3}} # {{url}}";

        var placeholders = SnippetPlaceholderEngine.ExtractPlaceholders(template);
        Assert.Equal(3, placeholders.Count);
        Assert.Equal("token", placeholders[0].Name);
        Assert.False(placeholders[0].HasDefault);
        Assert.Equal(string.Empty, placeholders[0].DefaultValue);
        Assert.Equal("url", placeholders[1].Name);
        Assert.Equal("https://api.example.com:8443/v1", placeholders[1].DefaultValue);
        Assert.Equal(2, placeholders[1].OccurrenceCount);
        Assert.Equal("retries", placeholders[2].Name);
        Assert.Equal("3", placeholders[2].DefaultValue);

        var expanded = SnippetPlaceholderEngine.Expand(
            template,
            new Dictionary<string, string> { ["TOKEN"] = "abc123", ["retries"] = "5" });

        Assert.Contains("Bearer abc123", expanded);
        Assert.Contains("https://api.example.com:8443/v1", expanded);
        Assert.Contains("--retry 5", expanded);
        Assert.DoesNotContain("{{url}}", expanded);
    }

    [Fact]
    public void ClipboardContentDetector_ClassifiesAllKindsAndMaintainsPinPreservingRingBuffer()
    {
        Assert.Equal(ClipboardContentKind.Json, ClipboardContentDetector.Detect("""{"ok": true, "n": 1}"""));
        Assert.Equal(ClipboardContentKind.Url, ClipboardContentDetector.Detect("https://learn.microsoft.com/en-us/windows/apps/winui/"));
        Assert.Equal(ClipboardContentKind.Uuid, ClipboardContentDetector.Detect("550e8400-e29b-41d4-a716-446655440000"));
        Assert.Equal(ClipboardContentKind.HexColor, ClipboardContentDetector.Detect("#0078D4"));
        Assert.Equal(ClipboardContentKind.Sql, ClipboardContentDetector.Detect("SELECT id, name FROM users WHERE active = 1 ORDER BY id;"));
        Assert.Equal(ClipboardContentKind.Multiline, ClipboardContentDetector.Detect("line one\nline two\nline three"));
        Assert.Equal(ClipboardContentKind.PlainText, ClipboardContentDetector.Detect("just a plain note"));

        // Valid 3-part Base64Url JWT
        const string sampleJwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJ1c3JfMSIsIm5hbWUiOiJBZGEifQ.dummysig";
        Assert.Equal(ClipboardContentKind.Jwt, ClipboardContentDetector.Detect(sampleJwt));

        // Pin-preserving ring buffer
        var detector = new ClipboardContentDetector(maxCapacity: 3);
        var e1 = detector.Add("first item")!;
        detector.SetPinned(e1.Id, true);
        detector.Add("second item");
        detector.Add("third item");
        detector.Add("fourth item"); // evicts oldest unpinned, preserves pinned e1

        var all = detector.Query(null);
        Assert.Equal(3, all.Count);
        Assert.Contains(all, e => e.Id == e1.Id && e.IsPinned);

        var cleared = detector.ClearUnpinned();
        Assert.Equal(2, cleared);
        Assert.Single(detector.Query(null));
    }

    [Fact]
    public void TextPipelineEngine_AndSnippetVaultStore_ExecuteChainedOpsRecipesAndExportImport()
    {
        // Multi-step pipeline: Trim -> RemoveEmpty -> Deduplicate -> SortAsc -> WrapQuoteJoin
        var steps = new List<PipelineStep>
        {
            new() { Kind = PipelineStepKind.TrimLines, IsEnabled = true },
            new() { Kind = PipelineStepKind.RemoveEmptyLines, IsEnabled = true },
            new() { Kind = PipelineStepKind.DeduplicateLines, IsEnabled = true },
            new() { Kind = PipelineStepKind.SortLinesAsc, IsEnabled = true },
            new() { Kind = PipelineStepKind.WrapQuoteJoin, IsEnabled = true, Param1 = "'", Param2 = ", " }
        };

        var run = TextPipelineEngine.Run("  banana \n\n apple \n banana \n cherry ", steps);
        Assert.True(run.IsSuccess, run.ErrorMessage);
        Assert.Equal("'apple', 'banana', 'cherry'", run.FinalOutput);
        Assert.Equal(5, run.StepOutputs.Count);

        // Base64 -> Pretty JSON chain
        var b64Json = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"b":2,"a":1}"""));
        var decodeAndPretty = TextPipelineEngine.Run(b64Json,
        [
            new PipelineStep { Kind = PipelineStepKind.Base64Decode, IsEnabled = true },
            new PipelineStep { Kind = PipelineStepKind.JsonPrettify, IsEnabled = true }
        ]);
        Assert.True(decodeAndPretty.IsSuccess, decodeAndPretty.ErrorMessage);
        Assert.Contains("\"a\": 1", decodeAndPretty.FinalOutput);

        // Case conversion + SHA-256 hash
        var snake = TextPipelineEngine.ExecuteSingleStep("helloWorldFoo", new PipelineStep { Kind = PipelineStepKind.CaseConvert, Param1 = "snake_case" });
        Assert.Equal("hello_world_foo", snake);
        var sha = TextPipelineEngine.ExecuteSingleStep("abc", new PipelineStep { Kind = PipelineStepKind.Sha256Hash });
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", sha);

        // Store built-ins, CRUD, JSON export/import
        var backing = new Dictionary<string, string>();
        var store = new SnippetVaultStore(
            key => backing.TryGetValue(key, out var v) ? v : null,
            (key, val) => backing[key] = val);

        Assert.True(store.Snippets.Count >= 10);
        Assert.True(store.Recipes.Count >= 5);

        var added = store.AddOrUpdateSnippet(new SnippetItem
        {
            Title = "Custom Retry Loop",
            Language = "C#",
            Category = "Resilience",
            Code = "for (int i = 0; i < {{max:3}}; i++) { }"
        });
        Assert.NotNull(store.FindSnippetById(added.Id));
        Assert.True(store.ToggleFavorite(added.Id));

        var exportedJson = store.ExportToJson();
        var backing2 = new Dictionary<string, string>();
        var store2 = new SnippetVaultStore(
            key => backing2.TryGetValue(key, out var v) ? v : null,
            (key, val) => backing2[key] = val);
        var imported = store2.ImportFromJson(exportedJson, replaceExisting: true);
        Assert.Null(imported.ErrorMessage);
        Assert.NotNull(store2.FindSnippetById(added.Id));
    }
}

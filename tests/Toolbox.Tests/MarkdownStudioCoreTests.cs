using System.Text.Json;
using Toolbox.Extension.MarkdownStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class MarkdownStudioCoreTests : IDisposable
{
    private readonly string _tempDir;

    public MarkdownStudioCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_MarkdownTests_{Guid.NewGuid():N}");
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
    public void MarkdownParser_ParsesHeadingsInlinesCodeBlocksTablesBlockquotesAndTasks()
    {
        const string md = """
            # Main Title

            Paragraph with **bold**, *italic*, ~~strike~~, `inline_code`, snake_case_var, and [Docs](https://example.com).

            > Quoted **highlight** line.

            ## Checklist

            - [x] Done item
            - [ ] Pending item

            | Name | Count | Align |
            | :--- | :---: | ---: |
            | Alpha | 10 | Right |
            | Beta \| Pipe | 20 | End |

            ```json
            {"ok": true, "count": 2}
            ```

            ---
            """;

        var doc = MarkdownParser.Parse(md);

        Assert.Equal(2, doc.Headings.Count);
        Assert.Equal("Main Title", doc.Headings[0].Text);
        Assert.Equal(1, doc.Headings[0].Level);
        Assert.Equal("Checklist", doc.Headings[1].Text);
        Assert.Equal(2, doc.Headings[1].Level);

        Assert.Contains(doc.Blocks, b => b is ParagraphBlock);
        Assert.Contains(doc.Blocks, b => b is BlockquoteBlock);
        Assert.Contains(doc.Blocks, b => b is HorizontalRuleBlock);

        var list = Assert.Single(doc.Blocks.OfType<ListBlock>());
        Assert.Equal(2, list.Items.Count);
        Assert.True(list.Items[0].IsTaskItem && list.Items[0].IsChecked);
        Assert.True(list.Items[1].IsTaskItem && !list.Items[1].IsChecked);

        var table = Assert.Single(doc.Blocks.OfType<TableBlock>());
        Assert.Equal(3, table.Headers.Count);
        Assert.Equal([TableColumnAlignment.Left, TableColumnAlignment.Center, TableColumnAlignment.Right], table.Alignments);
        Assert.Equal(2, table.Rows.Count);

        var code = Assert.Single(doc.Blocks.OfType<CodeBlock>());
        Assert.Equal("json", code.Language);
        using var parsedJson = JsonDocument.Parse(code.Code);
        Assert.True(parsedJson.RootElement.GetProperty("ok").GetBoolean());

        // Stats calculation
        var stats = MarkdownStatsCalculator.Calculate(md, doc);
        Assert.Equal(2, stats.HeadingCount);
        Assert.Equal(1, stats.CodeBlockCount);
        Assert.Equal(2, stats.TotalTaskCount);
        Assert.Equal(1, stats.CompletedTaskCount);
        Assert.Equal("1/2 tasks", stats.TaskProgressDisplay);
        Assert.True(stats.WordCount > 15);
    }

    [Fact]
    public void MarkdownTaskHelper_TogglesCheckboxesPreservingCrlfLineEndings()
    {
        var source = "# Tasks\r\n- [ ] First\r\n- [x] Second\r\n";

        var toggled1 = MarkdownTaskHelper.ToggleTaskAtLine(source, 1);
        Assert.Equal("# Tasks\r\n- [x] First\r\n- [x] Second\r\n", toggled1);

        var toggled2 = MarkdownTaskHelper.SetTaskStateAtLine(toggled1, 2, isChecked: false);
        Assert.Equal("# Tasks\r\n- [x] First\r\n- [ ] Second\r\n", toggled2);

        // Out-of-range or non-task line returns unchanged
        Assert.Equal(toggled2, MarkdownTaskHelper.ToggleTaskAtLine(toggled2, 0));
        Assert.Equal(toggled2, MarkdownTaskHelper.ToggleTaskAtLine(toggled2, 99));
    }

    [Fact]
    public void MarkdownHtmlExporter_ProducesStandaloneAdaptiveHtml5_AndSanitizesUnsafeLinks()
    {
        const string md = """
            # Report <Title>

            Check [Safe](https://example.com) and [Bad](javascript:alert(1)).

            - [x] Complete
            """;

        var html = MarkdownHtmlExporter.ExportDocument(md, "My <Report>");
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("prefers-color-scheme: dark", html);
        Assert.Contains("&lt;Report&gt;", html);
        Assert.Contains("href=\"https://example.com\"", html);
        Assert.DoesNotContain("javascript:alert", html);
        Assert.Contains("href=\"#\"", html);
        Assert.Contains("type=\"checkbox\"", html);
    }

    [Fact]
    public void ScratchpadStore_SeedsWelcomeGuide_SupportsDailyScratchpadCrudAndFullTextSearch()
    {
        var store = new ScratchpadStore(_tempDir);
        var initialNotes = store.GetAllNotes();
        var welcome = Assert.Single(initialNotes);
        Assert.Equal(ScratchpadStore.WelcomeNoteId, welcome.Id);

        // Welcome guide JSON block must be valid JSON for JSON Schema handoff
        var welcomeContent = store.LoadContent(welcome.Id);
        var welcomeDoc = MarkdownParser.Parse(welcomeContent);
        var jsonBlock = welcomeDoc.Blocks.OfType<CodeBlock>().First(c => c.Language.Equals("json", StringComparison.OrdinalIgnoreCase));
        using (var doc = JsonDocument.Parse(jsonBlock.Code))
        {
            Assert.Equal("winui-toolbox", doc.RootElement.GetProperty("service").GetString());
        }

        // Daily scratchpad is idempotent for the same date
        var date = new DateOnly(2026, 11, 29);
        var daily1 = store.GetOrCreateTodayScratchpad(date);
        var daily2 = store.GetOrCreateTodayScratchpad(date);
        Assert.Equal(daily1.Id, daily2.Id);
        Assert.True(daily1.IsDailyScratchpad);

        // Create, save, rename, tag, search, reload from disk, delete
        var note = store.CreateNote("Architecture Notes", "# Arch\nSecretKeywordXYZ", tags: ["design", "v3"]);
        store.SaveContent(note.Id, "# Arch\nUpdated SecretKeywordXYZ");
        store.RenameNote(note.Id, "Architecture v3");

        var searchByBody = store.Search("SecretKeywordXYZ");
        Assert.Single(searchByBody);
        Assert.Equal(note.Id, searchByBody[0].Id);

        var reloaded = new ScratchpadStore(_tempDir);
        var persisted = reloaded.GetNote(note.Id);
        Assert.NotNull(persisted);
        Assert.Equal("Architecture v3", persisted!.Title);
        Assert.Contains("Updated SecretKeywordXYZ", reloaded.LoadContent(note.Id));

        Assert.True(reloaded.DeleteNote(note.Id));
        Assert.Null(reloaded.GetNote(note.Id));
    }
}

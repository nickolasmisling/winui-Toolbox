using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Toolbox.Extension.PublishingStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class PublishingStudioCoreTests
{
    [Fact]
    public void ReportComposerService_And_ReportStore_HandleSectionsFootnotesHtmlAndSafeExport()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox_PubTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            ReportDocument doc = ReportComposerService.CreateFromTemplate(
                ReportTemplateKind.DesignDoc,
                "WinUI Toolbox v5",
                "Verifier");
            ReportComposerService.AddOrUpdateReference(doc, new ReportReference
            {
                Id = "arch1",
                Label = "Plugin Architecture",
                Url = "https://example.invalid/arch"
            });
            ReportComposerService.AddSection(doc, "Security", level: 2, body: "See [ref:arch1] for details.");

            string md = ReportComposerService.ExportMarkdown(doc);
            Assert.Contains("[^1]", md);
            Assert.Contains("Plugin Architecture", md);

            string html = ReportComposerService.ExportHtml(doc);
            XDocument parsedHtml = XDocument.Parse(html);
            Assert.NotNull(parsedHtml.Root);

            var store = new ReportStore(Path.Combine(tempDir, "reports"));
            store.SaveReport(doc);
            ReportDocument reloaded = store.LoadReport(doc.Id);
            Assert.Equal(doc.Title, reloaded.Title);
            Assert.Equal(doc.Sections.Count, reloaded.Sections.Count);

            // Safe export + external modification guard
            string exportPath = Path.Combine(tempDir, "report.md");
            string initialHash = ReportComposerService.SafeExportToFile(exportPath, md, expectedBaselineHash: null, allowOverwriteCollision: true);
            File.WriteAllText(exportPath, "externally modified content");

            Assert.ThrowsAny<Exception>(() =>
                ReportComposerService.SafeExportToFile(exportPath, md, expectedBaselineHash: initialHash, allowOverwriteCollision: true));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TranscriptParser_Analytics_And_DesignReferenceStore_ParseAnalyzeAndPersist()
    {
        const string srt = "1\r\n00:00:01,000 --> 00:00:05,000\r\nAlice: Welcome to WinUI Toolbox café!\r\n\r\n2\r\n00:00:06,000 --> 00:00:10,000\r\nBob: Latency dropped significantly.\r\n";
        TranscriptDocument doc = TranscriptParser.Parse(srt, "Sync");
        Assert.Equal(TranscriptFormat.Srt, doc.SourceFormat);
        Assert.Equal(2, doc.Segments.Count);

        string exportedSrt = TranscriptParser.ExportSrt(doc);
        Assert.Contains("café!", exportedSrt);
        Assert.Contains("00:00:01,000 --> 00:00:05,000", exportedSrt);

        TranscriptAnalyticsResult analytics = TranscriptAnalytics.Analyze(doc);
        Assert.Equal(2, analytics.Speakers.Count);

        var matches = TranscriptAnalytics.Search(doc, "Latency", useRegex: false, caseSensitive: false);
        Assert.Single(matches);

        string refPath = Path.Combine(Path.GetTempPath(), "WinUIToolbox_Refs_" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var refStore = new DesignReferenceStore(seedDefaults: true);
            Assert.NotEmpty(refStore.Items);
            int initialCount = refStore.Items.Count;
            refStore.Add(
                "Custom Reference",
                "https://learn.microsoft.com/windows/apps/winui/",
                notes: "WinUI docs",
                category: "WinUI");
            refStore.SaveToFile(refPath);

            var reloadedStore = new DesignReferenceStore(seedDefaults: false);
            reloadedStore.LoadFromFile(refPath);
            Assert.Equal(initialCount + 1, reloadedStore.Items.Count);
        }
        finally
        {
            try { if (File.Exists(refPath)) File.Delete(refPath); } catch { }
        }
    }
}

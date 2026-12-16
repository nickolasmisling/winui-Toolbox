using System;
using System.IO;
using System.Linq;
using Toolbox.Extension.UtilitiesHub.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class UtilitiesHubCoreTests
{
    [Fact]
    public void DecimalCalculatorService_EvaluatesExactDecimalsProgrammerBasesAndUnits()
    {
        CalcEvalResult exactSum = DecimalCalculatorService.Evaluate("0.1 + 0.2");
        Assert.True(exactSum.Success, exactSum.ErrorMessage);
        Assert.Equal(0.3m, exactSum.Value);
        Assert.Equal("0.3", exactSum.FormattedValue);

        CalcEvalResult funcExpr = DecimalCalculatorService.Evaluate("sqrt(144) + 2^3");
        Assert.True(funcExpr.Success, funcExpr.ErrorMessage);
        Assert.Equal(20m, funcExpr.Value);

        ProgrammerNumberResult hexParsed = DecimalCalculatorService.ParseProgrammerNumber("FF", ProgrammerBase.Hex, isUnsigned: true);
        Assert.True(hexParsed.Success, hexParsed.ErrorMessage);
        Assert.Equal("255", hexParsed.Decimal);
        Assert.Equal("377", hexParsed.Octal);
        Assert.Contains("1111", hexParsed.BinaryGrouped);

        ProgrammerNumberResult shifted = DecimalCalculatorService.ApplyBitwise(
            1L,
            1UL,
            ProgrammerBitwiseOp.ShiftLeft,
            4UL,
            isUnsigned: true);
        Assert.True(shifted.Success, shifted.ErrorMessage);
        Assert.Equal("16", shifted.Decimal);

        Assert.Equal(1m, DecimalCalculatorService.ConvertUnit(UnitCategory.Storage, 1024m, "B", "KiB"));
        Assert.Equal(32m, DecimalCalculatorService.ConvertUnit(UnitCategory.Temperature, 0m, "C", "F"));
    }

    [Fact]
    public void PasswordGeneratorService_EnforcesClassesComputesEntropyAndGeneratesPassphrases()
    {
        var pwBatch = PasswordGeneratorService.GeneratePasswords(new PasswordOptions(
            Length: 20,
            IncludeUppercase: true,
            IncludeLowercase: true,
            IncludeDigits: true,
            IncludeSymbols: true,
            ExcludeAmbiguous: true,
            Count: 5));

        Assert.Equal(5, pwBatch.Items.Count);
        foreach (GeneratedSecret item in pwBatch.Items)
        {
            Assert.Equal(20, item.Value.Length);
            Assert.Contains(item.Value, char.IsUpper);
            Assert.Contains(item.Value, char.IsLower);
            Assert.Contains(item.Value, char.IsDigit);
            Assert.Contains(item.Value, c => !char.IsLetterOrDigit(c));
            Assert.DoesNotContain(item.Value, c => "0O1lI|".Contains(c));
            Assert.True(item.Strength.EntropyBits > 60);
        }

        var phraseBatch = PasswordGeneratorService.GeneratePassphrases(new PassphraseOptions(
            WordCount: 5,
            Separator: "-",
            CapitalizeWords: true,
            AppendNumber: true,
            Count: 2));

        Assert.Equal(2, phraseBatch.Items.Count);
        Assert.Equal(6, phraseBatch.Items[0].Value.Split('-').Length);
        Assert.Contains(phraseBatch.Items[0].Value, char.IsDigit);
    }

    [Fact]
    public void ScratchDiskService_And_LightweightWebViewerService_PersistSlotsAndStripScripts()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "WinUIToolbox_ScratchTest_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var disk = new ScratchDiskService(tempRoot, quotaBytes: 64 * 1024);
            Assert.NotEmpty(disk.GetSlots());

            ScratchSlotInfo slot = disk.CreateSlot("API Notes", "Initial baseline", new[] { "api", "notes" });
            Assert.False(slot.HasUnsavedChanges);

            ScratchSlotInfo modified = disk.UpdateWorkingText(slot.Id, "Modified working text");
            Assert.True(modified.HasUnsavedChanges);

            ScratchSlotInfo reverted = disk.RevertToBaseline(slot.Id);
            Assert.False(reverted.HasUnsavedChanges);
            Assert.Equal("Initial baseline", reverted.CurrentText);

            disk.UpdateWorkingText(slot.Id, "Committed baseline");
            ScratchSlotInfo saved = disk.SaveBaseline(slot.Id);
            Assert.False(saved.HasUnsavedChanges);
            Assert.Equal("Committed baseline", saved.SavedBaseline);

            disk.TogglePin(slot.Id);
            ScratchPurgeResult purged = disk.PurgeUnpinned();
            Assert.NotNull(disk.GetSlot(slot.Id));
            Assert.True(purged.PurgedCount >= 0);

            ScratchQuotaStatus quota = disk.GetQuotaStatus();
            Assert.Equal(64 * 1024, quota.QuotaBytes);
            Assert.True(quota.UsedBytes > 0);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        const string sampleHtml = """
            <!doctype html>
            <html>
            <head>
              <base href="https://docs.example.com/v2/">
              <title>Reader &amp; Test</title>
              <meta name="description" content="Clean reader summary">
              <style>.hidden { display: none; }</style>
              <script>window.alert('should not appear');</script>
            </head>
            <body>
              <h1>Hello &amp; Welcome</h1>
              <p>Safe paragraph text.</p>
              <a href="guide/intro page.html">Intro Guide</a>
            </body>
            </html>
            """;

        WebDocumentResult doc = LightweightWebViewerService.ParseHtml(
            sampleHtml,
            new Uri("https://docs.example.com/index.html"),
            requestedTarget: "https://docs.example.com/index.html");

        Assert.True(doc.Success);
        Assert.Equal("Reader & Test", doc.Title);
        Assert.Contains("Hello & Welcome", doc.ReadableText);
        Assert.Contains("Safe paragraph text.", doc.ReadableText);
        Assert.DoesNotContain("should not appear", doc.ReadableText);
        Assert.DoesNotContain("display: none", doc.ReadableText);
        Assert.Contains(doc.Links, l => l.ResolvedUrl == "https://docs.example.com/v2/guide/intro%20page.html");

        var history = new WebNavigationHistory();
        WebDocumentResult docA = LightweightWebViewerService.ParseHtml("<html><title>A</title></html>", new Uri("https://a.example/"));
        history.Push(docA);
        history.Push(doc);
        Assert.True(history.CanGoBack);
        Assert.Equal("A", history.GoBack()?.Title);
        Assert.True(history.CanGoForward);
        Assert.Equal("Reader & Test", history.GoForward()?.Title);
    }
}

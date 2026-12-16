using System;
using System.IO;
using System.Linq;
using Toolbox.Extension.CodeWorkbench.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class CodeWorkbenchCoreTests
{
    [Fact]
    public void CompletionEngine_And_CodeDiagnosticsService_RankCompletionsAndBindToSourceHash()
    {
        var completion = new CompletionEngine();
        const string csharp = "public class OrderProcessor { public void ProcessOrder() { Proc";
        var ctx = completion.ExtractContext(csharp, csharp.Length, CodeLanguage.CSharp);
        var items = completion.GetCompletions(csharp, csharp.Length, CodeLanguage.CSharp);
        Assert.Equal("Proc", ctx.Prefix);
        Assert.Contains(items, i => i.Text == "ProcessOrder");

        var diagnostics = new CodeDiagnosticsService();
        const string brokenJson = "{\n  \"name\": \"winui\",\n  \"count\": \n}";
        DiagnosticsReport jsonReport = diagnostics.Analyze(brokenJson, CodeLanguage.Json);
        Assert.True(jsonReport.ErrorCount >= 1);
        Assert.True(CodeDiagnosticsService.IsReportCurrent(jsonReport, brokenJson));
        Assert.False(CodeDiagnosticsService.IsReportCurrent(jsonReport, "{}"));

        const string unbalancedCs = "public class Demo {\n  // TODO: add body\n  void Run() {\n";
        DiagnosticsReport csReport = diagnostics.Analyze(unbalancedCs, CodeLanguage.CSharp);
        Assert.Contains(csReport.Items, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(csReport.Items, d => d.Severity == DiagnosticSeverity.Info && d.Message.Contains("TODO"));
    }

    [Fact]
    public void PatchReviewService_PreservesCrLfDetectsConflictsAppliesAndUndoes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox_PatchTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string targetFile = Path.Combine(tempDir, "sample.cs");
            const string originalCrLf = "line1\r\nline2\r\n";
            const string proposedLf = "line1\nline2_updated\n";
            File.WriteAllText(targetFile, originalCrLf);

            var patchService = new PatchReviewService();
            PatchEntry entry = patchService.CreateWholeFileEntry(targetFile, proposedLf);
            Assert.True(entry.UsesCrLf);
            Assert.False(entry.HasConflict);

            // Must require explicit confirmation
            PatchApplyResult unconfirmed = patchService.ApplySelected(new[] { entry }, confirmed: false);
            Assert.False(unconfirmed.Success);

            PatchApplyResult applied = patchService.ApplySelected(new[] { entry }, confirmed: true);
            Assert.True(applied.Success, string.Join("; ", applied.Errors));
            string afterApply = File.ReadAllText(targetFile);
            Assert.Equal("line1\r\nline2_updated\r\n", afterApply);
            Assert.True(patchService.CanUndo);

            PatchUndoResult undone = patchService.UndoLastApply();
            Assert.True(undone.Success, string.Join("; ", undone.Errors));
            Assert.Equal(originalCrLf, File.ReadAllText(targetFile));

            // Conflict detection when disk changes after patch creation
            PatchEntry staleEntry = patchService.CreateWholeFileEntry(targetFile, "line1\nchanged\n");
            File.WriteAllText(targetFile, "external_edit\r\n");
            int conflicts = patchService.RefreshConflicts(new[] { staleEntry });
            Assert.Equal(1, conflicts);
            Assert.True(staleEntry.HasConflict);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CodeDraftStore_TestDiscoveryService_And_LibraryExplorerService_DiscoverAndPersist()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox_DraftTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var draftStore = new CodeDraftStore(Path.Combine(tempDir, "drafts"));
            CodeDraft draft = draftStore.CreateNew("Unicode Draft", CodeLanguage.Python, "print('héllo')\r\n");
            draft.CurrentContent = "print('héllo world')\r\n";
            Assert.True(draft.IsDirty);
            draftStore.Save(draft);

            CodeDraft? loaded = draftStore.Load(draft.Id);
            Assert.NotNull(loaded);
            Assert.Equal("print('héllo world')\r\n", loaded!.CurrentContent);
            Assert.True(loaded.IsDirty);

            CodeDraft reverted = draftStore.RevertToBaseline(loaded);
            Assert.False(reverted.IsDirty);
            Assert.Equal("print('héllo')\r\n", reverted.CurrentContent);

            // Static Python unittest discovery (zero execution)
            string pyDir = Path.Combine(tempDir, "py_tests");
            Directory.CreateDirectory(pyDir);
            File.WriteAllText(
                Path.Combine(pyDir, "test_math.py"),
                "import unittest\nclass MathTests(unittest.TestCase):\n    def test_add(self):\n        self.assertEqual(1 + 1, 2)\n");

            using var discovery = new TestDiscoveryService();
            var pyTests = discovery.DiscoverTests(pyDir);
            Assert.Contains(pyTests, t => t.Runner == TestRunnerKind.PythonUnittest && t.Name == "test_add");

            // Static C# xUnit discovery on this test project
            string testsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tests"));
            if (Directory.Exists(testsDir))
            {
                var dotnetTests = discovery.DiscoverTests(testsDir);
                Assert.True(dotnetTests.Count >= 50);
                Assert.Contains(dotnetTests, t => t.Runner == TestRunnerKind.DotNet);
            }

            var libs = new LibraryExplorerService();
            var dotNetLibs = libs.ScanDotNet(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")));
            Assert.NotEmpty(dotNetLibs);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

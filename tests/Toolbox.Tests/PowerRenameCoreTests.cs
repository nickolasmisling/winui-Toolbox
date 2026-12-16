using System;
using System.IO;
using System.Linq;
using Toolbox.Extension.PowerRename.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class PowerRenameCoreTests
{
    [Fact]
    public void PowerRenameEngine_ComputesRegexCounterCaseTransformsDetectsCollisionsAppliesAndUndoes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox_RenameTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string fileA = Path.Combine(tempDir, "a.txt");
            string fileB = Path.Combine(tempDir, "b.txt");
            File.WriteAllText(fileA, "alpha");
            File.WriteAllText(fileB, "beta");

            // 1. Two-phase swap a.txt <-> b.txt + UndoLastBatch
            var engine = new PowerRenameEngine();
            var items = new[]
            {
                new RenameItem(fileA, "a.txt", false),
                new RenameItem(fileB, "b.txt", false)
            };
            var swapOpts = new RenameRuleOptions
            {
                SearchPattern = "^(.*)$",
                ReplacePattern = "$1",
                UseRegex = true,
                Scope = RenameScope.NameOnly
            };
            var swapPreview = new RenamePreviewResult();
            swapPreview.Rows.Add(new RenamePreviewRow { OriginalFullPath = fileA, OriginalName = "a.txt", NewName = "b.txt", NewFullPath = fileB, WillChange = true, IsSelected = true });
            swapPreview.Rows.Add(new RenamePreviewRow { OriginalFullPath = fileB, OriginalName = "b.txt", NewName = "a.txt", NewFullPath = fileA, WillChange = true, IsSelected = true });
            PowerRenameEngine.RecomputeConflicts(swapPreview);
            Assert.All(swapPreview.Rows, r => Assert.False(r.HasConflict));

            RenameApplyResult applied = engine.Apply(swapPreview.Rows, tempDir);
            Assert.True(applied.Success, applied.Error);
            Assert.Equal("beta", File.ReadAllText(fileA));
            Assert.Equal("alpha", File.ReadAllText(fileB));
            Assert.True(engine.CanUndo);

            RenameApplyResult undone = engine.UndoLastBatch();
            Assert.True(undone.Success, undone.Error);
            Assert.Equal("alpha", File.ReadAllText(fileA));
            Assert.Equal("beta", File.ReadAllText(fileB));

            // 2. Regex + ${counter:3} + SnakeCase + CSV export
            var preview = PowerRenameEngine.ComputePreview(
                items,
                new RenameRuleOptions
                {
                    SearchPattern = ".*",
                    ReplacePattern = "img_${counter:3}",
                    UseRegex = true,
                    EnumerateItems = true,
                    EnumerateStart = 1,
                    EnumeratePadding = 3,
                    Scope = RenameScope.NameOnly
                });
            Assert.Equal("img_001.txt", preview.Rows[0].NewName);
            Assert.Equal("img_002.txt", preview.Rows[1].NewName);
            Assert.Contains("OriginalName", PowerRenameEngine.ExportPreviewCsv(preview.Rows));

            // 3. Collision detection when both map to same name
            var collisionPreview = PowerRenameEngine.ComputePreview(
                items,
                new RenameRuleOptions { SearchPattern = ".*", ReplacePattern = "same", UseRegex = true, Scope = RenameScope.NameOnly });
            Assert.True(collisionPreview.ConflictCount > 0);
            Assert.Equal("snake_case_name", CaseConverter.Apply("SnakeCaseName", CaseTransform.SnakeCase));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using Toolbox.Extension.PowerRename.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class PowerRenameCoreTests
{
    [Fact]
    public void RecursiveRename_TracksActualPathsAndUndoesNestedChanges()
    {
        var root = Directory.CreateTempSubdirectory("ToolboxRecursive_");
        try
        {
            string original = Path.Combine(root.FullName, "old", "mid", "old child", "old.txt");
            string renamed = Path.Combine(root.FullName, "new", "mid", "new child", "new.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            File.WriteAllText(original, "unchanged content");
            var options = new RenameRuleOptions
            {
                IncludeFiles = true, IncludeFolders = true, IncludeSubfolders = true,
                SearchPattern = "old", ReplacePattern = "new"
            };
            var (items, _) = PowerRenameEngine.ScanDirectory(root.FullName, options);
            var preview = PowerRenameEngine.ComputePreview(items, options);
            Assert.Equal(3, preview.ChangedCount);
            var parent = preview.Rows.Single(r => r.OriginalName == "old");
            parent.IsSelected = false;
            PowerRenameEngine.RecomputeConflicts(preview);
            Assert.Equal(Path.Combine(root.FullName, "old", "mid", "new child", "new.txt"),
                preview.Rows.Single(r => !r.IsDirectory).NewFullPath);
            parent.IsSelected = true;
            PowerRenameEngine.RecomputeConflicts(preview);
            Assert.Contains(renamed, PowerRenameEngine.ExportPreviewCsv(preview.Rows));

            var engine = new PowerRenameEngine();
            var applied = engine.Apply(preview.Rows, root.FullName);
            Assert.True(applied.Success, applied.Error);
            Assert.Equal("unchanged content", File.ReadAllText(renamed));
            Assert.Contains(new RenameOperation(original, renamed), applied.Record!.Operations);
            // A new file occupies the original folder name. Undo must be reversible and retryable.
            string blocker = Path.Combine(root.FullName, "old");
            File.WriteAllText(blocker, "other file");
            var blocked = engine.UndoLastBatch();
            Assert.False(blocked.Success);
            Assert.True(blocked.RolledBack);
            Assert.Equal("other file", File.ReadAllText(blocker));
            Assert.Equal("unchanged content", File.ReadAllText(renamed));
            Assert.True(engine.CanUndo);
            File.Delete(blocker);
            var undone = engine.UndoLastBatch();
            Assert.True(undone.Success, undone.Error);
            Assert.Equal("unchanged content", File.ReadAllText(original));
            Assert.False(engine.CanUndo);
            Assert.Empty(root.EnumerateFileSystemInfos(".__pr_tmp_*", SearchOption.AllDirectories));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void RecursiveRename_LateCollisionRollsBackCompletedChildren()
    {
        var root = Directory.CreateTempSubdirectory("ToolboxRollback_");
        try
        {
            string oldDir = root.CreateSubdirectory("old").FullName;
            string oldFile = Path.Combine(oldDir, "old.txt");
            File.WriteAllText(oldFile, "keep");
            var options = new RenameRuleOptions
            {
                IncludeFiles = true, IncludeFolders = true, IncludeSubfolders = true,
                SearchPattern = "old", ReplacePattern = "new"
            };
            var preview = PowerRenameEngine.ComputePreview(
                PowerRenameEngine.ScanDirectory(root.FullName, options).Items, options);
            var target = root.CreateSubdirectory("new");
            var engine = new PowerRenameEngine();
            var result = engine.Apply(preview.Rows, root.FullName);
            Assert.False(result.Success);
            Assert.True(result.RolledBack);
            Assert.False(engine.CanUndo);
            Assert.Empty(target.EnumerateFileSystemInfos());
            Assert.Equal("keep", File.ReadAllText(oldFile));
            Assert.Empty(root.EnumerateFileSystemInfos(".__pr_tmp_*", SearchOption.AllDirectories));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("con.report.txt")]
    [InlineData("COM1.tar.gz")]
    [InlineData("nul.txt.bak")]
    public void Preview_FlagsDeviceNamesBeforeTheFirstExtension(string target)
    {
        var preview = PowerRenameEngine.ComputePreview(
            [new RenameItem("sample", "sample", false)],
            new RenameRuleOptions { SearchPattern = "sample", ReplacePattern = target },
            _ => false);
        Assert.Equal(1, preview.ConflictCount);
        Assert.Contains("Reserved", preview.Rows[0].ConflictReason);
    }

    [Fact]
    public void Preview_FormatsSmallestSignedCounter()
    {
        var preview = PowerRenameEngine.ComputePreview([new RenameItem("file", "file", false)],
            new RenameRuleOptions { ReplacePattern = "file_${counter}", EnumerateStart = long.MinValue },
            _ => false);
        Assert.Equal("file_-9223372036854775808", preview.Rows[0].NewName);
    }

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

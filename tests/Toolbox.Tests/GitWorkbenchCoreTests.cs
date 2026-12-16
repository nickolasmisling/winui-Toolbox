using Toolbox.Extension.GitWorkbench.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class GitWorkbenchCoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly GitCliService _git = new();

    public GitWorkbenchCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WinUIToolbox_GitTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                // Clear read-only attributes that git sets on object pack files
                foreach (var file in Directory.EnumerateFiles(_tempDir, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup locks.
        }
    }

    [Fact]
    public void ParsePorcelainV2Status_AndParseUnifiedDiff_HandleBranchAheadBehindRenamesAndLineNumbers()
    {
        const string porcelain = """
            # branch.oid 1234567890abcdef1234567890abcdef12345678
            # branch.head main
            # branch.upstream origin/main
            # branch.ab +2 -1
            1 M. N... 100644 100644 100644 aaaaaaa bbbbbbb src/App.cs
            1 .M N... 100644 100644 100644 aaaaaaa bbbbbbb README.md
            2 R. N... 100644 100644 100644 aaaaaaa bbbbbbb R100 new name.txt	old name.txt
            ? untracked.log
            """;

        var status = GitCliService.ParsePorcelainV2Status(@"C:\repo", porcelain);
        Assert.Equal("main", status.Branch);
        Assert.Equal("origin/main", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(1, status.Behind);
        Assert.False(status.IsDetached);
        Assert.Equal(2, status.StagedFiles.Count);
        Assert.Contains(status.StagedFiles, f => f.Path == "src/App.cs" && f.StatusBadge == "M");
        Assert.Contains(status.StagedFiles, f => f.Path == "new name.txt" && f.OriginalPath == "old name.txt" && f.StatusBadge == "R");
        Assert.Single(status.UnstagedFiles);
        Assert.Equal("README.md", status.UnstagedFiles[0].Path);
        Assert.Single(status.UntrackedFiles);
        Assert.Equal("untracked.log", status.UntrackedFiles[0].Path);

        const string diff = """
            diff --git a/a.txt b/a.txt
            --- a/a.txt
            +++ b/a.txt
            @@ -10,3 +10,4 @@
             context line
            -old line
            +new line 1
            +new line 2
            """;
        var lines = GitCliService.ParseUnifiedDiff(diff);
        Assert.Contains(lines, l => l.Kind == GitDiffLineKind.Hunk);
        var ctx = lines.Single(l => l.Kind == GitDiffLineKind.Context);
        Assert.Equal(10, ctx.OldLineNo);
        Assert.Equal(10, ctx.NewLineNo);
        var rem = lines.Single(l => l.Kind == GitDiffLineKind.Removed);
        Assert.Equal(11, rem.OldLineNo);
        Assert.Null(rem.NewLineNo);
        var added = lines.Where(l => l.Kind == GitDiffLineKind.Added).ToList();
        Assert.Equal(2, added.Count);
        Assert.Equal(11, added[0].NewLineNo);
        Assert.Equal(12, added[1].NewLineNo);
    }

    [Fact]
    public async Task GitCliService_EndToEndDemoRepoWorkflow_DiscoveryStatusDiffStageCommitBranchesStashAndStats()
    {
        if (!await _git.IsGitAvailableAsync())
        {
            return;
        }

        var repoDir = Path.Combine(_tempDir, "demo-repo");
        var created = await _git.CreateDemoRepoAsync(repoDir);
        Assert.True(created.Success, created.Message);

        // FindGitRoot & DiscoverRepositories
        Assert.Equal(Path.GetFullPath(repoDir), _git.FindGitRoot(Path.Combine(repoDir, "src", "AppConfig.json")));
        var discovered = _git.DiscoverRepositories([_tempDir], maxDepth: 2);
        Assert.Contains(Path.GetFullPath(repoDir), discovered);

        // Status reflects staged + unstaged + untracked
        var status = await _git.GetStatusAsync(repoDir);
        Assert.False(status.IsClean);
        Assert.NotEmpty(status.StagedFiles);
        Assert.NotEmpty(status.UnstagedFiles);
        Assert.NotEmpty(status.UntrackedFiles);

        // File diff & side-by-side contents
        var stagedDiff = await _git.GetFileDiffAsync(repoDir, "src/AppConfig.json", staged: true);
        Assert.True(stagedDiff.Additions > 0);
        Assert.NotEmpty(stagedDiff.Lines);

        var sideBySide = await _git.GetFileContentsForSideBySideDiffAsync(repoDir, "src/AppConfig.json", staged: true);
        Assert.Contains("Dark Fluent", sideBySide.LeftContent);
        Assert.Contains("Adaptive Fluent", sideBySide.RightContent);

        // Commit staged change & verify commit log + detail + repo stats
        var commitRes = await _git.CommitAsync(repoDir, "feat: enable adaptive theme and zen mode");
        Assert.True(commitRes.Success, commitRes.Message);

        var log = await _git.GetCommitLogAsync(repoDir, maxCount: 20, search: "adaptive theme");
        Assert.Single(log);
        var detail = await _git.GetCommitDetailAsync(repoDir, log[0].Hash);
        Assert.NotNull(detail);
        Assert.Contains(detail!.ChangedFiles, f => f.Path == "src/AppConfig.json");

        // Branches, stashes, stats
        var branches = await _git.GetBranchesAsync(repoDir);
        Assert.True(branches.Count >= 2);
        Assert.Contains(branches, b => b.Name == "feature/light-theme");

        var stashes = await _git.GetStashesAsync(repoDir);
        Assert.NotEmpty(stashes);

        var stats = await _git.GetRepoStatsAsync(repoDir);
        Assert.True(stats.TotalCommits >= 4);
        Assert.True(stats.TagCount >= 1);
        Assert.True(stats.TopContributors.Count >= 2);

        // Path traversal guard on DiscardFileAsync
        var traversal = await _git.DiscardFileAsync(repoDir, @"..\..\outside.txt", isUntracked: true);
        Assert.False(traversal.Success);
    }
}

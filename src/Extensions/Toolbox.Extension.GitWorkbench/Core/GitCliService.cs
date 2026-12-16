using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.GitWorkbench.Core;

/// <summary>
/// Pure-C# Git CLI facade with zero WinUI/Contracts dependencies.
/// Executes git.exe safely using <see cref="ProcessStartInfo.ArgumentList"/> (no shell interpolation),
/// UTF-8 encoding, and non-interactive environment settings.
/// </summary>
public sealed class GitCliService
{
    private const char RecordSeparator = '\x1E';
    private const char FieldSeparator = '\x1F';
    private const int DefaultTimeoutMs = 20_000;
    private const int MaxDiffLines = 4_000;
    private const long MaxUntrackedPreviewBytes = 512 * 1024;

    private static readonly Regex HunkHeaderRegex = new(
        @"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@",
        RegexOptions.Compiled);

    private static readonly Regex ShortlogRegex = new(
        @"^\s*(\d+)\s+(.+?)\s+<([^>]*)>\s*$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> SkippedScanDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "node_modules", "bin", "obj", "packages",
        "artifacts", "dist", "build", "target", ".nuget", "TestResults",
        "$RECYCLE.BIN", "System Volume Information", "Windows", "Program Files", "Program Files (x86)"
    };

    private readonly string _gitExecutable;

    public GitCliService(string gitExecutable = "git")
    {
        _gitExecutable = string.IsNullOrWhiteSpace(gitExecutable) ? "git" : gitExecutable.Trim();
    }

    /// <summary>
    /// Returns default local roots that commonly contain Git repositories on Windows.
    /// </summary>
    public static IReadOnlyList<string> GetDefaultSearchRoots()
    {
        var roots = new List<string>
        {
            @"C:\projects",
            @"C:\code",
            @"C:\dev"
        };

        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                roots.Add(Path.Combine(userProfile, "source", "repos"));
                roots.Add(Path.Combine(userProfile, "projects"));
                roots.Add(Path.Combine(userProfile, "code"));
            }
        }
        catch
        {
            // Ignore profile lookup failures in restricted environments.
        }

        return roots
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Walks upward from <paramref name="path"/> (file or folder) to locate the enclosing Git repository root.
    /// Supports both standard <c>.git</c> directories and worktree/submodule <c>.git</c> pointer files.
    /// </summary>
    public string? FindGitRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(path.Trim());
        }
        catch
        {
            return null;
        }

        if (File.Exists(candidate))
        {
            candidate = Path.GetDirectoryName(candidate) ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
        {
            return null;
        }

        DirectoryInfo? current = new DirectoryInfo(candidate);
        while (current is not null)
        {
            if (HasGitMarker(current.FullName))
            {
                return TrimTrailingSeparators(current.FullName);
            }

            current = current.Parent;
        }

        return null;
    }

    /// <summary>
    /// Scans <paramref name="searchRoots"/> up to <paramref name="maxDepth"/> levels deep for Git repositories.
    /// </summary>
    public IReadOnlyList<string> DiscoverRepositories(IEnumerable<string> searchRoots, int maxDepth = 2)
    {
        if (searchRoots is null)
        {
            return Array.Empty<string>();
        }

        int clampedDepth = Math.Clamp(maxDepth, 0, 4);
        var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawRoot in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot))
            {
                continue;
            }

            string normalizedRoot;
            try
            {
                normalizedRoot = TrimTrailingSeparators(Path.GetFullPath(rawRoot.Trim()));
            }
            catch
            {
                continue;
            }

            if (!Directory.Exists(normalizedRoot))
            {
                continue;
            }

            ScanDirectoryForRepos(normalizedRoot, 0, clampedDepth, discovered);
        }

        return discovered
            .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<bool> IsGitAvailableAsync(CancellationToken ct = default)
    {
        GitCommandResult result = await RunGitRawAsync(
            workingDirectory: Directory.GetCurrentDirectory(),
            args: new[] { "--version" },
            includeSafeConfig: false,
            ct: ct,
            timeoutMs: 5_000);
        return result.Success;
    }

    public async Task<GitCommandResult> InitRepoAsync(string folderPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return FailureResult("Target folder does not exist.");
        }

        return await RunGitAsync(folderPath, new[] { "init" }, ct);
    }

    /// <summary>
    /// Creates an isolated sample Git repository populated with realistic commits, branches,
    /// tags, a stash, staged changes, unstaged edits, and an untracked file for instant exploration.
    /// </summary>
    public async Task<GitCommandResult> CreateDemoRepoAsync(string targetDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            return FailureResult("Target directory is required.");
        }

        string fullDir = TrimTrailingSeparators(Path.GetFullPath(targetDir.Trim()));
        if (HasGitMarker(fullDir))
        {
            return new GitCommandResult
            {
                Success = true,
                ExitCode = 0,
                StdOut = fullDir
            };
        }

        try
        {
            Directory.CreateDirectory(fullDir);
            GitCommandResult init = await RunGitAsync(fullDir, new[] { "init", "-b", "main" }, ct);
            if (!init.Success)
            {
                init = await RunGitAsync(fullDir, new[] { "init" }, ct);
                if (!init.Success)
                {
                    return init;
                }
            }

            await RunGitAsync(fullDir, new[] { "config", "user.name", "Alex Rivera" }, ct);
            await RunGitAsync(fullDir, new[] { "config", "user.email", "alex@winuitoolbox.dev" }, ct);

            Directory.CreateDirectory(Path.Combine(fullDir, "src"));
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "README.md"),
                "# WinUI Toolbox Demo Repository\n\nSample Git repository created by Git Workbench.\n\n## Features\n- Live staging & commits\n- Color-coded unified diffs\n- Searchable commit history\n",
                new UTF8Encoding(false),
                ct);
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "AppConfig.json"),
                "{\n  \"appName\": \"WinUI Toolbox\",\n  \"theme\": \"Dark Fluent\",\n  \"autoRefreshSeconds\": 10\n}\n",
                new UTF8Encoding(false),
                ct);

            await StageAllAsync(fullDir, ct);
            GitCommandResult c1 = await CommitAsync(fullDir, "chore: initial repository scaffold", ct);
            if (!c1.Success)
            {
                return c1;
            }

            await RunGitAsync(fullDir, new[] { "tag", "v1.0.0" }, ct);

            // Second commit on main by a second contributor for rich contributor insights
            await RunGitAsync(fullDir, new[] { "config", "user.name", "Samira Patel" }, ct);
            await RunGitAsync(fullDir, new[] { "config", "user.email", "samira@winuitoolbox.dev" }, ct);
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "DiffEngine.cs"),
                "namespace Demo;\n\npublic sealed class DiffEngine\n{\n    public int ComputeScore(int added, int removed) => added + removed;\n}\n",
                new UTF8Encoding(false),
                ct);
            await StageAllAsync(fullDir, ct);
            await CommitAsync(fullDir, "feat: add DiffEngine scoring helper", ct);

            // Create a feature branch with a commit, then return to main
            await RunGitAsync(fullDir, new[] { "config", "user.name", "Alex Rivera" }, ct);
            await RunGitAsync(fullDir, new[] { "config", "user.email", "alex@winuitoolbox.dev" }, ct);
            string baseBranch = (await GetStatusAsync(fullDir, ct)).Branch;
            await CreateBranchAsync(fullDir, "feature/light-theme", checkout: true, ct);
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "ThemeTokens.json"),
                "{\n  \"surface\": \"#FAFAFC\",\n  \"accent\": \"#0067C0\"\n}\n",
                new UTF8Encoding(false),
                ct);
            await StageAllAsync(fullDir, ct);
            await CommitAsync(fullDir, "feat(theme): add Light Fluent design tokens", ct);
            await CheckoutBranchAsync(fullDir, baseBranch, isRemote: false, ct);

            // Third commit on base branch
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "README.md"),
                "# WinUI Toolbox Demo Repository\n\nSample Git repository created by Git Workbench.\n\n## Features\n- Live staging & commits\n- Color-coded unified diffs\n- Searchable commit history\n- Branch, stash & contributor insights\n",
                new UTF8Encoding(false),
                ct);
            await StageAllAsync(fullDir, ct);
            await CommitAsync(fullDir, "docs: document branch & contributor insights", ct);

            // Create 1 stash entry
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "DiffEngine.cs"),
                "namespace Demo;\n\npublic sealed class DiffEngine\n{\n    // WIP stashed experiment\n    public int ComputeScore(int added, int removed) => (added * 2) + removed;\n}\n",
                new UTF8Encoding(false),
                ct);
            await StashPushAsync(fullDir, "WIP: weighted diff scoring prototype", includeUntracked: false, ct);

            // Leave 1 staged change, 1 unstaged modification, and 1 untracked file so Changes & Diff lights up!
            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "AppConfig.json"),
                "{\n  \"appName\": \"WinUI Toolbox\",\n  \"theme\": \"Adaptive Fluent\",\n  \"autoRefreshSeconds\": 5,\n  \"enableZenMode\": true\n}\n",
                new UTF8Encoding(false),
                ct);
            await StageFileAsync(fullDir, "src/AppConfig.json", ct);

            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "src", "DiffEngine.cs"),
                "namespace Demo;\n\npublic sealed class DiffEngine\n{\n    public int ComputeScore(int added, int removed)\n    {\n        return Math.Max(0, added) + Math.Max(0, removed);\n    }\n\n    public string FormatSummary(int added, int removed) => $\"+{added} -{removed}\";\n}\n",
                new UTF8Encoding(false),
                ct);

            await File.WriteAllTextAsync(
                Path.Combine(fullDir, "CHANGELOG.md"),
                "# Changelog\n\n## Unreleased\n- Added Git Workbench interactive demo\n",
                new UTF8Encoding(false),
                ct);

            return new GitCommandResult
            {
                Success = true,
                ExitCode = 0,
                StdOut = fullDir
            };
        }
        catch (Exception ex)
        {
            return FailureResult($"Failed to create demo repository: {ex.Message}");
        }
    }

    public async Task<GitRepoStatus> GetStatusAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        GitCommandResult result = await RunGitAsync(
            normalizedRoot,
            new[] { "status", "--porcelain=v2", "--branch", "-uall" },
            ct);

        if (!result.Success)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(result.Message)
                    ? $"Failed to inspect git status for '{normalizedRoot}'."
                    : result.Message);
        }

        return ParsePorcelainV2Status(normalizedRoot, result.StdOut);
    }

    public async Task<GitDiffResult> GetFileDiffAsync(
        string repoRoot,
        string relativePath,
        bool staged,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string gitPath = NormalizeGitRelativePath(relativePath);
        if (string.IsNullOrWhiteSpace(gitPath))
        {
            return new GitDiffResult { RelativePath = string.Empty, IsStaged = staged };
        }

        var args = new List<string> { "diff" };
        if (staged)
        {
            args.Add("--cached");
        }

        args.Add("--no-ext-diff");
        args.Add("--unified=3");
        args.Add("--");
        args.Add(gitPath);

        GitCommandResult result = await RunGitAsync(normalizedRoot, args, ct);
        string rawDiff = result.StdOut;

        // Untracked files produce empty output from `git diff`; synthesize an added-file unified diff preview.
        if (string.IsNullOrWhiteSpace(rawDiff) && !staged)
        {
            GitDiffResult? untrackedPreview = await TryBuildUntrackedFileDiffAsync(normalizedRoot, gitPath, ct);
            if (untrackedPreview is not null)
            {
                return untrackedPreview;
            }
        }

        IReadOnlyList<GitDiffLine> lines = ParseUnifiedDiff(rawDiff, MaxDiffLines, out bool truncated, out bool isBinary, out int additions, out int deletions);

        return new GitDiffResult
        {
            RelativePath = gitPath,
            IsStaged = staged,
            IsBinary = isBinary,
            IsTruncated = truncated,
            Additions = additions,
            Deletions = deletions,
            Lines = lines
        };
    }

    /// <summary>
    /// Retrieves left/right file snapshots for side-by-side comparison (e.g. feeding DevTools Diff Viewer).
    /// </summary>
    public async Task<GitSideBySideContents> GetFileContentsForSideBySideDiffAsync(
        string repoRoot,
        string relativePath,
        bool staged,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string gitPath = NormalizeGitRelativePath(relativePath);
        string fileName = Path.GetFileName(gitPath);

        if (staged)
        {
            string headContent = await TryReadGitObjectTextAsync(normalizedRoot, $"HEAD:{gitPath}", ct);
            string indexContent = await TryReadGitObjectTextAsync(normalizedRoot, $":{gitPath}", ct);
            return new GitSideBySideContents
            {
                RelativePath = gitPath,
                LeftLabel = $"HEAD · {fileName}",
                LeftContent = headContent,
                RightLabel = $"Staged · {fileName}",
                RightContent = indexContent
            };
        }

        string baseContent = await TryReadGitObjectTextAsync(normalizedRoot, $":{gitPath}", ct);
        if (string.IsNullOrEmpty(baseContent))
        {
            baseContent = await TryReadGitObjectTextAsync(normalizedRoot, $"HEAD:{gitPath}", ct);
        }

        string workTreeContent = string.Empty;
        string? fullPath = TryResolvePathInsideRepo(normalizedRoot, gitPath);
        if (fullPath is not null && File.Exists(fullPath))
        {
            try
            {
                workTreeContent = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct);
            }
            catch
            {
                workTreeContent = string.Empty;
            }
        }

        return new GitSideBySideContents
        {
            RelativePath = gitPath,
            LeftLabel = $"Index · {fileName}",
            LeftContent = baseContent,
            RightLabel = $"Working Tree · {fileName}",
            RightContent = workTreeContent
        };
    }

    public Task<GitCommandResult> StageFileAsync(string repoRoot, string relativePath, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string gitPath = NormalizeGitRelativePath(relativePath);
        return RunGitAsync(normalizedRoot, new[] { "add", "--", gitPath }, ct);
    }

    public async Task<GitCommandResult> UnstageFileAsync(string repoRoot, string relativePath, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string gitPath = NormalizeGitRelativePath(relativePath);

        // `git restore --staged` works cleanly for repos with HEAD; on unborn repos (0 commits) fall back to `git rm --cached`.
        bool hasHead = await HasHeadCommitAsync(normalizedRoot, ct);
        if (!hasHead)
        {
            return await RunGitAsync(normalizedRoot, new[] { "rm", "--cached", "--quiet", "--", gitPath }, ct);
        }

        GitCommandResult restore = await RunGitAsync(normalizedRoot, new[] { "restore", "--staged", "--", gitPath }, ct);
        if (restore.Success)
        {
            return restore;
        }

        return await RunGitAsync(normalizedRoot, new[] { "reset", "HEAD", "--", gitPath }, ct);
    }

    public Task<GitCommandResult> StageAllAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        return RunGitAsync(normalizedRoot, new[] { "add", "-A" }, ct);
    }

    public async Task<GitCommandResult> UnstageAllAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        bool hasHead = await HasHeadCommitAsync(normalizedRoot, ct);
        if (!hasHead)
        {
            GitCommandResult rmResult = await RunGitAsync(normalizedRoot, new[] { "rm", "-r", "--cached", "--quiet", "." }, ct);
            return rmResult;
        }

        return await RunGitAsync(normalizedRoot, new[] { "reset" }, ct);
    }

    public async Task<GitCommandResult> DiscardFileAsync(
        string repoRoot,
        string relativePath,
        bool isUntracked = false,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string gitPath = NormalizeGitRelativePath(relativePath);

        if (isUntracked)
        {
            string? fullPath = TryResolvePathInsideRepo(normalizedRoot, gitPath);
            if (fullPath is null)
            {
                return FailureResult("Refused to delete path outside repository root.");
            }

            try
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
                else if (Directory.Exists(fullPath))
                {
                    Directory.Delete(fullPath, recursive: true);
                }

                return new GitCommandResult
                {
                    Success = true,
                    ExitCode = 0,
                    StdOut = $"Removed untracked path '{gitPath}'."
                };
            }
            catch (Exception ex)
            {
                return FailureResult($"Could not remove untracked file '{gitPath}': {ex.Message}");
            }
        }

        GitCommandResult checkout = await RunGitAsync(normalizedRoot, new[] { "checkout", "--", gitPath }, ct);
        if (checkout.Success)
        {
            return checkout;
        }

        return await RunGitAsync(normalizedRoot, new[] { "restore", "--worktree", "--", gitPath }, ct);
    }

    public Task<GitCommandResult> CommitAsync(string repoRoot, string message, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string trimmed = message?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return Task.FromResult(FailureResult("Commit message cannot be empty."));
        }

        return RunGitAsync(normalizedRoot, new[] { "commit", "-m", trimmed }, ct);
    }

    public async Task<IReadOnlyList<GitCommitEntry>> GetCommitLogAsync(
        string repoRoot,
        int maxCount = 100,
        string? search = null,
        string? author = null,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        int clampedMax = Math.Clamp(maxCount, 1, 500);
        const string logFormat = "--format=%x1e%H%x1f%h%x1f%an%x1f%ae%x1f%ar%x1f%aI%x1f%D%x1f%P%x1f%s%x1f%b";

        string trimmedSearch = search?.Trim() ?? string.Empty;
        string trimmedAuthor = author?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(trimmedSearch))
        {
            var args = new List<string> { "log", "-n", clampedMax.ToString(CultureInfo.InvariantCulture), logFormat };
            if (!string.IsNullOrEmpty(trimmedAuthor))
            {
                args.Add("--regexp-ignore-case");
                args.Add($"--author={trimmedAuthor}");
            }

            GitCommandResult result = await RunGitAsync(normalizedRoot, args, ct);
            if (!result.Success)
            {
                return Array.Empty<GitCommitEntry>();
            }

            return ParseCommitLogOutput(result.StdOut);
        }

        // Combined search across commit message (--grep), author (--author), and SHA prefix.
        var merged = new List<GitCommitEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void MergeRange(IEnumerable<GitCommitEntry> entries)
        {
            foreach (GitCommitEntry entry in entries)
            {
                if (!string.IsNullOrEmpty(entry.Hash) && seen.Add(entry.Hash))
                {
                    merged.Add(entry);
                }
            }
        }

        // 1. Direct SHA lookup if search looks like a hex commit hash prefix.
        if (IsHexHashPrefix(trimmedSearch))
        {
            var shaArgs = new List<string> { "log", "-n", "1", logFormat, trimmedSearch };
            GitCommandResult shaRes = await RunGitAsync(normalizedRoot, shaArgs, ct);
            if (shaRes.Success)
            {
                IReadOnlyList<GitCommitEntry> shaMatches = ParseCommitLogOutput(shaRes.StdOut);
                if (!string.IsNullOrEmpty(trimmedAuthor))
                {
                    shaMatches = shaMatches
                        .Where(c => c.AuthorName.Contains(trimmedAuthor, StringComparison.OrdinalIgnoreCase) ||
                                    c.AuthorEmail.Contains(trimmedAuthor, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                MergeRange(shaMatches);
            }
        }

        // 2. Message grep match.
        var grepArgs = new List<string>
        {
            "log",
            "-n",
            clampedMax.ToString(CultureInfo.InvariantCulture),
            "--regexp-ignore-case",
            "--fixed-strings",
            $"--grep={trimmedSearch}",
            logFormat
        };
        if (!string.IsNullOrEmpty(trimmedAuthor))
        {
            grepArgs.Add($"--author={trimmedAuthor}");
        }

        GitCommandResult grepRes = await RunGitAsync(normalizedRoot, grepArgs, ct);
        if (grepRes.Success)
        {
            MergeRange(ParseCommitLogOutput(grepRes.StdOut));
        }

        // 3. Author match when no explicit separate author filter was supplied.
        if (string.IsNullOrEmpty(trimmedAuthor))
        {
            var authorArgs = new List<string>
            {
                "log",
                "-n",
                clampedMax.ToString(CultureInfo.InvariantCulture),
                "--regexp-ignore-case",
                $"--author={trimmedSearch}",
                logFormat
            };
            GitCommandResult authorRes = await RunGitAsync(normalizedRoot, authorArgs, ct);
            if (authorRes.Success)
            {
                MergeRange(ParseCommitLogOutput(authorRes.StdOut));
            }
        }

        return merged
            .OrderByDescending(c => c.IsoDate, StringComparer.Ordinal)
            .Take(clampedMax)
            .ToList();
    }

    public async Task<GitCommitDetail?> GetCommitDetailAsync(
        string repoRoot,
        string hash,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string trimmedHash = hash?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedHash))
        {
            return null;
        }

        const string metaFormat = "--format=%x1e%H%x1f%h%x1f%an%x1f%ae%x1f%ar%x1f%aI%x1f%D%x1f%P%x1f%s%x1f%b";

        Task<GitCommandResult> metaTask = RunGitAsync(normalizedRoot, new[] { "show", "-s", metaFormat, trimmedHash }, ct);
        Task<GitCommandResult> nameStatusTask = RunGitAsync(normalizedRoot, new[] { "show", "--name-status", "--format=", trimmedHash }, ct);
        Task<GitCommandResult> numstatTask = RunGitAsync(normalizedRoot, new[] { "show", "--numstat", "--format=", trimmedHash }, ct);
        Task<GitCommandResult> patchTask = RunGitAsync(normalizedRoot, new[] { "show", "--format=", "--patch", "--no-ext-diff", "--unified=3", trimmedHash }, ct);

        await Task.WhenAll(metaTask, nameStatusTask, numstatTask, patchTask);

        GitCommandResult metaRes = metaTask.Result;
        if (!metaRes.Success)
        {
            return null;
        }

        GitCommitEntry? commit = ParseCommitLogOutput(metaRes.StdOut).FirstOrDefault();
        if (commit is null)
        {
            return null;
        }

        IReadOnlyList<GitCommitFileStat> changedFiles = ParseCommitFileStats(
            nameStatusTask.Result.Success ? nameStatusTask.Result.StdOut : string.Empty,
            numstatTask.Result.Success ? numstatTask.Result.StdOut : string.Empty);

        IReadOnlyList<GitDiffLine> diffLines = ParseUnifiedDiff(
            patchTask.Result.Success ? patchTask.Result.StdOut : string.Empty,
            MaxDiffLines,
            out bool truncated,
            out _,
            out int diffAdds,
            out int diffDels);

        int totalAdds = changedFiles.Count > 0 ? changedFiles.Sum(f => f.Additions) : diffAdds;
        int totalDels = changedFiles.Count > 0 ? changedFiles.Sum(f => f.Deletions) : diffDels;

        return new GitCommitDetail
        {
            Commit = commit,
            ChangedFiles = changedFiles,
            DiffLines = diffLines,
            TotalAdditions = totalAdds,
            TotalDeletions = totalDels,
            IsDiffTruncated = truncated
        };
    }

    public async Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        const string format = "--format=%(HEAD)%1f%(refname:short)%1f%(refname)%1f%(upstream:short)%1f%(committerdate:relative)%1f%(objectname:short)%1f%(contents:subject)";
        GitCommandResult result = await RunGitAsync(
            normalizedRoot,
            new[] { "for-each-ref", "--sort=-committerdate", format, "refs/heads", "refs/remotes" },
            ct);

        if (!result.Success)
        {
            return Array.Empty<GitBranchInfo>();
        }

        return ParseBranchesOutput(result.StdOut);
    }

    public async Task<GitCommandResult> CheckoutBranchAsync(
        string repoRoot,
        string branchName,
        bool isRemote = false,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string trimmed = branchName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return FailureResult("Branch name cannot be empty.");
        }

        if (isRemote)
        {
            GitCommandResult trackResult = await RunGitAsync(normalizedRoot, new[] { "checkout", "--track", trimmed }, ct);
            if (trackResult.Success)
            {
                return trackResult;
            }

            // If local branch with matching short name already exists, switch to it directly.
            int slash = trimmed.IndexOf('/');
            if (slash > 0 && slash < trimmed.Length - 1)
            {
                string localShort = trimmed[(slash + 1)..];
                GitCommandResult localResult = await RunGitAsync(normalizedRoot, new[] { "checkout", localShort }, ct);
                if (localResult.Success)
                {
                    return localResult;
                }
            }

            return trackResult;
        }

        return await RunGitAsync(normalizedRoot, new[] { "checkout", trimmed }, ct);
    }

    public Task<GitCommandResult> CreateBranchAsync(
        string repoRoot,
        string branchName,
        bool checkout = true,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        string trimmed = branchName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Any(char.IsWhiteSpace) || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return Task.FromResult(FailureResult("Invalid branch name. Avoid spaces and '..'."));
        }

        return checkout
            ? RunGitAsync(normalizedRoot, new[] { "checkout", "-b", trimmed }, ct)
            : RunGitAsync(normalizedRoot, new[] { "branch", trimmed }, ct);
    }

    public async Task<IReadOnlyList<GitStashEntry>> GetStashesAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        GitCommandResult result = await RunGitAsync(
            normalizedRoot,
            new[] { "stash", "list", "--format=%gd%x1f%ar%x1f%gs" },
            ct);

        if (!result.Success)
        {
            return Array.Empty<GitStashEntry>();
        }

        return ParseStashesOutput(result.StdOut);
    }

    public Task<GitCommandResult> StashPushAsync(
        string repoRoot,
        string? message = null,
        bool includeUntracked = true,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        var args = new List<string> { "stash", "push" };
        if (includeUntracked)
        {
            args.Add("-u");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-m");
            args.Add(message.Trim());
        }

        return RunGitAsync(normalizedRoot, args, ct);
    }

    public Task<GitCommandResult> StashPopAsync(
        string repoRoot,
        string? stashRef = null,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        var args = new List<string> { "stash", "pop" };
        if (!string.IsNullOrWhiteSpace(stashRef))
        {
            args.Add(stashRef.Trim());
        }

        return RunGitAsync(normalizedRoot, args, ct);
    }

    public Task<GitCommandResult> StashApplyAsync(
        string repoRoot,
        string? stashRef = null,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        var args = new List<string> { "stash", "apply" };
        if (!string.IsNullOrWhiteSpace(stashRef))
        {
            args.Add(stashRef.Trim());
        }

        return RunGitAsync(normalizedRoot, args, ct);
    }

    public Task<GitCommandResult> StashDropAsync(
        string repoRoot,
        string stashRef,
        CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);
        if (string.IsNullOrWhiteSpace(stashRef))
        {
            return Task.FromResult(FailureResult("Stash reference cannot be empty."));
        }

        return RunGitAsync(normalizedRoot, new[] { "stash", "drop", stashRef.Trim() }, ct);
    }

    public async Task<GitRepoStats> GetRepoStatsAsync(string repoRoot, CancellationToken ct = default)
    {
        string normalizedRoot = EnsureValidRepoRoot(repoRoot);

        Task<GitCommandResult> commitCountTask = RunGitAsync(normalizedRoot, new[] { "rev-list", "--count", "HEAD" }, ct);
        Task<GitCommandResult> refsTask = RunGitAsync(normalizedRoot, new[] { "for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes" }, ct);
        Task<GitCommandResult> tagsTask = RunGitAsync(normalizedRoot, new[] { "tag", "--list" }, ct);
        Task<GitCommandResult> stashesTask = RunGitAsync(normalizedRoot, new[] { "stash", "list" }, ct);
        Task<GitCommandResult> shortlogTask = RunGitAsync(normalizedRoot, new[] { "shortlog", "-sne", "HEAD" }, ct);

        await Task.WhenAll(commitCountTask, refsTask, tagsTask, stashesTask, shortlogTask);

        int totalCommits = 0;
        if (commitCountTask.Result.Success)
        {
            _ = int.TryParse(commitCountTask.Result.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out totalCommits);
        }

        int localBranches = 0;
        int remoteBranches = 0;
        if (refsTask.Result.Success)
        {
            foreach (string rawLine in SplitLines(refsTask.Result.StdOut))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("refs/heads/", StringComparison.Ordinal))
                {
                    localBranches++;
                }
                else if (line.StartsWith("refs/remotes/", StringComparison.Ordinal) &&
                         !line.EndsWith("/HEAD", StringComparison.Ordinal))
                {
                    remoteBranches++;
                }
            }
        }

        int tagCount = tagsTask.Result.Success
            ? SplitLines(tagsTask.Result.StdOut).Count(l => !string.IsNullOrWhiteSpace(l))
            : 0;

        int stashCount = stashesTask.Result.Success
            ? SplitLines(stashesTask.Result.StdOut).Count(l => !string.IsNullOrWhiteSpace(l))
            : 0;

        IReadOnlyList<GitContributorStat> contributors = shortlogTask.Result.Success
            ? ParseContributorsOutput(shortlogTask.Result.StdOut, totalCommits)
            : Array.Empty<GitContributorStat>();

        return new GitRepoStats
        {
            TotalCommits = totalCommits,
            BranchCount = localBranches,
            RemoteBranchCount = remoteBranches,
            TagCount = tagCount,
            StashCount = stashCount,
            TopContributors = contributors
        };
    }

    // =========================================================================
    // Pure Static Parsers (100% deterministic & unit-testable)
    // =========================================================================

    public static GitRepoStatus ParsePorcelainV2Status(string repoRoot, string porcelainOutput)
    {
        string branch = "(unknown)";
        string? upstream = null;
        string? headOid = null;
        int ahead = 0;
        int behind = 0;
        bool isDetached = false;
        bool isUnborn = false;

        var staged = new List<GitFileChange>();
        var unstaged = new List<GitFileChange>();
        var untracked = new List<GitFileChange>();

        foreach (string rawLine in SplitLines(porcelainOutput))
        {
            if (string.IsNullOrEmpty(rawLine))
            {
                continue;
            }

            if (rawLine.StartsWith("# ", StringComparison.Ordinal))
            {
                if (rawLine.StartsWith("# branch.oid ", StringComparison.Ordinal))
                {
                    string oid = rawLine["# branch.oid ".Length..].Trim();
                    if (string.Equals(oid, "(initial)", StringComparison.Ordinal))
                    {
                        isUnborn = true;
                        headOid = null;
                    }
                    else
                    {
                        headOid = oid;
                    }
                }
                else if (rawLine.StartsWith("# branch.head ", StringComparison.Ordinal))
                {
                    string head = rawLine["# branch.head ".Length..].Trim();
                    if (string.Equals(head, "(detached)", StringComparison.Ordinal))
                    {
                        isDetached = true;
                        branch = !string.IsNullOrEmpty(headOid) && headOid.Length >= 7
                            ? $"HEAD ({headOid[..7]})"
                            : "HEAD (detached)";
                    }
                    else
                    {
                        branch = head;
                    }
                }
                else if (rawLine.StartsWith("# branch.upstream ", StringComparison.Ordinal))
                {
                    upstream = rawLine["# branch.upstream ".Length..].Trim();
                }
                else if (rawLine.StartsWith("# branch.ab ", StringComparison.Ordinal))
                {
                    string ab = rawLine["# branch.ab ".Length..].Trim();
                    string[] parts = ab.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        _ = int.TryParse(parts[0].TrimStart('+', '-'), NumberStyles.Integer, CultureInfo.InvariantCulture, out ahead);
                        _ = int.TryParse(parts[1].TrimStart('+', '-'), NumberStyles.Integer, CultureInfo.InvariantCulture, out behind);
                    }
                }

                continue;
            }

            if (rawLine.StartsWith("1 ", StringComparison.Ordinal))
            {
                // 1 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <path>
                if (TryExtractAfterSpaceCount(rawLine, 8, out string path) && rawLine.Length >= 4)
                {
                    char x = rawLine[2];
                    char y = rawLine[3];
                    string cleanPath = UnquoteGitPath(path);

                    if (x != '.')
                    {
                        staged.Add(new GitFileChange
                        {
                            Path = cleanPath,
                            IndexStatus = x,
                            WorkTreeStatus = y == '.' ? ' ' : y,
                            IsStaged = true,
                            StatusBadge = x.ToString()
                        });
                    }

                    if (y != '.')
                    {
                        unstaged.Add(new GitFileChange
                        {
                            Path = cleanPath,
                            IndexStatus = x == '.' ? ' ' : x,
                            WorkTreeStatus = y,
                            IsStaged = false,
                            StatusBadge = y.ToString()
                        });
                    }
                }
            }
            else if (rawLine.StartsWith("2 ", StringComparison.Ordinal))
            {
                // 2 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <X><score> <path>\t<origPath>
                if (TryExtractAfterSpaceCount(rawLine, 9, out string pathsPart) && rawLine.Length >= 4)
                {
                    char x = rawLine[2];
                    char y = rawLine[3];
                    int tabIdx = pathsPart.IndexOf('\t');
                    string newPath = tabIdx >= 0 ? UnquoteGitPath(pathsPart[..tabIdx]) : UnquoteGitPath(pathsPart);
                    string? origPath = tabIdx >= 0 ? UnquoteGitPath(pathsPart[(tabIdx + 1)..]) : null;

                    if (x != '.')
                    {
                        staged.Add(new GitFileChange
                        {
                            Path = newPath,
                            OriginalPath = origPath,
                            IndexStatus = x,
                            WorkTreeStatus = y == '.' ? ' ' : y,
                            IsStaged = true,
                            StatusBadge = x.ToString()
                        });
                    }

                    if (y != '.')
                    {
                        unstaged.Add(new GitFileChange
                        {
                            Path = newPath,
                            OriginalPath = origPath,
                            IndexStatus = x == '.' ? ' ' : x,
                            WorkTreeStatus = y,
                            IsStaged = false,
                            StatusBadge = y.ToString()
                        });
                    }
                }
            }
            else if (rawLine.StartsWith("u ", StringComparison.Ordinal))
            {
                // u <XY> <sub> <m1> <m2> <m3> <mW> <h1> <h2> <h3> <path>
                if (TryExtractAfterSpaceCount(rawLine, 10, out string path) && rawLine.Length >= 4)
                {
                    char x = rawLine[2];
                    char y = rawLine[3];
                    unstaged.Add(new GitFileChange
                    {
                        Path = UnquoteGitPath(path),
                        IndexStatus = x,
                        WorkTreeStatus = y,
                        IsStaged = false,
                        StatusBadge = "U"
                    });
                }
            }
            else if (rawLine.StartsWith("? ", StringComparison.Ordinal))
            {
                string path = UnquoteGitPath(rawLine[2..]);
                if (!string.IsNullOrEmpty(path))
                {
                    untracked.Add(new GitFileChange
                    {
                        Path = path,
                        IndexStatus = '?',
                        WorkTreeStatus = '?',
                        IsStaged = false,
                        StatusBadge = "?"
                    });
                }
            }
        }

        return new GitRepoStatus
        {
            RepoRoot = repoRoot,
            Branch = branch,
            Upstream = upstream,
            Ahead = ahead,
            Behind = behind,
            IsDetached = isDetached,
            IsUnborn = isUnborn,
            HeadOid = headOid,
            StagedFiles = staged,
            UnstagedFiles = unstaged,
            UntrackedFiles = untracked
        };
    }

    public static IReadOnlyList<GitDiffLine> ParseUnifiedDiff(string rawDiff, int maxLines = MaxDiffLines)
    {
        return ParseUnifiedDiff(rawDiff, maxLines, out _, out _, out _, out _);
    }

    public static IReadOnlyList<GitDiffLine> ParseUnifiedDiff(
        string rawDiff,
        int maxLines,
        out bool isTruncated,
        out bool isBinary,
        out int additions,
        out int deletions)
    {
        isTruncated = false;
        isBinary = false;
        additions = 0;
        deletions = 0;

        if (string.IsNullOrEmpty(rawDiff))
        {
            return Array.Empty<GitDiffLine>();
        }

        var lines = new List<GitDiffLine>();
        int oldLine = 0;
        int newLine = 0;
        bool inHunk = false;

        foreach (string rawLine in SplitLines(rawDiff))
        {
            if (lines.Count >= maxLines)
            {
                isTruncated = true;
                break;
            }

            if (rawLine.StartsWith("Binary files ", StringComparison.Ordinal) ||
                rawLine.StartsWith("GIT binary patch", StringComparison.Ordinal))
            {
                isBinary = true;
                inHunk = false;
                lines.Add(new GitDiffLine { Kind = GitDiffLineKind.Header, Text = rawLine });
                continue;
            }

            if (rawLine.StartsWith("diff --git ", StringComparison.Ordinal) ||
                rawLine.StartsWith("index ", StringComparison.Ordinal) ||
                rawLine.StartsWith("new file mode ", StringComparison.Ordinal) ||
                rawLine.StartsWith("deleted file mode ", StringComparison.Ordinal) ||
                rawLine.StartsWith("old mode ", StringComparison.Ordinal) ||
                rawLine.StartsWith("new mode ", StringComparison.Ordinal) ||
                rawLine.StartsWith("similarity index ", StringComparison.Ordinal) ||
                rawLine.StartsWith("rename from ", StringComparison.Ordinal) ||
                rawLine.StartsWith("rename to ", StringComparison.Ordinal) ||
                rawLine.StartsWith("copy from ", StringComparison.Ordinal) ||
                rawLine.StartsWith("copy to ", StringComparison.Ordinal) ||
                rawLine.StartsWith("--- ", StringComparison.Ordinal) ||
                rawLine.StartsWith("+++ ", StringComparison.Ordinal))
            {
                inHunk = false;
                lines.Add(new GitDiffLine { Kind = GitDiffLineKind.Header, Text = rawLine });
                continue;
            }

            if (rawLine.StartsWith("@@ ", StringComparison.Ordinal))
            {
                Match m = HunkHeaderRegex.Match(rawLine);
                if (m.Success)
                {
                    _ = int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out oldLine);
                    _ = int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out newLine);
                }

                inHunk = true;
                lines.Add(new GitDiffLine { Kind = GitDiffLineKind.Hunk, Text = rawLine });
                continue;
            }

            if (inHunk)
            {
                if (rawLine.StartsWith('+'))
                {
                    additions++;
                    lines.Add(new GitDiffLine
                    {
                        Kind = GitDiffLineKind.Added,
                        OldLineNo = null,
                        NewLineNo = newLine++,
                        Text = rawLine[1..]
                    });
                    continue;
                }

                if (rawLine.StartsWith('-'))
                {
                    deletions++;
                    lines.Add(new GitDiffLine
                    {
                        Kind = GitDiffLineKind.Removed,
                        OldLineNo = oldLine++,
                        NewLineNo = null,
                        Text = rawLine[1..]
                    });
                    continue;
                }

                if (rawLine.StartsWith(' '))
                {
                    lines.Add(new GitDiffLine
                    {
                        Kind = GitDiffLineKind.Context,
                        OldLineNo = oldLine++,
                        NewLineNo = newLine++,
                        Text = rawLine[1..]
                    });
                    continue;
                }

                if (rawLine.StartsWith('\\'))
                {
                    lines.Add(new GitDiffLine { Kind = GitDiffLineKind.Header, Text = rawLine });
                    continue;
                }
            }

            if (!string.IsNullOrEmpty(rawLine))
            {
                lines.Add(new GitDiffLine { Kind = GitDiffLineKind.Header, Text = rawLine });
            }
        }

        return lines;
    }

    public static IReadOnlyList<GitCommitEntry> ParseCommitLogOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<GitCommitEntry>();
        }

        var commits = new List<GitCommitEntry>();
        string[] records = output.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries);

        foreach (string record in records)
        {
            string[] fields = record.Split(FieldSeparator);
            if (fields.Length < 9)
            {
                continue;
            }

            string hash = fields[0].Trim();
            if (string.IsNullOrEmpty(hash))
            {
                continue;
            }

            string shortHash = fields[1].Trim();
            string authorName = fields[2].Trim();
            string authorEmail = fields[3].Trim();
            string relativeDate = fields[4].Trim();
            string isoDate = fields[5].Trim();
            string refsRaw = fields[6].Trim();
            string parentsRaw = fields[7].Trim();
            string subject = fields[8].Trim();
            string body = fields.Length > 9 ? fields[9].Trim() : string.Empty;

            IReadOnlyList<string> refs = string.IsNullOrWhiteSpace(refsRaw)
                ? Array.Empty<string>()
                : refsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(r => r.Trim())
                    .Where(r => !string.IsNullOrEmpty(r))
                    .ToList();

            IReadOnlyList<string> parents = string.IsNullOrWhiteSpace(parentsRaw)
                ? Array.Empty<string>()
                : parentsRaw.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

            commits.Add(new GitCommitEntry
            {
                Hash = hash,
                ShortHash = shortHash,
                AuthorName = authorName,
                AuthorEmail = authorEmail,
                RelativeDate = relativeDate,
                IsoDate = isoDate,
                Subject = subject,
                Body = body,
                Refs = refs,
                ParentHashes = parents
            });
        }

        return commits;
    }

    public static IReadOnlyList<GitBranchInfo> ParseBranchesOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<GitBranchInfo>();
        }

        var branches = new List<GitBranchInfo>();
        foreach (string rawLine in SplitLines(output))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            string[] fields = rawLine.Split(FieldSeparator);
            if (fields.Length < 3)
            {
                continue;
            }

            bool isCurrent = string.Equals(fields[0].Trim(), "*", StringComparison.Ordinal);
            string shortName = fields[1].Trim();
            string fullRef = fields[2].Trim();
            bool isRemote = fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal);

            if (isRemote && (fullRef.EndsWith("/HEAD", StringComparison.Ordinal) || shortName.EndsWith("/HEAD", StringComparison.Ordinal)))
            {
                continue;
            }

            string? upstream = fields.Length > 3 && !string.IsNullOrWhiteSpace(fields[3]) ? fields[3].Trim() : null;
            string? relDate = fields.Length > 4 && !string.IsNullOrWhiteSpace(fields[4]) ? fields[4].Trim() : null;
            string? shortHash = fields.Length > 5 && !string.IsNullOrWhiteSpace(fields[5]) ? fields[5].Trim() : null;
            string subject = fields.Length > 6 ? fields[6].Trim() : string.Empty;

            branches.Add(new GitBranchInfo
            {
                Name = shortName,
                IsCurrent = isCurrent,
                IsRemote = isRemote,
                Upstream = upstream,
                LastCommitRelativeDate = relDate,
                LastCommitShortHash = shortHash,
                LastCommitSubject = subject
            });
        }

        return branches
            .OrderByDescending(b => b.IsCurrent)
            .ThenBy(b => b.IsRemote)
            .ToList();
    }

    public static IReadOnlyList<GitStashEntry> ParseStashesOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<GitStashEntry>();
        }

        var stashes = new List<GitStashEntry>();
        foreach (string rawLine in SplitLines(output))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            string[] fields = rawLine.Split(FieldSeparator);
            if (fields.Length < 3)
            {
                continue;
            }

            stashes.Add(new GitStashEntry
            {
                Ref = fields[0].Trim(),
                RelativeDate = fields[1].Trim(),
                Message = fields[2].Trim()
            });
        }

        return stashes;
    }

    public static IReadOnlyList<GitContributorStat> ParseContributorsOutput(string output, int totalCommitsHint = 0)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<GitContributorStat>();
        }

        var raw = new List<(string Name, string Email, int Count)>();
        foreach (string line in SplitLines(output))
        {
            Match match = ShortlogRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
            {
                raw.Add((match.Groups[2].Value.Trim(), match.Groups[3].Value.Trim(), count));
            }
        }

        int total = totalCommitsHint > 0 ? totalCommitsHint : raw.Sum(r => r.Count);
        if (total <= 0)
        {
            total = 1;
        }

        return raw
            .OrderByDescending(r => r.Count)
            .Take(12)
            .Select(r => new GitContributorStat
            {
                Name = r.Name,
                Email = r.Email,
                CommitCount = r.Count,
                SharePercent = Math.Round(100.0 * r.Count / total, 1)
            })
            .ToList();
    }

    // =========================================================================
    // Internal Helpers
    // =========================================================================

    private static IReadOnlyList<GitCommitFileStat> ParseCommitFileStats(string nameStatusOut, string numstatOut)
    {
        var statusByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string rawLine in SplitLines(nameStatusOut))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            string[] parts = rawLine.Split('\t');
            if (parts.Length >= 2)
            {
                string statusCode = parts[0].Trim();
                string badge = statusCode.Length > 0 ? statusCode[0].ToString() : "M";
                string path = parts.Length >= 3 ? $"{parts[1]} -> {parts[2]}" : parts[1];
                string key = parts.Length >= 3 ? parts[2] : parts[1];
                statusByPath[key] = badge;
                statusByPath[path] = badge;
            }
        }

        var stats = new List<GitCommitFileStat>();
        foreach (string rawLine in SplitLines(numstatOut))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            string[] parts = rawLine.Split('\t');
            if (parts.Length < 3)
            {
                continue;
            }

            bool isBinary = parts[0] == "-" || parts[1] == "-";
            int adds = 0;
            int dels = 0;
            if (!isBinary)
            {
                _ = int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out adds);
                _ = int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out dels);
            }

            string path = parts[2].Trim();
            string status = statusByPath.TryGetValue(path, out string? found) ? found : "M";

            stats.Add(new GitCommitFileStat
            {
                Path = path,
                Status = status,
                Additions = adds,
                Deletions = dels,
                IsBinary = isBinary
            });
        }

        if (stats.Count == 0 && statusByPath.Count > 0)
        {
            foreach (KeyValuePair<string, string> kv in statusByPath)
            {
                stats.Add(new GitCommitFileStat
                {
                    Path = kv.Key,
                    Status = kv.Value
                });
            }
        }

        return stats;
    }

    private async Task<GitDiffResult?> TryBuildUntrackedFileDiffAsync(string repoRoot, string gitPath, CancellationToken ct)
    {
        string? fullPath = TryResolvePathInsideRepo(repoRoot, gitPath);
        if (fullPath is null || !File.Exists(fullPath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length == 0)
            {
                return new GitDiffResult
                {
                    RelativePath = gitPath,
                    IsStaged = false,
                    Lines = new[]
                    {
                        new GitDiffLine { Kind = GitDiffLineKind.Header, Text = $"--- /dev/null" },
                        new GitDiffLine { Kind = GitDiffLineKind.Header, Text = $"+++ b/{gitPath}" },
                        new GitDiffLine { Kind = GitDiffLineKind.Hunk, Text = "@@ -0,0 +0,0 @@ (empty untracked file)" }
                    }
                };
            }

            int probeSize = (int)Math.Min(info.Length, 8192);
            byte[] probe = new byte[probeSize];
            await using (FileStream fs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read = await fs.ReadAsync(probe.AsMemory(0, probeSize), ct);
                for (int i = 0; i < read; i++)
                {
                    if (probe[i] == 0)
                    {
                        return new GitDiffResult
                        {
                            RelativePath = gitPath,
                            IsStaged = false,
                            IsBinary = true,
                            Lines = new[]
                            {
                                new GitDiffLine { Kind = GitDiffLineKind.Header, Text = $"Binary untracked file ({info.Length:N0} bytes): {gitPath}" }
                            }
                        };
                    }
                }
            }

            bool truncated = info.Length > MaxUntrackedPreviewBytes;
            string content;
            if (truncated)
            {
                byte[] buffer = new byte[MaxUntrackedPreviewBytes];
                await using FileStream fs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                content = Encoding.UTF8.GetString(buffer, 0, read);
            }
            else
            {
                content = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct);
            }

            string[] textLines = SplitLines(content);
            int logicalLineCount = textLines.Length;
            if (logicalLineCount > 0 &&
                textLines[logicalLineCount - 1].Length == 0 &&
                (content.EndsWith('\n') || content.EndsWith('\r')))
            {
                logicalLineCount--;
            }

            int takeCount = Math.Min(logicalLineCount, MaxDiffLines - 3);
            if (logicalLineCount > takeCount)
            {
                truncated = true;
            }

            var diffLines = new List<GitDiffLine>(takeCount + 3)
            {
                new() { Kind = GitDiffLineKind.Header, Text = "--- /dev/null" },
                new() { Kind = GitDiffLineKind.Header, Text = $"+++ b/{gitPath}" },
                new() { Kind = GitDiffLineKind.Hunk, Text = $"@@ -0,0 +1,{takeCount} @@ (untracked file)" }
            };

            for (int i = 0; i < takeCount; i++)
            {
                diffLines.Add(new GitDiffLine
                {
                    Kind = GitDiffLineKind.Added,
                    OldLineNo = null,
                    NewLineNo = i + 1,
                    Text = textLines[i]
                });
            }

            return new GitDiffResult
            {
                RelativePath = gitPath,
                IsStaged = false,
                IsBinary = false,
                IsTruncated = truncated,
                Additions = takeCount,
                Deletions = 0,
                Lines = diffLines
            };
        }
        catch
        {
            return null;
        }
    }

    private async Task<string> TryReadGitObjectTextAsync(string repoRoot, string objectSpec, CancellationToken ct)
    {
        GitCommandResult result = await RunGitAsync(repoRoot, new[] { "show", objectSpec }, ct);
        return result.Success ? result.StdOut : string.Empty;
    }

    private async Task<bool> HasHeadCommitAsync(string repoRoot, CancellationToken ct)
    {
        GitCommandResult result = await RunGitAsync(repoRoot, new[] { "rev-parse", "--verify", "HEAD" }, ct);
        return result.Success;
    }

    private Task<GitCommandResult> RunGitAsync(
        string workingDirectory,
        IReadOnlyList<string> args,
        CancellationToken ct = default,
        int timeoutMs = DefaultTimeoutMs)
    {
        return RunGitRawAsync(workingDirectory, args, includeSafeConfig: true, ct, timeoutMs);
    }

    private async Task<GitCommandResult> RunGitRawAsync(
        string workingDirectory,
        IReadOnlyList<string> args,
        bool includeSafeConfig,
        CancellationToken ct,
        int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _gitExecutable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["LC_ALL"] = "C";

        if (includeSafeConfig)
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.quotepath=false");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("color.ui=false");
        }

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                return FailureResult($"Failed to launch '{_gitExecutable}'.");
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                return ct.IsCancellationRequested
                    ? FailureResult("Git operation was cancelled.")
                    : FailureResult($"Git command timed out after {timeoutMs / 1000}s.");
            }

            string stdout = await stdoutTask;
            string stderr = await stderrTask;

            return new GitCommandResult
            {
                Success = process.ExitCode == 0,
                ExitCode = process.ExitCode,
                StdOut = stdout,
                StdErr = stderr
            };
        }
        catch (Win32Exception)
        {
            return FailureResult($"Git executable ('{_gitExecutable}') was not found on PATH.");
        }
        catch (Exception ex)
        {
            return FailureResult($"Git invocation failed: {ex.Message}");
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race on exit.
        }
    }

    private static void ScanDirectoryForRepos(string dir, int currentDepth, int maxDepth, HashSet<string> results)
    {
        if (HasGitMarker(dir))
        {
            results.Add(dir);
            return;
        }

        if (currentDepth >= maxDepth)
        {
            return;
        }

        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(dir);
        }
        catch
        {
            return;
        }

        foreach (string subDir in subDirs)
        {
            string name = Path.GetFileName(subDir);
            if (string.IsNullOrEmpty(name) || SkippedScanDirectories.Contains(name))
            {
                continue;
            }

            try
            {
                FileAttributes attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            ScanDirectoryForRepos(TrimTrailingSeparators(subDir), currentDepth + 1, maxDepth, results);
        }
    }

    private static bool HasGitMarker(string directoryPath)
    {
        string gitMarker = Path.Combine(directoryPath, ".git");
        return Directory.Exists(gitMarker) || File.Exists(gitMarker);
    }

    private static string EnsureValidRepoRoot(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            throw new ArgumentException("Repository root path is required.", nameof(repoRoot));
        }

        string full = TrimTrailingSeparators(Path.GetFullPath(repoRoot.Trim()));
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"Repository folder does not exist: {full}");
        }

        return full;
    }

    private static string NormalizeGitRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        return relativePath.Trim().Replace('\\', '/').TrimStart('/');
    }

    private static string? TryResolvePathInsideRepo(string repoRoot, string gitRelativePath)
    {
        try
        {
            string rootWithSep = TrimTrailingSeparators(Path.GetFullPath(repoRoot)) + Path.DirectorySeparatorChar;
            string combined = Path.GetFullPath(Path.Combine(repoRoot, gitRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            return combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) ? combined : null;
        }
        catch
        {
            return null;
        }
    }

    private static string TrimTrailingSeparators(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed + Path.DirectorySeparatorChar;
        }

        return trimmed;
    }

    private static bool TryExtractAfterSpaceCount(string line, int spaceCount, out string remainder)
    {
        int found = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == ' ')
            {
                found++;
                if (found == spaceCount)
                {
                    remainder = i + 1 < line.Length ? line[(i + 1)..] : string.Empty;
                    return !string.IsNullOrEmpty(remainder);
                }
            }
        }

        remainder = string.Empty;
        return false;
    }

    private static string UnquoteGitPath(string path)
    {
        string trimmed = path.TrimEnd('\r', '\n');
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return trimmed;
    }

    private static bool IsHexHashPrefix(string value)
    {
        if (value.Length < 4 || value.Length > 40)
        {
            return false;
        }

        foreach (char c in value)
        {
            bool isHex = (c >= '0' && c <= '9') ||
                         (c >= 'a' && c <= 'f') ||
                         (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
    }

    private static GitCommandResult FailureResult(string message) => new()
    {
        Success = false,
        ExitCode = -1,
        StdErr = message
    };
}

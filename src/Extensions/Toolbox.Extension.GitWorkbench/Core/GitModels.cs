using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.GitWorkbench.Core;

public enum GitDiffLineKind
{
    Header = 0,
    Hunk = 1,
    Added = 2,
    Removed = 3,
    Context = 4
}

public sealed class GitFileChange
{
    public string Path { get; init; } = string.Empty;

    public string? OriginalPath { get; init; }

    public char IndexStatus { get; init; } = ' ';

    public char WorkTreeStatus { get; init; } = ' ';

    public bool IsStaged { get; init; }

    public string StatusBadge { get; init; } = "M";

    public bool IsUntracked => IndexStatus == '?' && WorkTreeStatus == '?';

    public bool IsConflict => StatusBadge == "U";

    public string DisplayPath => string.IsNullOrEmpty(OriginalPath)
        ? Path
        : $"{OriginalPath} -> {Path}";
}

public sealed class GitRepoStatus
{
    public string RepoRoot { get; init; } = string.Empty;

    public string Branch { get; init; } = string.Empty;

    public string? Upstream { get; init; }

    public int Ahead { get; init; }

    public int Behind { get; init; }

    public bool IsDetached { get; init; }

    public bool IsUnborn { get; init; }

    public string? HeadOid { get; init; }

    public IReadOnlyList<GitFileChange> StagedFiles { get; init; } = Array.Empty<GitFileChange>();

    public IReadOnlyList<GitFileChange> UnstagedFiles { get; init; } = Array.Empty<GitFileChange>();

    public IReadOnlyList<GitFileChange> UntrackedFiles { get; init; } = Array.Empty<GitFileChange>();

    public IReadOnlyList<GitFileChange> WorkingTreeFiles =>
        UnstagedFiles.Count == 0
            ? UntrackedFiles
            : UntrackedFiles.Count == 0
                ? UnstagedFiles
                : UnstagedFiles.Concat(UntrackedFiles).ToList();

    public int TotalChangeCount => StagedFiles.Count + UnstagedFiles.Count + UntrackedFiles.Count;

    public bool IsClean => TotalChangeCount == 0;
}

public sealed class GitCommitEntry
{
    public string Hash { get; init; } = string.Empty;

    public string ShortHash { get; init; } = string.Empty;

    public string AuthorName { get; init; } = string.Empty;

    public string AuthorEmail { get; init; } = string.Empty;

    public string RelativeDate { get; init; } = string.Empty;

    public string IsoDate { get; init; } = string.Empty;

    public string Subject { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public IReadOnlyList<string> Refs { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> ParentHashes { get; init; } = Array.Empty<string>();
}

public sealed class GitCommitFileStat
{
    public string Path { get; init; } = string.Empty;

    public string Status { get; init; } = "M";

    public int Additions { get; init; }

    public int Deletions { get; init; }

    public bool IsBinary { get; init; }
}

public sealed class GitCommitDetail
{
    public GitCommitEntry Commit { get; init; } = new();

    public IReadOnlyList<GitCommitFileStat> ChangedFiles { get; init; } = Array.Empty<GitCommitFileStat>();

    public IReadOnlyList<GitDiffLine> DiffLines { get; init; } = Array.Empty<GitDiffLine>();

    public int TotalAdditions { get; init; }

    public int TotalDeletions { get; init; }

    public bool IsDiffTruncated { get; init; }
}

public sealed class GitBranchInfo
{
    public string Name { get; init; } = string.Empty;

    public bool IsCurrent { get; init; }

    public bool IsRemote { get; init; }

    public string? Upstream { get; init; }

    public string LastCommitSubject { get; init; } = string.Empty;

    public string? LastCommitRelativeDate { get; init; }

    public string? LastCommitShortHash { get; init; }
}

public sealed class GitStashEntry
{
    public string Ref { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string RelativeDate { get; init; } = string.Empty;
}

public sealed class GitDiffLine
{
    public GitDiffLineKind Kind { get; init; }

    public int? OldLineNo { get; init; }

    public int? NewLineNo { get; init; }

    public string Text { get; init; } = string.Empty;
}

public sealed class GitDiffResult
{
    public string RelativePath { get; init; } = string.Empty;

    public bool IsStaged { get; init; }

    public bool IsBinary { get; init; }

    public bool IsTruncated { get; init; }

    public int Additions { get; init; }

    public int Deletions { get; init; }

    public IReadOnlyList<GitDiffLine> Lines { get; init; } = Array.Empty<GitDiffLine>();
}

public sealed class GitSideBySideContents
{
    public string RelativePath { get; init; } = string.Empty;

    public string LeftLabel { get; init; } = string.Empty;

    public string LeftContent { get; init; } = string.Empty;

    public string RightLabel { get; init; } = string.Empty;

    public string RightContent { get; init; } = string.Empty;
}

public sealed class GitContributorStat
{
    public string Name { get; init; } = string.Empty;

    public string Email { get; init; } = string.Empty;

    public int CommitCount { get; init; }

    public double SharePercent { get; init; }
}

public sealed class GitRepoStats
{
    public int TotalCommits { get; init; }

    public int BranchCount { get; init; }

    public int RemoteBranchCount { get; init; }

    public int TagCount { get; init; }

    public int StashCount { get; init; }

    public IReadOnlyList<GitContributorStat> TopContributors { get; init; } = Array.Empty<GitContributorStat>();
}

public sealed class GitCommandResult
{
    public bool Success { get; init; }

    public int ExitCode { get; init; }

    public string StdOut { get; init; } = string.Empty;

    public string StdErr { get; init; } = string.Empty;

    public string Message
    {
        get
        {
            if (Success)
            {
                return string.IsNullOrWhiteSpace(StdOut) ? StdErr.Trim() : StdOut.Trim();
            }

            return string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : StdErr.Trim();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Extension.GitWorkbench.Core;

namespace Toolbox.Extension.GitWorkbench.UI;

internal enum GitWorkbenchMode
{
    Changes = 0,
    History = 1,
    BranchesInsights = 2
}

internal sealed class GitWorkspaceSnapshot
{
    public string? SelectedFolder { get; init; }

    public string? RepoRoot { get; init; }

    public bool IsGitAvailable { get; init; } = true;

    public bool IsLoading { get; init; }

    public string? ErrorMessage { get; init; }

    public GitRepoStatus? Status { get; init; }

    public IReadOnlyList<GitBranchInfo> Branches { get; init; } = Array.Empty<GitBranchInfo>();

    public IReadOnlyList<GitStashEntry> Stashes { get; init; } = Array.Empty<GitStashEntry>();

    public GitRepoStats? Stats { get; init; }

    public IReadOnlyList<string> KnownRepositories { get; init; } = Array.Empty<string>();
}

internal interface IGitWorkbenchController
{
    GitCliService GitService { get; }

    GitWorkspaceSnapshot CurrentSnapshot { get; }

    bool CanOpenInTerminal { get; }

    bool CanRevealInFileExplorer { get; }

    bool CanOpenSideBySideDiff { get; }

    Task SelectFolderAsync(string folderPath);

    Task BrowseForRepoAsync();

    Task RefreshAllAsync();

    Task InitRepoAsync(string folderPath);

    Task CreateOrOpenDemoRepoAsync();

    Task StageFileAsync(string relativePath);

    Task UnstageFileAsync(string relativePath);

    Task StageAllAsync();

    Task UnstageAllAsync();

    Task DiscardFileAsync(FrameworkElement dialogHost, GitFileChange file);

    Task<bool> CommitAsync(string message);

    Task CheckoutBranchAsync(GitBranchInfo branch);

    Task CreateBranchAsync(FrameworkElement dialogHost);

    Task StashPushAsync(FrameworkElement dialogHost);

    Task StashPopAsync(string? stashRef = null);

    Task StashApplyAsync(string? stashRef = null);

    Task StashDropAsync(FrameworkElement dialogHost, GitStashEntry stash);

    void OpenMainWorkbench(GitWorkbenchMode mode, GitFileChange? focusFile = null);

    Task OpenSideBySideDiffAsync(GitFileChange file);

    Task OpenInTerminalAsync(string folderPath);

    Task RevealInFileExplorerAsync(string path);

    void CopyToClipboard(string text, string label);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.GitWorkbench.Core;
using Windows.System;

namespace Toolbox.Extension.GitWorkbench.UI;

/// <summary>
/// Activity Bar Sidebar for Git Workbench built 100% in pure C# WinUI 3 (zero XAML/XBF).
/// Displays repository selector, current branch &amp; ahead/behind badges, quick commit controls,
/// Staged &amp; Working Tree change lists with inline stage/unstage, and compact Branches &amp; Stashes.
/// </summary>
internal sealed class GitSidebarView : UserControl
{
    private readonly IGitWorkbenchController _controller;

    private GitWorkspaceSnapshot _snapshot = new();
    private bool _suppressRepoSelection;

    // Cards & labels for live theme updates
    private readonly Border _repoCard;
    private readonly Border _nonRepoBanner;
    private readonly Border _commitCard;
    private readonly Border _stagedCard;
    private readonly Border _changesCard;
    private readonly Border _branchesCard;
    private readonly Border _stashesCard;

    private readonly TextBlock _repoSectionLabel;
    private readonly ComboBox _repoComboBox;
    private readonly Border _branchPillBorder;
    private readonly FontIcon _branchPillIcon;
    private readonly TextBlock _branchPillText;
    private readonly Border _aheadPillBorder;
    private readonly TextBlock _aheadPillText;
    private readonly Border _behindPillBorder;
    private readonly TextBlock _behindPillText;
    private readonly TextBlock _repoPathCaption;

    private readonly TextBlock _nonRepoTitleText;
    private readonly TextBlock _nonRepoBodyText;
    private readonly Button _initRepoButton;

    private readonly TextBlock _commitSectionLabel;
    private readonly TextBox _commitMessageBox;
    private readonly Button _commitStagedButton;
    private readonly TextBlock _commitButtonText;
    private readonly Button _stageAllQuickButton;

    private readonly TextBlock _stagedHeaderLabel;
    private readonly StackPanel _stagedListPanel;

    private readonly TextBlock _changesHeaderLabel;
    private readonly StackPanel _changesListPanel;

    private readonly TextBlock _branchesHeaderLabel;
    private readonly StackPanel _branchesListPanel;

    private readonly TextBlock _stashesHeaderLabel;
    private readonly StackPanel _stashesListPanel;

    private readonly StackPanel _repoContentPanel;

    public GitSidebarView(IGitWorkbenchController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var rootStack = new StackPanel
        {
            Padding = new Thickness(10, 8, 10, 14),
            Spacing = 10
        };

        // --- 1. Repository Selector Card ---
        var repoInner = new StackPanel { Spacing = 8 };

        var repoHeader = new Grid { ColumnSpacing = 4 };
        repoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        repoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        repoHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _repoSectionLabel = GitThemeHelper.MakeSectionLabel("Repository", this);
        Grid.SetColumn(_repoSectionLabel, 0);
        repoHeader.Children.Add(_repoSectionLabel);

        Button browseBtn = GitThemeHelper.MakeIconOnlyButton("\uED25", "Browse for Git repository or folder...", fontSize: 12, minWidth: 26, minHeight: 24);
        browseBtn.Click += async (_, _) => await _controller.BrowseForRepoAsync();
        Grid.SetColumn(browseBtn, 1);
        repoHeader.Children.Add(browseBtn);

        Button refreshBtn = GitThemeHelper.MakeIconOnlyButton("\uE72C", "Refresh Git status, history & branches", fontSize: 12, minWidth: 26, minHeight: 24);
        refreshBtn.Click += async (_, _) => await _controller.RefreshAllAsync();
        Grid.SetColumn(refreshBtn, 2);
        repoHeader.Children.Add(refreshBtn);

        repoInner.Children.Add(repoHeader);

        _repoComboBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Select a Git repository..."
        };
        _repoComboBox.SelectionChanged += async (_, _) =>
        {
            if (_suppressRepoSelection)
            {
                return;
            }

            if (_repoComboBox.SelectedItem is ComboBoxItem item && item.Tag is string path && !string.IsNullOrWhiteSpace(path))
            {
                await _controller.SelectFolderAsync(path);
            }
        };
        repoInner.Children.Add(_repoComboBox);

        // Current branch + ahead/behind pill row
        var branchRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var branchPillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        _branchPillIcon = GitThemeHelper.MakeIcon("\uE895", 11);
        _branchPillText = new TextBlock
        {
            Text = "no repo",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 155,
            VerticalAlignment = VerticalAlignment.Center
        };
        branchPillContent.Children.Add(_branchPillIcon);
        branchPillContent.Children.Add(_branchPillText);

        _branchPillBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 3, 7, 3),
            BorderThickness = new Thickness(1),
            Child = branchPillContent
        };
        branchRow.Children.Add(_branchPillBorder);

        _aheadPillBorder = GitThemeHelper.MakePillBadge("↑0", this, out _aheadPillText);
        _aheadPillBorder.Visibility = Visibility.Collapsed;
        branchRow.Children.Add(_aheadPillBorder);

        _behindPillBorder = GitThemeHelper.MakePillBadge("↓0", this, out _behindPillText);
        _behindPillBorder.Visibility = Visibility.Collapsed;
        branchRow.Children.Add(_behindPillBorder);

        repoInner.Children.Add(branchRow);

        _repoPathCaption = new TextBlock
        {
            Text = "No folder selected",
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        repoInner.Children.Add(_repoPathCaption);

        // Quick open main tab buttons
        var quickNavRow = new Grid { ColumnSpacing = 6 };
        quickNavRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        quickNavRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Button openChangesBtn = GitThemeHelper.MakeIconTextButton("\uE8AB", "Diff View", tooltip: "Open Changes & Diff in Main Tab");
        openChangesBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        openChangesBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        openChangesBtn.Padding = new Thickness(6, 4, 6, 4);
        openChangesBtn.Click += (_, _) => _controller.OpenMainWorkbench(GitWorkbenchMode.Changes);
        Grid.SetColumn(openChangesBtn, 0);
        quickNavRow.Children.Add(openChangesBtn);

        Button openHistoryBtn = GitThemeHelper.MakeIconTextButton("\uE81C", "History", tooltip: "Open Commit History in Main Tab");
        openHistoryBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        openHistoryBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        openHistoryBtn.Padding = new Thickness(6, 4, 6, 4);
        openHistoryBtn.Click += (_, _) => _controller.OpenMainWorkbench(GitWorkbenchMode.History);
        Grid.SetColumn(openHistoryBtn, 1);
        quickNavRow.Children.Add(openHistoryBtn);

        repoInner.Children.Add(quickNavRow);

        _repoCard = WrapCard(repoInner);
        rootStack.Children.Add(_repoCard);

        // --- 2. Non-Repo / Init Banner ---
        var nonRepoStack = new StackPanel { Spacing = 8 };
        _nonRepoTitleText = new TextBlock
        {
            Text = "Not a Git Repository",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        };
        _nonRepoBodyText = new TextBlock
        {
            Text = "Select an existing repository above or initialize Git in the current folder.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _initRepoButton = GitThemeHelper.MakeIconTextButton("\uE710", "Initialize Git Repo (git init)", accent: true, tooltip: "Run git init in the selected folder");
        _initRepoButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _initRepoButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        _initRepoButton.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_snapshot.SelectedFolder))
            {
                await _controller.InitRepoAsync(_snapshot.SelectedFolder);
            }
            else
            {
                await _controller.BrowseForRepoAsync();
            }
        };

        nonRepoStack.Children.Add(_nonRepoTitleText);
        nonRepoStack.Children.Add(_nonRepoBodyText);
        nonRepoStack.Children.Add(_initRepoButton);

        Button demoRepoSidebarBtn = GitThemeHelper.MakeIconTextButton("\uE895", "Try Demo Repo", tooltip: "Create/open a sample Git repository with commits, branches, stash & diffs");
        demoRepoSidebarBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        demoRepoSidebarBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        demoRepoSidebarBtn.Click += async (_, _) => await _controller.CreateOrOpenDemoRepoAsync();
        nonRepoStack.Children.Add(demoRepoSidebarBtn);

        _nonRepoBanner = WrapCard(nonRepoStack);
        _nonRepoBanner.Visibility = Visibility.Collapsed;
        rootStack.Children.Add(_nonRepoBanner);

        // --- 3. Repo-Active Content Container ---
        _repoContentPanel = new StackPanel { Spacing = 10 };

        // 3a. Quick Commit Card
        var commitStack = new StackPanel { Spacing = 7 };
        _commitSectionLabel = GitThemeHelper.MakeSectionLabel("Quick Commit", this);
        commitStack.Children.Add(_commitSectionLabel);

        // Rule #2: Always set AcceptsReturn = true BEFORE any .Text assignment.
        _commitMessageBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Commit message...",
            MinHeight = 56,
            MaxHeight = 96,
            FontSize = 12.5
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_commitMessageBox, ScrollBarVisibility.Auto);
        _commitMessageBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter &&
                (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
            {
                e.Handled = true;
                await TriggerCommitAsync();
            }
        };
        commitStack.Children.Add(_commitMessageBox);

        var commitButtons = new Grid { ColumnSpacing = 6 };
        commitButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        commitButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var commitBtnContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        commitBtnContent.Children.Add(GitThemeHelper.MakeIcon("\uE73E", 12));
        _commitButtonText = new TextBlock
        {
            Text = "Commit Staged",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        commitBtnContent.Children.Add(_commitButtonText);

        _commitStagedButton = new Button
        {
            Content = commitBtnContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 5, 8, 5)
        };
        if (GitThemeHelper.TryGetStyle("AccentButtonStyle") is { } accentStyle)
        {
            _commitStagedButton.Style = accentStyle;
        }
        ToolTipService.SetToolTip(_commitStagedButton, "Commit all staged changes (Ctrl+Enter)");
        _commitStagedButton.Click += async (_, _) => await TriggerCommitAsync();
        Grid.SetColumn(_commitStagedButton, 0);
        commitButtons.Children.Add(_commitStagedButton);

        _stageAllQuickButton = GitThemeHelper.MakeIconTextButton("\uE710", "Stage All", tooltip: "Stage all working tree & untracked changes (git add -A)");
        _stageAllQuickButton.Padding = new Thickness(8, 5, 8, 5);
        _stageAllQuickButton.Click += async (_, _) => await _controller.StageAllAsync();
        Grid.SetColumn(_stageAllQuickButton, 1);
        commitButtons.Children.Add(_stageAllQuickButton);

        commitStack.Children.Add(commitButtons);
        _commitCard = WrapCard(commitStack);
        _repoContentPanel.Children.Add(_commitCard);

        // 3b. Staged Changes Card
        var stagedInner = new StackPanel { Spacing = 6 };
        var stagedHeader = new Grid { ColumnSpacing = 4 };
        stagedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stagedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _stagedHeaderLabel = GitThemeHelper.MakeSectionLabel("Staged Changes (0)", this);
        Grid.SetColumn(_stagedHeaderLabel, 0);
        stagedHeader.Children.Add(_stagedHeaderLabel);

        Button unstageAllBtn = GitThemeHelper.MakeIconOnlyButton("\uE738", "Unstage all staged changes", fontSize: 11, minWidth: 24, minHeight: 22);
        unstageAllBtn.Click += async (_, _) => await _controller.UnstageAllAsync();
        Grid.SetColumn(unstageAllBtn, 1);
        stagedHeader.Children.Add(unstageAllBtn);

        stagedInner.Children.Add(stagedHeader);
        _stagedListPanel = new StackPanel { Spacing = 3 };
        stagedInner.Children.Add(_stagedListPanel);
        _stagedCard = WrapCard(stagedInner);
        _repoContentPanel.Children.Add(_stagedCard);

        // 3c. Working Tree Changes Card
        var changesInner = new StackPanel { Spacing = 6 };
        var changesHeader = new Grid { ColumnSpacing = 4 };
        changesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        changesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _changesHeaderLabel = GitThemeHelper.MakeSectionLabel("Working Tree (0)", this);
        Grid.SetColumn(_changesHeaderLabel, 0);
        changesHeader.Children.Add(_changesHeaderLabel);

        Button stageAllHeaderBtn = GitThemeHelper.MakeIconOnlyButton("\uE710", "Stage all working tree changes", fontSize: 11, minWidth: 24, minHeight: 22);
        stageAllHeaderBtn.Click += async (_, _) => await _controller.StageAllAsync();
        Grid.SetColumn(stageAllHeaderBtn, 1);
        changesHeader.Children.Add(stageAllHeaderBtn);

        changesInner.Children.Add(changesHeader);
        _changesListPanel = new StackPanel { Spacing = 3 };
        changesInner.Children.Add(_changesListPanel);
        _changesCard = WrapCard(changesInner);
        _repoContentPanel.Children.Add(_changesCard);

        // 3d. Compact Branches Card
        var branchesInner = new StackPanel { Spacing = 6 };
        var branchesHeader = new Grid { ColumnSpacing = 4 };
        branchesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        branchesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        branchesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _branchesHeaderLabel = GitThemeHelper.MakeSectionLabel("Branches (0)", this);
        Grid.SetColumn(_branchesHeaderLabel, 0);
        branchesHeader.Children.Add(_branchesHeaderLabel);

        Button newBranchBtn = GitThemeHelper.MakeIconOnlyButton("\uE710", "Create new branch...", fontSize: 11, minWidth: 24, minHeight: 22);
        newBranchBtn.Click += async (_, _) => await _controller.CreateBranchAsync(this);
        Grid.SetColumn(newBranchBtn, 1);
        branchesHeader.Children.Add(newBranchBtn);

        Button allBranchesBtn = GitThemeHelper.MakeIconOnlyButton("\uE9D2", "Open Branches & Insights in Main Tab", fontSize: 11, minWidth: 24, minHeight: 22);
        allBranchesBtn.Click += (_, _) => _controller.OpenMainWorkbench(GitWorkbenchMode.BranchesInsights);
        Grid.SetColumn(allBranchesBtn, 2);
        branchesHeader.Children.Add(allBranchesBtn);

        branchesInner.Children.Add(branchesHeader);
        _branchesListPanel = new StackPanel { Spacing = 3 };
        branchesInner.Children.Add(_branchesListPanel);
        _branchesCard = WrapCard(branchesInner);
        _repoContentPanel.Children.Add(_branchesCard);

        // 3e. Compact Stashes Card
        var stashesInner = new StackPanel { Spacing = 6 };
        var stashesHeader = new Grid { ColumnSpacing = 4 };
        stashesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stashesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _stashesHeaderLabel = GitThemeHelper.MakeSectionLabel("Stashes (0)", this);
        Grid.SetColumn(_stashesHeaderLabel, 0);
        stashesHeader.Children.Add(_stashesHeaderLabel);

        Button pushStashBtn = GitThemeHelper.MakeIconOnlyButton("\uE7B8", "Stash current changes...", fontSize: 11, minWidth: 24, minHeight: 22);
        pushStashBtn.Click += async (_, _) => await _controller.StashPushAsync(this);
        Grid.SetColumn(pushStashBtn, 1);
        stashesHeader.Children.Add(pushStashBtn);

        stashesInner.Children.Add(stashesHeader);
        _stashesListPanel = new StackPanel { Spacing = 3 };
        stashesInner.Children.Add(_stashesListPanel);
        _stashesCard = WrapCard(stashesInner);
        _repoContentPanel.Children.Add(_stashesCard);

        rootStack.Children.Add(_repoContentPanel);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = rootStack
        };

        Loaded += (_, _) =>
        {
            UpdateSnapshot(_controller.CurrentSnapshot);
        };
        ActualThemeChanged += (_, _) => ApplyThemeAndRender();
    }

    public void UpdateSnapshot(GitWorkspaceSnapshot snapshot)
    {
        _snapshot = snapshot ?? new GitWorkspaceSnapshot();
        ApplyThemeAndRender();
    }

    private async System.Threading.Tasks.Task TriggerCommitAsync()
    {
        string msg = _commitMessageBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(msg))
        {
            return;
        }

        bool committed = await _controller.CommitAsync(msg);
        if (committed)
        {
            _commitMessageBox.Text = string.Empty;
        }
    }

    private void ApplyThemeAndRender()
    {
        Brush cardBg = GitThemeHelper.CardBackground(this);
        Brush cardBorder = GitThemeHelper.CardBorder(this);
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush accentText = GitThemeHelper.AccentText(this);

        foreach (Border card in new[] { _repoCard, _nonRepoBanner, _commitCard, _stagedCard, _changesCard, _branchesCard, _stashesCard })
        {
            card.Background = cardBg;
            card.BorderBrush = cardBorder;
        }

        _repoSectionLabel.Foreground = secondaryText;
        _commitSectionLabel.Foreground = secondaryText;
        _stagedHeaderLabel.Foreground = secondaryText;
        _changesHeaderLabel.Foreground = secondaryText;
        _branchesHeaderLabel.Foreground = secondaryText;
        _stashesHeaderLabel.Foreground = secondaryText;
        _repoPathCaption.Foreground = secondaryText;
        _nonRepoTitleText.Foreground = primaryText;
        _nonRepoBodyText.Foreground = secondaryText;

        PopulateRepoDropdown();

        bool hasRepo = !string.IsNullOrWhiteSpace(_snapshot.RepoRoot) && _snapshot.Status is not null;

        if (!_snapshot.IsGitAvailable)
        {
            _branchPillText.Text = "git missing";
            _branchPillIcon.Foreground = GitThemeHelper.ErrorBrush(this);
            _branchPillText.Foreground = GitThemeHelper.ErrorBrush(this);
            _branchPillBorder.Background = GitThemeHelper.SubtleSurface(this);
            _branchPillBorder.BorderBrush = cardBorder;
            _aheadPillBorder.Visibility = Visibility.Collapsed;
            _behindPillBorder.Visibility = Visibility.Collapsed;
            _repoPathCaption.Text = "git.exe was not found on PATH.";
            _nonRepoBanner.Visibility = Visibility.Visible;
            _nonRepoTitleText.Text = "Git CLI Not Found";
            _nonRepoBodyText.Text = "Install Git for Windows and ensure git.exe is available on PATH.";
            _initRepoButton.Visibility = Visibility.Collapsed;
            _repoContentPanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (!hasRepo)
        {
            _branchPillText.Text = "no repo";
            _branchPillIcon.Foreground = secondaryText;
            _branchPillText.Foreground = secondaryText;
            _branchPillBorder.Background = GitThemeHelper.SubtleSurface(this);
            _branchPillBorder.BorderBrush = cardBorder;
            _aheadPillBorder.Visibility = Visibility.Collapsed;
            _behindPillBorder.Visibility = Visibility.Collapsed;

            _repoPathCaption.Text = !string.IsNullOrWhiteSpace(_snapshot.SelectedFolder)
                ? _snapshot.SelectedFolder
                : "No Git repository selected";
            ToolTipService.SetToolTip(_repoPathCaption, _repoPathCaption.Text);

            _nonRepoBanner.Visibility = Visibility.Visible;
            _nonRepoTitleText.Text = string.IsNullOrWhiteSpace(_snapshot.SelectedFolder)
                ? "No Repository Open"
                : "Folder Is Not a Git Repo";
            _nonRepoBodyText.Text = string.IsNullOrWhiteSpace(_snapshot.SelectedFolder)
                ? "Pick a local folder or select one of your discovered repositories."
                : $"'{Path.GetFileName(_snapshot.SelectedFolder)}' does not have a .git directory yet. Initialize it now or pick another repository.";
            _initRepoButton.Visibility = Visibility.Visible;
            _repoContentPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _nonRepoBanner.Visibility = Visibility.Collapsed;
        _repoContentPanel.Visibility = Visibility.Visible;

        GitRepoStatus status = _snapshot.Status!;
        string branchDisplay = status.IsUnborn ? $"{status.Branch} (new)" : status.Branch;
        _branchPillText.Text = branchDisplay;
        (Brush pillFg, Brush pillBg, Brush pillBorder) = GitThemeHelper.GetRefPillColors(this, status.IsDetached ? "tag:" : "HEAD");
        _branchPillIcon.Foreground = pillFg;
        _branchPillText.Foreground = pillFg;
        _branchPillBorder.Background = pillBg;
        _branchPillBorder.BorderBrush = pillBorder;
        ToolTipService.SetToolTip(_branchPillBorder, string.IsNullOrWhiteSpace(status.Upstream)
            ? $"Branch: {status.Branch}"
            : $"Branch: {status.Branch} → {status.Upstream}");

        if (status.Ahead > 0)
        {
            _aheadPillText.Text = $"↑{status.Ahead}";
            _aheadPillText.Foreground = GitThemeHelper.SuccessBrush(this);
            _aheadPillBorder.Background = GitThemeHelper.SubtleSurface(this);
            _aheadPillBorder.BorderBrush = cardBorder;
            _aheadPillBorder.Visibility = Visibility.Visible;
        }
        else
        {
            _aheadPillBorder.Visibility = Visibility.Collapsed;
        }

        if (status.Behind > 0)
        {
            _behindPillText.Text = $"↓{status.Behind}";
            _behindPillText.Foreground = GitThemeHelper.WarningBrush(this);
            _behindPillBorder.Background = GitThemeHelper.SubtleSurface(this);
            _behindPillBorder.BorderBrush = cardBorder;
            _behindPillBorder.Visibility = Visibility.Visible;
        }
        else
        {
            _behindPillBorder.Visibility = Visibility.Collapsed;
        }

        _repoPathCaption.Text = status.RepoRoot;
        ToolTipService.SetToolTip(_repoPathCaption, status.RepoRoot);

        // Quick Commit button label & enabled hint
        _commitButtonText.Text = status.StagedFiles.Count > 0
            ? $"Commit ({status.StagedFiles.Count})"
            : "Commit Staged";
        _commitStagedButton.IsEnabled = status.StagedFiles.Count > 0;
        _stageAllQuickButton.IsEnabled = status.WorkingTreeFiles.Count > 0;

        // Staged Changes list
        _stagedHeaderLabel.Text = $"STAGED CHANGES ({status.StagedFiles.Count})";
        RenderFileChangeList(_stagedListPanel, status.StagedFiles, staged: true, emptyText: "No staged files yet.");

        // Working Tree Changes list
        IReadOnlyList<GitFileChange> workingTree = status.WorkingTreeFiles;
        _changesHeaderLabel.Text = $"CHANGES ({workingTree.Count})";
        RenderFileChangeList(_changesListPanel, workingTree, staged: false, emptyText: "Working tree is clean.");

        // Compact Branches list (show local branches, up to 8)
        List<GitBranchInfo> localBranches = _snapshot.Branches.Where(b => !b.IsRemote).ToList();
        _branchesHeaderLabel.Text = $"BRANCHES ({localBranches.Count})";
        RenderBranchesList(localBranches, primaryText, secondaryText, accentText);

        // Compact Stashes list
        _stashesHeaderLabel.Text = $"STASHES ({_snapshot.Stashes.Count})";
        RenderStashesList(_snapshot.Stashes, primaryText, secondaryText);
    }

    private void PopulateRepoDropdown()
    {
        _suppressRepoSelection = true;
        try
        {
            _repoComboBox.Items.Clear();

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
            {
                candidates.Add(_snapshot.RepoRoot);
            }
            else if (!string.IsNullOrWhiteSpace(_snapshot.SelectedFolder))
            {
                candidates.Add(_snapshot.SelectedFolder);
            }

            foreach (string known in _snapshot.KnownRepositories)
            {
                if (!candidates.Contains(known, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(known);
                }
            }

            string? activeTarget = _snapshot.RepoRoot ?? _snapshot.SelectedFolder;
            int selectedIndex = -1;

            for (int i = 0; i < candidates.Count; i++)
            {
                string path = candidates[i];
                string folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(folderName))
                {
                    folderName = path;
                }

                var item = new ComboBoxItem
                {
                    Content = folderName,
                    Tag = path
                };
                ToolTipService.SetToolTip(item, path);
                _repoComboBox.Items.Add(item);

                if (activeTarget is not null && string.Equals(path, activeTarget, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i;
                }
            }

            if (selectedIndex >= 0)
            {
                _repoComboBox.SelectedIndex = selectedIndex;
            }
        }
        finally
        {
            _suppressRepoSelection = false;
        }
    }

    private void RenderFileChangeList(StackPanel hostPanel, IReadOnlyList<GitFileChange> files, bool staged, string emptyText)
    {
        hostPanel.Children.Clear();

        if (files.Count == 0)
        {
            hostPanel.Children.Add(new TextBlock
            {
                Text = emptyText,
                FontSize = 11.5,
                Foreground = GitThemeHelper.SecondaryText(this),
                Margin = new Thickness(2, 2, 2, 2)
            });
            return;
        }

        Brush subtleSurface = GitThemeHelper.SubtleSurface(this);
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);

        int cap = Math.Min(files.Count, 30);
        for (int i = 0; i < cap; i++)
        {
            GitFileChange file = files[i];
            string fileName = Path.GetFileName(file.Path);
            string dirPart = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? string.Empty;

            var rowGrid = new Grid
            {
                ColumnSpacing = 6,
                Padding = new Thickness(5, 4, 4, 4),
                Background = subtleSurface,
                CornerRadius = new CornerRadius(4)
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = GitThemeHelper.MakeStatusBadge(file.StatusBadge, this);
            Grid.SetColumn(badge, 0);
            rowGrid.Children.Add(badge);

            var fileButton = new Button
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 0, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };

            var nameStack = new StackPanel { Spacing = 0 };
            nameStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(fileName) ? file.Path : fileName,
                FontSize = 12,
                Foreground = primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(dirPart))
            {
                nameStack.Children.Add(new TextBlock
                {
                    Text = dirPart,
                    FontSize = 10.5,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            fileButton.Content = nameStack;
            ToolTipService.SetToolTip(fileButton, $"{(staged ? "Staged" : "Working Tree")}: {file.DisplayPath}\nClick to view diff");
            fileButton.Click += (_, _) => _controller.OpenMainWorkbench(GitWorkbenchMode.Changes, file);
            Grid.SetColumn(fileButton, 1);
            rowGrid.Children.Add(fileButton);

            Button actionBtn = staged
                ? GitThemeHelper.MakeIconOnlyButton("\uE738", $"Unstage {file.Path}", fontSize: 10.5, minWidth: 24, minHeight: 22)
                : GitThemeHelper.MakeIconOnlyButton("\uE710", $"Stage {file.Path}", fontSize: 10.5, minWidth: 24, minHeight: 22);
            actionBtn.Click += async (_, _) =>
            {
                if (staged)
                {
                    await _controller.UnstageFileAsync(file.Path);
                }
                else
                {
                    await _controller.StageFileAsync(file.Path);
                }
            };
            Grid.SetColumn(actionBtn, 2);
            rowGrid.Children.Add(actionBtn);

            hostPanel.Children.Add(rowGrid);
        }

        if (files.Count > cap)
        {
            hostPanel.Children.Add(new TextBlock
            {
                Text = $"+ {files.Count - cap} more files (open Diff View to inspect all)",
                FontSize = 11,
                Foreground = secondaryText,
                Margin = new Thickness(2, 2, 0, 0)
            });
        }
    }

    private void RenderBranchesList(IReadOnlyList<GitBranchInfo> localBranches, Brush primaryText, Brush secondaryText, Brush accentText)
    {
        _branchesListPanel.Children.Clear();

        if (localBranches.Count == 0)
        {
            _branchesListPanel.Children.Add(new TextBlock
            {
                Text = "No local branches yet (create an initial commit).",
                FontSize = 11.5,
                Foreground = secondaryText,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        Brush subtleSurface = GitThemeHelper.SubtleSurface(this);
        int cap = Math.Min(localBranches.Count, 8);
        for (int i = 0; i < cap; i++)
        {
            GitBranchInfo branch = localBranches[i];

            var row = new Grid
            {
                ColumnSpacing = 6,
                Padding = new Thickness(6, 4, 4, 4),
                Background = branch.IsCurrent ? GitThemeHelper.SelectedSurface(this) : subtleSurface,
                CornerRadius = new CornerRadius(4)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = GitThemeHelper.MakeIcon(branch.IsCurrent ? "\uE73E" : "\uE895", 11, branch.IsCurrent ? accentText : secondaryText);
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            var nameText = new TextBlock
            {
                Text = branch.Name,
                FontSize = 12,
                FontWeight = branch.IsCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = branch.IsCurrent ? accentText : primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(nameText, string.IsNullOrWhiteSpace(branch.LastCommitSubject)
                ? branch.Name
                : $"{branch.Name}\n{branch.LastCommitSubject}");
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);

            if (!branch.IsCurrent)
            {
                var checkoutBtn = new Button
                {
                    Content = "Switch",
                    FontSize = 10.5,
                    Padding = new Thickness(6, 2, 6, 2),
                    MinHeight = 22
                };
                ToolTipService.SetToolTip(checkoutBtn, $"git checkout {branch.Name}");
                checkoutBtn.Click += async (_, _) => await _controller.CheckoutBranchAsync(branch);
                Grid.SetColumn(checkoutBtn, 2);
                row.Children.Add(checkoutBtn);
            }

            _branchesListPanel.Children.Add(row);
        }
    }

    private void RenderStashesList(IReadOnlyList<GitStashEntry> stashes, Brush primaryText, Brush secondaryText)
    {
        _stashesListPanel.Children.Clear();

        if (stashes.Count == 0)
        {
            _stashesListPanel.Children.Add(new TextBlock
            {
                Text = "No stashes saved.",
                FontSize = 11.5,
                Foreground = secondaryText
            });
            return;
        }

        Brush subtleSurface = GitThemeHelper.SubtleSurface(this);
        int cap = Math.Min(stashes.Count, 5);
        for (int i = 0; i < cap; i++)
        {
            GitStashEntry stash = stashes[i];

            var row = new Grid
            {
                ColumnSpacing = 6,
                Padding = new Thickness(6, 4, 4, 4),
                Background = subtleSurface,
                CornerRadius = new CornerRadius(4)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 1 };
            textStack.Children.Add(new TextBlock
            {
                Text = stash.Ref,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText
            });
            textStack.Children.Add(new TextBlock
            {
                Text = stash.Message,
                FontSize = 11,
                Foreground = secondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            ToolTipService.SetToolTip(textStack, $"{stash.Ref} ({stash.RelativeDate})\n{stash.Message}");
            Grid.SetColumn(textStack, 0);
            row.Children.Add(textStack);

            var popBtn = new Button
            {
                Content = "Pop",
                FontSize = 10.5,
                Padding = new Thickness(6, 2, 6, 2),
                MinHeight = 22,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(popBtn, $"git stash pop {stash.Ref}");
            popBtn.Click += async (_, _) => await _controller.StashPopAsync(stash.Ref);
            Grid.SetColumn(popBtn, 1);
            row.Children.Add(popBtn);

            _stashesListPanel.Children.Add(row);
        }
    }

    private Border WrapCard(UIElement child) => new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(9, 8, 9, 9),
        BorderThickness = new Thickness(1),
        Background = GitThemeHelper.CardBackground(this),
        BorderBrush = GitThemeHelper.CardBorder(this),
        Child = child
    };
}

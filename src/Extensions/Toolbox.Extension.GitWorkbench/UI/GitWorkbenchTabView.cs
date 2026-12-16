using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.GitWorkbench.Core;
using Windows.System;

namespace Toolbox.Extension.GitWorkbench.UI;

/// <summary>
/// Main Workspace Tab for Git Workbench built 100% in pure C# WinUI 3 (zero XAML/XBF).
/// Features 3 interactive views: (1) Changes &amp; Diff, (2) Searchable Commit History with Commit Detail &amp; Diff,
/// and (3) Branches, Stashes &amp; Contributor Insights Dashboard.
/// </summary>
internal sealed class GitWorkbenchTabView : UserControl
{
    private readonly IGitWorkbenchController _controller;

    private GitWorkspaceSnapshot _snapshot = new();
    private GitWorkbenchMode _activeMode = GitWorkbenchMode.Changes;

    // Changes & Diff state
    private GitFileChange? _selectedFile;
    private GitDiffResult? _currentFileDiff;
    private CancellationTokenSource? _diffCts;

    // Commit History state
    private IReadOnlyList<GitCommitEntry> _commits = Array.Empty<GitCommitEntry>();
    private string? _selectedCommitHash;
    private GitCommitDetail? _selectedCommitDetail;
    private string? _selectedCommitFileFilter;
    private string? _lastLoadedHistoryRepo;
    private CancellationTokenSource? _historyCts;
    private CancellationTokenSource? _commitDetailCts;

    // Branches filter state (0 = All, 1 = Local, 2 = Remote)
    private int _branchFilterMode;

    // Constructor-created controls that also refresh on ActualThemeChanged
    private readonly List<TextBlock> _secondaryThemedLabels = new();
    private readonly List<FontIcon> _accentThemedIcons = new();

    // Root layout & Top Repo Bar
    private readonly Grid _rootGrid;
    private readonly Border _topBarBorder;
    private readonly FontIcon _repoHeaderIcon;
    private readonly TextBlock _repoTitleText;
    private readonly Border _topBranchPill;
    private readonly TextBlock _topBranchPillText;
    private readonly Border _topSyncPill;
    private readonly TextBlock _topSyncPillText;
    private readonly TextBlock _repoFullPathText;
    private readonly Button _openTerminalBtn;
    private readonly Button _revealExplorerBtn;

    // Mode switcher bar
    private readonly Border _modeBarBorder;
    private readonly ToggleButton _modeChangesBtn;
    private readonly TextBlock _modeChangesLabel;
    private readonly ToggleButton _modeHistoryBtn;
    private readonly ToggleButton _modeInsightsBtn;

    // Non-repo empty state
    private readonly ScrollViewer _emptyStateScroll;
    private readonly Border _emptyStateCard;
    private readonly TextBlock _emptyStateTitle;
    private readonly TextBlock _emptyStateDesc;
    private readonly Button _emptyInitRepoBtn;
    private readonly StackPanel _discoveredReposPanel;
    private readonly TextBlock _discoveredReposHeader;

    // Mode 1: Changes & Diff controls
    private readonly Grid _changesModeGrid;
    private readonly Border _changesLeftCard;
    private readonly Border _changesRightCard;
    private readonly TextBlock _leftCommitLabel;
    private readonly TextBox _leftCommitBox;
    private readonly Button _leftCommitBtn;
    private readonly TextBlock _leftCommitBtnText;
    private readonly TextBlock _leftStagedHeader;
    private readonly StackPanel _leftStagedPanel;
    private readonly TextBlock _leftWorkingHeader;
    private readonly StackPanel _leftWorkingPanel;

    private readonly Border _diffHeaderBorder;
    private readonly TextBlock _diffFilePathText;
    private readonly Border _diffScopePill;
    private readonly TextBlock _diffScopePillText;
    private readonly TextBlock _diffStatsAddedText;
    private readonly TextBlock _diffStatsRemovedText;
    private readonly Button _diffStageToggleBtn;
    private readonly TextBlock _diffStageToggleText;
    private readonly Button _diffDiscardBtn;
    private readonly Button _diffSideBySideBtn;
    private readonly Button _diffRevealFileBtn;
    private readonly Button _diffCopyPathBtn;
    private readonly GitDiffViewerControl _fileDiffViewer;

    // Mode 2: Commit History controls
    private readonly Grid _historyModeGrid;
    private readonly Border _historyFilterBar;
    private readonly TextBox _historySearchBox;
    private readonly TextBox _historyAuthorBox;
    private readonly ComboBox _historyMaxCountCombo;
    private readonly TextBlock _historyCountText;
    private readonly Border _historyTableCard;
    private readonly Border _historyTableHeader;
    private readonly StackPanel _historyRowsPanel;
    private readonly Border _commitDetailCard;
    private readonly Border _commitDetailHeader;
    private readonly TextBlock _commitDetailSubjectText;
    private readonly TextBlock _commitDetailMetaText;
    private readonly TextBlock _commitDetailBodyText;
    private readonly TextBlock _commitDetailSummaryText;
    private readonly Button _commitCopyShaBtn;
    private readonly Border _commitFilesBorder;
    private readonly TextBlock _commitFilesHeader;
    private readonly StackPanel _commitFilesPanel;
    private readonly GitDiffViewerControl _commitDiffViewer;

    // Mode 3: Branches & Insights controls
    private readonly ScrollViewer _insightsModeScroll;
    private readonly Border _statCommitsCard;
    private readonly TextBlock _statCommitsValue;
    private readonly TextBlock _statCommitsCaption;
    private readonly Border _statBranchesCard;
    private readonly TextBlock _statBranchesValue;
    private readonly TextBlock _statBranchesCaption;
    private readonly Border _statTagsCard;
    private readonly TextBlock _statTagsValue;
    private readonly TextBlock _statTagsCaption;
    private readonly Border _statStashesCard;
    private readonly TextBlock _statStashesValue;
    private readonly TextBlock _statStashesCaption;

    private readonly Border _branchesManagerCard;
    private readonly TextBlock _branchesManagerTitle;
    private readonly ToggleButton _branchFilterAllBtn;
    private readonly ToggleButton _branchFilterLocalBtn;
    private readonly ToggleButton _branchFilterRemoteBtn;
    private readonly StackPanel _branchesManagerList;

    private readonly Border _stashesManagerCard;
    private readonly TextBlock _stashesManagerTitle;
    private readonly StackPanel _stashesManagerList;

    private readonly Border _contributorsCard;
    private readonly TextBlock _contributorsTitle;
    private readonly TextBlock _contributorsSubtitle;
    private readonly StackPanel _contributorsChartPanel;

    public GitWorkbenchTabView(IGitWorkbenchController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        _rootGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top Repo Bar
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode Tabs
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Active Mode Content

        // =====================================================================
        // ROW 0: Top Repo Bar
        // =====================================================================
        var topBarGrid = new Grid { ColumnSpacing = 12 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var topLeftStack = new StackPanel { Spacing = 3 };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _repoHeaderIcon = GitThemeHelper.MakeIcon("\uE895", 16);
        _repoTitleText = new TextBlock
        {
            Text = "Git Workbench",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _topBranchPill = GitThemeHelper.MakePillBadge("no repo", this, out _topBranchPillText);
        _topSyncPill = GitThemeHelper.MakePillBadge(string.Empty, this, out _topSyncPillText);
        _topSyncPill.Visibility = Visibility.Collapsed;

        titleRow.Children.Add(_repoHeaderIcon);
        titleRow.Children.Add(_repoTitleText);
        titleRow.Children.Add(_topBranchPill);
        titleRow.Children.Add(_topSyncPill);
        topLeftStack.Children.Add(titleRow);

        _repoFullPathText = new TextBlock
        {
            Text = "Select or open a Git repository to inspect changes, commit history, and branches.",
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        topLeftStack.Children.Add(_repoFullPathText);
        Grid.SetColumn(topLeftStack, 0);
        topBarGrid.Children.Add(topLeftStack);

        var topActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button topRefreshBtn = GitThemeHelper.MakeIconTextButton("\uE72C", "Refresh", tooltip: "Refresh Git status, history, branches & stats");
        topRefreshBtn.Click += async (_, _) => await RefreshAllWithHistoryAsync();
        topActions.Children.Add(topRefreshBtn);

        Button topBrowseBtn = GitThemeHelper.MakeIconTextButton("\uED25", "Open Repo", tooltip: "Browse for a Git repository folder");
        topBrowseBtn.Click += async (_, _) => await _controller.BrowseForRepoAsync();
        topActions.Children.Add(topBrowseBtn);

        _openTerminalBtn = GitThemeHelper.MakeIconTextButton("\uE756", "Terminal", tooltip: "Open repository root in Terminal Runner");
        _openTerminalBtn.Click += async (_, _) =>
        {
            string? dir = _snapshot.RepoRoot ?? _snapshot.SelectedFolder;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                await _controller.OpenInTerminalAsync(dir);
            }
        };
        topActions.Children.Add(_openTerminalBtn);

        _revealExplorerBtn = GitThemeHelper.MakeIconTextButton("\uE8B7", "Explorer", tooltip: "Reveal repository root in File Explorer");
        _revealExplorerBtn.Click += async (_, _) =>
        {
            string? dir = _snapshot.RepoRoot ?? _snapshot.SelectedFolder;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                await _controller.RevealInFileExplorerAsync(dir);
            }
        };
        topActions.Children.Add(_revealExplorerBtn);

        Grid.SetColumn(topActions, 1);
        topBarGrid.Children.Add(topActions);

        _topBarBorder = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        _rootGrid.Children.Add(_topBarBorder);

        // =====================================================================
        // ROW 1: 3-Mode Tab Switcher Bar
        // =====================================================================
        var modeTabsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        var changesTabContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        changesTabContent.Children.Add(GitThemeHelper.MakeIcon("\uE8AB", 13));
        _modeChangesLabel = new TextBlock { Text = "Changes & Diff", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        changesTabContent.Children.Add(_modeChangesLabel);

        _modeChangesBtn = new ToggleButton
        {
            Content = changesTabContent,
            Padding = new Thickness(12, 6, 12, 6),
            IsChecked = true
        };
        _modeChangesBtn.Click += (_, _) => SetActiveMode(GitWorkbenchMode.Changes);
        modeTabsPanel.Children.Add(_modeChangesBtn);

        var historyTabContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        historyTabContent.Children.Add(GitThemeHelper.MakeIcon("\uE81C", 13));
        historyTabContent.Children.Add(new TextBlock { Text = "Commit History", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

        _modeHistoryBtn = new ToggleButton
        {
            Content = historyTabContent,
            Padding = new Thickness(12, 6, 12, 6),
            IsChecked = false
        };
        _modeHistoryBtn.Click += (_, _) => SetActiveMode(GitWorkbenchMode.History);
        modeTabsPanel.Children.Add(_modeHistoryBtn);

        var insightsTabContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        insightsTabContent.Children.Add(GitThemeHelper.MakeIcon("\uE9D2", 13));
        insightsTabContent.Children.Add(new TextBlock { Text = "Branches & Insights", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

        _modeInsightsBtn = new ToggleButton
        {
            Content = insightsTabContent,
            Padding = new Thickness(12, 6, 12, 6),
            IsChecked = false
        };
        _modeInsightsBtn.Click += (_, _) => SetActiveMode(GitWorkbenchMode.BranchesInsights);
        modeTabsPanel.Children.Add(_modeInsightsBtn);

        _modeBarBorder = new Border
        {
            Padding = new Thickness(14, 7, 14, 7),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = modeTabsPanel
        };
        Grid.SetRow(_modeBarBorder, 1);
        _rootGrid.Children.Add(_modeBarBorder);

        // =====================================================================
        // ROW 2: Content Host (Empty State + 3 Mode Views)
        // =====================================================================
        var contentHost = new Grid();
        Grid.SetRow(contentHost, 2);
        _rootGrid.Children.Add(contentHost);

        // --- Empty / Non-Repo State ---
        var emptyStack = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var emptyIcon = GitThemeHelper.MakeIcon("\uE895", 34);
        emptyIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _accentThemedIcons.Add(emptyIcon);
        emptyStack.Children.Add(emptyIcon);

        _emptyStateTitle = new TextBlock
        {
            Text = "Open a Git Repository",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptyStack.Children.Add(_emptyStateTitle);

        _emptyStateDesc = new TextBlock
        {
            Text = "Select an auto-discovered repository below, browse for any local folder, or initialize a new Git repository.",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptyStack.Children.Add(_emptyStateDesc);

        var emptyButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4)
        };

        _emptyInitRepoBtn = GitThemeHelper.MakeIconTextButton("\uE710", "Initialize Git Repo (git init)", accent: true);
        _emptyInitRepoBtn.Click += async (_, _) =>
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
        emptyButtons.Children.Add(_emptyInitRepoBtn);

        Button emptyDemoBtn = GitThemeHelper.MakeIconTextButton("\uE895", "Try Demo Repo", tooltip: "Create/open a sample Git repository with commits, diffs, branches & stashes");
        emptyDemoBtn.Click += async (_, _) => await _controller.CreateOrOpenDemoRepoAsync();
        emptyButtons.Children.Add(emptyDemoBtn);

        Button emptyBrowseBtn = GitThemeHelper.MakeIconTextButton("\uED25", "Browse Folder...");
        emptyBrowseBtn.Click += async (_, _) => await _controller.BrowseForRepoAsync();
        emptyButtons.Children.Add(emptyBrowseBtn);
        emptyStack.Children.Add(emptyButtons);

        _discoveredReposHeader = GitThemeHelper.MakeSectionLabel("Discovered Local Repositories", this);
        _discoveredReposHeader.Margin = new Thickness(0, 8, 0, 0);
        emptyStack.Children.Add(_discoveredReposHeader);

        _discoveredReposPanel = new StackPanel { Spacing = 6 };
        emptyStack.Children.Add(_discoveredReposPanel);

        _emptyStateCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24),
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            MinWidth = 520,
            Child = emptyStack
        };

        _emptyStateScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _emptyStateCard,
            Visibility = Visibility.Collapsed
        };
        contentHost.Children.Add(_emptyStateScroll);

        // =====================================================================
        // MODE 1: Changes & Diff
        // =====================================================================
        _changesModeGrid = new Grid
        {
            Padding = new Thickness(12),
            ColumnSpacing = 12
        };
        _changesModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300), MinWidth = 250 });
        _changesModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left Pane: Quick Commit + Staged & Working Tree Lists
        var leftPaneGrid = new Grid { RowSpacing = 10 };
        leftPaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftPaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var leftCommitPanel = new StackPanel { Spacing = 6 };
        _leftCommitLabel = GitThemeHelper.MakeSectionLabel("Commit Staged Changes", this);
        leftCommitPanel.Children.Add(_leftCommitLabel);

        // Rule #2: AcceptsReturn = true before any .Text assignment
        _leftCommitBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Commit subject (Ctrl+Enter)...",
            MinHeight = 52,
            MaxHeight = 88,
            FontSize = 12.5
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_leftCommitBox, ScrollBarVisibility.Auto);
        _leftCommitBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter &&
                (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
            {
                e.Handled = true;
                await TriggerTabCommitAsync();
            }
        };
        leftCommitPanel.Children.Add(_leftCommitBox);

        var leftCommitBtns = new Grid { ColumnSpacing = 6 };
        leftCommitBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        leftCommitBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftCommitBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftCommitBtnInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        leftCommitBtnInner.Children.Add(GitThemeHelper.MakeIcon("\uE73E", 12));
        _leftCommitBtnText = new TextBlock { Text = "Commit", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        leftCommitBtnInner.Children.Add(_leftCommitBtnText);

        _leftCommitBtn = new Button
        {
            Content = leftCommitBtnInner,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 5, 8, 5)
        };
        if (GitThemeHelper.TryGetStyle("AccentButtonStyle") is { } commitAccent)
        {
            _leftCommitBtn.Style = commitAccent;
        }
        _leftCommitBtn.Click += async (_, _) => await TriggerTabCommitAsync();
        Grid.SetColumn(_leftCommitBtn, 0);
        leftCommitBtns.Children.Add(_leftCommitBtn);

        Button stageAllBtn = GitThemeHelper.MakeIconOnlyButton("\uE710", "Stage all changes (git add -A)", fontSize: 12);
        stageAllBtn.Click += async (_, _) => await _controller.StageAllAsync();
        Grid.SetColumn(stageAllBtn, 1);
        leftCommitBtns.Children.Add(stageAllBtn);

        Button unstageAllBtn = GitThemeHelper.MakeIconOnlyButton("\uE738", "Unstage all staged changes", fontSize: 12);
        unstageAllBtn.Click += async (_, _) => await _controller.UnstageAllAsync();
        Grid.SetColumn(unstageAllBtn, 2);
        leftCommitBtns.Children.Add(unstageAllBtn);

        leftCommitPanel.Children.Add(leftCommitBtns);
        Grid.SetRow(leftCommitPanel, 0);
        leftPaneGrid.Children.Add(leftCommitPanel);

        var fileListsStack = new StackPanel { Spacing = 10 };
        _leftStagedHeader = GitThemeHelper.MakeSectionLabel("Staged (0)", this);
        fileListsStack.Children.Add(_leftStagedHeader);
        _leftStagedPanel = new StackPanel { Spacing = 3 };
        fileListsStack.Children.Add(_leftStagedPanel);

        _leftWorkingHeader = GitThemeHelper.MakeSectionLabel("Working Tree (0)", this);
        _leftWorkingHeader.Margin = new Thickness(0, 6, 0, 0);
        fileListsStack.Children.Add(_leftWorkingHeader);
        _leftWorkingPanel = new StackPanel { Spacing = 3 };
        fileListsStack.Children.Add(_leftWorkingPanel);

        var fileListScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = fileListsStack
        };
        Grid.SetRow(fileListScroll, 1);
        leftPaneGrid.Children.Add(fileListScroll);

        _changesLeftCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = leftPaneGrid
        };
        Grid.SetColumn(_changesLeftCard, 0);
        _changesModeGrid.Children.Add(_changesLeftCard);

        // Right Pane: File Action Header + Unified Diff Viewer
        var rightPaneGrid = new Grid { RowSpacing = 8 };
        rightPaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightPaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var diffHeaderGrid = new Grid { ColumnSpacing = 8 };
        diffHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diffHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var diffTitleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var diffPathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        _diffFilePathText = new TextBlock
        {
            Text = "No file selected",
            FontFamily = GitThemeHelper.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _diffScopePill = GitThemeHelper.MakePillBadge("DIFF", this, out _diffScopePillText);
        _diffScopePill.Visibility = Visibility.Collapsed;

        _diffStatsAddedText = new TextBlock
        {
            Text = string.Empty,
            FontFamily = GitThemeHelper.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _diffStatsRemovedText = new TextBlock
        {
            Text = string.Empty,
            FontFamily = GitThemeHelper.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        diffPathRow.Children.Add(_diffFilePathText);
        diffPathRow.Children.Add(_diffScopePill);
        diffPathRow.Children.Add(_diffStatsAddedText);
        diffPathRow.Children.Add(_diffStatsRemovedText);
        diffTitleStack.Children.Add(diffPathRow);
        Grid.SetColumn(diffTitleStack, 0);
        diffHeaderGrid.Children.Add(diffTitleStack);

        var diffActionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var stageToggleInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        stageToggleInner.Children.Add(GitThemeHelper.MakeIcon("\uE710", 12));
        _diffStageToggleText = new TextBlock { Text = "Stage", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        stageToggleInner.Children.Add(_diffStageToggleText);
        _diffStageToggleBtn = new Button
        {
            Content = stageToggleInner,
            Padding = new Thickness(9, 4, 9, 4),
            IsEnabled = false
        };
        _diffStageToggleBtn.Click += async (_, _) =>
        {
            if (_selectedFile is null)
            {
                return;
            }

            if (_selectedFile.IsStaged)
            {
                await _controller.UnstageFileAsync(_selectedFile.Path);
            }
            else
            {
                await _controller.StageFileAsync(_selectedFile.Path);
            }
        };
        diffActionsPanel.Children.Add(_diffStageToggleBtn);

        _diffDiscardBtn = GitThemeHelper.MakeIconTextButton("\uE7A7", "Discard", tooltip: "Discard unstaged edits (asks for confirmation)");
        _diffDiscardBtn.Padding = new Thickness(9, 4, 9, 4);
        _diffDiscardBtn.IsEnabled = false;
        _diffDiscardBtn.Click += async (_, _) =>
        {
            if (_selectedFile is not null && !_selectedFile.IsStaged)
            {
                await _controller.DiscardFileAsync(this, _selectedFile);
            }
        };
        diffActionsPanel.Children.Add(_diffDiscardBtn);

        _diffSideBySideBtn = GitThemeHelper.MakeIconTextButton("\uE8AB", "Side-by-Side", tooltip: "Open side-by-side comparison in DevTools Diff Viewer");
        _diffSideBySideBtn.Padding = new Thickness(9, 4, 9, 4);
        _diffSideBySideBtn.IsEnabled = false;
        _diffSideBySideBtn.Click += async (_, _) =>
        {
            if (_selectedFile is not null)
            {
                await _controller.OpenSideBySideDiffAsync(_selectedFile);
            }
        };
        diffActionsPanel.Children.Add(_diffSideBySideBtn);

        _diffRevealFileBtn = GitThemeHelper.MakeIconOnlyButton("\uE8B7", "Reveal selected file in File Explorer", fontSize: 12);
        _diffRevealFileBtn.IsEnabled = false;
        _diffRevealFileBtn.Click += async (_, _) =>
        {
            if (_selectedFile is not null && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
            {
                string fullFilePath = Path.Combine(_snapshot.RepoRoot, _selectedFile.Path.Replace('/', Path.DirectorySeparatorChar));
                await _controller.RevealInFileExplorerAsync(fullFilePath);
            }
        };
        diffActionsPanel.Children.Add(_diffRevealFileBtn);

        _diffCopyPathBtn = GitThemeHelper.MakeIconOnlyButton("\uE8C8", "Copy relative file path", fontSize: 12);
        _diffCopyPathBtn.IsEnabled = false;
        _diffCopyPathBtn.Click += (_, _) =>
        {
            if (_selectedFile is not null)
            {
                _controller.CopyToClipboard(_selectedFile.Path, "Relative Path");
            }
        };
        diffActionsPanel.Children.Add(_diffCopyPathBtn);

        Grid.SetColumn(diffActionsPanel, 1);
        diffHeaderGrid.Children.Add(diffActionsPanel);

        _diffHeaderBorder = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7, 10, 7),
            BorderThickness = new Thickness(1),
            Child = diffHeaderGrid
        };
        Grid.SetRow(_diffHeaderBorder, 0);
        rightPaneGrid.Children.Add(_diffHeaderBorder);

        _fileDiffViewer = new GitDiffViewerControl();
        Grid.SetRow(_fileDiffViewer, 1);
        rightPaneGrid.Children.Add(_fileDiffViewer);

        _changesRightCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = rightPaneGrid
        };
        Grid.SetColumn(_changesRightCard, 1);
        _changesModeGrid.Children.Add(_changesRightCard);

        contentHost.Children.Add(_changesModeGrid);

        // =====================================================================
        // MODE 2: Commit History
        // =====================================================================
        _historyModeGrid = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10,
            Visibility = Visibility.Collapsed
        };
        _historyModeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter Bar
        _historyModeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 170 }); // Commit Table
        _historyModeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.15, GridUnitType.Star), MinHeight = 200 }); // Commit Detail

        // Filter Bar
        var filterGrid = new Grid { ColumnSpacing = 8 };
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _historySearchBox = new TextBox
        {
            PlaceholderText = "Search commit message, author, or SHA..."
        };
        _historySearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                await LoadCommitHistoryAsync();
            }
        };
        Grid.SetColumn(_historySearchBox, 0);
        filterGrid.Children.Add(_historySearchBox);

        _historyAuthorBox = new TextBox
        {
            PlaceholderText = "Filter by author..."
        };
        _historyAuthorBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                await LoadCommitHistoryAsync();
            }
        };
        Grid.SetColumn(_historyAuthorBox, 1);
        filterGrid.Children.Add(_historyAuthorBox);

        _historyMaxCountCombo = new ComboBox { Width = 96 };
        _historyMaxCountCombo.Items.Add(new ComboBoxItem { Content = "50", Tag = 50 });
        _historyMaxCountCombo.Items.Add(new ComboBoxItem { Content = "100", Tag = 100 });
        _historyMaxCountCombo.Items.Add(new ComboBoxItem { Content = "250", Tag = 250 });
        _historyMaxCountCombo.SelectedIndex = 1;
        _historyMaxCountCombo.SelectionChanged += async (_, _) =>
        {
            if (_activeMode == GitWorkbenchMode.History && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
            {
                await LoadCommitHistoryAsync();
            }
        };
        Grid.SetColumn(_historyMaxCountCombo, 2);
        filterGrid.Children.Add(_historyMaxCountCombo);

        Button searchBtn = GitThemeHelper.MakeIconTextButton("\uE721", "Search", accent: true);
        searchBtn.Click += async (_, _) => await LoadCommitHistoryAsync();
        Grid.SetColumn(searchBtn, 3);
        filterGrid.Children.Add(searchBtn);

        Button clearFilterBtn = GitThemeHelper.MakeIconTextButton("\uE711", "Clear");
        clearFilterBtn.Click += async (_, _) =>
        {
            _historySearchBox.Text = string.Empty;
            _historyAuthorBox.Text = string.Empty;
            await LoadCommitHistoryAsync();
        };
        Grid.SetColumn(clearFilterBtn, 4);
        filterGrid.Children.Add(clearFilterBtn);

        _historyCountText = new TextBlock
        {
            Text = "0 commits",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        };
        Grid.SetColumn(_historyCountText, 5);
        filterGrid.Children.Add(_historyCountText);

        _historyFilterBar = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Child = filterGrid
        };
        Grid.SetRow(_historyFilterBar, 0);
        _historyModeGrid.Children.Add(_historyFilterBar);

        // Commit Table Card
        var tableContainer = new Grid();
        tableContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerCols = MakeCommitColumnsGrid();
        headerCols.Padding = new Thickness(10, 6, 10, 6);
        headerCols.Children.Add(MakeTableHeaderCell("SHA", 0));
        headerCols.Children.Add(MakeTableHeaderCell("COMMIT MESSAGE & REFS", 1));
        headerCols.Children.Add(MakeTableHeaderCell("AUTHOR", 2));
        headerCols.Children.Add(MakeTableHeaderCell("DATE", 3));

        _historyTableHeader = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerCols
        };
        Grid.SetRow(_historyTableHeader, 0);
        tableContainer.Children.Add(_historyTableHeader);

        _historyRowsPanel = new StackPanel { Spacing = 2, Padding = new Thickness(4) };
        var historyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _historyRowsPanel
        };
        Grid.SetRow(historyScroll, 1);
        tableContainer.Children.Add(historyScroll);

        _historyTableCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = tableContainer
        };
        Grid.SetRow(_historyTableCard, 1);
        _historyModeGrid.Children.Add(_historyTableCard);

        // Commit Details Card (Metadata + Changed Files + Diff)
        var detailGrid = new Grid { RowSpacing = 8 };
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var detailHeaderGrid = new Grid { ColumnSpacing = 8 };
        detailHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var detailMetaStack = new StackPanel { Spacing = 3 };
        _commitDetailSubjectText = new TextBlock
        {
            Text = "Select a commit above to inspect details and diff",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _commitDetailMetaText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _commitDetailBodyText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            Visibility = Visibility.Collapsed
        };
        detailMetaStack.Children.Add(_commitDetailSubjectText);
        detailMetaStack.Children.Add(_commitDetailMetaText);
        detailMetaStack.Children.Add(_commitDetailBodyText);
        Grid.SetColumn(detailMetaStack, 0);
        detailHeaderGrid.Children.Add(detailMetaStack);

        var detailRightActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _commitDetailSummaryText = new TextBlock
        {
            Text = string.Empty,
            FontFamily = GitThemeHelper.MonospaceFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        detailRightActions.Children.Add(_commitDetailSummaryText);

        _commitCopyShaBtn = GitThemeHelper.MakeIconTextButton("\uE8C8", "Copy SHA", tooltip: "Copy full commit SHA to clipboard");
        _commitCopyShaBtn.Padding = new Thickness(8, 4, 8, 4);
        _commitCopyShaBtn.IsEnabled = false;
        _commitCopyShaBtn.Click += (_, _) =>
        {
            if (_selectedCommitDetail is not null)
            {
                _controller.CopyToClipboard(_selectedCommitDetail.Commit.Hash, "Commit SHA");
            }
        };
        detailRightActions.Children.Add(_commitCopyShaBtn);
        Grid.SetColumn(detailRightActions, 1);
        detailHeaderGrid.Children.Add(detailRightActions);

        _commitDetailHeader = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7, 10, 7),
            BorderThickness = new Thickness(1),
            Child = detailHeaderGrid
        };
        Grid.SetRow(_commitDetailHeader, 0);
        detailGrid.Children.Add(_commitDetailHeader);

        var detailSplit = new Grid { ColumnSpacing = 10 };
        detailSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250), MinWidth = 200 });
        detailSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var filesPanelWrap = new Grid { RowSpacing = 6 };
        filesPanelWrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        filesPanelWrap.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var filesHdrRow = new Grid();
        filesHdrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filesHdrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _commitFilesHeader = GitThemeHelper.MakeSectionLabel("Changed Files (0)", this);
        Grid.SetColumn(_commitFilesHeader, 0);
        filesHdrRow.Children.Add(_commitFilesHeader);

        var allFilesBtn = new Button
        {
            Content = "All",
            FontSize = 11,
            Padding = new Thickness(7, 2, 7, 2),
            MinHeight = 22
        };
        allFilesBtn.Click += (_, _) =>
        {
            _selectedCommitFileFilter = null;
            RenderSelectedCommitDetail();
        };
        Grid.SetColumn(allFilesBtn, 1);
        filesHdrRow.Children.Add(allFilesBtn);

        Grid.SetRow(filesHdrRow, 0);
        filesPanelWrap.Children.Add(filesHdrRow);

        _commitFilesPanel = new StackPanel { Spacing = 3 };
        var commitFilesScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _commitFilesPanel
        };
        Grid.SetRow(commitFilesScroll, 1);
        filesPanelWrap.Children.Add(commitFilesScroll);

        _commitFilesBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Child = filesPanelWrap
        };
        Grid.SetColumn(_commitFilesBorder, 0);
        detailSplit.Children.Add(_commitFilesBorder);

        _commitDiffViewer = new GitDiffViewerControl();
        Grid.SetColumn(_commitDiffViewer, 1);
        detailSplit.Children.Add(_commitDiffViewer);

        Grid.SetRow(detailSplit, 1);
        detailGrid.Children.Add(detailSplit);

        _commitDetailCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = detailGrid
        };
        Grid.SetRow(_commitDetailCard, 2);
        _historyModeGrid.Children.Add(_commitDetailCard);

        contentHost.Children.Add(_historyModeGrid);

        // =====================================================================
        // MODE 3: Branches, Stashes & Insights
        // =====================================================================
        var insightsRoot = new StackPanel
        {
            Padding = new Thickness(14),
            Spacing = 14
        };

        // Top 4 Stat Summary Cards
        var statsGrid = new Grid { ColumnSpacing = 12 };
        for (int i = 0; i < 4; i++)
        {
            statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        _statCommitsCard = BuildStatCard("\uE81C", "Total Commits", "0", "Commits on HEAD", out _statCommitsValue, out _statCommitsCaption);
        Grid.SetColumn(_statCommitsCard, 0);
        statsGrid.Children.Add(_statCommitsCard);

        _statBranchesCard = BuildStatCard("\uE895", "Branches", "0", "0 local · 0 remote", out _statBranchesValue, out _statBranchesCaption);
        Grid.SetColumn(_statBranchesCard, 1);
        statsGrid.Children.Add(_statBranchesCard);

        _statTagsCard = BuildStatCard("\uE8EC", "Tags", "0", "Annotated & lightweight", out _statTagsValue, out _statTagsCaption);
        Grid.SetColumn(_statTagsCard, 2);
        statsGrid.Children.Add(_statTagsCard);

        _statStashesCard = BuildStatCard("\uE7B8", "Stashes", "0", "Saved work-in-progress", out _statStashesValue, out _statStashesCaption);
        Grid.SetColumn(_statStashesCard, 3);
        statsGrid.Children.Add(_statStashesCard);

        insightsRoot.Children.Add(statsGrid);

        // Bottom 2-column grid: Branches + Stashes on left, Contributors Bar Chart on right
        var insightsColumns = new Grid { ColumnSpacing = 14 };
        insightsColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        insightsColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftColStack = new StackPanel { Spacing = 14 };

        // Branches Manager Card
        var branchesCardInner = new StackPanel { Spacing = 10 };
        var branchesTopBar = new Grid { ColumnSpacing = 8 };
        branchesTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        branchesTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        branchesTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _branchesManagerTitle = new TextBlock
        {
            Text = "Branches Manager",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_branchesManagerTitle, 0);
        branchesTopBar.Children.Add(_branchesManagerTitle);

        var branchFilters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _branchFilterAllBtn = new ToggleButton { Content = "All", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), IsChecked = true };
        _branchFilterLocalBtn = new ToggleButton { Content = "Local", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), IsChecked = false };
        _branchFilterRemoteBtn = new ToggleButton { Content = "Remote", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), IsChecked = false };
        _branchFilterAllBtn.Click += (_, _) => SetBranchFilter(0);
        _branchFilterLocalBtn.Click += (_, _) => SetBranchFilter(1);
        _branchFilterRemoteBtn.Click += (_, _) => SetBranchFilter(2);
        branchFilters.Children.Add(_branchFilterAllBtn);
        branchFilters.Children.Add(_branchFilterLocalBtn);
        branchFilters.Children.Add(_branchFilterRemoteBtn);
        Grid.SetColumn(branchFilters, 1);
        branchesTopBar.Children.Add(branchFilters);

        Button createBranchBtn = GitThemeHelper.MakeIconTextButton("\uE710", "New Branch", accent: true);
        createBranchBtn.Padding = new Thickness(9, 4, 9, 4);
        createBranchBtn.Click += async (_, _) => await _controller.CreateBranchAsync(this);
        Grid.SetColumn(createBranchBtn, 2);
        branchesTopBar.Children.Add(createBranchBtn);

        branchesCardInner.Children.Add(branchesTopBar);
        _branchesManagerList = new StackPanel { Spacing = 5 };
        branchesCardInner.Children.Add(_branchesManagerList);

        _branchesManagerCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = branchesCardInner
        };
        leftColStack.Children.Add(_branchesManagerCard);

        // Stashes Manager Card
        var stashesCardInner = new StackPanel { Spacing = 10 };
        var stashesTopBar = new Grid { ColumnSpacing = 8 };
        stashesTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stashesTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _stashesManagerTitle = new TextBlock
        {
            Text = "Stash Manager",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_stashesManagerTitle, 0);
        stashesTopBar.Children.Add(_stashesManagerTitle);

        Button stashPushBtn = GitThemeHelper.MakeIconTextButton("\uE7B8", "Stash Changes", tooltip: "Save working changes to a new stash");
        stashPushBtn.Padding = new Thickness(9, 4, 9, 4);
        stashPushBtn.Click += async (_, _) => await _controller.StashPushAsync(this);
        Grid.SetColumn(stashPushBtn, 1);
        stashesTopBar.Children.Add(stashPushBtn);

        stashesCardInner.Children.Add(stashesTopBar);
        _stashesManagerList = new StackPanel { Spacing = 6 };
        stashesCardInner.Children.Add(_stashesManagerList);

        _stashesManagerCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = stashesCardInner
        };
        leftColStack.Children.Add(_stashesManagerCard);

        Grid.SetColumn(leftColStack, 0);
        insightsColumns.Children.Add(leftColStack);

        // Right Column: Top Contributors Horizontal Bar Chart Card
        var contribInner = new StackPanel { Spacing = 10 };
        _contributorsTitle = new TextBlock
        {
            Text = "Top Contributors",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        };
        _contributorsSubtitle = new TextBlock
        {
            Text = "Commit share across repository history",
            FontSize = 11.5
        };
        contribInner.Children.Add(_contributorsTitle);
        contribInner.Children.Add(_contributorsSubtitle);

        _contributorsChartPanel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        contribInner.Children.Add(_contributorsChartPanel);

        _contributorsCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            VerticalAlignment = VerticalAlignment.Top,
            Child = contribInner
        };
        Grid.SetColumn(_contributorsCard, 1);
        insightsColumns.Children.Add(_contributorsCard);

        insightsRoot.Children.Add(insightsColumns);

        _insightsModeScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = insightsRoot,
            Visibility = Visibility.Collapsed
        };
        contentHost.Children.Add(_insightsModeScroll);

        Content = _rootGrid;

        Loaded += (_, _) =>
        {
            UpdateSnapshot(_controller.CurrentSnapshot);
        };
        ActualThemeChanged += (_, _) => ApplyThemeAndRenderAll();
    }

    public void DisposeCancellations()
    {
        CancelAndDispose(ref _diffCts);
        CancelAndDispose(ref _historyCts);
        CancelAndDispose(ref _commitDetailCts);
    }

    public void SetActiveMode(GitWorkbenchMode mode)
    {
        _activeMode = mode;
        _modeChangesBtn.IsChecked = mode == GitWorkbenchMode.Changes;
        _modeHistoryBtn.IsChecked = mode == GitWorkbenchMode.History;
        _modeInsightsBtn.IsChecked = mode == GitWorkbenchMode.BranchesInsights;

        UpdateModeVisibility();

        if (mode == GitWorkbenchMode.History &&
            !string.IsNullOrWhiteSpace(_snapshot.RepoRoot) &&
            (!string.Equals(_lastLoadedHistoryRepo, _snapshot.RepoRoot, StringComparison.OrdinalIgnoreCase) || _commits.Count == 0))
        {
            _ = LoadCommitHistoryAsync();
        }
    }

    public void FocusFileChange(GitFileChange file)
    {
        SetActiveMode(GitWorkbenchMode.Changes);
        _selectedFile = file;
        RenderChangesLists();
        _ = LoadSelectedFileDiffAsync();
    }

    public void UpdateSnapshot(GitWorkspaceSnapshot snapshot)
    {
        string? previousRepo = _snapshot.RepoRoot;
        _snapshot = snapshot ?? new GitWorkspaceSnapshot();

        bool repoChanged = !string.Equals(previousRepo, _snapshot.RepoRoot, StringComparison.OrdinalIgnoreCase);
        if (repoChanged)
        {
            _selectedFile = null;
            _currentFileDiff = null;
            _commits = Array.Empty<GitCommitEntry>();
            _selectedCommitHash = null;
            _selectedCommitDetail = null;
            _selectedCommitFileFilter = null;
            _lastLoadedHistoryRepo = null;
        }
        else if (_selectedFile is not null && _snapshot.Status is not null)
        {
            // Keep selected file matched to fresh status object (or clear if it disappeared after stage/unstage/commit).
            IReadOnlyList<GitFileChange> pool = _selectedFile.IsStaged
                ? _snapshot.Status.StagedFiles
                : _snapshot.Status.WorkingTreeFiles;
            GitFileChange? refreshed = pool.FirstOrDefault(f => string.Equals(f.Path, _selectedFile.Path, StringComparison.OrdinalIgnoreCase));
            if (refreshed is not null)
            {
                _selectedFile = refreshed;
            }
            else
            {
                // If user just staged/unstaged the file, follow it to the opposite list if present!
                IReadOnlyList<GitFileChange> otherPool = _selectedFile.IsStaged
                    ? _snapshot.Status.WorkingTreeFiles
                    : _snapshot.Status.StagedFiles;
                _selectedFile = otherPool.FirstOrDefault(f => string.Equals(f.Path, _selectedFile.Path, StringComparison.OrdinalIgnoreCase));
            }
        }

        // Auto-select first changed file if none selected and changes exist.
        if (_selectedFile is null && _snapshot.Status is not null)
        {
            _selectedFile = _snapshot.Status.WorkingTreeFiles.FirstOrDefault()
                ?? _snapshot.Status.StagedFiles.FirstOrDefault();
        }

        ApplyThemeAndRenderAll();

        if (!string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
        {
            if (_selectedFile is not null)
            {
                _ = LoadSelectedFileDiffAsync();
            }
            else
            {
                UpdateDiffHeaderAndEmpty();
            }

            if (_activeMode == GitWorkbenchMode.History || repoChanged)
            {
                _ = LoadCommitHistoryAsync();
            }
        }
    }

    private async Task RefreshAllWithHistoryAsync()
    {
        await _controller.RefreshAllAsync();
        if (!string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
        {
            await LoadCommitHistoryAsync();
        }
    }

    private async Task TriggerTabCommitAsync()
    {
        string msg = _leftCommitBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(msg))
        {
            return;
        }

        bool committed = await _controller.CommitAsync(msg);
        if (committed)
        {
            _leftCommitBox.Text = string.Empty;
            await LoadCommitHistoryAsync();
        }
    }

    private void SetBranchFilter(int filterMode)
    {
        _branchFilterMode = filterMode;
        _branchFilterAllBtn.IsChecked = filterMode == 0;
        _branchFilterLocalBtn.IsChecked = filterMode == 1;
        _branchFilterRemoteBtn.IsChecked = filterMode == 2;
        RenderBranchesManager();
    }

    private void UpdateModeVisibility()
    {
        bool hasRepo = _snapshot.IsGitAvailable && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot) && _snapshot.Status is not null;

        _modeBarBorder.Visibility = hasRepo ? Visibility.Visible : Visibility.Collapsed;
        _emptyStateScroll.Visibility = hasRepo ? Visibility.Collapsed : Visibility.Visible;
        _changesModeGrid.Visibility = hasRepo && _activeMode == GitWorkbenchMode.Changes ? Visibility.Visible : Visibility.Collapsed;
        _historyModeGrid.Visibility = hasRepo && _activeMode == GitWorkbenchMode.History ? Visibility.Visible : Visibility.Collapsed;
        _insightsModeScroll.Visibility = hasRepo && _activeMode == GitWorkbenchMode.BranchesInsights ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyThemeAndRenderAll()
    {
        Brush layerBg = GitThemeHelper.LayerBackground(this);
        Brush cardBg = GitThemeHelper.CardBackground(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush cardBorder = GitThemeHelper.CardBorder(this);
        Brush divider = GitThemeHelper.DividerBrush(this);
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush accentText = GitThemeHelper.AccentText(this);

        _rootGrid.Background = layerBg;
        _topBarBorder.Background = cardBg;
        _topBarBorder.BorderBrush = divider;
        _modeBarBorder.Background = layerBg;
        _modeBarBorder.BorderBrush = divider;

        _repoHeaderIcon.Foreground = accentText;
        _repoTitleText.Foreground = primaryText;
        _repoFullPathText.Foreground = secondaryText;

        foreach (TextBlock lbl in _secondaryThemedLabels)
        {
            lbl.Foreground = secondaryText;
        }

        foreach (FontIcon ic in _accentThemedIcons)
        {
            ic.Foreground = accentText;
        }

        _openTerminalBtn.IsEnabled = _controller.CanOpenInTerminal && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot ?? _snapshot.SelectedFolder);
        _revealExplorerBtn.IsEnabled = _controller.CanRevealInFileExplorer && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot ?? _snapshot.SelectedFolder);

        foreach (Border card in new[]
        {
            _emptyStateCard, _changesLeftCard, _changesRightCard,
            _historyFilterBar, _historyTableCard, _commitDetailCard,
            _statCommitsCard, _statBranchesCard, _statTagsCard, _statStashesCard,
            _branchesManagerCard, _stashesManagerCard, _contributorsCard
        })
        {
            card.Background = cardBg;
            card.BorderBrush = cardBorder;
        }

        _diffHeaderBorder.Background = subtleBg;
        _diffHeaderBorder.BorderBrush = cardBorder;
        _commitDetailHeader.Background = subtleBg;
        _commitDetailHeader.BorderBrush = cardBorder;
        _commitFilesBorder.Background = layerBg;
        _commitFilesBorder.BorderBrush = cardBorder;
        _historyTableHeader.Background = subtleBg;
        _historyTableHeader.BorderBrush = divider;

        _emptyStateTitle.Foreground = primaryText;
        _emptyStateDesc.Foreground = secondaryText;
        _discoveredReposHeader.Foreground = secondaryText;
        _leftCommitLabel.Foreground = secondaryText;
        _leftStagedHeader.Foreground = secondaryText;
        _leftWorkingHeader.Foreground = secondaryText;
        _diffFilePathText.Foreground = primaryText;
        _historyCountText.Foreground = secondaryText;
        _commitDetailSubjectText.Foreground = primaryText;
        _commitDetailMetaText.Foreground = secondaryText;
        _commitDetailBodyText.Foreground = primaryText;
        _commitDetailSummaryText.Foreground = secondaryText;
        _commitFilesHeader.Foreground = secondaryText;
        _branchesManagerTitle.Foreground = primaryText;
        _stashesManagerTitle.Foreground = primaryText;
        _contributorsTitle.Foreground = primaryText;
        _contributorsSubtitle.Foreground = secondaryText;

        UpdateModeVisibility();

        bool hasRepo = _snapshot.IsGitAvailable && !string.IsNullOrWhiteSpace(_snapshot.RepoRoot) && _snapshot.Status is not null;
        if (!hasRepo)
        {
            RenderEmptyState();
            return;
        }

        GitRepoStatus status = _snapshot.Status!;
        string repoName = Path.GetFileName(status.RepoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _repoTitleText.Text = string.IsNullOrWhiteSpace(repoName) ? status.RepoRoot : repoName;
        _repoFullPathText.Text = status.RepoRoot;

        string branchLabel = status.IsUnborn ? $"{status.Branch} (unborn)" : status.Branch;
        (Brush bFg, Brush bBg, Brush bBorder) = GitThemeHelper.GetRefPillColors(this, status.IsDetached ? "tag:" : "HEAD");
        _topBranchPillText.Text = branchLabel;
        _topBranchPillText.Foreground = bFg;
        _topBranchPill.Background = bBg;
        _topBranchPill.BorderBrush = bBorder;

        if (status.Ahead > 0 || status.Behind > 0)
        {
            var parts = new List<string>(2);
            if (status.Ahead > 0) parts.Add($"↑{status.Ahead}");
            if (status.Behind > 0) parts.Add($"↓{status.Behind}");
            _topSyncPillText.Text = string.Join(" ", parts);
            _topSyncPillText.Foreground = primaryText;
            _topSyncPill.Background = subtleBg;
            _topSyncPill.BorderBrush = cardBorder;
            _topSyncPill.Visibility = Visibility.Visible;
        }
        else
        {
            _topSyncPill.Visibility = Visibility.Collapsed;
        }

        _modeChangesLabel.Text = status.TotalChangeCount > 0
            ? $"Changes & Diff ({status.TotalChangeCount})"
            : "Changes & Diff";

        _leftCommitBtnText.Text = status.StagedFiles.Count > 0
            ? $"Commit ({status.StagedFiles.Count})"
            : "Commit";
        _leftCommitBtn.IsEnabled = status.StagedFiles.Count > 0;

        RenderChangesLists();
        UpdateDiffHeaderAndEmpty();
        RenderCommitTable();
        RenderSelectedCommitDetail();
        RenderInsightsDashboard();
        _fileDiffViewer.RefreshTheme();
        _commitDiffViewer.RefreshTheme();
    }

    private void RenderEmptyState()
    {
        _repoTitleText.Text = "Git Workbench";
        _topBranchPillText.Text = _snapshot.IsGitAvailable ? "no repo" : "git missing";
        _topBranchPillText.Foreground = _snapshot.IsGitAvailable ? GitThemeHelper.SecondaryText(this) : GitThemeHelper.ErrorBrush(this);
        _topBranchPill.Background = GitThemeHelper.SubtleSurface(this);
        _topBranchPill.BorderBrush = GitThemeHelper.CardBorder(this);
        _topSyncPill.Visibility = Visibility.Collapsed;
        _repoFullPathText.Text = _snapshot.SelectedFolder ?? "No repository currently selected.";

        if (!_snapshot.IsGitAvailable)
        {
            _emptyStateTitle.Text = "Git CLI Not Detected";
            _emptyStateDesc.Text = "git.exe was not found on your system PATH. Install Git for Windows and click Refresh.";
            _emptyInitRepoBtn.Visibility = Visibility.Collapsed;
        }
        else if (!string.IsNullOrWhiteSpace(_snapshot.SelectedFolder))
        {
            _emptyStateTitle.Text = "Folder Is Not a Git Repository";
            _emptyStateDesc.Text = $"'{_snapshot.SelectedFolder}' is not inside a Git repository. You can initialize one here with `git init`, browse for another folder, or open a discovered repo below.";
            _emptyInitRepoBtn.Visibility = Visibility.Visible;
        }
        else
        {
            _emptyStateTitle.Text = "Welcome to Git Workbench";
            _emptyStateDesc.Text = "Choose a discovered repository below or browse to any local folder to inspect changes, diffs, commit history, branches, and contributor insights.";
            _emptyInitRepoBtn.Visibility = Visibility.Collapsed;
        }

        _discoveredReposPanel.Children.Clear();
        if (_snapshot.KnownRepositories.Count == 0)
        {
            _discoveredReposHeader.Visibility = Visibility.Collapsed;
            return;
        }

        _discoveredReposHeader.Visibility = Visibility.Visible;
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush borderBrush = GitThemeHelper.CardBorder(this);
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);

        foreach (string repoPath in _snapshot.KnownRepositories.Take(10))
        {
            string name = Path.GetFileName(repoPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = GitThemeHelper.MakeIcon("\uE895", 14, GitThemeHelper.AccentText(this));
            Grid.SetColumn(icon, 0);
            rowGrid.Children.Add(icon);

            var txtStack = new StackPanel { Spacing = 1 };
            txtStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(name) ? repoPath : name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText
            });
            txtStack.Children.Add(new TextBlock
            {
                Text = repoPath,
                FontSize = 11,
                Foreground = secondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(txtStack, 1);
            rowGrid.Children.Add(txtStack);

            Button openBtn = GitThemeHelper.MakeIconTextButton("\uE8AD", "Open");
            openBtn.Padding = new Thickness(9, 4, 9, 4);
            openBtn.Click += async (_, _) => await _controller.SelectFolderAsync(repoPath);
            Grid.SetColumn(openBtn, 2);
            rowGrid.Children.Add(openBtn);

            _discoveredReposPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = subtleBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Child = rowGrid
            });
        }
    }

    // =========================================================================
    // MODE 1: Changes & Diff Rendering & Loading
    // =========================================================================

    private void RenderChangesLists()
    {
        _leftStagedPanel.Children.Clear();
        _leftWorkingPanel.Children.Clear();

        if (_snapshot.Status is null)
        {
            return;
        }

        GitRepoStatus status = _snapshot.Status;
        _leftStagedHeader.Text = $"STAGED ({status.StagedFiles.Count})";
        _leftWorkingHeader.Text = $"WORKING TREE ({status.WorkingTreeFiles.Count})";

        RenderSelectableChangeList(_leftStagedPanel, status.StagedFiles, staged: true, emptyLabel: "No staged changes.");
        RenderSelectableChangeList(_leftWorkingPanel, status.WorkingTreeFiles, staged: false, emptyLabel: "Working tree is clean.");
    }

    private void RenderSelectableChangeList(StackPanel container, IReadOnlyList<GitFileChange> files, bool staged, string emptyLabel)
    {
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush selectedBg = GitThemeHelper.SelectedSurface(this);

        if (files.Count == 0)
        {
            container.Children.Add(new TextBlock
            {
                Text = emptyLabel,
                FontSize = 12,
                Foreground = secondaryText,
                Margin = new Thickness(4, 2, 4, 2)
            });
            return;
        }

        foreach (GitFileChange file in files)
        {
            bool isSelected = _selectedFile is not null &&
                              _selectedFile.IsStaged == staged &&
                              string.Equals(_selectedFile.Path, file.Path, StringComparison.OrdinalIgnoreCase);

            string fileName = Path.GetFileName(file.Path);
            string dirName = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? string.Empty;

            var row = new Grid
            {
                ColumnSpacing = 6,
                Padding = new Thickness(6, 5, 4, 5),
                Background = isSelected ? selectedBg : subtleBg,
                CornerRadius = new CornerRadius(4)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = GitThemeHelper.MakeStatusBadge(file.StatusBadge, this);
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var selectBtn = new Button
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 0, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            var nameStack = new StackPanel { Spacing = 0 };
            nameStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(fileName) ? file.Path : fileName,
                FontSize = 12,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(dirName))
            {
                nameStack.Children.Add(new TextBlock
                {
                    Text = dirName,
                    FontSize = 10.5,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            selectBtn.Content = nameStack;
            ToolTipService.SetToolTip(selectBtn, file.DisplayPath);
            selectBtn.Click += (_, _) =>
            {
                _selectedFile = file;
                RenderChangesLists();
                _ = LoadSelectedFileDiffAsync();
            };
            Grid.SetColumn(selectBtn, 1);
            row.Children.Add(selectBtn);

            Button inlineBtn = staged
                ? GitThemeHelper.MakeIconOnlyButton("\uE738", $"Unstage {file.Path}", fontSize: 11, minWidth: 24, minHeight: 22)
                : GitThemeHelper.MakeIconOnlyButton("\uE710", $"Stage {file.Path}", fontSize: 11, minWidth: 24, minHeight: 22);
            inlineBtn.Click += async (_, _) =>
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
            Grid.SetColumn(inlineBtn, 2);
            row.Children.Add(inlineBtn);

            container.Children.Add(row);
        }
    }

    private void UpdateDiffHeaderAndEmpty()
    {
        if (_selectedFile is null)
        {
            _diffFilePathText.Text = _snapshot.Status?.IsClean == true
                ? "Working tree is clean"
                : "Select a changed file to view its diff";
            _diffScopePill.Visibility = Visibility.Collapsed;
            _diffStatsAddedText.Text = string.Empty;
            _diffStatsRemovedText.Text = string.Empty;
            _diffStageToggleBtn.IsEnabled = false;
            _diffDiscardBtn.IsEnabled = false;
            _diffSideBySideBtn.IsEnabled = false;
            _diffRevealFileBtn.IsEnabled = false;
            _diffCopyPathBtn.IsEnabled = false;

            if (_snapshot.Status?.IsClean == true)
            {
                _fileDiffViewer.ShowEmpty(
                    "Working tree is clean",
                    "There are no uncommitted edits. Switch to Commit History or Branches & Insights to explore repository history.");
            }
            else
            {
                _fileDiffViewer.ShowEmpty(
                    "Select a file to inspect its diff",
                    "Click any staged or working tree file on the left to view color-coded unified diff hunks.");
            }

            return;
        }

        _diffFilePathText.Text = _selectedFile.DisplayPath;
        ToolTipService.SetToolTip(_diffFilePathText, _selectedFile.DisplayPath);

        _diffScopePill.Visibility = Visibility.Visible;
        _diffScopePillText.Text = _selectedFile.IsStaged ? "STAGED" : (_selectedFile.IsUntracked ? "UNTRACKED" : "WORKING TREE");
        (Brush scopeFg, Brush scopeBg) = GitThemeHelper.GetStatusBadgeColors(this, _selectedFile.StatusBadge);
        _diffScopePillText.Foreground = scopeFg;
        _diffScopePill.Background = scopeBg;
        _diffScopePill.BorderBrush = GitThemeHelper.CardBorder(this);

        _diffStageToggleBtn.IsEnabled = true;
        _diffStageToggleText.Text = _selectedFile.IsStaged ? "Unstage" : "Stage";
        _diffDiscardBtn.IsEnabled = !_selectedFile.IsStaged;
        _diffSideBySideBtn.IsEnabled = _controller.CanOpenSideBySideDiff;
        _diffRevealFileBtn.IsEnabled = _controller.CanRevealInFileExplorer;
        _diffCopyPathBtn.IsEnabled = true;

        if (_currentFileDiff is not null &&
            string.Equals(_currentFileDiff.RelativePath, _selectedFile.Path, StringComparison.OrdinalIgnoreCase) &&
            _currentFileDiff.IsStaged == _selectedFile.IsStaged)
        {
            _diffStatsAddedText.Text = _currentFileDiff.Additions > 0 ? $"+{_currentFileDiff.Additions}" : string.Empty;
            _diffStatsAddedText.Foreground = GitThemeHelper.SuccessBrush(this);
            _diffStatsRemovedText.Text = _currentFileDiff.Deletions > 0 ? $"-{_currentFileDiff.Deletions}" : string.Empty;
            _diffStatsRemovedText.Foreground = GitThemeHelper.ErrorBrush(this);
        }
        else
        {
            _diffStatsAddedText.Text = string.Empty;
            _diffStatsRemovedText.Text = string.Empty;
        }
    }

    private async Task LoadSelectedFileDiffAsync()
    {
        if (_selectedFile is null || string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
        {
            UpdateDiffHeaderAndEmpty();
            return;
        }

        GitFileChange targetFile = _selectedFile;
        string repoRoot = _snapshot.RepoRoot;

        CancelAndDispose(ref _diffCts);
        _diffCts = new CancellationTokenSource();
        CancellationToken ct = _diffCts.Token;

        UpdateDiffHeaderAndEmpty();

        try
        {
            GitDiffResult diff = await Task.Run(
                () => _controller.GitService.GetFileDiffAsync(repoRoot, targetFile.Path, targetFile.IsStaged, ct),
                ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _currentFileDiff = diff;
            UpdateDiffHeaderAndEmpty();
            _fileDiffViewer.SetDiffLines(
                diff.Lines,
                isTruncated: diff.IsTruncated,
                isBinary: diff.IsBinary,
                emptyMessage: $"No diff output for '{targetFile.Path}'");
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection.
        }
        catch (Exception ex)
        {
            _fileDiffViewer.ShowEmpty("Could not load diff", ex.Message);
        }
    }

    // =========================================================================
    // MODE 2: Commit History Loading & Rendering
    // =========================================================================

    private async Task LoadCommitHistoryAsync()
    {
        if (string.IsNullOrWhiteSpace(_snapshot.RepoRoot))
        {
            return;
        }

        string repoRoot = _snapshot.RepoRoot;
        string? search = string.IsNullOrWhiteSpace(_historySearchBox.Text) ? null : _historySearchBox.Text.Trim();
        string? author = string.IsNullOrWhiteSpace(_historyAuthorBox.Text) ? null : _historyAuthorBox.Text.Trim();
        int maxCount = (_historyMaxCountCombo.SelectedItem as ComboBoxItem)?.Tag is int tagCount ? tagCount : 100;

        CancelAndDispose(ref _historyCts);
        _historyCts = new CancellationTokenSource();
        CancellationToken ct = _historyCts.Token;

        try
        {
            IReadOnlyList<GitCommitEntry> commits = await Task.Run(
                () => _controller.GitService.GetCommitLogAsync(repoRoot, maxCount, search, author, ct),
                ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _lastLoadedHistoryRepo = repoRoot;
            _commits = commits;
            _historyCountText.Text = $"{commits.Count} commit{(commits.Count == 1 ? string.Empty : "s")}";

            if (_selectedCommitHash is null || !commits.Any(c => string.Equals(c.Hash, _selectedCommitHash, StringComparison.OrdinalIgnoreCase)))
            {
                _selectedCommitHash = commits.FirstOrDefault()?.Hash;
                _selectedCommitDetail = null;
                _selectedCommitFileFilter = null;
            }

            RenderCommitTable();

            if (!string.IsNullOrWhiteSpace(_selectedCommitHash))
            {
                await LoadCommitDetailAsync(_selectedCommitHash);
            }
            else
            {
                RenderSelectedCommitDetail();
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
        catch (Exception ex)
        {
            _historyCountText.Text = "Error";
            _historyRowsPanel.Children.Clear();
            _historyRowsPanel.Children.Add(new TextBlock
            {
                Text = $"Could not load commit history: {ex.Message}",
                FontSize = 12,
                Foreground = GitThemeHelper.ErrorBrush(this),
                Margin = new Thickness(10)
            });
        }
    }

    private void RenderCommitTable()
    {
        _historyRowsPanel.Children.Clear();

        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush accentText = GitThemeHelper.AccentText(this);
        Brush selectedBg = GitThemeHelper.SelectedSurface(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);

        if (_commits.Count == 0)
        {
            _historyRowsPanel.Children.Add(new TextBlock
            {
                Text = "No commits match the current filter (or repository has no commits yet).",
                FontSize = 12.5,
                Foreground = secondaryText,
                Margin = new Thickness(12, 14, 12, 14)
            });
            return;
        }

        foreach (GitCommitEntry commit in _commits)
        {
            bool isSelected = string.Equals(_selectedCommitHash, commit.Hash, StringComparison.OrdinalIgnoreCase);

            Grid rowGrid = MakeCommitColumnsGrid();
            rowGrid.Padding = new Thickness(6, 5, 6, 5);

            // Col 0: Short SHA
            var shaPill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Background = subtleBg,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = commit.ShortHash,
                    FontFamily = GitThemeHelper.MonospaceFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentText
                }
            };
            Grid.SetColumn(shaPill, 0);
            rowGrid.Children.Add(shaPill);

            // Col 1: Ref pills + Subject
            var msgPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (string refLabel in commit.Refs.Take(3))
            {
                msgPanel.Children.Add(GitThemeHelper.MakeRefPill(refLabel, this));
            }
            msgPanel.Children.Add(new TextBlock
            {
                Text = commit.Subject,
                FontSize = 12.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(msgPanel, 1);
            rowGrid.Children.Add(msgPanel);

            // Col 2: Author
            var authorText = new TextBlock
            {
                Text = commit.AuthorName,
                FontSize = 12,
                Foreground = secondaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(authorText, 2);
            rowGrid.Children.Add(authorText);

            // Col 3: Relative date
            var dateText = new TextBlock
            {
                Text = commit.RelativeDate,
                FontSize = 11.5,
                Foreground = secondaryText,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dateText, 3);
            rowGrid.Children.Add(dateText);

            var rowButton = new Button
            {
                Content = rowGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Background = isSelected ? selectedBg : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(rowButton, $"{commit.Hash}\n{commit.Subject}\n{commit.AuthorName} <{commit.AuthorEmail}> · {commit.IsoDate}");
            rowButton.Click += async (_, _) =>
            {
                _selectedCommitHash = commit.Hash;
                _selectedCommitFileFilter = null;
                RenderCommitTable();
                await LoadCommitDetailAsync(commit.Hash);
            };

            _historyRowsPanel.Children.Add(rowButton);
        }
    }

    private async Task LoadCommitDetailAsync(string hash)
    {
        if (string.IsNullOrWhiteSpace(_snapshot.RepoRoot) || string.IsNullOrWhiteSpace(hash))
        {
            return;
        }

        string repoRoot = _snapshot.RepoRoot;
        CancelAndDispose(ref _commitDetailCts);
        _commitDetailCts = new CancellationTokenSource();
        CancellationToken ct = _commitDetailCts.Token;

        try
        {
            GitCommitDetail? detail = await Task.Run(
                () => _controller.GitService.GetCommitDetailAsync(repoRoot, hash, ct),
                ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _selectedCommitDetail = detail;
            RenderSelectedCommitDetail();
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
        catch (Exception ex)
        {
            _commitDiffViewer.ShowEmpty("Could not inspect commit", ex.Message);
        }
    }

    private void RenderSelectedCommitDetail()
    {
        _commitFilesPanel.Children.Clear();

        if (_selectedCommitDetail is null)
        {
            _commitDetailSubjectText.Text = "Select a commit above to inspect details and diff";
            _commitDetailMetaText.Text = string.Empty;
            _commitDetailBodyText.Visibility = Visibility.Collapsed;
            _commitDetailSummaryText.Text = string.Empty;
            _commitCopyShaBtn.IsEnabled = false;
            _commitFilesHeader.Text = "CHANGED FILES (0)";
            _commitDiffViewer.ShowEmpty("No commit selected", "Choose any commit in the history table above to view changed files and patch diff.");
            return;
        }

        GitCommitDetail detail = _selectedCommitDetail;
        GitCommitEntry c = detail.Commit;

        _commitDetailSubjectText.Text = c.Subject;
        _commitDetailMetaText.Text = $"{c.ShortHash} · {c.AuthorName} <{c.AuthorEmail}> · {c.RelativeDate} ({c.IsoDate})";
        if (!string.IsNullOrWhiteSpace(c.Body))
        {
            _commitDetailBodyText.Text = c.Body;
            _commitDetailBodyText.Visibility = Visibility.Visible;
        }
        else
        {
            _commitDetailBodyText.Visibility = Visibility.Collapsed;
        }

        _commitDetailSummaryText.Text = $"{detail.ChangedFiles.Count} file(s) · +{detail.TotalAdditions} -{detail.TotalDeletions}";
        _commitCopyShaBtn.IsEnabled = true;

        _commitFilesHeader.Text = $"CHANGED FILES ({detail.ChangedFiles.Count})";

        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush selectedBg = GitThemeHelper.SelectedSurface(this);
        Brush successFg = GitThemeHelper.SuccessBrush(this);
        Brush errorFg = GitThemeHelper.ErrorBrush(this);

        if (detail.ChangedFiles.Count == 0)
        {
            _commitFilesPanel.Children.Add(new TextBlock
            {
                Text = "No file stats for this commit.",
                FontSize = 11.5,
                Foreground = secondaryText
            });
        }
        else
        {
            foreach (GitCommitFileStat file in detail.ChangedFiles)
            {
                bool isFiltered = string.Equals(_selectedCommitFileFilter, file.Path, StringComparison.OrdinalIgnoreCase);

                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border badge = GitThemeHelper.MakeStatusBadge(file.Status, this);
                Grid.SetColumn(badge, 0);
                row.Children.Add(badge);

                var pathTxt = new TextBlock
                {
                    Text = Path.GetFileName(file.Path),
                    FontSize = 11.5,
                    FontWeight = isFiltered ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = primaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(pathTxt, 1);
                row.Children.Add(pathTxt);

                var statPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                if (file.IsBinary)
                {
                    statPanel.Children.Add(new TextBlock { Text = "bin", FontSize = 10.5, Foreground = secondaryText, FontFamily = GitThemeHelper.MonospaceFont });
                }
                else
                {
                    if (file.Additions > 0)
                    {
                        statPanel.Children.Add(new TextBlock { Text = $"+{file.Additions}", FontSize = 10.5, Foreground = successFg, FontFamily = GitThemeHelper.MonospaceFont });
                    }
                    if (file.Deletions > 0)
                    {
                        statPanel.Children.Add(new TextBlock { Text = $"-{file.Deletions}", FontSize = 10.5, Foreground = errorFg, FontFamily = GitThemeHelper.MonospaceFont });
                    }
                }
                Grid.SetColumn(statPanel, 2);
                row.Children.Add(statPanel);

                var btn = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(5, 4, 5, 4),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Background = isFiltered ? selectedBg : subtleBg
                };
                ToolTipService.SetToolTip(btn, $"{file.Path} (+{file.Additions} / -{file.Deletions})\nClick to filter diff to this file");
                btn.Click += (_, _) =>
                {
                    _selectedCommitFileFilter = isFiltered ? null : file.Path;
                    RenderSelectedCommitDetail();
                };

                _commitFilesPanel.Children.Add(btn);
            }
        }

        IReadOnlyList<GitDiffLine> linesToShow = string.IsNullOrWhiteSpace(_selectedCommitFileFilter)
            ? detail.DiffLines
            : FilterCommitDiffLinesForFile(detail.DiffLines, _selectedCommitFileFilter);

        _commitDiffViewer.SetDiffLines(
            linesToShow,
            isTruncated: detail.IsDiffTruncated && string.IsNullOrWhiteSpace(_selectedCommitFileFilter),
            isBinary: false,
            emptyMessage: "No patch diff available for this selection.");
    }

    private static IReadOnlyList<GitDiffLine> FilterCommitDiffLinesForFile(IReadOnlyList<GitDiffLine> allLines, string filePath)
    {
        var result = new List<GitDiffLine>();
        string normalized = filePath.Replace('\\', '/');
        bool capturing = false;

        foreach (GitDiffLine line in allLines)
        {
            if (line.Kind == GitDiffLineKind.Header && line.Text.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                capturing = line.Text.Contains($"b/{normalized}", StringComparison.OrdinalIgnoreCase) ||
                            line.Text.Contains($"a/{normalized}", StringComparison.OrdinalIgnoreCase);
            }

            if (capturing)
            {
                result.Add(line);
            }
        }

        return result.Count > 0 ? result : allLines;
    }

    // =========================================================================
    // MODE 3: Branches, Stashes & Insights Rendering
    // =========================================================================

    private void RenderInsightsDashboard()
    {
        GitRepoStats? stats = _snapshot.Stats;
        int totalCommits = stats?.TotalCommits ?? 0;
        int localCount = stats?.BranchCount ?? _snapshot.Branches.Count(b => !b.IsRemote);
        int remoteCount = stats?.RemoteBranchCount ?? _snapshot.Branches.Count(b => b.IsRemote);
        int tagCount = stats?.TagCount ?? 0;
        int stashCount = stats?.StashCount ?? _snapshot.Stashes.Count;

        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);

        _statCommitsValue.Text = totalCommits.ToString("N0", CultureInfo.InvariantCulture);
        _statCommitsValue.Foreground = primaryText;
        _statCommitsCaption.Foreground = secondaryText;

        _statBranchesValue.Text = (localCount + remoteCount).ToString("N0", CultureInfo.InvariantCulture);
        _statBranchesValue.Foreground = primaryText;
        _statBranchesCaption.Text = $"{localCount} local · {remoteCount} remote";
        _statBranchesCaption.Foreground = secondaryText;

        _statTagsValue.Text = tagCount.ToString("N0", CultureInfo.InvariantCulture);
        _statTagsValue.Foreground = primaryText;
        _statTagsCaption.Foreground = secondaryText;

        _statStashesValue.Text = stashCount.ToString("N0", CultureInfo.InvariantCulture);
        _statStashesValue.Foreground = primaryText;
        _statStashesCaption.Foreground = secondaryText;

        RenderBranchesManager();
        RenderStashesManager();
        RenderContributorsChart(stats);
    }

    private void RenderBranchesManager()
    {
        _branchesManagerList.Children.Clear();

        IEnumerable<GitBranchInfo> filtered = _branchFilterMode switch
        {
            1 => _snapshot.Branches.Where(b => !b.IsRemote),
            2 => _snapshot.Branches.Where(b => b.IsRemote),
            _ => _snapshot.Branches
        };

        List<GitBranchInfo> list = filtered.ToList();
        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush selectedBg = GitThemeHelper.SelectedSurface(this);
        Brush cardBorder = GitThemeHelper.CardBorder(this);

        if (list.Count == 0)
        {
            _branchesManagerList.Children.Add(new TextBlock
            {
                Text = "No branches found for this filter.",
                FontSize = 12,
                Foreground = secondaryText
            });
            return;
        }

        foreach (GitBranchInfo branch in list.Take(40))
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftInfo = new StackPanel { Spacing = 3 };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            nameRow.Children.Add(GitThemeHelper.MakeIcon(branch.IsCurrent ? "\uE73E" : "\uE895", 12,
                branch.IsCurrent ? GitThemeHelper.AccentText(this) : secondaryText));
            nameRow.Children.Add(new TextBlock
            {
                Text = branch.Name,
                FontSize = 12.5,
                FontWeight = branch.IsCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primaryText
            });
            if (branch.IsCurrent)
            {
                nameRow.Children.Add(GitThemeHelper.MakeRefPill("HEAD", this));
            }
            else if (branch.IsRemote)
            {
                nameRow.Children.Add(GitThemeHelper.MakeRefPill("origin/remote", this));
            }
            if (!string.IsNullOrWhiteSpace(branch.Upstream))
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = $"→ {branch.Upstream}",
                    FontSize = 11,
                    Foreground = secondaryText,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            leftInfo.Children.Add(nameRow);

            string subLine = string.IsNullOrWhiteSpace(branch.LastCommitSubject)
                ? branch.LastCommitRelativeDate ?? string.Empty
                : $"{branch.LastCommitShortHash} · {branch.LastCommitSubject} ({branch.LastCommitRelativeDate})";
            if (!string.IsNullOrWhiteSpace(subLine))
            {
                leftInfo.Children.Add(new TextBlock
                {
                    Text = subLine,
                    FontSize = 11,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            Grid.SetColumn(leftInfo, 0);
            row.Children.Add(leftInfo);

            if (!branch.IsCurrent)
            {
                Button checkoutBtn = GitThemeHelper.MakeIconTextButton("\uE8AD", "Checkout");
                checkoutBtn.Padding = new Thickness(9, 4, 9, 4);
                checkoutBtn.VerticalAlignment = VerticalAlignment.Center;
                checkoutBtn.Click += async (_, _) => await _controller.CheckoutBranchAsync(branch);
                Grid.SetColumn(checkoutBtn, 1);
                row.Children.Add(checkoutBtn);
            }

            _branchesManagerList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = branch.IsCurrent ? selectedBg : subtleBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Child = row
            });
        }
    }

    private void RenderStashesManager()
    {
        _stashesManagerList.Children.Clear();

        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush subtleBg = GitThemeHelper.SubtleSurface(this);
        Brush cardBorder = GitThemeHelper.CardBorder(this);

        if (_snapshot.Stashes.Count == 0)
        {
            _stashesManagerList.Children.Add(new TextBlock
            {
                Text = "No stashes saved in this repository. Use 'Stash Changes' to shelve uncommitted work.",
                FontSize = 12,
                Foreground = secondaryText,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (GitStashEntry stash in _snapshot.Stashes)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var infoStack = new StackPanel { Spacing = 2 };
            var refLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            refLine.Children.Add(new TextBlock
            {
                Text = stash.Ref,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = GitThemeHelper.AccentText(this)
            });
            refLine.Children.Add(new TextBlock
            {
                Text = stash.RelativeDate,
                FontSize = 11,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            });
            infoStack.Children.Add(refLine);
            infoStack.Children.Add(new TextBlock
            {
                Text = stash.Message,
                FontSize = 12,
                Foreground = primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(infoStack, 0);
            row.Children.Add(infoStack);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };

            var popBtn = new Button { Content = "Pop", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3) };
            popBtn.Click += async (_, _) => await _controller.StashPopAsync(stash.Ref);
            btns.Children.Add(popBtn);

            var applyBtn = new Button { Content = "Apply", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3) };
            applyBtn.Click += async (_, _) => await _controller.StashApplyAsync(stash.Ref);
            btns.Children.Add(applyBtn);

            Button dropBtn = GitThemeHelper.MakeIconOnlyButton("\uE74D", $"Drop {stash.Ref}", fontSize: 12);
            dropBtn.Click += async (_, _) => await _controller.StashDropAsync(this, stash);
            btns.Children.Add(dropBtn);

            Grid.SetColumn(btns, 1);
            row.Children.Add(btns);

            _stashesManagerList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = subtleBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Child = row
            });
        }
    }

    private void RenderContributorsChart(GitRepoStats? stats)
    {
        _contributorsChartPanel.Children.Clear();

        Brush primaryText = GitThemeHelper.PrimaryText(this);
        Brush secondaryText = GitThemeHelper.SecondaryText(this);
        Brush accentBrush = GitThemeHelper.AccentBrush(this);
        Brush trackBg = GitThemeHelper.SubtleSurface(this);

        if (stats is null || stats.TopContributors.Count == 0)
        {
            _contributorsChartPanel.Children.Add(new TextBlock
            {
                Text = "No commit history yet — contributor statistics will appear once commits exist.",
                FontSize = 12,
                Foreground = secondaryText,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        int maxCommits = Math.Max(1, stats.TopContributors.Max(c => c.CommitCount));

        for (int i = 0; i < stats.TopContributors.Count; i++)
        {
            GitContributorStat contrib = stats.TopContributors[i];
            double ratio = Math.Clamp((double)contrib.CommitCount / maxCommits, 0.04, 1.0);

            var itemStack = new StackPanel { Spacing = 4 };

            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            nameStack.Children.Add(new TextBlock
            {
                Text = $"#{i + 1}",
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = contrib.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(nameStack, 0);
            headerGrid.Children.Add(nameStack);

            var countTxt = new TextBlock
            {
                Text = $"{contrib.CommitCount:N0} ({contrib.SharePercent:F1}%)",
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(countTxt, 1);
            headerGrid.Children.Add(countTxt);
            itemStack.Children.Add(headerGrid);

            if (!string.IsNullOrWhiteSpace(contrib.Email))
            {
                itemStack.Children.Add(new TextBlock
                {
                    Text = contrib.Email,
                    FontSize = 10.5,
                    Foreground = secondaryText,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            // Proportional horizontal bar track using 2-column star Grid (adapts smoothly to any container width!)
            var barGrid = new Grid { Height = 8 };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });

            var fillBar = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = accentBrush
            };
            Grid.SetColumn(fillBar, 0);
            barGrid.Children.Add(fillBar);

            var barTrack = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = trackBg,
                Height = 8,
                Child = barGrid
            };
            itemStack.Children.Add(barTrack);

            _contributorsChartPanel.Children.Add(itemStack);
        }
    }

    // =========================================================================
    // Layout Helpers
    // =========================================================================

    private Border BuildStatCard(
        string glyph,
        string title,
        string initialValue,
        string caption,
        out TextBlock valueText,
        out TextBlock captionText)
    {
        var stack = new StackPanel { Spacing = 4 };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        FontIcon cardIcon = GitThemeHelper.MakeIcon(glyph, 13, GitThemeHelper.AccentText(this));
        _accentThemedIcons.Add(cardIcon);
        TextBlock cardLabel = GitThemeHelper.MakeSectionLabel(title, this);
        _secondaryThemedLabels.Add(cardLabel);
        topRow.Children.Add(cardIcon);
        topRow.Children.Add(cardLabel);
        stack.Children.Add(topRow);

        valueText = new TextBlock
        {
            Text = initialValue,
            FontSize = 24,
            FontWeight = FontWeights.Bold
        };
        stack.Children.Add(valueText);

        captionText = new TextBlock
        {
            Text = caption,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        stack.Children.Add(captionText);

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack
        };
    }

    private static Grid MakeCommitColumnsGrid()
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        return g;
    }

    private TextBlock MakeTableHeaderCell(string text, int column)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50,
            Foreground = GitThemeHelper.SecondaryText(this),
            HorizontalAlignment = column == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        Grid.SetColumn(tb, column);
        _secondaryThemedLabels.Add(tb);
        return tb;
    }

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
            cts.Dispose();
        }
        catch
        {
            // Ignore disposal races.
        }
        finally
        {
            cts = null;
        }
    }
}

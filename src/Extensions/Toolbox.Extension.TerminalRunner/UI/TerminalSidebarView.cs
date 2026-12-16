using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.TerminalRunner.Core;

namespace Toolbox.Extension.TerminalRunner.UI;

/// <summary>
/// Activity Bar Sidebar for Terminal &amp; System Workbench built 100% in pure C# WinUI 3 (zero XAML/XBF).
/// Displays live System Pulse card (RAM bar, processes, uptime, manual &amp; auto-refresh),
/// quick workspace launch buttons, and built-in + persisted user Saved Tasks with inline "+ Add Task" form.
/// </summary>
internal sealed class TerminalSidebarView : UserControl
{
    private readonly SystemMetricsService _metrics;
    private readonly Action _onNewTerminal;
    private readonly Action _onOpenSystemInspector;
    private readonly Action _onOpenSystemInspectorInSplit;
    private readonly Action<SavedTaskDefinition> _onRunTask;
    private readonly Func<SavedTaskDefinition, bool> _onAddUserTask;
    private readonly Action<string> _onDeleteUserTask;
    private readonly Action<SystemSnapshot>? _onSnapshotRefreshed;

    private IReadOnlyList<SavedTaskDefinition> _tasks;
    private SystemSnapshot? _lastSnapshot;
    private DispatcherTimer? _autoRefreshTimer;
    private bool _isRefreshingPulse;
    private bool _disposed;

    // Theme-sensitive elements
    private readonly Border _pulseCard;
    private readonly Border _procTile;
    private readonly Border _uptimeTile;
    private readonly Border _addTaskFormBorder;
    private readonly TextBlock _pulseSectionLabel;
    private readonly TextBlock _hostSubtitleText;
    private readonly TextBlock _ramLabelText;
    private readonly TextBlock _ramDetailText;
    private readonly ProgressBar _ramBar;
    private readonly TextBlock _procCountValueText;
    private readonly TextBlock _procCountCaptionText;
    private readonly TextBlock _uptimeValueText;
    private readonly TextBlock _uptimeCaptionText;
    private readonly ToggleButton _autoRefreshToggle;
    private readonly TextBlock _tasksSectionLabel;
    private readonly StackPanel _tasksListPanel;

    // Inline "+ Add Task" form controls
    private readonly TextBox _newTaskNameBox;
    private readonly TextBox _newTaskCommandBox;
    private readonly ComboBox _newTaskShellCombo;
    private readonly TextBox _newTaskCategoryBox;
    private readonly TextBox _newTaskWorkDirBox;
    private readonly TextBlock _newTaskErrorText;

    public TerminalSidebarView(
        SystemMetricsService metrics,
        IReadOnlyList<SavedTaskDefinition> initialTasks,
        Action onNewTerminal,
        Action onOpenSystemInspector,
        Action onOpenSystemInspectorInSplit,
        Action<SavedTaskDefinition> onRunTask,
        Func<SavedTaskDefinition, bool> onAddUserTask,
        Action<string> onDeleteUserTask,
        Action<SystemSnapshot>? onSnapshotRefreshed = null)
    {
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _tasks = initialTasks ?? Array.Empty<SavedTaskDefinition>();
        _onNewTerminal = onNewTerminal ?? throw new ArgumentNullException(nameof(onNewTerminal));
        _onOpenSystemInspector = onOpenSystemInspector ?? throw new ArgumentNullException(nameof(onOpenSystemInspector));
        _onOpenSystemInspectorInSplit = onOpenSystemInspectorInSplit ?? throw new ArgumentNullException(nameof(onOpenSystemInspectorInSplit));
        _onRunTask = onRunTask ?? throw new ArgumentNullException(nameof(onRunTask));
        _onAddUserTask = onAddUserTask ?? throw new ArgumentNullException(nameof(onAddUserTask));
        _onDeleteUserTask = onDeleteUserTask ?? throw new ArgumentNullException(nameof(onDeleteUserTask));
        _onSnapshotRefreshed = onSnapshotRefreshed;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var rootStack = new StackPanel
        {
            Padding = new Thickness(10, 8, 10, 14),
            Spacing = 12
        };

        // --- 1. Quick Launch Buttons ---
        var launchPanel = new StackPanel { Spacing = 6 };

        Button newTerminalBtn = TerminalThemeHelper.MakeIconTextButton("\uE756", "+ New Terminal Tab", accent: true, tooltip: "Open a new interactive PowerShell/CMD tab");
        newTerminalBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        newTerminalBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        newTerminalBtn.Click += (_, _) => _onNewTerminal();
        launchPanel.Children.Add(newTerminalBtn);

        var inspectorRow = new Grid { ColumnSpacing = 6 };
        inspectorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inspectorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button inspectorBtn = TerminalThemeHelper.MakeIconTextButton("\uE9D9", "Processes & Ports", tooltip: "Open live Windows Processes & Ports Inspector");
        inspectorBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        inspectorBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        inspectorBtn.Click += (_, _) => _onOpenSystemInspector();
        Grid.SetColumn(inspectorBtn, 0);
        inspectorRow.Children.Add(inspectorBtn);

        Button inspectorSplitBtn = TerminalThemeHelper.MakeIconOnlyButton("\uE89F", "Open Processes & Ports in Split Pane");
        inspectorSplitBtn.Click += (_, _) => _onOpenSystemInspectorInSplit();
        Grid.SetColumn(inspectorSplitBtn, 1);
        inspectorRow.Children.Add(inspectorSplitBtn);

        launchPanel.Children.Add(inspectorRow);
        rootStack.Children.Add(launchPanel);

        // --- 2. Live System Pulse Card ---
        var pulseContent = new StackPanel { Spacing = 8 };

        var pulseHeader = new Grid { ColumnSpacing = 4 };
        pulseHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pulseHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pulseHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pulseSectionLabel = TerminalThemeHelper.MakeSectionLabel("System Pulse", this);
        Grid.SetColumn(_pulseSectionLabel, 0);
        pulseHeader.Children.Add(_pulseSectionLabel);

        Button refreshPulseBtn = TerminalThemeHelper.MakeIconOnlyButton("\uE72C", "Refresh System Pulse now", fontSize: 12);
        refreshPulseBtn.MinWidth = 26;
        refreshPulseBtn.MinHeight = 24;
        refreshPulseBtn.Padding = new Thickness(5, 3, 5, 3);
        refreshPulseBtn.Click += async (_, _) => await RefreshPulseAsync();
        Grid.SetColumn(refreshPulseBtn, 1);
        pulseHeader.Children.Add(refreshPulseBtn);

        _autoRefreshToggle = new ToggleButton
        {
            Content = "Auto",
            FontSize = 11,
            Padding = new Thickness(7, 3, 7, 3),
            MinHeight = 24
        };
        ToolTipService.SetToolTip(_autoRefreshToggle, "Toggle 3-second automatic System Pulse refresh");
        _autoRefreshToggle.Checked += (_, _) => StartAutoRefreshTimer();
        _autoRefreshToggle.Unchecked += (_, _) => StopAutoRefreshTimer();
        Grid.SetColumn(_autoRefreshToggle, 2);
        pulseHeader.Children.Add(_autoRefreshToggle);

        pulseContent.Children.Add(pulseHeader);

        _hostSubtitleText = new TextBlock
        {
            Text = $"{Environment.MachineName} · {Environment.ProcessorCount} cores",
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        pulseContent.Children.Add(_hostSubtitleText);

        var ramHeaderRow = new Grid();
        ramHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ramHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _ramLabelText = new TextBlock
        {
            Text = "RAM",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(_ramLabelText, 0);
        ramHeaderRow.Children.Add(_ramLabelText);

        _ramDetailText = new TextBlock
        {
            Text = "-- / -- GB (--%)",
            FontSize = 11.5,
            FontFamily = TerminalThemeHelper.MonospaceFont,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(_ramDetailText, 1);
        ramHeaderRow.Children.Add(_ramDetailText);
        pulseContent.Children.Add(ramHeaderRow);

        _ramBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Height = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        pulseContent.Children.Add(_ramBar);

        var tilesGrid = new Grid { ColumnSpacing = 6 };
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _procCountValueText = new TextBlock
        {
            Text = "--",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            FontFamily = TerminalThemeHelper.MonospaceFont
        };
        _procCountCaptionText = new TextBlock
        {
            Text = "Processes",
            FontSize = 10.5
        };
        _procTile = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                Spacing = 1,
                Children = { _procCountValueText, _procCountCaptionText }
            }
        };
        Grid.SetColumn(_procTile, 0);
        tilesGrid.Children.Add(_procTile);

        _uptimeValueText = new TextBlock
        {
            Text = "--",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            FontFamily = TerminalThemeHelper.MonospaceFont,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _uptimeCaptionText = new TextBlock
        {
            Text = "Uptime",
            FontSize = 10.5
        };
        _uptimeTile = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                Spacing = 1,
                Children = { _uptimeValueText, _uptimeCaptionText }
            }
        };
        Grid.SetColumn(_uptimeTile, 1);
        tilesGrid.Children.Add(_uptimeTile);

        pulseContent.Children.Add(tilesGrid);

        _pulseCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = pulseContent
        };
        rootStack.Children.Add(_pulseCard);

        // --- 3. Saved Tasks / Snippets Section ---
        var tasksHeader = new Grid();
        tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _tasksSectionLabel = TerminalThemeHelper.MakeSectionLabel("Saved Tasks", this);
        Grid.SetColumn(_tasksSectionLabel, 0);
        tasksHeader.Children.Add(_tasksSectionLabel);

        Button addTaskBtn = TerminalThemeHelper.MakeIconTextButton("\uE710", "Add Task", tooltip: "Create a custom reusable terminal task");
        addTaskBtn.Padding = new Thickness(8, 3, 8, 3);
        addTaskBtn.Click += (_, _) => ToggleAddTaskForm();
        Grid.SetColumn(addTaskBtn, 1);
        tasksHeader.Children.Add(addTaskBtn);

        rootStack.Children.Add(tasksHeader);

        // Inline Collapsible Add Task Form
        var formStack = new StackPanel { Spacing = 6 };
        _newTaskNameBox = new TextBox
        {
            PlaceholderText = "Task name (e.g. Build Release)"
        };
        formStack.Children.Add(_newTaskNameBox);

        _newTaskCommandBox = new TextBox
        {
            PlaceholderText = "Command (e.g. dotnet build -c Release)",
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 12
        };
        formStack.Children.Add(_newTaskCommandBox);

        var shellCatRow = new Grid { ColumnSpacing = 6 };
        shellCatRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        shellCatRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _newTaskShellCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _newTaskShellCombo.Items.Add("PowerShell");
        _newTaskShellCombo.Items.Add("CMD");
        _newTaskShellCombo.SelectedIndex = 0;
        Grid.SetColumn(_newTaskShellCombo, 0);
        shellCatRow.Children.Add(_newTaskShellCombo);

        _newTaskCategoryBox = new TextBox
        {
            PlaceholderText = "Category",
            Text = "Custom"
        };
        Grid.SetColumn(_newTaskCategoryBox, 1);
        shellCatRow.Children.Add(_newTaskCategoryBox);
        formStack.Children.Add(shellCatRow);

        _newTaskWorkDirBox = new TextBox
        {
            PlaceholderText = "Working dir (optional)",
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 11.5
        };
        formStack.Children.Add(_newTaskWorkDirBox);

        _newTaskErrorText = new TextBlock
        {
            FontSize = 11.5,
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };
        formStack.Children.Add(_newTaskErrorText);

        var formActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Button cancelFormBtn = new()
        {
            Content = "Cancel",
            Padding = new Thickness(10, 4, 10, 4)
        };
        cancelFormBtn.Click += (_, _) => HideAddTaskForm();
        formActions.Children.Add(cancelFormBtn);

        Button saveFormBtn = TerminalThemeHelper.MakeIconTextButton("\uE74E", "Save", accent: true, tooltip: "Save task to settings");
        saveFormBtn.Padding = new Thickness(10, 4, 10, 4);
        saveFormBtn.Click += (_, _) => SubmitNewTaskForm();
        formActions.Children.Add(saveFormBtn);
        formStack.Children.Add(formActions);

        _addTaskFormBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9),
            Visibility = Visibility.Collapsed,
            Child = formStack
        };
        rootStack.Children.Add(_addTaskFormBorder);

        _tasksListPanel = new StackPanel { Spacing = 6 };
        rootStack.Children.Add(_tasksListPanel);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = rootStack
        };

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += async (_, _) =>
        {
            ApplyTheme();
            RebuildTaskCards();
            await RefreshPulseAsync();
        };
        Unloaded += (_, _) => StopAutoRefreshTimer();

        ApplyTheme();
        RebuildTaskCards();
    }

    public void UpdateSnapshot(SystemSnapshot snapshot)
    {
        if (_disposed || snapshot is null)
        {
            return;
        }

        _lastSnapshot = snapshot;
        _hostSubtitleText.Text = $"{snapshot.MachineName} · {snapshot.ProcessorCount} cores";
        _ramDetailText.Text =
            $"{SystemMetricsService.FormatMemoryMb(snapshot.UsedMemoryMb)} / {SystemMetricsService.FormatMemoryMb(snapshot.TotalMemoryMb)} ({snapshot.MemoryUsagePercent:F0}%)";
        _ramBar.Value = snapshot.MemoryUsagePercent;
        _ramBar.Foreground = TerminalThemeHelper.MemoryUsageBrush(this, snapshot.MemoryUsagePercent);
        _procCountValueText.Text = snapshot.ProcessCount.ToString();
        _uptimeValueText.Text = SystemMetricsService.FormatUptime(snapshot.Uptime);
    }

    public void SetTasks(IReadOnlyList<SavedTaskDefinition> tasks)
    {
        _tasks = tasks ?? Array.Empty<SavedTaskDefinition>();
        RebuildTaskCards();
    }

    public async Task RefreshPulseAsync()
    {
        if (_disposed || _isRefreshingPulse)
        {
            return;
        }

        _isRefreshingPulse = true;
        try
        {
            SystemSnapshot snapshot = await Task.Run(() => _metrics.GetSystemSnapshot());
            if (!_disposed)
            {
                UpdateSnapshot(snapshot);
                _onSnapshotRefreshed?.Invoke(snapshot);
            }
        }
        catch
        {
            // Keep prior metrics visible if refresh fails transiently.
        }
        finally
        {
            _isRefreshingPulse = false;
        }
    }

    public void DisposeTimers()
    {
        _disposed = true;
        if (DispatcherQueue is { HasThreadAccess: false } dq)
        {
            dq.TryEnqueue(StopAutoRefreshTimer);
            return;
        }

        StopAutoRefreshTimer();
    }

    private void StartAutoRefreshTimer()
    {
        if (_disposed)
        {
            return;
        }

        StopAutoRefreshTimer();
        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _autoRefreshTimer.Tick += async (_, _) => await RefreshPulseAsync();
        _autoRefreshTimer.Start();
    }

    private void StopAutoRefreshTimer()
    {
        if (_autoRefreshTimer is not null)
        {
            _autoRefreshTimer.Stop();
            _autoRefreshTimer = null;
        }
    }

    private void ToggleAddTaskForm()
    {
        if (_addTaskFormBorder.Visibility == Visibility.Visible)
        {
            HideAddTaskForm();
        }
        else
        {
            _newTaskErrorText.Visibility = Visibility.Collapsed;
            _addTaskFormBorder.Visibility = Visibility.Visible;
            _newTaskNameBox.Focus(FocusState.Programmatic);
        }
    }

    private void HideAddTaskForm()
    {
        _addTaskFormBorder.Visibility = Visibility.Collapsed;
        _newTaskErrorText.Visibility = Visibility.Collapsed;
        _newTaskNameBox.Text = string.Empty;
        _newTaskCommandBox.Text = string.Empty;
        _newTaskWorkDirBox.Text = string.Empty;
        _newTaskCategoryBox.Text = "Custom";
        _newTaskShellCombo.SelectedIndex = 0;
    }

    private void SubmitNewTaskForm()
    {
        ShellKind shell = _newTaskShellCombo.SelectedIndex == 1 ? ShellKind.Cmd : ShellKind.PowerShell;
        bool valid = SavedTaskManager.TryCreateUserTask(
            _newTaskNameBox.Text,
            _newTaskCommandBox.Text,
            shell,
            _newTaskWorkDirBox.Text,
            _newTaskCategoryBox.Text,
            description: "User-defined saved task",
            out SavedTaskDefinition? task,
            out string? validationError);

        if (!valid || task is null)
        {
            _newTaskErrorText.Text = validationError ?? "Invalid task definition.";
            _newTaskErrorText.Foreground = TerminalThemeHelper.ErrorBrush(this);
            _newTaskErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (_onAddUserTask(task))
        {
            HideAddTaskForm();
        }
    }

    private void RebuildTaskCards()
    {
        _tasksListPanel.Children.Clear();

        Brush cardBg = TerminalThemeHelper.CardBackground(this);
        Brush cardBorder = TerminalThemeHelper.CardBorder(this);
        Brush primary = TerminalThemeHelper.PrimaryText(this);
        Brush secondary = TerminalThemeHelper.SecondaryText(this);
        Brush accent = TerminalThemeHelper.AccentText(this);
        Brush warning = TerminalThemeHelper.WarningBrush(this);

        foreach (SavedTaskDefinition task in _tasks)
        {
            SavedTaskDefinition captured = task;
            bool isBuiltIn = SavedTaskManager.IsBuiltInPreset(captured);

            var cardGrid = new Grid { RowSpacing = 4 };
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var topRow = new Grid { ColumnSpacing = 5 };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = captured.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 0);
            topRow.Children.Add(nameText);

            Border shellBadge = TerminalThemeHelper.MakePillBadge(
                captured.Shell == ShellKind.PowerShell ? "PS" : "CMD",
                this,
                out _,
                captured.Shell == ShellKind.PowerShell ? accent : warning);
            Grid.SetColumn(shellBadge, 1);
            topRow.Children.Add(shellBadge);

            var runBtn = new Button
            {
                Content = TerminalThemeHelper.MakeIcon("\uE768", 11),
                Padding = new Thickness(6, 3, 6, 3),
                MinWidth = 26,
                MinHeight = 24,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(runBtn, $"Run '{captured.Name}' in Terminal");
            runBtn.Click += (_, _) => _onRunTask(captured);
            Grid.SetColumn(runBtn, 2);
            topRow.Children.Add(runBtn);

            if (!isBuiltIn)
            {
                var deleteBtn = new Button
                {
                    Content = TerminalThemeHelper.MakeIcon("\uE74D", 11),
                    Padding = new Thickness(5, 3, 5, 3),
                    MinWidth = 24,
                    MinHeight = 24,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(deleteBtn, $"Delete saved task '{captured.Name}'");
                deleteBtn.Click += (_, _) => _onDeleteUserTask(captured.Id);
                Grid.SetColumn(deleteBtn, 3);
                topRow.Children.Add(deleteBtn);
            }

            Grid.SetRow(topRow, 0);
            cardGrid.Children.Add(topRow);

            var cmdText = new TextBlock
            {
                Text = captured.Command,
                FontFamily = TerminalThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = secondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            Grid.SetRow(cmdText, 1);
            cardGrid.Children.Add(cmdText);

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 8, 7),
                Child = cardGrid
            };

            string tooltipText = string.IsNullOrWhiteSpace(captured.Description)
                ? $"[{captured.Category}] {captured.Command}"
                : $"{captured.Description}\n[{captured.Category} · {captured.Shell}] {captured.Command}";
            ToolTipService.SetToolTip(card, tooltipText);

            _tasksListPanel.Children.Add(card);
        }
    }

    private void ApplyTheme()
    {
        Brush card = TerminalThemeHelper.CardBackground(this);
        Brush subtle = TerminalThemeHelper.SubtleSurface(this);
        Brush border = TerminalThemeHelper.CardBorder(this);
        Brush primary = TerminalThemeHelper.PrimaryText(this);
        Brush secondary = TerminalThemeHelper.SecondaryText(this);

        _pulseCard.Background = card;
        _pulseCard.BorderBrush = border;
        _procTile.Background = subtle;
        _uptimeTile.Background = subtle;
        _addTaskFormBorder.Background = card;
        _addTaskFormBorder.BorderBrush = border;

        _pulseSectionLabel.Foreground = secondary;
        _hostSubtitleText.Foreground = secondary;
        _ramLabelText.Foreground = secondary;
        _ramDetailText.Foreground = primary;
        _procCountValueText.Foreground = primary;
        _procCountCaptionText.Foreground = secondary;
        _uptimeValueText.Foreground = primary;
        _uptimeCaptionText.Foreground = secondary;
        _tasksSectionLabel.Foreground = secondary;

        if (_lastSnapshot is not null)
        {
            _ramBar.Foreground = TerminalThemeHelper.MemoryUsageBrush(this, _lastSnapshot.MemoryUsagePercent);
        }

        RebuildTaskCards();
    }
}

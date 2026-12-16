using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.App.Services;
using Toolbox.Contracts;

namespace Toolbox.App.Views;

/// <summary>
/// Developer Studio Action Console &amp; 500-Entry Action History view:
/// inspect and invoke any registered host or extension command with an optional
/// string/JSON payload, view structured status/timing/error results, and browse or
/// re-run the last 500 command executions.
/// </summary>
internal sealed class ActionConsoleView : UserControl
{
    private readonly CommandRegistry _commandRegistry;
    private readonly ActionHistoryService _actionHistory;
    private readonly Func<FluentPalette> _getPalette;

    private readonly Button _consoleModeBtn;
    private readonly Button _historyModeBtn;
    private readonly TextBlock _historyModeLabel;
    private readonly TextBlock _subtitleText;

    // Mode 0: Action Console
    private readonly Grid _consolePane;
    private readonly TextBox _commandSearchBox;
    private readonly ComboBox _categoryFilterCombo;
    private readonly ListView _commandsListView;
    private readonly TextBlock _selectedCmdTitle;
    private readonly TextBlock _selectedCmdMeta;
    private readonly ComboBox _payloadModeCombo;
    private readonly TextBox _payloadEditor;
    private readonly Button _invokeButton;
    private readonly Border _resultCard;
    private readonly TextBlock _resultStatusBadge;
    private readonly TextBlock _resultDurationText;
    private readonly TextBlock _resultDetailText;

    // Mode 1: Action History (500)
    private readonly Grid _historyPane;
    private readonly TextBox _historySearchBox;
    private readonly ComboBox _historyStatusCombo;
    private readonly TextBlock _historySummaryText;
    private readonly StackPanel _historyRowsPanel;

    private IReadOnlyList<CommandContribution> _filteredCommands = Array.Empty<CommandContribution>();
    private CommandContribution? _selectedCommand;
    private int _activeMode; // 0 = Console, 1 = History
    private bool _suppressCategoryChange;

    public ActionConsoleView(
        CommandRegistry commandRegistry,
        ActionHistoryService actionHistory,
        Func<FluentPalette> getPalette)
    {
        _commandRegistry = commandRegistry;
        _actionHistory = actionHistory;
        _getPalette = getPalette;

        var root = new Grid
        {
            Padding = new Thickness(22, 18, 22, 18),
            RowSpacing = 12
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top Header + Mode Switcher
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 2 };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Action Console & Execution History",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        });
        _subtitleText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.78
        };
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 0);
        headerGrid.Children.Add(titleStack);

        var modeBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _consoleModeBtn = new Button
        {
            Content = new TextBlock { Text = "Action Console", FontSize = 12.5, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(6)
        };
        _consoleModeBtn.Click += (_, _) => SwitchMode(0);
        modeBar.Children.Add(_consoleModeBtn);

        _historyModeLabel = new TextBlock
        {
            Text = "Action History (0)",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        };
        _historyModeBtn = new Button
        {
            Content = _historyModeLabel,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(6)
        };
        _historyModeBtn.Click += (_, _) => SwitchMode(1);
        modeBar.Children.Add(_historyModeBtn);

        Grid.SetColumn(modeBar, 1);
        headerGrid.Children.Add(modeBar);

        Grid.SetRow(headerGrid, 0);
        root.Children.Add(headerGrid);

        // =====================================================================
        // MODE 0: ACTION CONSOLE (Split: Command Explorer | Payload & Invoker)
        // =====================================================================
        _consolePane = new Grid { ColumnSpacing = 14 };
        _consolePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        _consolePane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left: Search + Category + Command List
        var leftGrid = new Grid { RowSpacing = 8 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var filterGrid = new Grid { ColumnSpacing = 8 };
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _commandSearchBox = new TextBox
        {
            PlaceholderText = "Filter actions by title, ID, or category...",
            FontSize = 12.5
        };
        _commandSearchBox.TextChanged += (_, _) => RebuildCommandList();
        Grid.SetColumn(_commandSearchBox, 0);
        filterGrid.Children.Add(_commandSearchBox);

        _categoryFilterCombo = new ComboBox { MinWidth = 140, FontSize = 12 };
        _categoryFilterCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressCategoryChange) RebuildCommandList();
        };
        Grid.SetColumn(_categoryFilterCombo, 1);
        filterGrid.Children.Add(_categoryFilterCombo);

        Grid.SetRow(filterGrid, 0);
        leftGrid.Children.Add(filterGrid);

        _commandsListView = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single
        };
        _commandsListView.SelectionChanged += (_, _) => OnCommandSelectionChanged();
        Grid.SetRow(_commandsListView, 1);
        leftGrid.Children.Add(_commandsListView);

        Grid.SetColumn(leftGrid, 0);
        _consolePane.Children.Add(leftGrid);

        // Right: Selected Action Inspector + Payload Editor + Invoke + Result Card
        var rightStack = new StackPanel { Spacing = 12 };

        _selectedCmdTitle = new TextBlock
        {
            Text = "Select an action on the left",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        rightStack.Children.Add(_selectedCmdTitle);

        _selectedCmdMeta = new TextBlock
        {
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 11.5,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        rightStack.Children.Add(_selectedCmdMeta);

        var payloadHeader = new Grid { ColumnSpacing = 10 };
        payloadHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        payloadHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var payloadTitle = new TextBlock
        {
            Text = "Optional Payload Argument",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(payloadTitle, 0);
        payloadHeader.Children.Add(payloadTitle);

        _payloadModeCombo = new ComboBox { MinWidth = 155, FontSize = 12, SelectedIndex = 0 };
        _payloadModeCombo.Items.Add("No Argument (null)");
        _payloadModeCombo.Items.Add("String Argument");
        _payloadModeCombo.Items.Add("JSON / Array Payload");
        Grid.SetColumn(_payloadModeCombo, 1);
        payloadHeader.Children.Add(_payloadModeCombo);
        rightStack.Children.Add(payloadHeader);

        _payloadEditor = new TextBox
        {
            AcceptsReturn = true,
            IsEnabled = false,
            MinHeight = 110,
            MaxHeight = 200,
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 12,
            PlaceholderText = "Enter a file path, JSON string, or JSON array of paths (e.g. [\"fileA.json\", \"fileB.json\"])..."
        };
        _payloadModeCombo.SelectionChanged += (_, _) =>
        {
            _payloadEditor.IsEnabled = _payloadModeCombo.SelectedIndex > 0;
        };
        rightStack.Children.Add(_payloadEditor);

        var invokeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _invokeButton = new Button
        {
            Content = "Invoke Action",
            Padding = new Thickness(16, 7, 16, 7),
            IsEnabled = false
        };
        _invokeButton.Click += async (_, _) => await InvokeSelectedCommandAsync();
        invokeRow.Children.Add(_invokeButton);

        var clearPayloadBtn = new Button
        {
            Content = "Clear Payload",
            Padding = new Thickness(12, 7, 12, 7)
        };
        clearPayloadBtn.Click += (_, _) =>
        {
            _payloadEditor.Text = string.Empty;
            _payloadModeCombo.SelectedIndex = 0;
        };
        invokeRow.Children.Add(clearPayloadBtn);
        rightStack.Children.Add(invokeRow);

        // Structured Execution Result Card
        _resultStatusBadge = new TextBlock { Text = "Idle", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _resultDurationText = new TextBlock { Text = "", FontFamily = ThemeHelper.MonospaceFont, FontSize = 11.5, Opacity = 0.78 };
        _resultDetailText = new TextBlock
        {
            Text = "Select any host or extension command and click 'Invoke Action' to inspect status, latency, and diagnostics.",
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };

        var resultStack = new StackPanel { Spacing = 8 };
        var resTop = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        resTop.Children.Add(new TextBlock { Text = "LAST INVOCATION", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        resTop.Children.Add(_resultStatusBadge);
        resTop.Children.Add(_resultDurationText);
        resultStack.Children.Add(resTop);
        resultStack.Children.Add(_resultDetailText);

        _resultCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Child = resultStack
        };
        rightStack.Children.Add(_resultCard);

        var rightScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rightStack
        };
        Grid.SetColumn(rightScroller, 1);
        _consolePane.Children.Add(rightScroller);

        Grid.SetRow(_consolePane, 1);
        root.Children.Add(_consolePane);

        // =====================================================================
        // MODE 1: ACTION HISTORY (500-ENTRY RING BUFFER)
        // =====================================================================
        _historyPane = new Grid { RowSpacing = 10, Visibility = Visibility.Collapsed };
        _historyPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _historyPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var histToolbar = new Grid { ColumnSpacing = 8 };
        histToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        histToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        histToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        histToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _historySearchBox = new TextBox
        {
            PlaceholderText = "Filter history by command ID, title, or argument...",
            FontSize = 12.5
        };
        _historySearchBox.TextChanged += (_, _) => RebuildHistoryRows();
        Grid.SetColumn(_historySearchBox, 0);
        histToolbar.Children.Add(_historySearchBox);

        _historyStatusCombo = new ComboBox { MinWidth = 120, FontSize = 12, SelectedIndex = 0 };
        _historyStatusCombo.Items.Add("All Status");
        _historyStatusCombo.Items.Add("Succeeded");
        _historyStatusCombo.Items.Add("Failed");
        _historyStatusCombo.SelectionChanged += (_, _) => RebuildHistoryRows();
        Grid.SetColumn(_historyStatusCombo, 1);
        histToolbar.Children.Add(_historyStatusCombo);

        _historySummaryText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.78,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_historySummaryText, 2);
        histToolbar.Children.Add(_historySummaryText);

        var clearHistBtn = new Button { Content = "Clear History" };
        clearHistBtn.Click += (_, _) => _actionHistory.Clear();
        Grid.SetColumn(clearHistBtn, 3);
        histToolbar.Children.Add(clearHistBtn);

        Grid.SetRow(histToolbar, 0);
        _historyPane.Children.Add(histToolbar);

        _historyRowsPanel = new StackPanel { Spacing = 6, Padding = new Thickness(0, 2, 4, 12) };
        var histScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _historyRowsPanel
        };
        Grid.SetRow(histScroller, 1);
        _historyPane.Children.Add(histScroller);

        Grid.SetRow(_historyPane, 1);
        root.Children.Add(_historyPane);

        Content = root;

        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
    }

    public void SwitchMode(int mode)
    {
        _activeMode = mode == 1 ? 1 : 0;
        _consolePane.Visibility = _activeMode == 0 ? Visibility.Visible : Visibility.Collapsed;
        _historyPane.Visibility = _activeMode == 1 ? Visibility.Visible : Visibility.Collapsed;
        ApplyModeStyles();
        if (_activeMode == 1)
        {
            RebuildHistoryRows();
        }
    }

    public void Refresh()
    {
        var palette = _getPalette();
        _resultCard.Background = palette.CardBackground;
        _resultCard.BorderBrush = palette.CardBorder;
        ApplyModeStyles();
        RebuildCategoryFilter();
        RebuildCommandList();
        RebuildHistoryRows();
    }

    public void RefreshHistoryOnly()
    {
        UpdateModeBadges();
        if (_activeMode == 1)
        {
            RebuildHistoryRows();
        }
    }

    private void ApplyModeStyles()
    {
        var palette = _getPalette();
        UpdateModeBadges();

        _consoleModeBtn.Background = _activeMode == 0 ? palette.AccentSubtleBackground : palette.SubtlePillBackground;
        _consoleModeBtn.BorderBrush = _activeMode == 0 ? palette.AccentBrush : palette.CardBorder;
        _consoleModeBtn.BorderThickness = new Thickness(1);

        _historyModeBtn.Background = _activeMode == 1 ? palette.AccentSubtleBackground : palette.SubtlePillBackground;
        _historyModeBtn.BorderBrush = _activeMode == 1 ? palette.AccentBrush : palette.CardBorder;
        _historyModeBtn.BorderThickness = new Thickness(1);
    }

    private void UpdateModeBadges()
    {
        var cmdCount = _commandRegistry.GetCommands().Count;
        var histCount = _actionHistory.Count;
        _historyModeLabel.Text = $"Action History ({histCount}/{ActionHistoryService.MaxEntries})";
        _subtitleText.Text = $"{cmdCount} registered host & extension actions  •  {histCount} recent executions recorded (500-entry ring buffer)";
    }

    private void RebuildCategoryFilter()
    {
        _suppressCategoryChange = true;
        var prior = _categoryFilterCombo.SelectedItem as string ?? "All Categories";
        _categoryFilterCombo.Items.Clear();
        _categoryFilterCombo.Items.Add("All Categories");

        var categories = _commandRegistry.GetCommands()
            .Select(c => string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase);

        var selectedIdx = 0;
        var idx = 1;
        foreach (var cat in categories)
        {
            _categoryFilterCombo.Items.Add(cat);
            if (string.Equals(cat, prior, StringComparison.OrdinalIgnoreCase))
            {
                selectedIdx = idx;
            }
            idx++;
        }

        _categoryFilterCombo.SelectedIndex = selectedIdx;
        _suppressCategoryChange = false;
    }

    private void RebuildCommandList()
    {
        var palette = _getPalette();
        var query = _commandSearchBox.Text?.Trim() ?? string.Empty;
        var selectedCat = _categoryFilterCombo.SelectedItem as string;
        var filterCat = !string.IsNullOrWhiteSpace(selectedCat) && !string.Equals(selectedCat, "All Categories", StringComparison.OrdinalIgnoreCase)
            ? selectedCat
            : null;

        var all = string.IsNullOrEmpty(query)
            ? _commandRegistry.GetCommands()
            : _commandRegistry.Search(query);

        _filteredCommands = all
            .Where(c => filterCat is null ||
                        string.Equals(string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category, filterCat, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var priorId = _selectedCommand?.Id;
        _commandsListView.Items.Clear();
        var restoreIndex = -1;

        for (var i = 0; i < _filteredCommands.Count; i++)
        {
            var cmd = _filteredCommands[i];
            if (string.Equals(cmd.Id, priorId, StringComparison.OrdinalIgnoreCase))
            {
                restoreIndex = i;
            }

            var row = new Grid { Tag = cmd, ColumnSpacing = 8, Padding = new Thickness(4, 5, 4, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = string.IsNullOrWhiteSpace(cmd.IconGlyph) ? "\uE756" : cmd.IconGlyph,
                FontSize = 13.5,
                Foreground = palette.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(cmd.Category) ? cmd.Title : $"{cmd.Category}: {cmd.Title}",
                FontSize = 12.5,
                Foreground = palette.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = cmd.Id,
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 10.5,
                Foreground = palette.TextMuted
            });
            Grid.SetColumn(stack, 1);
            row.Children.Add(stack);

            if (!string.IsNullOrWhiteSpace(cmd.ShortcutHint))
            {
                var pill = new Border
                {
                    Background = palette.SubtlePillBackground,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1, 5, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = cmd.ShortcutHint,
                        FontFamily = ThemeHelper.MonospaceFont,
                        FontSize = 10.5,
                        Foreground = palette.TextSecondary
                    }
                };
                Grid.SetColumn(pill, 2);
                row.Children.Add(pill);
            }

            _commandsListView.Items.Add(row);
        }

        if (_commandsListView.Items.Count > 0)
        {
            _commandsListView.SelectedIndex = restoreIndex >= 0 ? restoreIndex : 0;
        }
        else
        {
            _selectedCommand = null;
            OnCommandSelectionChanged();
        }

        UpdateModeBadges();
    }

    private void OnCommandSelectionChanged()
    {
        if (_commandsListView.SelectedIndex >= 0 && _commandsListView.SelectedIndex < _filteredCommands.Count)
        {
            _selectedCommand = _filteredCommands[_commandsListView.SelectedIndex];
            _selectedCmdTitle.Text = string.IsNullOrWhiteSpace(_selectedCommand.Category)
                ? _selectedCommand.Title
                : $"{_selectedCommand.Category}: {_selectedCommand.Title}";

            var parts = new List<string> { $"ID: {_selectedCommand.Id}" };
            if (!string.IsNullOrWhiteSpace(_selectedCommand.ExtensionId))
            {
                parts.Add($"Owner: {_selectedCommand.ExtensionId}");
            }
            else
            {
                parts.Add("Owner: toolbox.host");
            }
            if (!string.IsNullOrWhiteSpace(_selectedCommand.ShortcutHint))
            {
                parts.Add($"Shortcut: {_selectedCommand.ShortcutHint}");
            }
            _selectedCmdMeta.Text = string.Join("  •  ", parts);
            _invokeButton.IsEnabled = true;
        }
        else
        {
            _selectedCommand = null;
            _selectedCmdTitle.Text = "No action selected";
            _selectedCmdMeta.Text = string.Empty;
            _invokeButton.IsEnabled = false;
        }
    }

    private async Task InvokeSelectedCommandAsync()
    {
        if (_selectedCommand is null)
        {
            return;
        }

        var palette = _getPalette();
        object? arg = null;
        if (_payloadModeCombo.SelectedIndex == 1)
        {
            arg = _payloadEditor.Text;
        }
        else if (_payloadModeCombo.SelectedIndex == 2)
        {
            var raw = _payloadEditor.Text?.Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array &&
                        doc.RootElement.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String))
                    {
                        arg = doc.RootElement.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList();
                    }
                    else if (doc.RootElement.ValueKind == JsonValueKind.String)
                    {
                        arg = doc.RootElement.GetString();
                    }
                    else
                    {
                        arg = raw;
                    }
                }
                catch (Exception ex)
                {
                    _resultStatusBadge.Text = "Invalid JSON";
                    _resultStatusBadge.Foreground = palette.ErrorForeground;
                    _resultDurationText.Text = string.Empty;
                    _resultDetailText.Text = $"JSON payload parse error: {ex.Message}";
                    return;
                }
            }
        }

        _invokeButton.IsEnabled = false;
        _resultStatusBadge.Text = "Pending...";
        _resultStatusBadge.Foreground = palette.WarningForeground;
        _resultDurationText.Text = string.Empty;
        _resultDetailText.Text = $"Invoking '{_selectedCommand.Id}'...";

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await _commandRegistry.ExecuteCommandAsync(_selectedCommand.Id, arg);
            sw.Stop();
            _resultStatusBadge.Text = "Succeeded";
            _resultStatusBadge.Foreground = palette.SuccessForeground;
            _resultDurationText.Text = $"{sw.Elapsed.TotalMilliseconds:F1} ms";
            _resultDetailText.Text = $"Command '{_selectedCommand.Id}' completed cleanly{(arg is null ? "." : $" with argument: {ActionHistoryService.FormatArgumentPreview(arg)}")}";
        }
        catch (Exception ex)
        {
            sw.Stop();
            _resultStatusBadge.Text = "Failed";
            _resultStatusBadge.Foreground = palette.ErrorForeground;
            _resultDurationText.Text = $"{sw.Elapsed.TotalMilliseconds:F1} ms";
            _resultDetailText.Text = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            _invokeButton.IsEnabled = _selectedCommand is not null;
            RefreshHistoryOnly();
        }
    }

    private void RebuildHistoryRows()
    {
        var palette = _getPalette();
        _historyRowsPanel.Children.Clear();
        UpdateModeBadges();

        var all = _actionHistory.GetEntries();
        var query = _historySearchBox.Text?.Trim() ?? string.Empty;
        var statusFilter = _historyStatusCombo.SelectedIndex; // 0=All, 1=Succeeded, 2=Failed

        var filtered = all
            .AsEnumerable()
            .Reverse()
            .Where(e =>
            {
                if (statusFilter == 1 && e.Status != ActionExecutionStatus.Succeeded) return false;
                if (statusFilter == 2 && e.Status != ActionExecutionStatus.Failed) return false;
                if (!string.IsNullOrEmpty(query) &&
                    !e.CommandId.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !e.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !e.Category.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !(e.ArgumentPreview?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return false;
                }
                return true;
            })
            .ToList();

        _historySummaryText.Text = $"Showing {filtered.Count} of {all.Count}";

        if (filtered.Count == 0)
        {
            _historyRowsPanel.Children.Add(new TextBlock
            {
                Text = all.Count == 0
                    ? "No command executions recorded yet. Run commands from the Action Console or Command Palette (Ctrl+Shift+P)."
                    : "No history entries match the current filter.",
                FontSize = 12.5,
                Foreground = palette.TextMuted,
                Margin = new Thickness(4, 14, 4, 14)
            });
            return;
        }

        foreach (var entry in filtered)
        {
            var (statusText, statusBg, statusFg) = entry.Status switch
            {
                ActionExecutionStatus.Succeeded => ("Succeeded", palette.SuccessBackground, palette.SuccessForeground),
                ActionExecutionStatus.Failed => ("Failed", palette.ErrorBackground, palette.ErrorForeground),
                _ => ("Pending", palette.WarningBackground, palette.WarningForeground)
            };

            var card = new Border
            {
                Background = palette.CardBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var timeBlock = new TextBlock
            {
                Text = entry.Timestamp.ToString("HH:mm:ss"),
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = palette.TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeBlock, 0);
            grid.Children.Add(timeBlock);

            var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Category) ? entry.Title : $"{entry.Category}: {entry.Title}",
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = palette.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var detailLine = entry.CommandId;
            if (!string.IsNullOrWhiteSpace(entry.ArgumentPreview))
            {
                detailLine += $"  •  arg: {entry.ArgumentPreview}";
            }
            if (!string.IsNullOrWhiteSpace(entry.ErrorMessage))
            {
                detailLine += $"  •  error: {entry.ErrorMessage}";
            }
            infoStack.Children.Add(new TextBlock
            {
                Text = detailLine,
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = entry.Status == ActionExecutionStatus.Failed ? palette.ErrorForeground : palette.TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            var durBlock = new TextBlock
            {
                Text = $"{entry.ElapsedMs:F1} ms",
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = palette.TextMuted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(durBlock, 2);
            grid.Children.Add(durBlock);

            var pill = new Border
            {
                Background = statusBg,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = statusText,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = statusFg
                }
            };
            Grid.SetColumn(pill, 3);
            grid.Children.Add(pill);

            var rerunBtn = new Button
            {
                Content = "Re-Run",
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = _commandRegistry.HasCommand(entry.CommandId)
            };
            var capturedEntry = entry;
            rerunBtn.Click += async (_, _) =>
            {
                try
                {
                    await _commandRegistry.ExecuteCommandAsync(capturedEntry.CommandId, capturedEntry.RawArgument);
                }
                catch
                {
                    // Recorded automatically in ActionHistoryService and logged.
                }
            };
            Grid.SetColumn(rerunBtn, 4);
            grid.Children.Add(rerunBtn);

            card.Child = grid;
            _historyRowsPanel.Children.Add(card);
        }
    }
}

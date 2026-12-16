using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.App.Services;
using Toolbox.Contracts;
using Windows.System;
using Windows.UI;

namespace Toolbox.App.Views;

internal sealed record OpenTabQuickItem(string TabId, string Title, string PaneLabel, string? IconGlyph);

internal sealed class CommandPaletteOverlay : Grid
{
    private readonly CommandRegistry _commandRegistry;
    private readonly Func<IReadOnlyList<OpenTabQuickItem>> _getOpenTabs;
    private readonly Func<FluentPalette> _getPalette;
    private readonly Action<CommandContribution> _onExecuteCommand;
    private readonly Action<string> _onFocusTab;

    private readonly Border _panelBorder;
    private readonly TextBox _searchBox;
    private readonly ListView _resultsList;
    private readonly TextBlock _emptyLabel;
    private readonly TextBlock _countLabel;
    private readonly TextBlock _modeBadge;

    private readonly List<PaletteEntry> _currentEntries = new();

    public CommandPaletteOverlay(
        CommandRegistry commandRegistry,
        Func<IReadOnlyList<OpenTabQuickItem>> getOpenTabs,
        Func<FluentPalette> getPalette,
        Action<CommandContribution> onExecuteCommand,
        Action<string> onFocusTab)
    {
        _commandRegistry = commandRegistry;
        _getOpenTabs = getOpenTabs;
        _getPalette = getPalette;
        _onExecuteCommand = onExecuteCommand;
        _onFocusTab = onFocusTab;

        Visibility = Visibility.Collapsed;
        Background = new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00));

        PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this))
            {
                Hide();
            }
        };

        _panelBorder = new Border
        {
            Width = 650,
            MaxHeight = 490,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 52, 0, 0),
            Padding = new Thickness(12)
        };

        var panelGrid = new Grid { RowSpacing = 8 };
        panelGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panelGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panelGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Search input row
        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Type '> ' for commands, or search open tabs & commands...",
            FontSize = 14
        };
        _searchBox.TextChanged += (_, _) => UpdateResults();
        _searchBox.PreviewKeyDown += OnSearchPreviewKeyDown;
        Grid.SetColumn(_searchBox, 0);
        inputGrid.Children.Add(_searchBox);

        _modeBadge = new TextBlock
        {
            Text = "COMMANDS",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0)
        };
        Grid.SetColumn(_modeBadge, 1);
        inputGrid.Children.Add(_modeBadge);

        Grid.SetRow(inputGrid, 0);
        panelGrid.Children.Add(inputGrid);

        // Results list
        var listContainer = new Grid();
        _resultsList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            MaxHeight = 360
        };
        _resultsList.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: PaletteEntry entry })
            {
                ActivateAndHide(entry);
            }
        };
        listContainer.Children.Add(_resultsList);

        _emptyLabel = new TextBlock
        {
            Text = "No matching tabs or commands found.",
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 24),
            Visibility = Visibility.Collapsed
        };
        listContainer.Children.Add(_emptyLabel);

        Grid.SetRow(listContainer, 1);
        panelGrid.Children.Add(listContainer);

        // Footer
        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _countLabel = new TextBlock { FontSize = 11.5 };
        Grid.SetColumn(_countLabel, 0);
        footer.Children.Add(_countLabel);

        var navHint = new TextBlock
        {
            Text = "'> ' Commands  •  ↑↓ Navigate  •  Enter Run  •  Esc Close",
            FontSize = 11.5,
            Opacity = 0.72
        };
        Grid.SetColumn(navHint, 1);
        footer.Children.Add(navHint);

        Grid.SetRow(footer, 2);
        panelGrid.Children.Add(footer);

        _panelBorder.Child = panelGrid;
        Children.Add(_panelBorder);

        ActualThemeChanged += (_, _) => ApplyTheme();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Show(bool commandMode = true)
    {
        ApplyTheme();
        Visibility = Visibility.Visible;
        _searchBox.Text = commandMode ? "> " : string.Empty;
        _searchBox.SelectionStart = _searchBox.Text.Length;
        UpdateResults();
        _searchBox.Focus(FocusState.Programmatic);
    }

    public void Hide()
    {
        Visibility = Visibility.Collapsed;
    }

    public void Toggle(bool commandMode = true)
    {
        if (IsOpen)
        {
            Hide();
        }
        else
        {
            Show(commandMode);
        }
    }

    private void ApplyTheme()
    {
        var palette = _getPalette();
        _panelBorder.Background = palette.ThemeId switch
        {
            WorkbenchThemeId.LightFluent => new SolidColorBrush(Color.FromArgb(0xFA, 0xFB, 0xFB, 0xFD)),
            WorkbenchThemeId.Classic98 => new SolidColorBrush(Color.FromArgb(0xFF, 0xD4, 0xD0, 0xC8)),
            WorkbenchThemeId.MidnightSlate => new SolidColorBrush(Color.FromArgb(0xFC, 0x0F, 0x17, 0x2A)),
            WorkbenchThemeId.HighContrastDark => new SolidColorBrush(Color.FromArgb(0xFF, 0x05, 0x05, 0x05)),
            _ => new SolidColorBrush(Color.FromArgb(0xFA, 0x20, 0x21, 0x26))
        };
        _panelBorder.BorderBrush = palette.CardBorder;
        _emptyLabel.Foreground = palette.TextMuted;
        _countLabel.Foreground = palette.TextMuted;
        _modeBadge.Foreground = palette.AccentBrush;

        if (IsOpen)
        {
            UpdateResults();
        }
    }

    private void UpdateResults()
    {
        var palette = _getPalette();
        var raw = _searchBox.Text ?? string.Empty;
        var commandsOnly = raw.TrimStart().StartsWith('>');
        var query = commandsOnly ? raw.TrimStart()[1..].Trim() : raw.Trim();

        _modeBadge.Text = commandsOnly ? "COMMANDS" : "TABS & COMMANDS";
        _currentEntries.Clear();
        _resultsList.Items.Clear();

        // In quick-open mode (Ctrl+P / no '>' prefix), list matching Open Tabs first!
        if (!commandsOnly)
        {
            var openTabs = _getOpenTabs();
            foreach (var tab in openTabs)
            {
                if (string.IsNullOrEmpty(query) ||
                    CommandRegistry.ComputeFuzzyScore(tab.Title, query) > 0 ||
                    CommandRegistry.ComputeFuzzyScore(tab.TabId, query) > 0)
                {
                    var entry = new PaletteEntry(tab, null, false);
                    _currentEntries.Add(entry);
                    _resultsList.Items.Add(BuildTabRow(entry, tab, palette));
                }
            }
        }

        // Commands (recently used prioritized at top when query is empty)
        var matchedCommands = _commandRegistry.SearchWithRecents(query);
        foreach (var (cmd, isRecent) in matchedCommands)
        {
            var entry = new PaletteEntry(null, cmd, isRecent);
            _currentEntries.Add(entry);
            _resultsList.Items.Add(BuildCommandRow(entry, cmd, isRecent, palette));
        }

        _emptyLabel.Visibility = _currentEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _countLabel.Text = $"{_currentEntries.Count} result{(_currentEntries.Count == 1 ? "" : "s")}";

        if (_resultsList.Items.Count > 0)
        {
            _resultsList.SelectedIndex = 0;
        }
    }

    private static Grid BuildTabRow(PaletteEntry entry, OpenTabQuickItem tab, FluentPalette palette)
    {
        var row = new Grid
        {
            Tag = entry,
            ColumnSpacing = 10,
            Padding = new Thickness(6, 6, 6, 6)
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            FontFamily = ThemeHelper.IconFont,
            Glyph = string.IsNullOrWhiteSpace(tab.IconGlyph) ? "\uE8A5" : tab.IconGlyph,
            FontSize = 14,
            Foreground = palette.SuccessForeground,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        row.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = tab.Title,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = palette.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = $"Open Tab  •  {tab.TabId}",
            FontSize = 11,
            FontFamily = ThemeHelper.MonospaceFont,
            Foreground = palette.TextMuted
        });
        Grid.SetColumn(textStack, 1);
        row.Children.Add(textStack);

        var panePill = new Border
        {
            Background = palette.SuccessBackground,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = tab.PaneLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.SuccessForeground
            }
        };
        Grid.SetColumn(panePill, 2);
        row.Children.Add(panePill);

        return row;
    }

    private static Grid BuildCommandRow(PaletteEntry entry, CommandContribution cmd, bool isRecent, FluentPalette palette)
    {
        var row = new Grid
        {
            Tag = entry,
            ColumnSpacing = 10,
            Padding = new Thickness(6, 6, 6, 6)
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            FontFamily = ThemeHelper.IconFont,
            Glyph = string.IsNullOrWhiteSpace(cmd.IconGlyph) ? "\uE756" : cmd.IconGlyph,
            FontSize = 14,
            Foreground = palette.AccentBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        row.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 2 };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(cmd.Category))
        {
            titleLine.Children.Add(new Border
            {
                Background = palette.AccentSubtleBackground,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = cmd.Category,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = palette.AccentBrush
                }
            });
        }

        titleLine.Children.Add(new TextBlock
        {
            Text = cmd.Title,
            FontSize = 13,
            Foreground = palette.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        textStack.Children.Add(titleLine);

        textStack.Children.Add(new TextBlock
        {
            Text = cmd.Id,
            FontSize = 11,
            FontFamily = ThemeHelper.MonospaceFont,
            Foreground = palette.TextMuted
        });
        Grid.SetColumn(textStack, 1);
        row.Children.Add(textStack);

        var rightPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (isRecent)
        {
            rightPills.Children.Add(new Border
            {
                Background = palette.WarningBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = "Recent",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = palette.WarningForeground
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(cmd.ShortcutHint))
        {
            rightPills.Children.Add(new Border
            {
                Background = palette.SubtlePillBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = cmd.ShortcutHint,
                    FontSize = 11,
                    FontFamily = ThemeHelper.MonospaceFont,
                    Foreground = palette.TextSecondary
                }
            });
        }

        Grid.SetColumn(rightPills, 2);
        row.Children.Add(rightPills);

        return row;
    }

    private void OnSearchPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Hide();
                e.Handled = true;
                break;

            case VirtualKey.Down:
                if (_resultsList.Items.Count > 0)
                {
                    var next = (_resultsList.SelectedIndex + 1) % _resultsList.Items.Count;
                    _resultsList.SelectedIndex = next;
                    _resultsList.ScrollIntoView(_resultsList.SelectedItem);
                }
                e.Handled = true;
                break;

            case VirtualKey.Up:
                if (_resultsList.Items.Count > 0)
                {
                    var prev = _resultsList.SelectedIndex <= 0
                        ? _resultsList.Items.Count - 1
                        : _resultsList.SelectedIndex - 1;
                    _resultsList.SelectedIndex = prev;
                    _resultsList.ScrollIntoView(_resultsList.SelectedItem);
                }
                e.Handled = true;
                break;

            case VirtualKey.Enter:
                if (_resultsList.SelectedIndex >= 0 && _resultsList.SelectedIndex < _currentEntries.Count)
                {
                    ActivateAndHide(_currentEntries[_resultsList.SelectedIndex]);
                }
                e.Handled = true;
                break;
        }
    }

    private void ActivateAndHide(PaletteEntry entry)
    {
        Hide();
        if (entry.Tab is not null)
        {
            _onFocusTab(entry.Tab.TabId);
        }
        else if (entry.Command is not null)
        {
            _onExecuteCommand(entry.Command);
        }
    }

    private sealed record PaletteEntry(OpenTabQuickItem? Tab, CommandContribution? Command, bool IsRecent);
}

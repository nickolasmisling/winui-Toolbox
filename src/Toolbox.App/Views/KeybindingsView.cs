using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.App.Services;
using Toolbox.Contracts;

namespace Toolbox.App.Views;

/// <summary>
/// Searchable Keyboard Shortcuts &amp; Commands Reference tab showing every registered
/// host and extension command, category, shortcut keycap, and one-click Run trigger.
/// </summary>
internal sealed class KeybindingsView : UserControl
{
    private readonly CommandRegistry _commandRegistry;
    private readonly Func<FluentPalette> _getPalette;
    private readonly Action<CommandContribution> _onExecuteCommand;

    private readonly TextBox _searchBox;
    private readonly CheckBox _shortcutsOnlyCheck;
    private readonly StackPanel _categoryChipsPanel;
    private readonly TextBlock _summaryText;
    private readonly StackPanel _rowsPanel;

    private string _selectedCategory = "All";

    public KeybindingsView(
        CommandRegistry commandRegistry,
        Func<FluentPalette> getPalette,
        Action<CommandContribution> onExecuteCommand)
    {
        _commandRegistry = commandRegistry;
        _getPalette = getPalette;
        _onExecuteCommand = onExecuteCommand;

        var outerGrid = new Grid
        {
            Padding = new Thickness(28, 22, 28, 24),
            RowSpacing = 14,
            MaxWidth = 1040,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Row 0: Header
        var headerStack = new StackPanel { Spacing = 4 };
        headerStack.Children.Add(new TextBlock
        {
            Text = "Keyboard Shortcuts & Commands Reference",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold
        });
        _summaryText = new TextBlock
        {
            FontSize = 12.5,
            Opacity = 0.78
        };
        headerStack.Children.Add(_summaryText);
        Grid.SetRow(headerStack, 0);
        outerGrid.Children.Add(headerStack);

        // Row 1: Search bar + Shortcuts-only toggle
        var searchRow = new Grid { ColumnSpacing = 12 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Search commands by title, category, command ID, or shortcut (e.g. Ctrl+K Z, Split, SQLite)...",
            FontSize = 13
        };
        _searchBox.TextChanged += (_, _) => RebuildRows();
        Grid.SetColumn(_searchBox, 0);
        searchRow.Children.Add(_searchBox);

        _shortcutsOnlyCheck = new CheckBox
        {
            Content = "Shortcuts only",
            VerticalAlignment = VerticalAlignment.Center
        };
        _shortcutsOnlyCheck.Checked += (_, _) => RebuildRows();
        _shortcutsOnlyCheck.Unchecked += (_, _) => RebuildRows();
        Grid.SetColumn(_shortcutsOnlyCheck, 1);
        searchRow.Children.Add(_shortcutsOnlyCheck);

        Grid.SetRow(searchRow, 1);
        outerGrid.Children.Add(searchRow);

        // Row 2: Scrollable category filter chips
        _categoryChipsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        var chipScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _categoryChipsPanel
        };
        Grid.SetRow(chipScroller, 2);
        outerGrid.Children.Add(chipScroller);

        // Row 3: Scrollable command rows
        _rowsPanel = new StackPanel { Spacing = 6, Padding = new Thickness(0, 2, 4, 16) };
        var rowsScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rowsPanel
        };
        Grid.SetRow(rowsScroller, 3);
        outerGrid.Children.Add(rowsScroller);

        Content = outerGrid;

        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) => Refresh();
    }

    public void Refresh()
    {
        RebuildCategoryChips();
        RebuildRows();
    }

    private void RebuildCategoryChips()
    {
        var palette = _getPalette();
        _categoryChipsPanel.Children.Clear();

        var commands = _commandRegistry.GetCommands();
        var categories = new List<string> { "All" };
        categories.AddRange(commands
            .Select(c => string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase));

        if (!categories.Contains(_selectedCategory, StringComparer.OrdinalIgnoreCase))
        {
            _selectedCategory = "All";
        }

        foreach (var category in categories)
        {
            var isActive = string.Equals(_selectedCategory, category, StringComparison.OrdinalIgnoreCase);
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = category,
                    FontSize = 11.5,
                    FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isActive ? palette.AccentBrush : palette.TextSecondary
                },
                Background = isActive ? palette.AccentSubtleBackground : palette.SubtlePillBackground,
                BorderBrush = isActive ? palette.AccentBrush : palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 3, 11, 4)
            };
            var captured = category;
            chip.Click += (_, _) =>
            {
                _selectedCategory = captured;
                RebuildCategoryChips();
                RebuildRows();
            };
            _categoryChipsPanel.Children.Add(chip);
        }
    }

    private void RebuildRows()
    {
        var palette = _getPalette();
        _rowsPanel.Children.Clear();

        var allCommands = _commandRegistry.GetCommands();
        var withShortcuts = allCommands.Count(c => !string.IsNullOrWhiteSpace(c.ShortcutHint));
        var categoryCount = allCommands
            .Select(c => string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var query = _searchBox.Text?.Trim() ?? string.Empty;
        var shortcutsOnly = _shortcutsOnlyCheck.IsChecked == true;

        var filtered = allCommands
            .Where(c =>
            {
                if (shortcutsOnly && string.IsNullOrWhiteSpace(c.ShortcutHint))
                {
                    return false;
                }

                var cat = string.IsNullOrWhiteSpace(c.Category) ? "General" : c.Category;
                if (!string.Equals(_selectedCategory, "All", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(cat, _selectedCategory, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (string.IsNullOrEmpty(query))
                {
                    return true;
                }

                return c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       cat.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       c.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       (!string.IsNullOrWhiteSpace(c.ShortcutHint) &&
                        c.ShortcutHint.Contains(query, StringComparison.OrdinalIgnoreCase));
            })
            .OrderByDescending(c => !string.IsNullOrWhiteSpace(c.ShortcutHint))
            .ThenBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _summaryText.Text = $"{allCommands.Count} registered commands  •  {withShortcuts} keyboard shortcuts  •  {categoryCount} categories  •  Showing {filtered.Count}";

        if (filtered.Count == 0)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = "No commands match the current filter.",
                FontSize = 13,
                Foreground = palette.TextMuted,
                Margin = new Thickness(4, 16, 4, 16)
            });
            return;
        }

        foreach (var cmd in filtered)
        {
            _rowsPanel.Children.Add(BuildCommandRow(cmd, palette));
        }
    }

    private FrameworkElement BuildCommandRow(CommandContribution cmd, FluentPalette palette)
    {
        var border = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 9, 12, 9)
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            FontFamily = ThemeHelper.IconFont,
            Glyph = string.IsNullOrWhiteSpace(cmd.IconGlyph) ? "\uE756" : cmd.IconGlyph,
            FontSize = 15,
            Foreground = palette.AccentBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(cmd.Category))
        {
            titleRow.Children.Add(new Border
            {
                Background = palette.AccentSubtleBackground,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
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
        titleRow.Children.Add(new TextBlock
        {
            Text = cmd.Title,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = palette.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        textStack.Children.Add(titleRow);

        textStack.Children.Add(new TextBlock
        {
            Text = cmd.Id,
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = 11,
            Foreground = palette.TextMuted
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        if (!string.IsNullOrWhiteSpace(cmd.ShortcutHint))
        {
            var keycap = new Border
            {
                Background = palette.SubtlePillBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = cmd.ShortcutHint,
                    FontFamily = ThemeHelper.MonospaceFont,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = palette.TextPrimary
                }
            };
            Grid.SetColumn(keycap, 2);
            grid.Children.Add(keycap);
        }

        var runBtn = new Button
        {
            Content = "Run",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        var captured = cmd;
        runBtn.Click += (_, _) => _onExecuteCommand(captured);
        Grid.SetColumn(runBtn, 3);
        grid.Children.Add(runBtn);

        border.Child = grid;
        return border;
    }
}

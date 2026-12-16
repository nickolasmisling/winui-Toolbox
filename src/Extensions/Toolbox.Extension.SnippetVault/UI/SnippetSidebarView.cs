using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.SnippetVault.Core;

namespace Toolbox.Extension.SnippetVault.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Snippets &amp; Pipeline:
/// - Mode shortcuts (Snippet Vault, Smart Clipboard, Text Pipeline) + New Snippet
/// - Search box + Language filter chips (All, ★ Favorites, C#, SQL, PowerShell, JSON, Git, Docker)
/// - Quick Snippet list with placeholder count badges and inline 1-click Copy button.
/// </summary>
internal sealed class SnippetSidebarView : UserControl
{
    private static readonly string[] FilterChips =
    [
        "All",
        "★ Favorites",
        "C#",
        "SQL",
        "PowerShell",
        "JSON",
        "Git",
        "Docker",
        "Regex",
        "HTTP"
    ];

    private readonly SnippetVaultStore _store;
    private readonly Action _onOpenSnippets;
    private readonly Action _onOpenClipboard;
    private readonly Action _onOpenPipeline;
    private readonly Action _onNewSnippet;
    private readonly Action<SnippetItem> _onSnippetSelected;
    private readonly Action<SnippetItem> _onQuickCopySnippet;

    private readonly TextBlock _subtitleText;
    private readonly TextBox _searchBox;
    private readonly StackPanel _chipsContainer;
    private readonly StackPanel _snippetsListPanel;
    private readonly TextBlock _countFooterText;
    private readonly List<TextBlock> _sectionHeaders = new();

    private string _activeChip = "All";
    private bool _disposed;

    public SnippetSidebarView(
        SnippetVaultStore store,
        Action onOpenSnippets,
        Action onOpenClipboard,
        Action onOpenPipeline,
        Action onNewSnippet,
        Action<SnippetItem> onSnippetSelected,
        Action<SnippetItem> onQuickCopySnippet)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _onOpenSnippets = onOpenSnippets;
        _onOpenClipboard = onOpenClipboard;
        _onOpenPipeline = onOpenPipeline;
        _onNewSnippet = onNewSnippet;
        _onSnippetSelected = onSnippetSelected;
        _onQuickCopySnippet = onQuickCopySnippet;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Subtitle
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode shortcuts
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search + filter chips
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Quick snippets list
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer count

        _subtitleText = new TextBlock
        {
            Text = "{{Placeholders}} · Smart Clipboard · 19-Step Text Pipeline",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        // 1. Mode Shortcuts
        var modesSection = new StackPanel { Spacing = 5 };
        TextBlock modesLabel = SnippetVaultTheme.MakeSectionLabel("Workspaces", this);
        _sectionHeaders.Add(modesLabel);
        modesSection.Children.Add(modesLabel);

        Button btnSnippets = MakeFullWidthAction("\uE8F1", "Snippet Vault", accent: true, "Browse, edit & fill {{placeholder}} developer snippets");
        btnSnippets.Click += (_, _) => _onOpenSnippets();
        modesSection.Children.Add(btnSnippets);

        Button btnClipboard = MakeFullWidthAction("\uE77F", "Smart Clipboard", accent: false, "View auto-classified clipboard history with smart actions");
        btnClipboard.Click += (_, _) => _onOpenClipboard();
        modesSection.Children.Add(btnClipboard);

        Button btnPipeline = MakeFullWidthAction("\uE8AB", "Text Pipeline", accent: false, "Composable CyberChef-lite multi-step text transformer");
        btnPipeline.Click += (_, _) => _onOpenPipeline();
        modesSection.Children.Add(btnPipeline);

        Button btnNewSnippet = MakeFullWidthAction("\uE710", "+ New Snippet", accent: false, "Create a new reusable snippet");
        btnNewSnippet.Click += (_, _) => _onNewSnippet();
        modesSection.Children.Add(btnNewSnippet);

        Grid.SetRow(modesSection, 1);
        root.Children.Add(modesSection);

        // 2. Search + Language Filter Chips
        var filterSection = new StackPanel { Spacing = 6 };
        TextBlock quickLabel = SnippetVaultTheme.MakeSectionLabel("Quick Snippets", this);
        _sectionHeaders.Add(quickLabel);
        filterSection.Children.Add(quickLabel);

        _searchBox = new TextBox
        {
            PlaceholderText = "Search snippets, tags, code…",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _searchBox.TextChanged += (_, _) => RebuildSnippetsList();
        filterSection.Children.Add(_searchBox);

        _chipsContainer = new StackPanel { Spacing = 4 };
        filterSection.Children.Add(_chipsContainer);

        Grid.SetRow(filterSection, 2);
        root.Children.Add(filterSection);

        // 3. Scrollable Quick Snippets List
        _snippetsListPanel = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer
        {
            Content = _snippetsListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 3);
        root.Children.Add(scroller);

        // 4. Footer Count
        _countFooterText = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(_countFooterText, 4);
        root.Children.Add(_countFooterText);

        Content = root;

        _store.StateChanged += HandleStoreStateChanged;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RebuildChips();
            RebuildSnippetsList();
        };

        ApplyTheme();
        RebuildChips();
        RebuildSnippetsList();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.StateChanged -= HandleStoreStateChanged;
    }

    private void HandleStoreStateChanged()
    {
        if (_disposed) return;
        if (DispatcherQueue is { } dq && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(RebuildSnippetsList);
        }
        else
        {
            RebuildSnippetsList();
        }
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = SnippetVaultTheme.SecondaryText(this);
        _countFooterText.Foreground = SnippetVaultTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = SnippetVaultTheme.SecondaryText(this);
        }

        RebuildChips();
        RebuildSnippetsList();
    }

    private void RebuildChips()
    {
        _chipsContainer.Children.Clear();

        // Lay out chips neatly in compact horizontal rows so they never overflow a narrow sidebar.
        StackPanel? currentRow = null;
        int approxRowChars = 0;

        foreach (string chip in FilterChips)
        {
            int chipWeight = chip.Length + 4;
            if (currentRow is null || approxRowChars + chipWeight > 28)
            {
                currentRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4
                };
                _chipsContainer.Children.Add(currentRow);
                approxRowChars = 0;
            }

            bool isSelected = string.Equals(_activeChip, chip, StringComparison.OrdinalIgnoreCase);
            var label = new TextBlock
            {
                Text = chip,
                FontSize = 11,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSelected
                    ? SnippetVaultTheme.AccentText(this)
                    : SnippetVaultTheme.PrimaryText(this)
            };

            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(7, 2, 7, 2),
                MinHeight = 24,
                CornerRadius = new CornerRadius(11),
                Background = isSelected
                    ? SnippetVaultTheme.SelectedRowBackground(this)
                    : SnippetVaultTheme.SubtleSurface(this),
                BorderBrush = isSelected
                    ? SnippetVaultTheme.AccentBrush(this)
                    : SnippetVaultTheme.CardBorder(this),
                BorderThickness = new Thickness(1)
            };

            string captured = chip;
            btn.Click += (_, _) =>
            {
                _activeChip = captured;
                RebuildChips();
                RebuildSnippetsList();
            };

            currentRow.Children.Add(btn);
            approxRowChars += chipWeight;
        }
    }

    private void RebuildSnippetsList()
    {
        _snippetsListPanel.Children.Clear();

        bool favoritesOnly = string.Equals(_activeChip, "★ Favorites", StringComparison.OrdinalIgnoreCase);
        string? languageFilter = (!favoritesOnly && !string.Equals(_activeChip, "All", StringComparison.OrdinalIgnoreCase))
            ? _activeChip
            : null;

        IReadOnlyList<SnippetItem> matches = _store.SearchSnippets(_searchBox.Text, languageFilter, favoritesOnly);
        _countFooterText.Text = $"Showing {matches.Count} of {_store.Snippets.Count} snippets";

        if (matches.Count == 0)
        {
            _snippetsListPanel.Children.Add(new TextBlock
            {
                Text = "No snippets match the current filter.",
                FontSize = 12,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 8, 2, 8)
            });
            return;
        }

        foreach (SnippetItem snippet in matches)
        {
            _snippetsListPanel.Children.Add(BuildSnippetCard(snippet));
        }
    }

    private Border BuildSnippetCard(SnippetItem snippet)
    {
        (Brush langFg, Brush langBg) = SnippetVaultTheme.LanguageBadgeColors(this, snippet.Language);
        IReadOnlyList<SnippetPlaceholder> vars = SnippetPlaceholderEngine.ExtractPlaceholders(snippet.Code);

        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top badges row: Language + Star + Var count
        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        metaRow.Children.Add(SnippetVaultTheme.MakePillBadge(snippet.Language, this, langFg, langBg, langFg));

        if (snippet.IsFavorite)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = "★",
                FontSize = 12,
                Foreground = SnippetVaultTheme.FavoriteGold(this),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (vars.Count > 0)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = vars.Count == 1 ? "1 var" : $"{vars.Count} vars",
                FontSize = 10.5,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        Grid.SetColumn(metaRow, 0);
        Grid.SetRow(metaRow, 0);
        grid.Children.Add(metaRow);

        // Inline 1-click Copy button
        Button copyBtn = SnippetVaultTheme.MakeCompactIconButton("\uE8C8", $"Copy expanded '{snippet.Title}'");
        SnippetItem captured = snippet;
        copyBtn.Click += (_, _) => _onQuickCopySnippet(captured);
        Grid.SetColumn(copyBtn, 1);
        Grid.SetRow(copyBtn, 0);
        Grid.SetRowSpan(copyBtn, 2);
        copyBtn.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(copyBtn);

        // Title
        var titleText = new TextBlock
        {
            Text = snippet.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = SnippetVaultTheme.PrimaryText(this),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleText, 0);
        Grid.SetRow(titleText, 1);
        grid.Children.Add(titleText);

        var card = new Border
        {
            Background = SnippetVaultTheme.CardBackground(this),
            BorderBrush = SnippetVaultTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 6, 6),
            Child = grid
        };

        card.PointerEntered += (_, _) =>
        {
            card.Background = SnippetVaultTheme.SubtleSurface(this);
            card.BorderBrush = langFg;
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = SnippetVaultTheme.CardBackground(this);
            card.BorderBrush = SnippetVaultTheme.CardBorder(this);
        };
        card.Tapped += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, copyBtn))
            {
                return;
            }
            _onSnippetSelected(captured);
        };

        return card;
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = SnippetVaultTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}

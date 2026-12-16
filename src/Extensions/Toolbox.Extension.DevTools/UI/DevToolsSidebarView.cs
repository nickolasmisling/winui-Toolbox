using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.DevTools.Core;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Descriptor for a launchable tool shown in the DevTools sidebar.
/// </summary>
internal sealed record DevToolLauncherItem(
    string Id,
    string Title,
    string Category,
    string IconGlyph,
    string Description,
    string Keywords,
    Action OpenMain,
    Action OpenSplit);

/// <summary>
/// Searchable DevTools Suite sidebar with category badges, split-pane launch buttons,
/// and instant developer quick-actions (UUID/ULID copy, Compare 2 Files, Hash File).
/// </summary>
internal sealed class DevToolsSidebarView : UserControl
{
    private readonly IReadOnlyList<DevToolLauncherItem> _tools;
    private readonly Action _onCompareFiles;
    private readonly Action _onHashFile;
    private readonly Action<string, string> _onCopyWithNotification;

    private readonly TextBox _searchBox;
    private readonly StackPanel _toolListPanel;
    private readonly TextBlock _emptyStateText;
    private readonly TextBlock _headerSubtitle;
    private readonly TextBlock _quickActionsLabel;
    private readonly Border _quickActionsCard;

    public DevToolsSidebarView(
        IReadOnlyList<DevToolLauncherItem> tools,
        Action onCompareFiles,
        Action onHashFile,
        Action<string, string> onCopyWithNotification)
    {
        _tools = tools;
        _onCompareFiles = onCompareFiles;
        _onHashFile = onHashFile;
        _onCopyWithNotification = onCopyWithNotification;

        var root = new Grid
        {
            Padding = new Thickness(10, 10, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Compact subtitle (host sidebar header already shows "DEVTOOLS SUITE")
        _headerSubtitle = new TextBlock
        {
            Text = "Swiss-army knife for diffs, regex, JWT, crypto & more",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_headerSubtitle, 0);
        root.Children.Add(_headerSubtitle);

        // Search filter
        _searchBox = new TextBox
        {
            PlaceholderText = "Search tools (diff, regex, jwt, sha256, wcag, cron…)",
            FontSize = 12.5
        };
        _searchBox.TextChanged += (_, _) => RebuildToolList();
        Grid.SetRow(_searchBox, 1);
        root.Children.Add(_searchBox);

        // Scrollable tool cards list
        _toolListPanel = new StackPanel { Spacing = 8 };
        _emptyStateText = new TextBlock
        {
            Text = "No matching utilities.",
            FontSize = 12,
            Margin = new Thickness(4, 12, 4, 12),
            Visibility = Visibility.Collapsed
        };

        var listContainer = new StackPanel { Spacing = 4 };
        listContainer.Children.Add(_toolListPanel);
        listContainer.Children.Add(_emptyStateText);

        var scroll = new ScrollViewer
        {
            Content = listContainer,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        // Quick Actions card at bottom
        var quickStack = new StackPanel { Spacing = 6 };
        _quickActionsLabel = DevToolsTheme.MakeSectionLabel("Quick Actions", this);
        quickStack.Children.Add(_quickActionsLabel);

        var btnCompare = DevToolsTheme.MakeIconTextButton("\uE8AB", "Compare 2 Files…", tooltip: "Pick two files to compare side-by-side");
        btnCompare.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnCompare.HorizontalContentAlignment = HorizontalAlignment.Left;
        btnCompare.Click += (_, _) => _onCompareFiles();

        var btnHash = DevToolsTheme.MakeIconTextButton("\uE72E", "Hash a File…", tooltip: "Compute MD5, SHA-1, SHA-256 & SHA-512 for any file");
        btnHash.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnHash.HorizontalContentAlignment = HorizontalAlignment.Left;
        btnHash.Click += (_, _) => _onHashFile();

        var idRow = new Grid { ColumnSpacing = 6 };
        idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        idRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var btnUuid = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy UUID", tooltip: "Generate a UUID v4 and copy to clipboard");
        btnUuid.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnUuid.Click += (_, _) =>
        {
            string id = EncodingHashService.GenerateUuidV4();
            _onCopyWithNotification("UUID v4 Copied", id);
        };
        Grid.SetColumn(btnUuid, 0);

        var btnUlid = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy ULID", tooltip: "Generate a ULID and copy to clipboard");
        btnUlid.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnUlid.Click += (_, _) =>
        {
            string id = EncodingHashService.GenerateUlid();
            _onCopyWithNotification("ULID Copied", id);
        };
        Grid.SetColumn(btnUlid, 1);

        idRow.Children.Add(btnUuid);
        idRow.Children.Add(btnUlid);

        quickStack.Children.Add(btnCompare);
        quickStack.Children.Add(btnHash);
        quickStack.Children.Add(idRow);

        _quickActionsCard = DevToolsTheme.MakeCard(this, quickStack, new Thickness(10));
        Grid.SetRow(_quickActionsCard, 3);
        root.Children.Add(_quickActionsCard);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        ApplyTheme();
    }

    private void ApplyTheme()
    {
        _headerSubtitle.Foreground = DevToolsTheme.SecondaryText(this);
        _emptyStateText.Foreground = DevToolsTheme.SecondaryText(this);
        _quickActionsLabel.Foreground = DevToolsTheme.SecondaryText(this);
        _quickActionsCard.Background = DevToolsTheme.CardBackground(this);
        _quickActionsCard.BorderBrush = DevToolsTheme.CardBorder(this);
        RebuildToolList();
    }

    private void RebuildToolList()
    {
        _toolListPanel.Children.Clear();
        string query = (_searchBox.Text ?? string.Empty).Trim();

        IEnumerable<DevToolLauncherItem> matching = _tools;
        if (query.Length > 0)
        {
            matching = _tools.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        int count = 0;
        foreach (DevToolLauncherItem tool in matching)
        {
            count++;
            _toolListPanel.Children.Add(BuildToolCard(tool));
        }

        _emptyStateText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement BuildToolCard(DevToolLauncherItem tool)
    {
        Brush catBrush = DevToolsTheme.CategoryAccent(this, tool.Category);

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Icon badge
        var iconContainer = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = DevToolsTheme.SubtleSurface(this),
            VerticalAlignment = VerticalAlignment.Top,
            Child = DevToolsTheme.MakeIcon(tool.IconGlyph, 14, catBrush)
        };
        Grid.SetColumn(iconContainer, 0);
        Grid.SetRowSpan(iconContainer, 2);
        grid.Children.Add(iconContainer);

        // Title + category pill
        var titleStack = new StackPanel { Spacing = 3 };
        titleStack.Children.Add(new TextBlock
        {
            Text = tool.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = DevToolsTheme.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleStack.Children.Add(DevToolsTheme.MakePillBadge(tool.Category, this, catBrush));
        Grid.SetColumn(titleStack, 1);
        Grid.SetRow(titleStack, 0);
        grid.Children.Add(titleStack);

        // Split pane launch button
        var splitBtn = DevToolsTheme.MakeCompactIconButton("\uE8A1", $"Open {tool.Title} in Split Pane");
        splitBtn.VerticalAlignment = VerticalAlignment.Top;
        splitBtn.Click += (_, _) => tool.OpenSplit();
        Grid.SetColumn(splitBtn, 2);
        Grid.SetRow(splitBtn, 0);
        grid.Children.Add(splitBtn);

        // Description
        var desc = new TextBlock
        {
            Text = tool.Description,
            FontSize = 11.5,
            Foreground = DevToolsTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };
        Grid.SetColumn(desc, 1);
        Grid.SetColumnSpan(desc, 2);
        Grid.SetRow(desc, 1);
        grid.Children.Add(desc);

        var card = new Border
        {
            Background = DevToolsTheme.CardBackground(this),
            BorderBrush = DevToolsTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid
        };

        card.PointerEntered += (_, _) =>
        {
            card.Background = DevToolsTheme.SubtleSurface(this);
            card.BorderBrush = catBrush;
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = DevToolsTheme.CardBackground(this);
            card.BorderBrush = DevToolsTheme.CardBorder(this);
        };
        card.Tapped += (_, e) =>
        {
            // Ignore clicks originating from the Split button.
            if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, splitBtn))
            {
                return;
            }
            tool.OpenMain();
        };

        return card;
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

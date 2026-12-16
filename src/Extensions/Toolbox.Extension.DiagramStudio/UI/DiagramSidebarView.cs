using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.DiagramStudio.Core;

namespace Toolbox.Extension.DiagramStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Diagram Studio:
/// Primary actions (+ New Diagram, Open .mmd File...), Templates Library (5 starters with FLOW/SEQ/ER badges),
/// Quick Insert Snippets, and persisted Saved Diagrams backed by <see cref="DiagramStore"/>.
/// </summary>
internal sealed class DiagramSidebarView : UserControl
{
    private readonly DiagramStore _store;
    private readonly Action _onNewDiagram;
    private readonly Action _onOpenFile;
    private readonly Action<DiagramTemplate, bool> _onTemplateSelected;
    private readonly Action<DiagramSnippet> _onSnippetInsert;
    private readonly Action<SavedDiagramItem> _onSavedDiagramSelected;
    private readonly Action<string> _onSavedDiagramDelete;

    private readonly TextBlock _subtitleText;
    private readonly StackPanel _templatesPanel;
    private readonly StackPanel _snippetsPanel;
    private readonly StackPanel _savedPanel;
    private readonly List<TextBlock> _sectionHeaders = new();

    public DiagramSidebarView(
        DiagramStore store,
        Action onNewDiagram,
        Action onOpenFile,
        Action<DiagramTemplate, bool> onTemplateSelected,
        Action<DiagramSnippet> onSnippetInsert,
        Action<SavedDiagramItem> onSavedDiagramSelected,
        Action<string> onSavedDiagramDelete)
    {
        _store = store;
        _onNewDiagram = onNewDiagram;
        _onOpenFile = onOpenFile;
        _onTemplateSelected = onTemplateSelected;
        _onSnippetInsert = onSnippetInsert;
        _onSavedDiagramSelected = onSavedDiagramSelected;
        _onSavedDiagramDelete = onSavedDiagramDelete;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Mermaid Flowcharts · Sequence · ER Diagrams · Vector SVG",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Primary Actions
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsHeader = DiagramTheme.MakeSectionLabel("Actions", this);
        _sectionHeaders.Add(actionsHeader);
        actionsSection.Children.Add(actionsHeader);

        Button btnNew = MakeFullWidthAction("\uE710", "+ New Diagram", accent: true, "Create a fresh Mermaid Diagram Studio workspace");
        btnNew.Click += (_, _) => _onNewDiagram();
        actionsSection.Children.Add(btnNew);

        Button btnOpenFile = MakeFullWidthAction("\uE8E5", "Open .mmd File…", accent: false, "Open a local .mmd, .mermaid, or Markdown file");
        btnOpenFile.Click += (_, _) => _onOpenFile();
        actionsSection.Children.Add(btnOpenFile);

        body.Children.Add(actionsSection);

        // 2. Templates Library
        var templatesSection = new StackPanel { Spacing = 6 };
        TextBlock templatesHeader = DiagramTheme.MakeSectionLabel("Templates Library", this);
        _sectionHeaders.Add(templatesHeader);
        templatesSection.Children.Add(templatesHeader);

        _templatesPanel = new StackPanel { Spacing = 6 };
        templatesSection.Children.Add(_templatesPanel);
        body.Children.Add(templatesSection);

        // 3. Quick Insert Snippets
        var snippetsSection = new StackPanel { Spacing = 6 };
        TextBlock snippetsHeader = DiagramTheme.MakeSectionLabel("Quick Insert Snippets", this);
        _sectionHeaders.Add(snippetsHeader);
        snippetsSection.Children.Add(snippetsHeader);

        _snippetsPanel = new StackPanel { Spacing = 5 };
        snippetsSection.Children.Add(_snippetsPanel);
        body.Children.Add(snippetsSection);

        // 4. Persisted Saved Diagrams
        var savedSection = new StackPanel { Spacing = 6 };
        TextBlock savedHeader = DiagramTheme.MakeSectionLabel("Saved Diagrams", this);
        _sectionHeaders.Add(savedHeader);
        savedSection.Children.Add(savedHeader);

        _savedPanel = new StackPanel { Spacing = 6 };
        savedSection.Children.Add(_savedPanel);
        body.Children.Add(savedSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        Content = root;

        _store.StateChanged += OnStoreStateChanged;
        Unloaded += (_, _) => _store.StateChanged -= OnStoreStateChanged;
        Loaded += (_, _) => ApplyThemeAndRebuild();
        ActualThemeChanged += (_, _) => ApplyThemeAndRebuild();

        ApplyThemeAndRebuild();
    }

    private void OnStoreStateChanged()
    {
        if (DispatcherQueue is not null)
        {
            DispatcherQueue.TryEnqueue(RebuildSavedDiagrams);
        }
        else
        {
            RebuildSavedDiagrams();
        }
    }

    private void ApplyThemeAndRebuild()
    {
        _subtitleText.Foreground = DiagramTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = DiagramTheme.SecondaryText(this);
        }

        RebuildTemplates();
        RebuildSnippets();
        RebuildSavedDiagrams();
    }

    private void RebuildTemplates()
    {
        _templatesPanel.Children.Clear();

        foreach (DiagramTemplate template in DiagramTemplates.All)
        {
            Brush kindAccent = DiagramTheme.KindAccent(this, template.Kind);

            var grid = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(DiagramTheme.MakePillBadge(template.KindBadge, this, kindAccent));
            titleRow.Children.Add(new TextBlock
            {
                Text = template.Name,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = DiagramTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(titleRow, 0);
            Grid.SetRow(titleRow, 0);
            grid.Children.Add(titleRow);

            Button splitBtn = DiagramTheme.MakeCompactIconButton("\uE8A1", $"Open '{template.Name}' in Split Pane");
            DiagramTemplate captured = template;
            splitBtn.Click += (_, _) => _onTemplateSelected(captured, true);
            Grid.SetColumn(splitBtn, 1);
            Grid.SetRow(splitBtn, 0);
            grid.Children.Add(splitBtn);

            var desc = new TextBlock
            {
                Text = template.Description,
                FontSize = 11.2,
                Foreground = DiagramTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(desc, 0);
            Grid.SetColumnSpan(desc, 2);
            Grid.SetRow(desc, 1);
            grid.Children.Add(desc);

            var card = new Border
            {
                Background = DiagramTheme.CardBackground(this),
                BorderBrush = DiagramTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Child = grid
            };

            card.PointerEntered += (_, _) =>
            {
                card.Background = DiagramTheme.SubtleSurface(this);
                card.BorderBrush = kindAccent;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = DiagramTheme.CardBackground(this);
                card.BorderBrush = DiagramTheme.CardBorder(this);
            };
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, splitBtn))
                {
                    return;
                }
                _onTemplateSelected(captured, false);
            };

            _templatesPanel.Children.Add(card);
        }
    }

    private void RebuildSnippets()
    {
        _snippetsPanel.Children.Clear();

        foreach (DiagramSnippet snippet in DiagramTemplates.QuickSnippets)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border badge = DiagramTheme.MakePillBadge(snippet.Badge, this, DiagramTheme.AccentBrush(this));
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labelStack.Children.Add(new TextBlock
            {
                Text = snippet.Label,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = DiagramTheme.PrimaryText(this)
            });
            Grid.SetColumn(labelStack, 1);
            row.Children.Add(labelStack);

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, $"{snippet.Description}\n\n{snippet.Code}");
            DiagramSnippet captured = snippet;
            btn.Click += (_, _) => _onSnippetInsert(captured);
            _snippetsPanel.Children.Add(btn);
        }
    }

    private void RebuildSavedDiagrams()
    {
        _savedPanel.Children.Clear();
        IReadOnlyList<SavedDiagramItem> saved = _store.SavedDiagrams;

        if (saved.Count == 0)
        {
            _savedPanel.Children.Add(new Border
            {
                Background = DiagramTheme.SubtleSurface(this),
                BorderBrush = DiagramTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBlock
                {
                    Text = "No saved diagrams yet. Click Save in any Diagram Studio tab to persist it here.",
                    FontSize = 11.2,
                    Foreground = DiagramTheme.SecondaryText(this),
                    TextWrapping = TextWrapping.Wrap
                }
            });
            return;
        }

        foreach (SavedDiagramItem item in saved)
        {
            Brush kindAccent = DiagramTheme.KindAccent(this, item.Kind);
            string badgeText = item.Kind switch
            {
                DiagramKind.Sequence => "SEQ",
                DiagramKind.EntityRelationship => "ER",
                _ => "FLOW"
            };

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = DiagramTheme.MakePillBadge(badgeText, this, kindAccent);
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = DiagramTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = item.UpdatedUtc.ToLocalTime().ToString("MMM dd · HH:mm"),
                FontSize = 10.5,
                Foreground = DiagramTheme.SecondaryText(this)
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            Button deleteBtn = DiagramTheme.MakeCompactIconButton("\uE74D", $"Delete '{item.Name}'");
            string capturedId = item.Id;
            deleteBtn.Click += (_, _) => _onSavedDiagramDelete(capturedId);
            Grid.SetColumn(deleteBtn, 2);
            row.Children.Add(deleteBtn);

            SavedDiagramItem captured = item;
            var card = new Border
            {
                Background = DiagramTheme.CardBackground(this),
                BorderBrush = DiagramTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Child = row
            };
            card.PointerEntered += (_, _) =>
            {
                card.Background = DiagramTheme.SubtleSurface(this);
                card.BorderBrush = kindAccent;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = DiagramTheme.CardBackground(this);
                card.BorderBrush = DiagramTheme.CardBorder(this);
            };
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, deleteBtn))
                {
                    return;
                }
                _onSavedDiagramSelected(captured);
            };

            _savedPanel.Children.Add(card);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = DiagramTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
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

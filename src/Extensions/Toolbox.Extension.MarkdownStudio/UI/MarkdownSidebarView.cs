using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.MarkdownStudio.Core;

namespace Toolbox.Extension.MarkdownStudio.UI;

/// <summary>
/// Sidebar view for Markdown &amp; Scratchpad Studio: quick creation actions (+ New Note, Today's Scratchpad,
/// Open .md File...), searchable persisted notes library with tags &amp; delete actions, and a live
/// Document Outline (TOC) showing headings of the currently active Markdown document.
/// </summary>
internal sealed class MarkdownSidebarView : UserControl
{
    private readonly ScratchpadStore _store;
    private readonly Action _onNewNote;
    private readonly Action _onTodayScratchpad;
    private readonly Action _onOpenFile;
    private readonly Action<string> _onSelectNote;
    private readonly Action<string> _onDeleteNote;
    private readonly Action<MarkdownHeading> _onSelectHeading;

    private readonly TextBox _searchBox;
    private readonly StackPanel _notesListPanel;
    private readonly TextBlock _notesCountBadge;
    private readonly TextBlock _notesEmptyText;
    private readonly StackPanel _outlinePanel;
    private readonly TextBlock _outlineCountBadge;
    private readonly TextBlock _outlineEmptyText;
    private readonly Border _sectionDivider;

    private string? _activeNoteId;
    private IReadOnlyList<MarkdownHeading> _activeHeadings = Array.Empty<MarkdownHeading>();

    public MarkdownSidebarView(
        ScratchpadStore store,
        Action onNewNote,
        Action onTodayScratchpad,
        Action onOpenFile,
        Action<string> onSelectNote,
        Action<string> onDeleteNote,
        Action<MarkdownHeading> onSelectHeading)
    {
        _store = store;
        _onNewNote = onNewNote;
        _onTodayScratchpad = onTodayScratchpad;
        _onOpenFile = onOpenFile;
        _onSelectNote = onSelectNote;
        _onDeleteNote = onDeleteNote;
        _onSelectHeading = onSelectHeading;

        var root = new Grid
        {
            Padding = new Thickness(10, 10, 10, 10),
            RowSpacing = 8
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action buttons
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search filter
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Notes header
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.35, GridUnitType.Star) }); // Notes list
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Divider
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Outline header
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Outline list

        // Row 0: Action buttons
        var actionsStack = new StackPanel { Spacing = 6 };
        var topActionRow = new Grid { ColumnSpacing = 6 };
        topActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var btnNew = MarkdownTheme.MakeIconTextButton("\uE710", "New Note", accent: true, tooltip: "Create a new persisted scratchpad note");
        btnNew.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnNew.Click += (_, _) => _onNewNote();
        Grid.SetColumn(btnNew, 0);

        var btnToday = MarkdownTheme.MakeIconTextButton("\uE787", "Today", tooltip: "Open or create Today's Scratchpad (yyyy-MM-dd)");
        btnToday.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnToday.Click += (_, _) => _onTodayScratchpad();
        Grid.SetColumn(btnToday, 1);

        topActionRow.Children.Add(btnNew);
        topActionRow.Children.Add(btnToday);

        var btnOpenFile = MarkdownTheme.MakeIconTextButton("\uE8E5", "Open .md File…", tooltip: "Open an existing local Markdown file from disk");
        btnOpenFile.HorizontalAlignment = HorizontalAlignment.Stretch;
        btnOpenFile.HorizontalContentAlignment = HorizontalAlignment.Left;
        btnOpenFile.Click += (_, _) => _onOpenFile();

        actionsStack.Children.Add(topActionRow);
        actionsStack.Children.Add(btnOpenFile);
        Grid.SetRow(actionsStack, 0);
        root.Children.Add(actionsStack);

        // Row 1: Search box
        _searchBox = new TextBox
        {
            PlaceholderText = "Search notes, tags, or text…",
            FontSize = 12
        };
        _searchBox.TextChanged += (_, _) => RefreshNotesList();
        Grid.SetRow(_searchBox, 1);
        root.Children.Add(_searchBox);

        // Row 2: Notes header
        var notesHeader = new Grid();
        notesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        notesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        notesHeader.Children.Add(MarkdownTheme.MakeSectionLabel("Persisted Notes", this));
        _notesCountBadge = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_notesCountBadge, 1);
        notesHeader.Children.Add(_notesCountBadge);
        Grid.SetRow(notesHeader, 2);
        root.Children.Add(notesHeader);

        // Row 3: Scrollable Notes List
        _notesListPanel = new StackPanel { Spacing = 6 };
        _notesEmptyText = new TextBlock
        {
            Text = "No matching notes.",
            FontSize = 12,
            Margin = new Thickness(4, 10, 4, 10),
            Visibility = Visibility.Collapsed
        };

        var notesHost = new StackPanel { Spacing = 2 };
        notesHost.Children.Add(_notesListPanel);
        notesHost.Children.Add(_notesEmptyText);

        var notesScroll = new ScrollViewer
        {
            Content = notesHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(notesScroll, 3);
        root.Children.Add(notesScroll);

        // Row 4: Divider
        _sectionDivider = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 2, 0, 2)
        };
        Grid.SetRow(_sectionDivider, 4);
        root.Children.Add(_sectionDivider);

        // Row 5: Document Outline header
        var outlineHeader = new Grid();
        outlineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outlineHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outlineHeader.Children.Add(MarkdownTheme.MakeSectionLabel("Document Outline (TOC)", this));
        _outlineCountBadge = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_outlineCountBadge, 1);
        outlineHeader.Children.Add(_outlineCountBadge);
        Grid.SetRow(outlineHeader, 5);
        root.Children.Add(outlineHeader);

        // Row 6: Scrollable Outline
        _outlinePanel = new StackPanel { Spacing = 2 };
        _outlineEmptyText = new TextBlock
        {
            Text = "Open a Markdown document with headings (# / ## / ###) to view its live outline.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 8),
            Visibility = Visibility.Visible
        };

        var outlineHost = new StackPanel { Spacing = 2 };
        outlineHost.Children.Add(_outlinePanel);
        outlineHost.Children.Add(_outlineEmptyText);

        var outlineScroll = new ScrollViewer
        {
            Content = outlineHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(outlineScroll, 6);
        root.Children.Add(outlineScroll);

        Content = root;

        ApplyTheme();
        RefreshNotesList();
        RebuildOutline();

        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshNotesList();
            RebuildOutline();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RefreshNotesList();
            RebuildOutline();
        };
    }

    public void SetActiveNote(string? noteId)
    {
        _activeNoteId = noteId;
        RefreshNotesList();
    }

    public void UpdateOutline(IReadOnlyList<MarkdownHeading> headings)
    {
        _activeHeadings = headings ?? Array.Empty<MarkdownHeading>();
        RebuildOutline();
    }

    public void RefreshNotesList()
    {
        IReadOnlyList<ScratchpadNoteMetadata> notes = _store.Search(_searchBox.Text);
        _notesCountBadge.Text = notes.Count.ToString(CultureInfo.InvariantCulture);

        _notesListPanel.Children.Clear();
        _notesEmptyText.Visibility = notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (ScratchpadNoteMetadata note in notes)
        {
            _notesListPanel.Children.Add(BuildNoteCard(note));
        }
    }

    private UIElement BuildNoteCard(ScratchpadNoteMetadata note)
    {
        bool isActive = !string.IsNullOrEmpty(_activeNoteId) &&
                        string.Equals(_activeNoteId, note.Id, StringComparison.OrdinalIgnoreCase);

        string capturedId = note.Id;

        // Left clickable body: title + updated timestamp + tags (never nest Buttons inside Buttons in WinUI 3)
        var bodyStack = new StackPanel
        {
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (note.IsPinned)
        {
            titleRow.Children.Add(MarkdownTheme.MakeIcon("\uE718", 11, MarkdownTheme.AccentText(this)));
        }
        else if (note.IsDailyScratchpad)
        {
            titleRow.Children.Add(MarkdownTheme.MakeIcon("\uE787", 11, MarkdownTheme.AccentText(this)));
        }

        titleRow.Children.Add(new TextBlock
        {
            Text = note.Title,
            FontSize = 12.5,
            FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = MarkdownTheme.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });
        bodyStack.Children.Add(titleRow);

        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        metaRow.Children.Add(new TextBlock
        {
            Text = FormatUpdatedDate(note.UpdatedUtc),
            FontSize = 11,
            Foreground = MarkdownTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });

        foreach (string tag in note.Tags.Take(2))
        {
            metaRow.Children.Add(MarkdownTheme.MakeTagPill(tag, this));
        }
        bodyStack.Children.Add(metaRow);

        var openButton = new Button
        {
            Content = bodyStack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9, 7, 4, 7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5)
        };
        openButton.Click += (_, _) => _onSelectNote(capturedId);

        var deleteBtn = new Button
        {
            Content = MarkdownTheme.MakeIcon("\uE74D", 11, MarkdownTheme.MutedText(this)),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 4, 4, 4),
            MinWidth = 26,
            MinHeight = 26,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(deleteBtn, $"Delete '{note.Title}'");
        deleteBtn.Click += (_, _) => _onDeleteNote(capturedId);

        var cardGrid = new Grid();
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(openButton, 0);
        Grid.SetColumn(deleteBtn, 1);
        cardGrid.Children.Add(openButton);
        cardGrid.Children.Add(deleteBtn);

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = isActive ? MarkdownTheme.ActiveItemBackground(this) : MarkdownTheme.CardBackground(this),
            BorderBrush = isActive ? MarkdownTheme.ActiveItemBorder(this) : MarkdownTheme.CardBorder(this),
            BorderThickness = new Thickness(isActive ? 1.5 : 1),
            Child = cardGrid
        };
    }

    private void RebuildOutline()
    {
        _outlinePanel.Children.Clear();

        // Display H1-H3 prominently (plus H4-H6 if present, capped nicely)
        List<MarkdownHeading> visible = _activeHeadings.Where(h => h.Level <= 3).ToList();
        if (visible.Count == 0 && _activeHeadings.Count > 0)
        {
            visible = _activeHeadings.ToList();
        }

        _outlineCountBadge.Text = visible.Count.ToString(CultureInfo.InvariantCulture);
        _outlineEmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (MarkdownHeading heading in visible)
        {
            double indent = Math.Max(0, (heading.Level - 1) * 12);

            var row = new Grid
            {
                ColumnSpacing = 6,
                Margin = new Thickness(indent, 0, 0, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var levelPill = new TextBlock
            {
                Text = $"H{heading.Level}",
                FontFamily = MarkdownTheme.MonospaceFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = heading.Level == 1
                    ? MarkdownTheme.AccentText(this)
                    : MarkdownTheme.MutedText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(levelPill, 0);
            row.Children.Add(levelPill);

            var titleTb = new TextBlock
            {
                Text = heading.Text,
                FontSize = heading.Level == 1 ? 12.5 : 12,
                FontWeight = heading.Level == 1 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = MarkdownTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 1);
            row.Children.Add(titleTb);

            var lineTb = new TextBlock
            {
                Text = $"L{heading.LineNumber}",
                FontFamily = MarkdownTheme.MonospaceFont,
                FontSize = 10,
                Foreground = MarkdownTheme.MutedText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lineTb, 2);
            row.Children.Add(lineTb);

            var itemBtn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(itemBtn, $"Jump to '{heading.Text}' (line {heading.LineNumber})");

            MarkdownHeading capturedHeading = heading;
            itemBtn.Click += (_, _) => _onSelectHeading(capturedHeading);

            _outlinePanel.Children.Add(itemBtn);
        }
    }

    private void ApplyTheme()
    {
        _notesCountBadge.Foreground = MarkdownTheme.SecondaryText(this);
        _notesEmptyText.Foreground = MarkdownTheme.MutedText(this);
        _outlineCountBadge.Foreground = MarkdownTheme.SecondaryText(this);
        _outlineEmptyText.Foreground = MarkdownTheme.MutedText(this);
        _sectionDivider.Background = MarkdownTheme.DividerBrush(this);
    }

    private static string FormatUpdatedDate(DateTimeOffset updatedUtc)
    {
        DateTime local = updatedUtc.ToLocalTime().DateTime;
        DateTime today = DateTime.Today;
        if (local.Date == today)
        {
            return $"Today {local:HH:mm}";
        }
        if (local.Date == today.AddDays(-1))
        {
            return $"Yesterday {local:HH:mm}";
        }
        return local.Year == today.Year
            ? local.ToString("MMM dd", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

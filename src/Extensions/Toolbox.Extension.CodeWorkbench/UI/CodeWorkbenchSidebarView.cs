using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.CodeWorkbench.Core;

namespace Toolbox.Extension.CodeWorkbench.UI;

internal enum CodeWorkbenchMode
{
    Editor = 0,
    Diagnostics = 1,
    PatchReview = 2,
    TestExplorer = 3,
    LibraryExplorer = 4
}

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Code Workbench:
/// Mode Launchers, Recoverable Drafts (+ New Draft, Open File, Delete Draft with dirty badge),
/// and Quick Starter Scripts (PowerShell, Python, Node.js, JSON, C#).
/// </summary>
internal sealed class CodeWorkbenchSidebarView : UserControl
{
    private readonly Action<CodeWorkbenchMode> _onSwitchMode;
    private readonly Action _onNewDraft;
    private readonly Action _onOpenFile;
    private readonly Action<CodeDraft> _onSelectDraft;
    private readonly Action<string> _onDeleteDraft;
    private readonly Action<CodeStarterTemplate> _onOpenStarter;
    private readonly Func<IReadOnlyList<CodeDraft>> _getDrafts;
    private readonly Func<string?> _getActiveDraftId;

    private readonly TextBlock _subtitleText;
    private readonly StackPanel _draftsPanel;
    private readonly StackPanel _startersPanel;
    private readonly List<TextBlock> _sectionHeaders = new();

    public CodeWorkbenchSidebarView(
        Action<CodeWorkbenchMode> onSwitchMode,
        Action onNewDraft,
        Action onOpenFile,
        Action<CodeDraft> onSelectDraft,
        Action<string> onDeleteDraft,
        Action<CodeStarterTemplate> onOpenStarter,
        Func<IReadOnlyList<CodeDraft>> getDrafts,
        Func<string?> getActiveDraftId)
    {
        _onSwitchMode = onSwitchMode;
        _onNewDraft = onNewDraft;
        _onOpenFile = onOpenFile;
        _onSelectDraft = onSelectDraft;
        _onDeleteDraft = onDeleteDraft;
        _onOpenStarter = onOpenStarter;
        _getDrafts = getDrafts;
        _getActiveDraftId = getActiveDraftId;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Editor & Runner · Diagnostics · Patch Review · Tests · Libraries",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Mode Launchers
        var modeSection = new StackPanel { Spacing = 5 };
        TextBlock modesLabel = CodeWorkbenchTheme.MakeSectionLabel("Workbench Modes", this);
        _sectionHeaders.Add(modesLabel);
        modeSection.Children.Add(modesLabel);

        modeSection.Children.Add(MakeModeButton("\uE945", "Code Editor & Runner", accent: true, "Multi-tab code editor with autocomplete, runner, and draft recovery", () => _onSwitchMode(CodeWorkbenchMode.Editor)));
        modeSection.Children.Add(MakeModeButton("\uE7BA", "Static Diagnostics", accent: false, "Live structural, JSON/XML, delimiter, and Python compile checks", () => _onSwitchMode(CodeWorkbenchMode.Diagnostics)));
        modeSection.Children.Add(MakeModeButton("\uE8B8", "Patch Review & Undo", accent: false, "Guarded diff review, conflict detection, atomic apply, and undo", () => _onSwitchMode(CodeWorkbenchMode.PatchReview)));
        modeSection.Children.Add(MakeModeButton("\uE9D5", "Test Explorer", accent: false, "Static discovery & targeted execution for .NET xUnit and Python unittest", () => _onSwitchMode(CodeWorkbenchMode.TestExplorer)));
        modeSection.Children.Add(MakeModeButton("\uE8F1", "Library Explorer", accent: false, "Browse installed .NET NuGet, Python, and Node.js packages", () => _onSwitchMode(CodeWorkbenchMode.LibraryExplorer)));
        body.Children.Add(modeSection);

        // 2. Recoverable Drafts
        var draftsSection = new StackPanel { Spacing = 6 };
        var draftsHeaderRow = new Grid { ColumnSpacing = 6 };
        draftsHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        draftsHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        draftsHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock draftsLabel = CodeWorkbenchTheme.MakeSectionLabel("Recoverable Drafts", this);
        draftsLabel.VerticalAlignment = VerticalAlignment.Center;
        _sectionHeaders.Add(draftsLabel);
        Grid.SetColumn(draftsLabel, 0);
        draftsHeaderRow.Children.Add(draftsLabel);

        Button newDraftBtn = CodeWorkbenchTheme.MakeCompactIconButton("\uE710", "New Code Draft");
        newDraftBtn.Click += (_, _) => _onNewDraft();
        Grid.SetColumn(newDraftBtn, 1);
        draftsHeaderRow.Children.Add(newDraftBtn);

        Button openFileBtn = CodeWorkbenchTheme.MakeCompactIconButton("\uE8E5", "Open File in Code Workbench");
        openFileBtn.Click += (_, _) => _onOpenFile();
        Grid.SetColumn(openFileBtn, 2);
        draftsHeaderRow.Children.Add(openFileBtn);

        draftsSection.Children.Add(draftsHeaderRow);

        _draftsPanel = new StackPanel { Spacing = 5 };
        draftsSection.Children.Add(_draftsPanel);
        body.Children.Add(draftsSection);

        // 3. Quick Starter Scripts
        var startersSection = new StackPanel { Spacing = 6 };
        TextBlock startersLabel = CodeWorkbenchTheme.MakeSectionLabel("Quick Starter Scripts", this);
        _sectionHeaders.Add(startersLabel);
        startersSection.Children.Add(startersLabel);

        _startersPanel = new StackPanel { Spacing = 6 };
        startersSection.Children.Add(_startersPanel);
        body.Children.Add(startersSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshDrafts();
        };

        ApplyTheme();
        RefreshDrafts();
    }

    public void RefreshDrafts()
    {
        _draftsPanel.Children.Clear();
        IReadOnlyList<CodeDraft> drafts = _getDrafts();
        string? activeId = _getActiveDraftId();

        if (drafts.Count == 0)
        {
            _draftsPanel.Children.Add(new TextBlock
            {
                Text = "No saved drafts yet. Click + to create one.",
                FontSize = 11.5,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (CodeDraft draft in drafts)
        {
            bool isActive = string.Equals(draft.Id, activeId, StringComparison.Ordinal);
            Brush langBrush = CodeWorkbenchTheme.LanguageAccent(this, draft.Language);

            var row = new Grid { ColumnSpacing = 6, RowSpacing = 3 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            titleStack.Children.Add(CodeWorkbenchTheme.MakePillBadge(draft.Language.GetDisplayName(), this, langBrush));
            titleStack.Children.Add(new TextBlock
            {
                Text = draft.Title,
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 145
            });

            if (draft.IsDirty)
            {
                titleStack.Children.Add(CodeWorkbenchTheme.MakePillBadge(
                    "Modified",
                    this,
                    CodeWorkbenchTheme.WarningForeground(this),
                    CodeWorkbenchTheme.WarningBackground(this)));
            }

            Grid.SetColumn(titleStack, 0);
            Grid.SetRow(titleStack, 0);
            row.Children.Add(titleStack);

            Button deleteBtn = CodeWorkbenchTheme.MakeCompactIconButton("\uE74D", $"Delete draft '{draft.Title}'");
            string capturedId = draft.Id;
            deleteBtn.Click += (_, _) => _onDeleteDraft(capturedId);
            Grid.SetColumn(deleteBtn, 1);
            Grid.SetRow(deleteBtn, 0);
            row.Children.Add(deleteBtn);

            string subtitle = string.IsNullOrWhiteSpace(draft.FilePath)
                ? $"Draft · {draft.UpdatedUtc.ToLocalTime():MMM d, HH:mm}"
                : draft.FilePath;

            var subTb = new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(subTb, 0);
            Grid.SetColumnSpan(subTb, 2);
            Grid.SetRow(subTb, 1);
            row.Children.Add(subTb);

            var card = new Border
            {
                Background = isActive ? CodeWorkbenchTheme.SubtleSurface(this) : CodeWorkbenchTheme.CardBackground(this),
                BorderBrush = isActive ? CodeWorkbenchTheme.AccentBrush(this) : CodeWorkbenchTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Child = row
            };

            CodeDraft capturedDraft = draft;
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, deleteBtn))
                {
                    return;
                }
                _onSelectDraft(capturedDraft);
            };

            _draftsPanel.Children.Add(card);
        }
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = CodeWorkbenchTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = CodeWorkbenchTheme.SecondaryText(this);
        }

        RebuildStarters();
        RefreshDrafts();
    }

    private void RebuildStarters()
    {
        _startersPanel.Children.Clear();
        foreach (CodeStarterTemplate starter in CodeStarterTemplates.All)
        {
            Brush langBrush = CodeWorkbenchTheme.LanguageAccent(this, starter.Language);
            var grid = new Grid { RowSpacing = 3 };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            top.Children.Add(CodeWorkbenchTheme.MakePillBadge(starter.Language.GetDisplayName(), this, langBrush));
            top.Children.Add(new TextBlock
            {
                Text = starter.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetRow(top, 0);
            grid.Children.Add(top);

            var desc = new TextBlock
            {
                Text = starter.Description,
                FontSize = 11,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(desc, 1);
            grid.Children.Add(desc);

            var card = new Border
            {
                Background = CodeWorkbenchTheme.CardBackground(this),
                BorderBrush = CodeWorkbenchTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Child = grid
            };

            card.PointerEntered += (_, _) =>
            {
                card.Background = CodeWorkbenchTheme.SubtleSurface(this);
                card.BorderBrush = langBrush;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = CodeWorkbenchTheme.CardBackground(this);
                card.BorderBrush = CodeWorkbenchTheme.CardBorder(this);
            };

            CodeStarterTemplate captured = starter;
            card.Tapped += (_, _) => _onOpenStarter(captured);

            _startersPanel.Children.Add(card);
        }
    }

    private static Button MakeModeButton(string glyph, string text, bool accent, string tooltip, Action onClick)
    {
        Button btn = CodeWorkbenchTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}

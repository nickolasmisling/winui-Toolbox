using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.PowerRename.Core;

namespace Toolbox.Extension.PowerRename.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for PowerRename:
/// Workspace launcher, Folder picker, Undo Last Batch, Quick Presets, and Recent Folders.
/// </summary>
internal sealed class PowerRenameSidebarView : UserControl
{
    private readonly Action _onOpenWorkspace;
    private readonly Action _onBrowseFolder;
    private readonly Action _onUndoLastBatch;
    private readonly Action<RenamePreset> _onPresetSelected;
    private readonly Action<string> _onRecentFolderSelected;
    private readonly Func<IReadOnlyList<string>> _getRecentFolders;
    private readonly Func<int> _getUndoCount;

    private readonly TextBlock _subtitleText;
    private readonly Button _undoBtn;
    private readonly TextBlock _undoLabel;
    private readonly StackPanel _presetsPanel;
    private readonly StackPanel _recentPanel;

    public PowerRenameSidebarView(
        Action onOpenWorkspace,
        Action onBrowseFolder,
        Action onUndoLastBatch,
        Action<RenamePreset> onPresetSelected,
        Action<string> onRecentFolderSelected,
        Func<IReadOnlyList<string>> getRecentFolders,
        Func<int> getUndoCount)
    {
        _onOpenWorkspace = onOpenWorkspace;
        _onBrowseFolder = onBrowseFolder;
        _onUndoLastBatch = onUndoLastBatch;
        _onPresetSelected = onPresetSelected;
        _onRecentFolderSelected = onRecentFolderSelected;
        _getRecentFolders = getRecentFolders;
        _getUndoCount = getUndoCount;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Batch rename files & folders with regex, ${counter}, case transforms, and safe Undo.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Actions
        var actionsSection = new StackPanel { Spacing = 6 };
        actionsSection.Children.Add(PowerRenameTheme.MakeSectionLabel("Actions", this));

        Button openBtn = MakeFullWidthAction("\uE8AC", "Open PowerRename Tab", accent: true, "Open a PowerRename batch workspace");
        openBtn.Click += (_, _) => _onOpenWorkspace();
        actionsSection.Children.Add(openBtn);

        Button browseBtn = MakeFullWidthAction("\uE8B7", "Choose Folder…", accent: false, "Pick a folder to batch rename");
        browseBtn.Click += (_, _) => _onBrowseFolder();
        actionsSection.Children.Add(browseBtn);

        var undoContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        undoContent.Children.Add(PowerRenameTheme.MakeIcon("\uE7A7", 13));
        _undoLabel = new TextBlock { Text = "Undo Last Batch", VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        undoContent.Children.Add(_undoLabel);
        _undoBtn = new Button
        {
            Content = undoContent,
            Padding = new Thickness(10, 5, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        ToolTipService.SetToolTip(_undoBtn, "Restore original filenames from the last applied rename batch");
        _undoBtn.Click += (_, _) => _onUndoLastBatch();
        actionsSection.Children.Add(_undoBtn);

        body.Children.Add(actionsSection);

        // 2. Quick Presets
        var presetsSection = new StackPanel { Spacing = 6 };
        presetsSection.Children.Add(PowerRenameTheme.MakeSectionLabel("Quick Presets", this));
        _presetsPanel = new StackPanel { Spacing = 6 };
        presetsSection.Children.Add(_presetsPanel);
        body.Children.Add(presetsSection);

        // 3. Recent Folders
        var recentSection = new StackPanel { Spacing = 6 };
        recentSection.Children.Add(PowerRenameTheme.MakeSectionLabel("Recent Folders", this));
        _recentPanel = new StackPanel { Spacing = 4 };
        recentSection.Children.Add(_recentPanel);
        body.Children.Add(recentSection);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        Content = root;

        Loaded += (_, _) => RefreshAll();
        ActualThemeChanged += (_, _) => RefreshAll();

        // Explicit initial render
        RefreshAll();
    }

    public void RefreshAll()
    {
        _subtitleText.Foreground = PowerRenameTheme.SecondaryText(this);
        int undoCount = _getUndoCount();
        _undoBtn.IsEnabled = undoCount > 0;
        _undoLabel.Text = undoCount > 0 ? $"Undo Last Batch ({undoCount})" : "Undo Last Batch";

        RebuildPresets();
        RebuildRecentFolders();
    }

    private void RebuildPresets()
    {
        _presetsPanel.Children.Clear();
        Brush accentBrush = PowerRenameTheme.InfoForeground(this);
        Brush accentBg = PowerRenameTheme.InfoBackground(this);

        foreach (RenamePreset preset in RenamePresets.All)
        {
            var stack = new StackPanel { Spacing = 4 };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(PowerRenameTheme.MakePillBadge(preset.Badge, this, accentBrush, accentBg));
            header.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PowerRenameTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(header);

            stack.Children.Add(new TextBlock
            {
                Text = preset.Description,
                FontSize = 11.5,
                Foreground = PowerRenameTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });

            var card = new Border
            {
                Background = PowerRenameTheme.CardBackground(this),
                BorderBrush = PowerRenameTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Child = stack
            };

            RenamePreset captured = preset;
            card.PointerEntered += (_, _) =>
            {
                card.Background = PowerRenameTheme.SubtleSurface(this);
                card.BorderBrush = accentBrush;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = PowerRenameTheme.CardBackground(this);
                card.BorderBrush = PowerRenameTheme.CardBorder(this);
            };
            card.Tapped += (_, _) => _onPresetSelected(captured);

            _presetsPanel.Children.Add(card);
        }
    }

    private void RebuildRecentFolders()
    {
        _recentPanel.Children.Clear();
        IReadOnlyList<string> recent = _getRecentFolders();
        if (recent.Count == 0)
        {
            _recentPanel.Children.Add(new TextBlock
            {
                Text = "No recent folders yet.",
                FontSize = 11.5,
                Foreground = PowerRenameTheme.SecondaryText(this),
                Margin = new Thickness(2, 2, 0, 0)
            });
            return;
        }

        foreach (string folder in recent)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(PowerRenameTheme.MakeIcon("\uE8B7", 12, PowerRenameTheme.SecondaryText(this)));
            row.Children.Add(new TextBlock
            {
                Text = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : folder,
                FontSize = 12,
                Foreground = PowerRenameTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, folder);
            string captured = folder;
            btn.Click += (_, _) => _onRecentFolderSelected(captured);
            _recentPanel.Children.Add(btn);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = PowerRenameTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }
}

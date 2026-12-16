using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.DataStudio.Core;

namespace Toolbox.Extension.DataStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Data Studio:
/// Actions (New Converter Tab, JSONPath Explorer, Table &amp; SQL Export, Open Data File...),
/// Quick Format Conversion Presets (JSON → YAML, YAML → JSON, JSON → XML, CSV → JSON, TOML → JSON),
/// and clickable Starter Datasets cards with split-pane launch buttons.
/// </summary>
internal sealed class DataStudioSidebarView : UserControl
{
    private readonly Action _onNewConverter;
    private readonly Action _onOpenJsonPath;
    private readonly Action _onOpenTable;
    private readonly Action _onOpenFile;
    private readonly Action<QuickConversionPreset> _onQuickConversion;
    private readonly Action<DataStudioPreset, bool> _onPresetSelected;

    private readonly TextBlock _subtitleText;
    private readonly StackPanel _quickPresetsPanel;
    private readonly StackPanel _datasetsPanel;
    private readonly List<TextBlock> _sectionHeaders = new();

    public DataStudioSidebarView(
        Action onNewConverter,
        Action onOpenJsonPath,
        Action onOpenTable,
        Action onOpenFile,
        Action<QuickConversionPreset> onQuickConversion,
        Action<DataStudioPreset, bool> onPresetSelected)
    {
        _onNewConverter = onNewConverter;
        _onOpenJsonPath = onOpenJsonPath;
        _onOpenTable = onOpenTable;
        _onOpenFile = onOpenFile;
        _onQuickConversion = onQuickConversion;
        _onPresetSelected = onPresetSelected;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Convert JSON, YAML, XML, TOML & CSV · Query JSONPath · Export SQL",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Primary Actions
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsLabel = DataStudioTheme.MakeSectionLabel("Actions", this);
        _sectionHeaders.Add(actionsLabel);
        actionsSection.Children.Add(actionsLabel);

        Button btnNewConverter = MakeFullWidthAction("\uE8AB", "New Converter Tab", accent: true, "Open a fresh Format Converter workspace");
        btnNewConverter.Click += (_, _) => _onNewConverter();
        actionsSection.Children.Add(btnNewConverter);

        Button btnJsonPath = MakeFullWidthAction("\uE721", "JSONPath Explorer", accent: false, "Open Interactive JSON Tree & JSONPath Query Engine");
        btnJsonPath.Click += (_, _) => _onOpenJsonPath();
        actionsSection.Children.Add(btnJsonPath);

        Button btnTable = MakeFullWidthAction("\uE8EC", "Table & SQL Export", accent: false, "Inspect columns & export SQL INSERT, Markdown, CSV or JSON");
        btnTable.Click += (_, _) => _onOpenTable();
        actionsSection.Children.Add(btnTable);

        Button btnOpenFile = MakeFullWidthAction("\uE8E5", "Open Data File…", accent: false, "Open a .json, .yaml, .yml, .xml, .toml, or .csv file");
        btnOpenFile.Click += (_, _) => _onOpenFile();
        actionsSection.Children.Add(btnOpenFile);

        body.Children.Add(actionsSection);

        // 2. Quick Format Conversion Presets
        var quickSection = new StackPanel { Spacing = 6 };
        TextBlock quickLabel = DataStudioTheme.MakeSectionLabel("Quick Conversions", this);
        _sectionHeaders.Add(quickLabel);
        quickSection.Children.Add(quickLabel);

        _quickPresetsPanel = new StackPanel { Spacing = 5 };
        quickSection.Children.Add(_quickPresetsPanel);
        body.Children.Add(quickSection);

        // 3. Starter Datasets
        var datasetsSection = new StackPanel { Spacing = 6 };
        TextBlock datasetsLabel = DataStudioTheme.MakeSectionLabel("Starter Datasets", this);
        _sectionHeaders.Add(datasetsLabel);
        datasetsSection.Children.Add(datasetsLabel);

        _datasetsPanel = new StackPanel { Spacing = 7 };
        datasetsSection.Children.Add(_datasetsPanel);
        body.Children.Add(datasetsSection);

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
        Loaded += (_, _) => ApplyTheme();

        ApplyTheme();
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = DataStudioTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = DataStudioTheme.SecondaryText(this);
        }

        RebuildQuickPresets();
        RebuildDatasetCards();
    }

    private void RebuildQuickPresets()
    {
        _quickPresetsPanel.Children.Clear();
        foreach (QuickConversionPreset preset in DataStudioPresets.QuickConversions)
        {
            Brush srcAccent = DataStudioTheme.FormatAccent(this, preset.SourceFormat);
            Brush tgtAccent = DataStudioTheme.FormatAccent(this, preset.TargetFormat);

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border srcPill = DataStudioTheme.MakePillBadge(preset.SourceFormat.GetDisplayName(), this, srcAccent);
            var arrow = new TextBlock
            {
                Text = "→",
                FontSize = 12,
                Foreground = DataStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Border tgtPill = DataStudioTheme.MakePillBadge(preset.TargetFormat.GetDisplayName(), this, tgtAccent);

            Grid.SetColumn(srcPill, 0);
            Grid.SetColumn(arrow, 1);
            Grid.SetColumn(tgtPill, 2);
            row.Children.Add(srcPill);
            row.Children.Add(arrow);
            row.Children.Add(tgtPill);

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, $"Open {preset.Label} converter with sample dataset");
            QuickConversionPreset captured = preset;
            btn.Click += (_, _) => _onQuickConversion(captured);
            _quickPresetsPanel.Children.Add(btn);
        }
    }

    private void RebuildDatasetCards()
    {
        _datasetsPanel.Children.Clear();

        foreach (DataStudioPreset preset in DataStudioPresets.All)
        {
            Brush fmtBrush = DataStudioTheme.FormatAccent(this, preset.SourceFormat);

            var grid = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleStack.Children.Add(DataStudioTheme.MakePillBadge(preset.SourceFormat.GetDisplayName(), this, fmtBrush));
            titleStack.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DataStudioTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(titleStack, 0);
            Grid.SetRow(titleStack, 0);
            grid.Children.Add(titleStack);

            Button splitBtn = DataStudioTheme.MakeCompactIconButton("\uE8A1", $"Open '{preset.Name}' in Split Pane");
            DataStudioPreset captured = preset;
            splitBtn.Click += (_, _) => _onPresetSelected(captured, true);
            Grid.SetColumn(splitBtn, 1);
            Grid.SetRow(splitBtn, 0);
            grid.Children.Add(splitBtn);

            var desc = new TextBlock
            {
                Text = preset.Description,
                FontSize = 11.5,
                Foreground = DataStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(desc, 0);
            Grid.SetColumnSpan(desc, 2);
            Grid.SetRow(desc, 1);
            grid.Children.Add(desc);

            var card = new Border
            {
                Background = DataStudioTheme.CardBackground(this),
                BorderBrush = DataStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Child = grid
            };

            card.PointerEntered += (_, _) =>
            {
                card.Background = DataStudioTheme.SubtleSurface(this);
                card.BorderBrush = fmtBrush;
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = DataStudioTheme.CardBackground(this);
                card.BorderBrush = DataStudioTheme.CardBorder(this);
            };
            card.Tapped += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, splitBtn))
                {
                    return;
                }
                _onPresetSelected(captured, false);
            };

            _datasetsPanel.Children.Add(card);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = DataStudioTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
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

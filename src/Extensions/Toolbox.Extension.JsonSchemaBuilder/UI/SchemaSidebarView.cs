using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.JsonSchemaBuilder.Core;

namespace Toolbox.Extension.JsonSchemaBuilder.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar View for the JSON Schema Builder activity bar item.
/// Provides draft selection, quick actions, Phase 2 tool shortcuts (Codegen, Mock Data, Schema Diff),
/// and clickable starter templates.
/// </summary>
internal sealed class SchemaSidebarView : Grid
{
    private readonly ComboBox _draftCombo;
    private readonly StackPanel _templateListPanel;
    private readonly List<Border> _themedCards = new();
    private readonly List<TextBlock> _secondaryLabels = new();
    private readonly List<TextBlock> _sectionHeaders = new();
    private readonly Action<SchemaDraft> _onDraftChanged;
    private readonly Action _onNewWorkspace;
    private readonly Action _onInferFromFile;
    private readonly Action _onImportSchemaFile;
    private readonly Action<WorkspaceMode> _onOpenToolMode;
    private readonly Action<SchemaTemplate> _onTemplateSelected;
    private bool _isUpdating;

    public SchemaSidebarView(
        SchemaDraft initialDraft,
        Action<SchemaDraft> onDraftChanged,
        Action onNewWorkspace,
        Action onInferFromFile,
        Action onImportSchemaFile,
        Action<WorkspaceMode> onOpenToolMode,
        Action<SchemaTemplate> onTemplateSelected)
    {
        _onDraftChanged = onDraftChanged;
        _onNewWorkspace = onNewWorkspace;
        _onInferFromFile = onInferFromFile;
        _onImportSchemaFile = onImportSchemaFile;
        _onOpenToolMode = onOpenToolMode;
        _onTemplateSelected = onTemplateSelected;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Compact subtitle strip (host sidebar already renders the uppercase activity title)
        var headerBorder = new Border
        {
            Padding = new Thickness(12, 4, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        _themedCards.Add(headerBorder);

        var subtitle = new TextBlock
        {
            Text = "Infer, design, codegen, mock & diff schemas",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _secondaryLabels.Add(subtitle);
        headerBorder.Child = subtitle;
        SetRow(headerBorder, 0);
        Children.Add(headerBorder);

        // Scrollable Body
        var bodyStack = new StackPanel
        {
            Padding = new Thickness(12, 12, 12, 16),
            Spacing = 14
        };

        // Draft selector section
        var draftSection = new StackPanel { Spacing = 6 };
        TextBlock draftLabel = WinUiThemeHelper.MakeSectionLabel("Default Schema Draft", this);
        _sectionHeaders.Add(draftLabel);
        draftSection.Children.Add(draftLabel);

        _draftCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft202012.GetDisplayName(), Tag = SchemaDraft.Draft202012 });
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft201909.GetDisplayName(), Tag = SchemaDraft.Draft201909 });
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft07.GetDisplayName(), Tag = SchemaDraft.Draft07 });
        SelectDraft(initialDraft);
        _draftCombo.SelectionChanged += OnDraftSelectionChanged;
        draftSection.Children.Add(_draftCombo);
        bodyStack.Children.Add(draftSection);

        // Actions section
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsLabel = WinUiThemeHelper.MakeSectionLabel("Actions", this);
        _sectionHeaders.Add(actionsLabel);
        actionsSection.Children.Add(actionsLabel);

        Button newWorkspaceBtn = MakeFullWidthActionButton("\uE710", "New Schema Workspace", accent: true);
        newWorkspaceBtn.Click += (_, _) => _onNewWorkspace();
        actionsSection.Children.Add(newWorkspaceBtn);

        Button inferFileBtn = MakeFullWidthActionButton("\uE8E5", "Infer from JSON File...", accent: false);
        inferFileBtn.Click += (_, _) => _onInferFromFile();
        actionsSection.Children.Add(inferFileBtn);

        Button importSchemaBtn = MakeFullWidthActionButton("\uE8B5", "Import Schema File...", accent: false);
        importSchemaBtn.Click += (_, _) => _onImportSchemaFile();
        actionsSection.Children.Add(importSchemaBtn);

        bodyStack.Children.Add(actionsSection);

        // Schema Studio Tools section
        var toolsSection = new StackPanel { Spacing = 6 };
        TextBlock toolsLabel = WinUiThemeHelper.MakeSectionLabel("Schema Tools", this);
        _sectionHeaders.Add(toolsLabel);
        toolsSection.Children.Add(toolsLabel);

        Button codegenBtn = MakeFullWidthActionButton("\uE943", "Codegen (C# / TS / Zod / Python)", accent: false);
        codegenBtn.Click += (_, _) => _onOpenToolMode(WorkspaceMode.Codegen);
        toolsSection.Children.Add(codegenBtn);

        Button mockDataBtn = MakeFullWidthActionButton("\uE8B1", "Mock JSON Data Generator", accent: false);
        mockDataBtn.Click += (_, _) => _onOpenToolMode(WorkspaceMode.MockData);
        toolsSection.Children.Add(mockDataBtn);

        Button diffBtn = MakeFullWidthActionButton("\uE8AB", "Schema Diff & Breaking Changes", accent: false);
        diffBtn.Click += (_, _) => _onOpenToolMode(WorkspaceMode.SchemaDiff);
        toolsSection.Children.Add(diffBtn);

        bodyStack.Children.Add(toolsSection);

        // Starter Templates section
        var templatesSection = new StackPanel { Spacing = 7 };
        TextBlock templatesLabel = WinUiThemeHelper.MakeSectionLabel("Starter Templates", this);
        _sectionHeaders.Add(templatesLabel);
        templatesSection.Children.Add(templatesLabel);

        _templateListPanel = new StackPanel { Spacing = 6 };
        BuildTemplateCards();
        templatesSection.Children.Add(_templateListPanel);
        bodyStack.Children.Add(templatesSection);

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyStack
        };
        SetRow(scroller, 1);
        Children.Add(scroller);

        ApplyThemeColors();
        ActualThemeChanged += (_, _) => ApplyThemeColors();
    }

    public void SelectDraft(SchemaDraft draft)
    {
        _isUpdating = true;
        try
        {
            for (int i = 0; i < _draftCombo.Items.Count; i++)
            {
                if (_draftCombo.Items[i] is ComboBoxItem item &&
                    item.Tag is SchemaDraft itemDraft &&
                    itemDraft == draft)
                {
                    _draftCombo.SelectedIndex = i;
                    return;
                }
            }
            _draftCombo.SelectedIndex = 0;
        }
        finally
        {
            _isUpdating = false;
        }
    }

    private void OnDraftSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating)
        {
            return;
        }

        if (_draftCombo.SelectedItem is ComboBoxItem item && item.Tag is SchemaDraft draft)
        {
            _onDraftChanged(draft);
        }
    }

    private void BuildTemplateCards()
    {
        _templateListPanel.Children.Clear();

        foreach (SchemaTemplate template in SchemaTemplates.All)
        {
            var cardContent = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = template.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            SetColumn(nameBlock, 0);
            topRow.Children.Add(nameBlock);

            Border badge = WinUiThemeHelper.MakePillBadge(template.Category, this);
            _themedCards.Add(badge);
            SetColumn(badge, 1);
            topRow.Children.Add(badge);

            cardContent.Children.Add(topRow);

            var descBlock = new TextBlock
            {
                Text = template.Description,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            _secondaryLabels.Add(descBlock);
            cardContent.Children.Add(descBlock);

            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8, 10, 8),
                Content = cardContent
            };

            SchemaTemplate captured = template;
            button.Click += (_, _) => _onTemplateSelected(captured);
            ToolTipService.SetToolTip(button, $"Open '{template.Name}' template in JSON Schema Builder");

            _templateListPanel.Children.Add(button);
        }
    }

    private static Button MakeFullWidthActionButton(string glyph, string label, bool accent)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(WinUiThemeHelper.MakeIcon(glyph, 13.5));
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var btn = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6.5, 10, 6.5)
        };

        if (accent && WinUiThemeHelper.TryGetStyle("AccentButtonStyle") is { } accentStyle)
        {
            btn.Style = accentStyle;
        }

        return btn;
    }

    private void ApplyThemeColors()
    {
        var secondary = WinUiThemeHelper.SecondaryText(this);
        var divider = WinUiThemeHelper.DividerBrush(this);
        var subtle = WinUiThemeHelper.SubtleSurface(this);
        var border = WinUiThemeHelper.CardBorder(this);

        foreach (TextBlock label in _secondaryLabels)
        {
            label.Foreground = secondary;
        }

        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = secondary;
        }

        for (int i = 0; i < _themedCards.Count; i++)
        {
            Border b = _themedCards[i];
            if (i == 0)
            {
                b.BorderBrush = divider;
            }
            else
            {
                b.Background = subtle;
                b.BorderBrush = border;
                if (b.Child is TextBlock badgeText)
                {
                    badgeText.Foreground = secondary;
                }
            }
        }
    }
}

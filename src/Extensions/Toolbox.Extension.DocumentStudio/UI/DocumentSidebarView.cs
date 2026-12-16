using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.DocumentStudio.Core;

namespace Toolbox.Extension.DocumentStudio.UI;

internal enum DocumentStudioMode
{
    Generate,
    Extract,
    Jobs
}

/// <summary>
/// Sidebar view for Document Studio: mode launchers, starter templates, and recent outputs.
/// </summary>
internal sealed class DocumentSidebarView : Grid
{
    private readonly StackPanel _recentListPanel;
    private readonly Func<IReadOnlyList<string>> _getRecentOutputs;
    private readonly Action<string> _onOpenRecentOutput;

    public DocumentSidebarView(
        Action<DocumentStudioMode> onOpenMode,
        Action<DocumentTemplate> onSelectTemplate,
        Func<IReadOnlyList<string>> getRecentOutputs,
        Action<string> onOpenRecentOutput)
    {
        _getRecentOutputs = getRecentOutputs;
        _onOpenRecentOutput = onOpenRecentOutput;

        Padding = new Thickness(10, 12, 10, 12);

        var root = new StackPanel { Spacing = 14 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(DocumentStudioTheme.MakeIcon("\uE8A5", 16, DocumentStudioTheme.AccentText(this)));
        header.Children.Add(new TextBlock
        {
            Text = "Document Studio",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // Mode launchers
        root.Children.Add(DocumentStudioTheme.MakeSectionLabel("Workspaces", this));
        var modesPanel = new StackPanel { Spacing = 4 };
        modesPanel.Children.Add(MakeNavButton("\uE70F", "Generate Document", "Create PDF, DOCX, or XLSX", () => onOpenMode(DocumentStudioMode.Generate)));
        modesPanel.Children.Add(MakeNavButton("\uE8E5", "Extract & OCR", "Read PDF, DOCX, XLSX, or images", () => onOpenMode(DocumentStudioMode.Extract)));
        modesPanel.Children.Add(MakeNavButton("\uE81C", "Jobs & History", "View async queue & past runs", () => onOpenMode(DocumentStudioMode.Jobs)));
        root.Children.Add(modesPanel);

        // Templates
        root.Children.Add(DocumentStudioTheme.MakeSectionLabel("Starter Templates", this));
        var templatePanel = new StackPanel { Spacing = 4 };
        foreach (DocumentTemplate template in DocumentTemplates.All)
        {
            DocumentTemplate captured = template;
            string badge = captured.DefaultKind.ToString().ToUpperInvariant();
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
                Content = BuildTemplateItemContent(captured.Name, badge, captured.Description)
            };
            ToolTipService.SetToolTip(btn, captured.Description);
            btn.Click += (_, _) => onSelectTemplate(captured);
            templatePanel.Children.Add(btn);
        }
        root.Children.Add(templatePanel);

        // Recent outputs
        var recentHeader = new Grid();
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        recentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var recentLbl = DocumentStudioTheme.MakeSectionLabel("Recent Outputs", this);
        recentLbl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(recentLbl, 0);
        recentHeader.Children.Add(recentLbl);

        var refreshBtn = new Button
        {
            Content = DocumentStudioTheme.MakeIcon("\uE72C", 11),
            Padding = new Thickness(5, 3, 5, 3)
        };
        ToolTipService.SetToolTip(refreshBtn, "Refresh recent outputs");
        refreshBtn.Click += (_, _) => RefreshRecentOutputs();
        Grid.SetColumn(refreshBtn, 1);
        recentHeader.Children.Add(refreshBtn);

        root.Children.Add(recentHeader);

        _recentListPanel = new StackPanel { Spacing = 4 };
        root.Children.Add(_recentListPanel);

        var scroll = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Children.Add(scroll);

        Loaded += (_, _) => RefreshRecentOutputs();
        RefreshRecentOutputs();
    }

    public void RefreshRecentOutputs()
    {
        _recentListPanel.Children.Clear();
        IReadOnlyList<string> recents = _getRecentOutputs();
        if (recents.Count == 0)
        {
            _recentListPanel.Children.Add(new TextBlock
            {
                Text = "No generated documents yet.",
                FontSize = 11.5,
                Foreground = DocumentStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (string path in recents)
        {
            string captured = path;
            string name = Path.GetFileName(captured);
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Content = new TextBlock
                {
                    Text = name,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            ToolTipService.SetToolTip(btn, captured);
            btn.Click += (_, _) => _onOpenRecentOutput(captured);
            _recentListPanel.Children.Add(btn);
        }
    }

    private Button MakeNavButton(string glyph, string title, string subtitle, Action onClick)
    {
        var textStack = new StackPanel { Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = DocumentStudioTheme.SecondaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(DocumentStudioTheme.MakeIcon(glyph, 14, DocumentStudioTheme.AccentText(this)));
        row.Children.Add(textStack);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 6, 8, 6)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private UIElement BuildTemplateItemContent(string name, string badge, string description)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleTb = new TextBlock
        {
            Text = name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleTb, 0);
        grid.Children.Add(titleTb);

        var pill = DocumentStudioTheme.MakePillBadge(badge, this);
        Grid.SetColumn(pill, 1);
        grid.Children.Add(pill);

        return grid;
    }
}

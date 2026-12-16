using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.PublishingStudio.Core;

namespace Toolbox.Extension.PublishingStudio.UI;

public sealed class PublishingSidebarView : UserControl
{
    private readonly ReportStore _reportStore;
    private readonly Func<IReadOnlyList<string>> _getRecentTranscripts;
    private readonly Action<PublishingMode> _onOpenMode;
    private readonly Action<ReportTemplateKind> _onNewTemplate;
    private readonly Action<string> _onOpenSavedReport;
    private readonly Action<string> _onOpenTranscriptPath;

    private readonly StackPanel _rootPanel;
    private readonly StackPanel _savedReportsPanel;
    private readonly StackPanel _recentTranscriptsPanel;

    public PublishingSidebarView(
        ReportStore reportStore,
        Func<IReadOnlyList<string>> getRecentTranscripts,
        Action<PublishingMode> onOpenMode,
        Action<ReportTemplateKind> onNewTemplate,
        Action<string> onOpenSavedReport,
        Action<string> onOpenTranscriptPath)
    {
        _reportStore = reportStore;
        _getRecentTranscripts = getRecentTranscripts;
        _onOpenMode = onOpenMode;
        _onNewTemplate = onNewTemplate;
        _onOpenSavedReport = onOpenSavedReport;
        _onOpenTranscriptPath = onOpenTranscriptPath;

        _savedReportsPanel = new StackPanel { Spacing = 4 };
        _recentTranscriptsPanel = new StackPanel { Spacing = 4 };

        _rootPanel = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(10, 8, 10, 14)
        };

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _rootPanel
        };

        BuildStaticAndDynamic();
        Loaded += (_, _) => RefreshLists();
        ActualThemeChanged += (_, _) => BuildStaticAndDynamic();
    }

    public void RefreshLists()
    {
        _savedReportsPanel.Children.Clear();
        IReadOnlyList<ReportSummary> reports = _reportStore.ListReports();
        if (reports.Count == 0)
        {
            _savedReportsPanel.Children.Add(new TextBlock
            {
                Text = "No saved reports yet.",
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.SecondaryText(this),
                Margin = new Thickness(4, 2, 0, 2)
            });
        }
        else
        {
            foreach (ReportSummary r in reports)
            {
                var btn = MakeSidebarItemButton("\uE8A5", r.Title, $"{r.SectionCount} sections · {r.UpdatedUtc:MM/dd HH:mm}");
                btn.Click += (_, _) => _onOpenSavedReport(r.FilePath);
                _savedReportsPanel.Children.Add(btn);
            }
        }

        _recentTranscriptsPanel.Children.Clear();
        IReadOnlyList<string> transcripts = _getRecentTranscripts();
        if (transcripts.Count == 0)
        {
            _recentTranscriptsPanel.Children.Add(new TextBlock
            {
                Text = "No recent transcripts.",
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.SecondaryText(this),
                Margin = new Thickness(4, 2, 0, 2)
            });
        }
        else
        {
            foreach (string path in transcripts)
            {
                var btn = MakeSidebarItemButton("\uE8BD", Path.GetFileName(path), path);
                btn.Click += (_, _) => _onOpenTranscriptPath(path);
                _recentTranscriptsPanel.Children.Add(btn);
            }
        }
    }

    private void BuildStaticAndDynamic()
    {
        _rootPanel.Children.Clear();

        _rootPanel.Children.Add(PublishingStudioTheme.MakeSectionHeader(this, "WORKSPACES"));
        _rootPanel.Children.Add(MakeLauncherButton("\uE8A5", "Report Composer", "Sections, footnotes, MD/HTML export", PublishingMode.ReportComposer));
        _rootPanel.Children.Add(MakeLauncherButton("\uE8BD", "Transcript Workspace", "SRT/VTT analytics & search", PublishingMode.TranscriptWorkspace));
        _rootPanel.Children.Add(MakeLauncherButton("\uE82D", "Design References", "Searchable design & docs library", PublishingMode.DesignReferences));

        _rootPanel.Children.Add(PublishingStudioTheme.MakeSectionHeader(this, "TEMPLATES"));
        _rootPanel.Children.Add(MakeTemplateButton("\uE8A5", "Design Doc", "Context, Goals, Design, Risks, Rollout", ReportTemplateKind.DesignDoc));
        _rootPanel.Children.Add(MakeTemplateButton("\uE943", "ADR", "Architecture Decision Record", ReportTemplateKind.Adr));
        _rootPanel.Children.Add(MakeTemplateButton("\uE7BA", "Incident Postmortem", "Impact, Timeline, Root Cause, Actions", ReportTemplateKind.IncidentPostmortem));

        var savedHeader = new Grid();
        savedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        savedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var savedLabel = PublishingStudioTheme.MakeSectionHeader(this, "SAVED REPORTS");
        var refreshBtn = PublishingStudioTheme.MakeIconButton("\uE72C", "Refresh saved reports", 24);
        refreshBtn.Click += (_, _) => RefreshLists();
        Grid.SetColumn(refreshBtn, 1);
        savedHeader.Children.Add(savedLabel);
        savedHeader.Children.Add(refreshBtn);
        _rootPanel.Children.Add(savedHeader);
        _rootPanel.Children.Add(_savedReportsPanel);

        _rootPanel.Children.Add(PublishingStudioTheme.MakeSectionHeader(this, "RECENT TRANSCRIPTS"));
        _rootPanel.Children.Add(_recentTranscriptsPanel);

        RefreshLists();
    }

    private Button MakeLauncherButton(string glyph, string title, string subtitle, PublishingMode mode)
    {
        Button btn = MakeSidebarItemButton(glyph, title, subtitle);
        btn.Click += (_, _) => _onOpenMode(mode);
        return btn;
    }

    private Button MakeTemplateButton(string glyph, string title, string subtitle, ReportTemplateKind kind)
    {
        Button btn = MakeSidebarItemButton(glyph, title, subtitle);
        btn.Click += (_, _) => _onNewTemplate(kind);
        return btn;
    }

    private Button MakeSidebarItemButton(string glyph, string title, string subtitle)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = PublishingStudioTheme.MakeIcon(glyph, 14, PublishingStudioTheme.AccentText(this));
        var textStack = new StackPanel { Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = PublishingStudioTheme.SecondaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        Grid.SetColumn(textStack, 1);
        grid.Children.Add(icon);
        grid.Children.Add(textStack);

        return new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 6, 8, 6),
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1)
        };
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.LogInspector.Core;

namespace Toolbox.Extension.LogInspector.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Log Inspector:
/// - Actions: Open Log File, Sample Microservices Log, Windows Event Log, + New Log Tab
/// - Live Severity Facets (Fatal, Error, Warn, Info, Debug, Trace) with clickable toggles and counts
/// - Live Services / Sources Facets with clickable chips and error badges
/// - Recent Log Files persisted via ISettingsStore
/// </summary>
internal sealed class LogSidebarView : UserControl
{
    private readonly Action _onOpenFile;
    private readonly Action _onLoadSample;
    private readonly Action<string> _onOpenWindowsEvents;
    private readonly Action _onNewTab;
    private readonly Action<LogSeverity> _onToggleSeverity;
    private readonly Action _onResetSeverities;
    private readonly Action<string?> _onSelectService;
    private readonly Action<string> _onOpenRecentFile;
    private readonly Action _onClearRecentFiles;

    private readonly TextBlock _subtitleText;
    private readonly List<TextBlock> _sectionHeaders = new();
    private readonly StackPanel _severityPanel;
    private readonly StackPanel _servicesPanel;
    private readonly StackPanel _recentFilesPanel;
    private readonly Button _resetSevBtn;
    private readonly Button _clearRecentBtn;

    private LogSummaryStats _currentStats = new();
    private HashSet<LogSeverity> _enabledSeverities = new(Enum.GetValues<LogSeverity>());
    private string? _activeServiceFilter;
    private IReadOnlyList<string> _recentFiles = Array.Empty<string>();

    public LogSidebarView(
        Action onOpenFile,
        Action onLoadSample,
        Action<string> onOpenWindowsEvents,
        Action onNewTab,
        Action<LogSeverity> onToggleSeverity,
        Action onResetSeverities,
        Action<string?> onSelectService,
        Action<string> onOpenRecentFile,
        Action onClearRecentFiles)
    {
        _onOpenFile = onOpenFile;
        _onLoadSample = onLoadSample;
        _onOpenWindowsEvents = onOpenWindowsEvents;
        _onNewTab = onNewTab;
        _onToggleSeverity = onToggleSeverity;
        _onResetSeverities = onResetSeverities;
        _onSelectService = onSelectService;
        _onOpenRecentFile = onOpenRecentFile;
        _onClearRecentFiles = onClearRecentFiles;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "JSONL · Plain-Text · Live Tail · Windows Event Log · Trace IDs",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Actions section
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsLabel = LogInspectorTheme.MakeSectionLabel("Actions", this);
        _sectionHeaders.Add(actionsLabel);
        actionsSection.Children.Add(actionsLabel);

        Button btnOpenFile = MakeFullWidthAction("\uE8E5", "Open Log File…", accent: true, "Open a .log, .jsonl, .ndjson, or .txt log file");
        btnOpenFile.Click += (_, _) => _onOpenFile();
        actionsSection.Children.Add(btnOpenFile);

        Button btnSample = MakeFullWidthAction("\uE9D9", "Sample Microservices Log", accent: false, "Load 120-entry multi-service log with error spikes & correlation traces");
        btnSample.Click += (_, _) => _onLoadSample();
        actionsSection.Children.Add(btnSample);

        Button btnWinEvents = MakeFullWidthAction("\uE7BA", "Windows Event Log", accent: false, "Inspect recent Windows Application & System Event Log entries");
        btnWinEvents.Click += (_, _) => _onOpenWindowsEvents("Application");
        actionsSection.Children.Add(btnWinEvents);

        Button btnNewTab = MakeFullWidthAction("\uE710", "+ New Log Tab", accent: false, "Open a new Log Inspector tab");
        btnNewTab.Click += (_, _) => _onNewTab();
        actionsSection.Children.Add(btnNewTab);

        body.Children.Add(actionsSection);

        // 2. Severity Facets
        var sevSection = new StackPanel { Spacing = 6 };
        var sevHeaderRow = new Grid();
        sevHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sevHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock sevLabel = LogInspectorTheme.MakeSectionLabel("Severity Facets", this);
        _sectionHeaders.Add(sevLabel);
        Grid.SetColumn(sevLabel, 0);
        sevHeaderRow.Children.Add(sevLabel);

        _resetSevBtn = new Button
        {
            Content = new TextBlock { Text = "All", FontSize = 11 },
            Padding = new Thickness(6, 1, 6, 1),
            MinHeight = 20,
            Visibility = Visibility.Collapsed
        };
        _resetSevBtn.Click += (_, _) => _onResetSeverities();
        Grid.SetColumn(_resetSevBtn, 1);
        sevHeaderRow.Children.Add(_resetSevBtn);
        sevSection.Children.Add(sevHeaderRow);

        _severityPanel = new StackPanel { Spacing = 4 };
        sevSection.Children.Add(_severityPanel);
        body.Children.Add(sevSection);

        // 3. Services / Sources Facets
        var svcSection = new StackPanel { Spacing = 6 };
        TextBlock svcLabel = LogInspectorTheme.MakeSectionLabel("Services / Sources", this);
        _sectionHeaders.Add(svcLabel);
        svcSection.Children.Add(svcLabel);

        _servicesPanel = new StackPanel { Spacing = 4 };
        svcSection.Children.Add(_servicesPanel);
        body.Children.Add(svcSection);

        // 4. Recent Log Files
        var recentSection = new StackPanel { Spacing = 6 };
        var recentHeaderRow = new Grid();
        recentHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        recentHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock recentLabel = LogInspectorTheme.MakeSectionLabel("Recent Log Files", this);
        _sectionHeaders.Add(recentLabel);
        Grid.SetColumn(recentLabel, 0);
        recentHeaderRow.Children.Add(recentLabel);

        _clearRecentBtn = new Button
        {
            Content = new TextBlock { Text = "Clear", FontSize = 11 },
            Padding = new Thickness(6, 1, 6, 1),
            MinHeight = 20,
            Visibility = Visibility.Collapsed
        };
        _clearRecentBtn.Click += (_, _) => _onClearRecentFiles();
        Grid.SetColumn(_clearRecentBtn, 1);
        recentHeaderRow.Children.Add(_clearRecentBtn);
        recentSection.Children.Add(recentHeaderRow);

        _recentFilesPanel = new StackPanel { Spacing = 4 };
        recentSection.Children.Add(_recentFilesPanel);
        body.Children.Add(recentSection);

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

    public void UpdateFacets(
        LogSummaryStats overallStats,
        IReadOnlySet<LogSeverity> enabledSeverities,
        string? activeServiceFilter)
    {
        _currentStats = overallStats ?? new LogSummaryStats();
        _enabledSeverities = new HashSet<LogSeverity>(enabledSeverities);
        _activeServiceFilter = activeServiceFilter;

        RebuildSeverityFacets();
        RebuildServiceFacets();
    }

    public void UpdateRecentFiles(IReadOnlyList<string> recentFiles)
    {
        _recentFiles = recentFiles ?? Array.Empty<string>();
        RebuildRecentFiles();
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = LogInspectorTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = LogInspectorTheme.SecondaryText(this);
        }

        RebuildSeverityFacets();
        RebuildServiceFacets();
        RebuildRecentFiles();
    }

    private void RebuildSeverityFacets()
    {
        _severityPanel.Children.Clear();
        bool anyFilteredOut = _enabledSeverities.Count < Enum.GetValues<LogSeverity>().Length;
        _resetSevBtn.Visibility = anyFilteredOut ? Visibility.Visible : Visibility.Collapsed;

        foreach (LogSeverity sev in LogSeverityExtensions.AllDescending)
        {
            int count = _currentStats.SeverityCounts.GetValueOrDefault(sev);
            bool enabled = _enabledSeverities.Contains(sev);

            Brush sevFg = LogInspectorTheme.SeverityForeground(this, sev);
            Brush sevBg = LogInspectorTheme.SeverityBackground(this, sev);

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = sevFg,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var nameText = new TextBlock
            {
                Text = sev.DisplayName(),
                FontSize = 12,
                FontWeight = enabled ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = enabled ? LogInspectorTheme.PrimaryText(this) : LogInspectorTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);

            Border countPill = LogInspectorTheme.MakePillBadge(
                count.ToString(),
                this,
                foreground: count > 0 ? sevFg : LogInspectorTheme.SecondaryText(this),
                background: count > 0 ? sevBg : LogInspectorTheme.SubtleSurface(this),
                monospace: true);
            Grid.SetColumn(countPill, 2);
            row.Children.Add(countPill);

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4, 8, 4),
                Opacity = enabled ? 1.0 : 0.48
            };
            ToolTipService.SetToolTip(btn, enabled
                ? $"Hide {sev.DisplayName()} entries ({count})"
                : $"Show {sev.DisplayName()} entries ({count})");

            LogSeverity captured = sev;
            btn.Click += (_, _) => _onToggleSeverity(captured);
            _severityPanel.Children.Add(btn);
        }
    }

    private void RebuildServiceFacets()
    {
        _servicesPanel.Children.Clear();

        if (_currentStats.TopServices.Count == 0)
        {
            _servicesPanel.Children.Add(new TextBlock
            {
                Text = "Open a log to see services & sources.",
                FontSize = 11.5,
                Foreground = LogInspectorTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        int shown = 0;
        foreach (ServiceFacetCount svc in _currentStats.TopServices)
        {
            if (shown++ >= 14)
            {
                break;
            }

            bool isSelected = !string.IsNullOrWhiteSpace(_activeServiceFilter) &&
                              string.Equals(_activeServiceFilter, svc.Service, StringComparison.OrdinalIgnoreCase);

            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = svc.Service,
                FontFamily = LogInspectorTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSelected ? LogInspectorTheme.AccentText(this) : LogInspectorTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 0);
            row.Children.Add(nameText);

            if (svc.ErrorCount > 0)
            {
                Border errBadge = LogInspectorTheme.MakePillBadge(
                    $"{svc.ErrorCount} err",
                    this,
                    LogInspectorTheme.SeverityForeground(this, LogSeverity.Error),
                    LogInspectorTheme.SeverityBackground(this, LogSeverity.Error),
                    monospace: true);
                Grid.SetColumn(errBadge, 1);
                row.Children.Add(errBadge);
            }

            Border totalBadge = LogInspectorTheme.MakePillBadge(svc.Count.ToString(), this, monospace: true);
            Grid.SetColumn(totalBadge, 2);
            row.Children.Add(totalBadge);

            var btn = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4, 8, 4),
                BorderBrush = isSelected ? LogInspectorTheme.AccentBrush(this) : LogInspectorTheme.CardBorder(this),
                BorderThickness = new Thickness(1)
            };

            string capturedSvc = svc.Service;
            bool capturedSelected = isSelected;
            ToolTipService.SetToolTip(btn, capturedSelected
                ? $"Clear filter on '{capturedSvc}'"
                : $"Filter logs to service '{capturedSvc}' ({svc.Count} entries, {svc.ErrorCount} errors)");

            btn.Click += (_, _) => _onSelectService(capturedSelected ? null : capturedSvc);
            _servicesPanel.Children.Add(btn);
        }
    }

    private void RebuildRecentFiles()
    {
        _recentFilesPanel.Children.Clear();
        _clearRecentBtn.Visibility = _recentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_recentFiles.Count == 0)
        {
            _recentFilesPanel.Children.Add(new TextBlock
            {
                Text = "No recent log files yet.",
                FontSize = 11.5,
                Foreground = LogInspectorTheme.SecondaryText(this)
            });
            return;
        }

        foreach (string path in _recentFiles)
        {
            string fileName = Path.GetFileName(path);
            string dirName = Path.GetDirectoryName(path) ?? string.Empty;

            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = LogInspectorTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(dirName))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = dirName,
                    FontSize = 10.5,
                    Foreground = LogInspectorTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var btn = new Button
            {
                Content = stack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5)
            };
            ToolTipService.SetToolTip(btn, path);
            string capturedPath = path;
            btn.Click += (_, _) => _onOpenRecentFile(capturedPath);
            _recentFilesPanel.Children.Add(btn);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = LogInspectorTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }
}

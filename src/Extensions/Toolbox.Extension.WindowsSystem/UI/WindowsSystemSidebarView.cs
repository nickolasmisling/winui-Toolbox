using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;

namespace Toolbox.Extension.WindowsSystem.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Windows System Suite:
/// 5 mode launchers, live OS/CPU/Disk quick summary card, and Registry quick-jump bookmarks.
/// </summary>
internal sealed class WindowsSystemSidebarView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly DeviceInventoryService _deviceService;
    private readonly Action<WindowsSystemMode> _onOpenMode;
    private readonly Action<RegistryHiveKind, string> _onOpenRegistryBookmark;

    private readonly TextBlock _subtitleText;
    private readonly StackPanel _summaryCardBody;
    private readonly StackPanel _bookmarksPanel;
    private SystemHardwareSummary? _cachedSummary;
    private bool _isLoadingSummary;

    public WindowsSystemSidebarView(
        IExtensionContext context,
        DeviceInventoryService deviceService,
        Action<WindowsSystemMode> onOpenMode,
        Action<RegistryHiveKind, string> onOpenRegistryBookmark)
    {
        _context = context;
        _deviceService = deviceService;
        _onOpenMode = onOpenMode;
        _onOpenRegistryBookmark = onOpenRegistryBookmark;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Registry · Devices · Installed Apps · Dev Tools · Env & PATH",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Mode Launchers
        var launchersSection = new StackPanel { Spacing = 5 };
        launchersSection.Children.Add(WindowsSystemTheme.MakeSectionLabel("System Modules", this));

        launchersSection.Children.Add(MakeLauncher("\uE8F1", "Registry Explorer", accent: true, "Browse hives, search keys, export .reg, guarded HKCU edit", () => _onOpenMode(WindowsSystemMode.Registry)));
        launchersSection.Children.Add(MakeLauncher("\uE950", "Device Manager", accent: false, "Hardware inventory, OS/CPU/BIOS summary & disk usage", () => _onOpenMode(WindowsSystemMode.Devices)));
        launchersSection.Children.Add(MakeLauncher("\uE71D", "Installed Software", accent: false, "Searchable catalog of Machine & User apps with CSV/JSON export", () => _onOpenMode(WindowsSystemMode.Software)));
        launchersSection.Children.Add(MakeLauncher("\uEC7A", "Dev Tools Discovery", accent: false, "Discover dotnet, git, python, node, docker & live versions", () => _onOpenMode(WindowsSystemMode.DevTools)));
        launchersSection.Children.Add(MakeLauncher("\uE756", "Environment & PATH", accent: false, "Inspect Process/User/Machine vars, PATH health & Studio profiles", () => _onOpenMode(WindowsSystemMode.Environment)));

        body.Children.Add(launchersSection);

        // 2. Quick OS / CPU / Disk Summary Card
        var summarySection = new StackPanel { Spacing = 6 };
        var summaryHeader = new Grid();
        summaryHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summaryHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock summaryLbl = WindowsSystemTheme.MakeSectionLabel("Machine Snapshot", this);
        summaryLbl.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(summaryLbl, 0);
        summaryHeader.Children.Add(summaryLbl);

        Button refreshBtn = WindowsSystemTheme.MakeCompactIconButton("\uE72C", "Refresh OS, CPU & Disk summary");
        refreshBtn.Click += (_, _) => _ = RefreshSummaryAsync();
        Grid.SetColumn(refreshBtn, 1);
        summaryHeader.Children.Add(refreshBtn);

        summarySection.Children.Add(summaryHeader);

        _summaryCardBody = new StackPanel { Spacing = 6 };
        summarySection.Children.Add(WindowsSystemTheme.MakeCard(this, _summaryCardBody, new Thickness(10, 8, 10, 8)));
        body.Children.Add(summarySection);

        // 3. Registry Quick-Jump Bookmarks
        var bookmarksSection = new StackPanel { Spacing = 6 };
        bookmarksSection.Children.Add(WindowsSystemTheme.MakeSectionLabel("Registry Bookmarks", this));
        _bookmarksPanel = new StackPanel { Spacing = 5 };
        bookmarksSection.Children.Add(_bookmarksPanel);
        body.Children.Add(bookmarksSection);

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
            if (_cachedSummary is null && !_isLoadingSummary)
            {
                _ = RefreshSummaryAsync();
            }
        };

        // Explicit initial render in constructor (never rely on Loaded alone)
        RenderBookmarks();
        RenderSummaryPlaceholder();
        ApplyTheme();
        _ = RefreshSummaryAsync();
    }

    private Button MakeLauncher(string glyph, string label, bool accent, string tooltip, Action onClick)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(WindowsSystemTheme.MakeIcon(glyph, 14));
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 10, 6)
        };
        if (accent && WindowsSystemTheme.TryGetStyle("AccentButtonStyle") is { } style)
        {
            btn.Style = style;
        }
        ToolTipService.SetToolTip(btn, tooltip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = WindowsSystemTheme.SecondaryText(this);
        RenderBookmarks();
        if (_cachedSummary is not null)
        {
            RenderSummary(_cachedSummary);
        }
        else
        {
            RenderSummaryPlaceholder();
        }
    }

    private void RenderSummaryPlaceholder()
    {
        _summaryCardBody.Children.Clear();
        _summaryCardBody.Children.Add(new TextBlock
        {
            Text = "Inspecting local Windows hardware…",
            FontSize = 11.5,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });
    }

    private async Task RefreshSummaryAsync()
    {
        if (_isLoadingSummary) return;
        _isLoadingSummary = true;

        try
        {
            SystemHardwareSummary summary = await Task.Run(() => _deviceService.GetHardwareSummary());
            _cachedSummary = summary;
            _context.Workbench.DispatchOnUIThread(() => RenderSummary(summary));
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("WindowsSystem", $"Sidebar summary failed: {ex.Message}");
        }
        finally
        {
            _isLoadingSummary = false;
        }
    }

    private void RenderSummary(SystemHardwareSummary s)
    {
        _summaryCardBody.Children.Clear();

        _summaryCardBody.Children.Add(new TextBlock
        {
            Text = s.MachineName,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        });

        string osLine = string.IsNullOrWhiteSpace(s.OsDisplayVersion)
            ? $"{s.OsProductName} (Build {s.OsBuild})"
            : $"{s.OsProductName} {s.OsDisplayVersion} (Build {s.OsBuild})";
        _summaryCardBody.Children.Add(new TextBlock
        {
            Text = osLine,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });

        _summaryCardBody.Children.Add(new TextBlock
        {
            Text = $"{s.CpuName}",
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });

        var metaStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        metaStrip.Children.Add(WindowsSystemTheme.MakePillBadge($"{s.LogicalProcessorCount} cores", this));
        metaStrip.Children.Add(WindowsSystemTheme.MakePillBadge($"{s.TotalMemoryDisplay} RAM", this));
        _summaryCardBody.Children.Add(metaStrip);

        DriveHardwareInfo? primaryDrive = s.Drives.FirstOrDefault(d => d.IsReady && d.Name.StartsWith("C:", StringComparison.OrdinalIgnoreCase))
            ?? s.Drives.FirstOrDefault(d => d.IsReady);

        if (primaryDrive is not null)
        {
            var diskBox = new StackPanel { Spacing = 3, Margin = new Thickness(0, 2, 0, 0) };
            var diskHeader = new Grid();
            diskHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            diskHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var driveLbl = new TextBlock
            {
                Text = $"Disk {primaryDrive.Name.TrimEnd('\\')} ({primaryDrive.FreeDisplay} free)",
                FontSize = 11,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(driveLbl, 0);
            diskHeader.Children.Add(driveLbl);

            var pctLbl = new TextBlock
            {
                Text = $"{primaryDrive.UsedPercent:0}%",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryDrive.UsedPercent >= 90
                    ? WindowsSystemTheme.ErrorForeground(this)
                    : (primaryDrive.UsedPercent >= 75 ? WindowsSystemTheme.WarningForeground(this) : WindowsSystemTheme.SuccessForeground(this))
            };
            Grid.SetColumn(pctLbl, 1);
            diskHeader.Children.Add(pctLbl);
            diskBox.Children.Add(diskHeader);

            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = primaryDrive.UsedPercent,
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            diskBox.Children.Add(bar);
            _summaryCardBody.Children.Add(diskBox);
        }
    }

    private void RenderBookmarks()
    {
        _bookmarksPanel.Children.Clear();

        foreach (RegistryBookmark bm in RegistryExplorerService.DefaultBookmarks)
        {
            var inner = new StackPanel { Spacing = 2 };
            var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            topRow.Children.Add(WindowsSystemTheme.MakeIcon("\uE8F1", 12, WindowsSystemTheme.AccentText(this)));
            topRow.Children.Add(new TextBlock
            {
                Text = bm.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            });
            inner.Children.Add(topRow);

            inner.Children.Add(new TextBlock
            {
                Text = bm.FullPath,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });

            var btn = new Button
            {
                Content = inner,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6, 8, 6)
            };
            ToolTipService.SetToolTip(btn, $"{bm.FullPath}\n{bm.Description}");
            RegistryBookmark captured = bm;
            btn.Click += (_, _) => _onOpenRegistryBookmark(captured.Hive, captured.SubKeyPath);
            _bookmarksPanel.Children.Add(btn);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;

namespace Toolbox.Extension.WindowsSystem.UI;

/// <summary>
/// Mode 4: Installed Developer Tools Discovery.
/// Scans PATH and well-known Windows directories for 20 developer tools, probing live versions
/// with a tight 1.5s timeout, categorized grid cards, status pills, and "Reveal in File Explorer".
/// </summary>
internal sealed class DevToolsPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly InstalledToolsDiscoveryService _toolsService;
    private readonly Action<int>? _onFoundCountUpdated;

    private IReadOnlyList<InstalledToolItem> _tools = Array.Empty<InstalledToolItem>();
    private CancellationTokenSource? _scanCts;
    private bool _isScanning;

    private readonly Button _scanBtn;
    private readonly Button _cancelBtn;
    private readonly ComboBox _categoryCombo;
    private readonly ComboBox _statusFilterCombo;
    private readonly TextBox _filterBox;
    private readonly StackPanel _summaryPillsHost;
    private readonly StackPanel _categoriesHost;

    public DevToolsPanel(
        IExtensionContext context,
        InstalledToolsDiscoveryService toolsService,
        Action<int>? onFoundCountUpdated = null)
    {
        _context = context;
        _toolsService = toolsService;
        _onFoundCountUpdated = onFoundCountUpdated;

        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: Toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Summary pills
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 2: Categorized cards

        // Row 0: Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Scan
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Cancel
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Filter
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Category
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Status filter
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Export JSON

        _scanBtn = WindowsSystemTheme.MakeIconTextButton("\uE72C", "Scan & Probe Versions", accent: true, "Discover dev tools and probe --version (1.5s timeout per tool)");
        _scanBtn.Click += (_, _) => _ = RunFullScanAsync();
        Grid.SetColumn(_scanBtn, 0);
        toolbar.Children.Add(_scanBtn);

        _cancelBtn = WindowsSystemTheme.MakeIconTextButton("\uE711", "Stop", accent: false, "Cancel active version scan");
        _cancelBtn.Visibility = Visibility.Collapsed;
        _cancelBtn.Click += (_, _) => _scanCts?.Cancel();
        Grid.SetColumn(_cancelBtn, 1);
        toolbar.Children.Add(_cancelBtn);

        _filterBox = new TextBox
        {
            PlaceholderText = "Filter tools by name, path, or version…",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _filterBox.TextChanged += (_, _) => RenderCategories();
        Grid.SetColumn(_filterBox, 2);
        toolbar.Children.Add(_filterBox);

        _categoryCombo = new ComboBox { MinWidth = 145 };
        _categoryCombo.Items.Add("All Categories");
        foreach (string cat in _toolsService.GetCategories())
        {
            _categoryCombo.Items.Add(cat);
        }
        _categoryCombo.SelectedIndex = 0;
        _categoryCombo.SelectionChanged += (_, _) => RenderCategories();
        Grid.SetColumn(_categoryCombo, 3);
        toolbar.Children.Add(_categoryCombo);

        _statusFilterCombo = new ComboBox { MinWidth = 120 };
        _statusFilterCombo.Items.Add("All Tools");
        _statusFilterCombo.Items.Add("Installed Only");
        _statusFilterCombo.Items.Add("Not Found");
        _statusFilterCombo.SelectedIndex = 0;
        _statusFilterCombo.SelectionChanged += (_, _) => RenderCategories();
        Grid.SetColumn(_statusFilterCombo, 4);
        toolbar.Children.Add(_statusFilterCombo);

        Button exportJsonBtn = WindowsSystemTheme.MakeIconTextButton("\uE943", "Export JSON", accent: false, "Export discovered tools inventory as JSON");
        exportJsonBtn.Click += async (_, _) =>
        {
            string json = InstalledToolsDiscoveryService.ExportToJson(_tools);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "installed_dev_tools", "JSON File", ".json", json);
        };
        Grid.SetColumn(exportJsonBtn, 5);
        toolbar.Children.Add(exportJsonBtn);

        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        // Row 1: Summary pills strip
        _summaryPillsHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        Grid.SetRow(_summaryPillsHost, 1);
        root.Children.Add(_summaryPillsHost);

        // Row 2: Categorized scrollable grid
        _categoriesHost = new StackPanel { Spacing = 14 };
        var scroller = new ScrollViewer
        {
            Content = _categoriesHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroller, 2);
        root.Children.Add(scroller);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        // Instant fast discovery in constructor + kick off live version scan asynchronously
        _tools = _toolsService.DiscoverFast();
        _onFoundCountUpdated?.Invoke(_tools.Count(t => t.Found));
        RenderSummaryPills();
        RenderCategories();
        _ = RunFullScanAsync();
    }

    public async Task RunFullScanAsync()
    {
        if (_isScanning) return;
        _isScanning = true;
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        CancellationToken ct = _scanCts.Token;

        _scanBtn.IsEnabled = false;
        _cancelBtn.Visibility = Visibility.Visible;
        RenderSummaryPills(scanning: true);

        try
        {
            IReadOnlyList<InstalledToolItem> discovered = await _toolsService.DiscoverAsync(
                probeVersions: true,
                probeTimeoutMs: 1500,
                ct: ct);

            _tools = discovered;
            _onFoundCountUpdated?.Invoke(discovered.Count(t => t.Found));
        }
        catch (OperationCanceledException)
        {
            // Keep prior results if cancelled.
        }
        catch (Exception ex)
        {
            _context.Logger.Error("WindowsSystem", "Dev tools scan failed.", ex);
        }
        finally
        {
            _isScanning = false;
            _context.Workbench.DispatchOnUIThread(() =>
            {
                _scanBtn.IsEnabled = true;
                _cancelBtn.Visibility = Visibility.Collapsed;
                RenderSummaryPills(scanning: false);
                RenderCategories();
            });
        }
    }

    private void RenderSummaryPills(bool scanning = false)
    {
        _summaryPillsHost.Children.Clear();
        int installedCount = _tools.Count(t => t.Found);
        int missingCount = _tools.Count - installedCount;

        _summaryPillsHost.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{installedCount} Installed",
            this,
            WindowsSystemTheme.SuccessForeground(this),
            WindowsSystemTheme.SuccessBackground(this)));

        _summaryPillsHost.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{missingCount} Not Found",
            this));

        _summaryPillsHost.Children.Add(WindowsSystemTheme.MakePillBadge(
            $"{_tools.Count} Tracked Tools",
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this)));

        if (scanning)
        {
            _summaryPillsHost.Children.Add(WindowsSystemTheme.MakePillBadge(
                "Probing live versions (1.5s timeout)…",
                this,
                WindowsSystemTheme.WarningForeground(this),
                WindowsSystemTheme.WarningBackground(this)));
        }
    }

    private void RenderCategories()
    {
        _categoriesHost.Children.Clear();

        string? selectedCategory = _categoryCombo.SelectedIndex > 0 ? _categoryCombo.SelectedItem?.ToString() : null;
        int statusMode = _statusFilterCombo.SelectedIndex; // 0=All, 1=Installed, 2=Not Found
        string needle = _filterBox.Text?.Trim() ?? string.Empty;

        IEnumerable<InstalledToolItem> filtered = _tools;
        if (!string.IsNullOrEmpty(selectedCategory))
        {
            filtered = filtered.Where(t => string.Equals(t.Category, selectedCategory, StringComparison.OrdinalIgnoreCase));
        }
        if (statusMode == 1)
        {
            filtered = filtered.Where(t => t.Found);
        }
        else if (statusMode == 2)
        {
            filtered = filtered.Where(t => !t.Found);
        }
        if (!string.IsNullOrEmpty(needle))
        {
            filtered = filtered.Where(t =>
                t.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                t.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                t.ExecutablePath.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                t.VersionSummary.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                t.Category.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        List<InstalledToolItem> list = filtered.ToList();
        if (list.Count == 0)
        {
            _categoriesHost.Children.Add(new TextBlock
            {
                Text = "No developer tools match the current filter.",
                FontSize = 12,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        foreach (IGrouping<string, InstalledToolItem> group in list.GroupBy(t => t.Category, StringComparer.OrdinalIgnoreCase))
        {
            var section = new StackPanel { Spacing = 8 };
            int grpFound = group.Count(t => t.Found);
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            headerRow.Children.Add(WindowsSystemTheme.MakeSectionLabel(group.Key, this));
            headerRow.Children.Add(WindowsSystemTheme.MakePillBadge($"{grpFound}/{group.Count()}", this));
            section.Children.Add(headerRow);

            // 2-column responsive grid per category
            var cardsGrid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            List<InstalledToolItem> groupItems = group.OrderByDescending(t => t.Found).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int rowCount = (groupItems.Count + 1) / 2;
            for (int r = 0; r < rowCount; r++)
            {
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (int i = 0; i < groupItems.Count; i++)
            {
                Border card = BuildToolCard(groupItems[i]);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                cardsGrid.Children.Add(card);
            }

            section.Children.Add(cardsGrid);
            _categoriesHost.Children.Add(section);
        }
    }

    private Border BuildToolCard(InstalledToolItem tool)
    {
        var stack = new StackPanel { Spacing = 6 };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(tool.DisplayName) ? tool.Name : tool.DisplayName,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"({tool.Name})",
            FontFamily = WindowsSystemTheme.MonospaceFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        Border statusPill = tool.Found
            ? WindowsSystemTheme.MakePillBadge("Installed", this, WindowsSystemTheme.SuccessForeground(this), WindowsSystemTheme.SuccessBackground(this))
            : WindowsSystemTheme.MakePillBadge("Not Found", this);
        Grid.SetColumn(statusPill, 1);
        header.Children.Add(statusPill);
        stack.Children.Add(header);

        // Version line
        stack.Children.Add(new TextBlock
        {
            Text = tool.VersionSummary,
            FontFamily = WindowsSystemTheme.MonospaceFont,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
            Foreground = tool.Found ? WindowsSystemTheme.PrimaryText(this) : WindowsSystemTheme.SecondaryText(this)
        });

        // Executable path + actions
        if (tool.Found && !string.IsNullOrWhiteSpace(tool.ExecutablePath))
        {
            stack.Children.Add(new TextBlock
            {
                Text = tool.ExecutablePath,
                FontFamily = WindowsSystemTheme.MonospaceFont,
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextSelectionEnabled = true,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };

            Button revealBtn = WindowsSystemTheme.MakeIconTextButton("\uE8B7", "Reveal in File Explorer", accent: false, "Select executable in Windows File Explorer");
            string capturedPath = tool.ExecutablePath;
            revealBtn.Click += (_, _) => WindowsSystemTheme.RevealInExplorer(_context, capturedPath, selectFile: true);
            actions.Children.Add(revealBtn);

            Button copyBtn = WindowsSystemTheme.MakeCompactIconButton("\uE8C8", "Copy binary path");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(capturedPath);
                _context.Workbench.ShowNotification("Copied", capturedPath, NotificationLevel.Info);
            };
            actions.Children.Add(copyBtn);

            stack.Children.Add(actions);
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Not detected on PATH or standard Windows install directories.",
                FontSize = 11,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }

        return WindowsSystemTheme.MakeCard(this, stack, new Thickness(11, 9, 11, 9));
    }

    public void ApplyTheme()
    {
        RenderSummaryPills(_isScanning);
        RenderCategories();
    }
}

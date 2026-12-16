using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.WindowsSystem.Core;

namespace Toolbox.Extension.WindowsSystem.UI;

/// <summary>
/// Mode 2: Native Device Manager &amp; Hardware Inventory.
/// Displays top OS / CPU / BIOS / Disk usage summary strip, searchable grouped Device Tree/List
/// by Class, and an Instance ID &amp; Manufacturer detail card with Registry Explorer jump.
/// </summary>
internal sealed class DeviceManagerPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly DeviceInventoryService _deviceService;
    private readonly Action<RegistryHiveKind, string>? _onJumpToRegistry;

    private SystemHardwareSummary? _summary;
    private IReadOnlyList<DeviceEntry> _allDevices = Array.Empty<DeviceEntry>();
    private IReadOnlyList<DeviceEntry> _filteredDevices = Array.Empty<DeviceEntry>();
    private DeviceEntry? _selectedDevice;
    private readonly HashSet<string> _collapsedClasses = new(StringComparer.OrdinalIgnoreCase);
    private bool _isLoading;
    private bool _suppressClassCombo;

    private readonly Grid _summaryStrip;
    private readonly StackPanel _drivesStrip;
    private readonly TextBox _searchBox;
    private readonly ComboBox _classCombo;
    private readonly Border _countBadgeHost;
    private readonly StackPanel _deviceTreePanel;
    private readonly StackPanel _detailCardBody;

    public DeviceManagerPanel(
        IExtensionContext context,
        DeviceInventoryService deviceService,
        Action<RegistryHiveKind, string>? onJumpToRegistry = null)
    {
        _context = context;
        _deviceService = deviceService;
        _onJumpToRegistry = onJumpToRegistry;

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 0: OS/CPU/BIOS summary strip
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 1: Disk usage cards
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Row 2: Search + Class filter + Export toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Row 3: Split device list + detail card

        // Row 0: 3-column Hardware Summary strip (OS, CPU/RAM, BIOS/Platform)
        _summaryStrip = new Grid { ColumnSpacing = 8 };
        _summaryStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _summaryStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _summaryStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_summaryStrip, 0);
        root.Children.Add(_summaryStrip);

        // Row 1: Horizontal scrollable disk usage bar cards
        _drivesStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        var drivesScroller = new ScrollViewer
        {
            Content = _drivesStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(drivesScroller, 1);
        root.Children.Add(drivesScroller);

        // Row 2: Filter & Export Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Search devices by name, class, manufacturer, service, or Instance ID…",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _searchBox.TextChanged += (_, _) => ApplyFilterAndRender();
        Grid.SetColumn(_searchBox, 0);
        toolbar.Children.Add(_searchBox);

        _classCombo = new ComboBox { MinWidth = 170 };
        _classCombo.Items.Add("All Classes");
        _classCombo.SelectedIndex = 0;
        _classCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressClassCombo) ApplyFilterAndRender();
        };
        Grid.SetColumn(_classCombo, 1);
        toolbar.Children.Add(_classCombo);

        _countBadgeHost = new Border { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_countBadgeHost, 2);
        toolbar.Children.Add(_countBadgeHost);

        Button refreshBtn = WindowsSystemTheme.MakeCompactIconButton("\uE72C", "Rescan hardware and devices");
        refreshBtn.Click += (_, _) => _ = LoadInventoryAsync();
        Grid.SetColumn(refreshBtn, 3);
        toolbar.Children.Add(refreshBtn);

        Button exportCsvBtn = WindowsSystemTheme.MakeIconTextButton("\uE74E", "CSV", accent: false, "Export filtered devices as CSV");
        exportCsvBtn.Click += async (_, _) =>
        {
            string csv = DeviceInventoryService.ExportDevicesToCsv(_filteredDevices);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "windows_devices", "CSV File", ".csv", csv);
        };
        Grid.SetColumn(exportCsvBtn, 4);
        toolbar.Children.Add(exportCsvBtn);

        Button exportJsonBtn = WindowsSystemTheme.MakeIconTextButton("\uE943", "JSON", accent: false, "Export filtered devices as JSON");
        exportJsonBtn.Click += async (_, _) =>
        {
            string json = DeviceInventoryService.ExportDevicesToJson(_filteredDevices);
            await WindowsSystemTheme.SaveTextWithPickerAsync(_context, "windows_devices", "JSON File", ".json", json);
        };
        Grid.SetColumn(exportJsonBtn, 5);
        toolbar.Children.Add(exportJsonBtn);

        Grid.SetRow(toolbar, 2);
        root.Children.Add(toolbar);

        // Row 3: Split body — Left Grouped Device Tree (1.5*), Right Device Detail Card (1*)
        var split = new Grid { ColumnSpacing = 10 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star), MinWidth = 300 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star), MinWidth = 260 });

        _deviceTreePanel = new StackPanel { Spacing = 4 };
        var treeScroller = new ScrollViewer
        {
            Content = _deviceTreePanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border treeCard = WindowsSystemTheme.MakeCard(this, treeScroller, new Thickness(8));
        Grid.SetColumn(treeCard, 0);
        split.Children.Add(treeCard);

        _detailCardBody = new StackPanel { Spacing = 8 };
        var detailScroller = new ScrollViewer
        {
            Content = _detailCardBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border detailCard = WindowsSystemTheme.MakeCard(this, detailScroller, new Thickness(12));
        Grid.SetColumn(detailCard, 1);
        split.Children.Add(detailCard);

        Grid.SetRow(split, 3);
        root.Children.Add(split);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            if (_allDevices.Count == 0 && !_isLoading)
            {
                _ = LoadInventoryAsync();
            }
        };

        RenderLoadingState();
        _ = LoadInventoryAsync();
    }

    public async Task LoadInventoryAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        RenderLoadingState();

        try
        {
            (SystemHardwareSummary summary, IReadOnlyList<DeviceEntry> devices) = await Task.Run(() =>
            {
                SystemHardwareSummary hw = _deviceService.GetHardwareSummary();
                IReadOnlyList<DeviceEntry> devs = _deviceService.EnumerateDevices();
                return (hw, devs);
            });

            _summary = summary;
            _allDevices = devices;
            _selectedDevice = devices.FirstOrDefault();

            _context.Workbench.DispatchOnUIThread(() =>
            {
                PopulateClassFilter();
                RenderSummaryStrip();
                ApplyFilterAndRender();
            });
        }
        catch (Exception ex)
        {
            _context.Logger.Error("WindowsSystem", "Device inventory scan failed.", ex);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RenderLoadingState()
    {
        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge("Scanning…", this);
        if (_allDevices.Count == 0)
        {
            _deviceTreePanel.Children.Clear();
            _deviceTreePanel.Children.Add(new TextBlock
            {
                Text = "Enumerating native hardware tree from HKLM\\SYSTEM\\CurrentControlSet\\Enum…",
                FontSize = 12,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
        }
    }

    private void PopulateClassFilter()
    {
        string? prevSelection = _classCombo.SelectedItem?.ToString();
        _suppressClassCombo = true;
        _classCombo.Items.Clear();
        _classCombo.Items.Add("All Classes");

        foreach (DeviceClassGroup grp in DeviceInventoryService.GroupByClass(_allDevices))
        {
            _classCombo.Items.Add($"{grp.ClassName} ({grp.Devices.Count})");
        }

        int restoreIdx = 0;
        if (!string.IsNullOrEmpty(prevSelection))
        {
            for (int i = 0; i < _classCombo.Items.Count; i++)
            {
                if (string.Equals(_classCombo.Items[i]?.ToString(), prevSelection, StringComparison.OrdinalIgnoreCase))
                {
                    restoreIdx = i;
                    break;
                }
            }
        }

        _classCombo.SelectedIndex = restoreIdx;
        _suppressClassCombo = false;
    }

    private string? GetSelectedClassFilter()
    {
        string? raw = _classCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("All Classes", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int parenIdx = raw.LastIndexOf(" (", StringComparison.Ordinal);
        return parenIdx > 0 ? raw[..parenIdx] : raw;
    }

    private void RenderSummaryStrip()
    {
        _summaryStrip.Children.Clear();
        _drivesStrip.Children.Clear();

        if (_summary is null) return;

        // Card 1: OS & Machine
        string osSubtitle = string.IsNullOrWhiteSpace(_summary.OsDisplayVersion)
            ? $"Build {_summary.OsBuild} · {_summary.Architecture}"
            : $"Version {_summary.OsDisplayVersion} (Build {_summary.OsBuild}) · {_summary.Architecture}";
        Border osCard = MakeSummaryCard(
            "\uE770",
            "Operating System",
            _summary.OsProductName,
            osSubtitle,
            $"Host: {_summary.MachineName}  ·  Uptime: {_summary.UptimeDisplay}");
        Grid.SetColumn(osCard, 0);
        _summaryStrip.Children.Add(osCard);

        // Card 2: Processor & RAM
        string mhzText = _summary.CpuMhz > 0 ? $" · ~{_summary.CpuMhz} MHz" : string.Empty;
        Border cpuCard = MakeSummaryCard(
            "\uE950",
            "Processor & Memory",
            _summary.CpuName,
            $"{_summary.LogicalProcessorCount} Logical Processors{mhzText}",
            $"Physical RAM: {_summary.TotalMemoryDisplay}");
        Grid.SetColumn(cpuCard, 1);
        _summaryStrip.Children.Add(cpuCard);

        // Card 3: BIOS & Platform
        Border biosCard = MakeSummaryCard(
            "\uE7F4",
            "BIOS & Platform",
            $"{_summary.SystemManufacturer} {_summary.SystemProductName}".Trim(),
            $"BIOS Vendor: {_summary.BiosVendor}",
            $"BIOS Version: {_summary.BiosVersion}");
        Grid.SetColumn(biosCard, 2);
        _summaryStrip.Children.Add(biosCard);

        // Drives strip
        foreach (DriveHardwareInfo drive in _summary.Drives)
        {
            var stack = new StackPanel { Spacing = 4, MinWidth = 210 };
            var header = new Grid { ColumnSpacing = 6 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string title = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? $"{drive.Name.TrimEnd('\\')} ({drive.DriveType})"
                : $"{drive.Name.TrimEnd('\\')} {drive.VolumeLabel}";
            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(titleBlock, 0);
            header.Children.Add(titleBlock);

            if (!string.IsNullOrWhiteSpace(drive.FileSystem))
            {
                Border fsPill = WindowsSystemTheme.MakePillBadge(drive.FileSystem, this);
                Grid.SetColumn(fsPill, 1);
                header.Children.Add(fsPill);
            }
            stack.Children.Add(header);

            if (drive.IsReady && drive.TotalBytes > 0)
            {
                stack.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = drive.UsedPercent,
                    Height = 7
                });
                stack.Children.Add(new TextBlock
                {
                    Text = $"{drive.UsedDisplay} / {drive.TotalDisplay} ({drive.UsedPercent:0.0}% used · {drive.FreeDisplay} free)",
                    FontSize = 11,
                    Foreground = WindowsSystemTheme.SecondaryText(this)
                });
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Media not ready",
                    FontSize = 11,
                    Foreground = WindowsSystemTheme.SecondaryText(this)
                });
            }

            _drivesStrip.Children.Add(WindowsSystemTheme.MakeCard(this, stack, new Thickness(10, 7, 10, 7)));
        }
    }

    private Border MakeSummaryCard(string glyph, string label, string primary, string secondary, string tertiary)
    {
        var stack = new StackPanel { Spacing = 3 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(WindowsSystemTheme.MakeIcon(glyph, 13, WindowsSystemTheme.AccentText(this)));
        head.Children.Add(WindowsSystemTheme.MakeSectionLabel(label, this));
        stack.Children.Add(head);

        stack.Children.Add(new TextBlock
        {
            Text = primary,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        });
        stack.Children.Add(new TextBlock
        {
            Text = secondary,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });
        stack.Children.Add(new TextBlock
        {
            Text = tertiary,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = WindowsSystemTheme.SecondaryText(this)
        });

        return WindowsSystemTheme.MakeCard(this, stack, new Thickness(10, 8, 10, 8));
    }

    private void ApplyFilterAndRender()
    {
        string? query = _searchBox.Text?.Trim();
        string? classFilter = GetSelectedClassFilter();
        _filteredDevices = DeviceInventoryService.FilterDevices(_allDevices, query, classFilter);

        _countBadgeHost.Child = WindowsSystemTheme.MakePillBadge(
            $"{_filteredDevices.Count} / {_allDevices.Count} devices",
            this,
            WindowsSystemTheme.InfoForeground(this),
            WindowsSystemTheme.InfoBackground(this));

        RenderDeviceTree();
        RenderSelectedDeviceDetail();
    }

    private void RenderDeviceTree()
    {
        _deviceTreePanel.Children.Clear();

        if (_filteredDevices.Count == 0)
        {
            _deviceTreePanel.Children.Add(new TextBlock
            {
                Text = "No devices match the current filter.",
                FontSize = 12,
                Margin = new Thickness(6),
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        IReadOnlyList<DeviceClassGroup> groups = DeviceInventoryService.GroupByClass(_filteredDevices);
        bool forceExpand = !string.IsNullOrWhiteSpace(_searchBox.Text) || GetSelectedClassFilter() is not null;
        int renderedRows = 0;
        const int maxRenderedRows = 500;

        foreach (DeviceClassGroup group in groups)
        {
            bool collapsed = !forceExpand && _collapsedClasses.Contains(group.ClassName);

            var headerGrid = new Grid { ColumnSpacing = 6 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon chevron = WindowsSystemTheme.MakeIcon(collapsed ? "\uE76C" : "\uE70D", 11, WindowsSystemTheme.SecondaryText(this));
            Grid.SetColumn(chevron, 0);
            headerGrid.Children.Add(chevron);

            FontIcon classIcon = WindowsSystemTheme.MakeIcon(GetClassGlyph(group.ClassName), 13, WindowsSystemTheme.AccentText(this));
            Grid.SetColumn(classIcon, 1);
            headerGrid.Children.Add(classIcon);

            var classTitle = new TextBlock
            {
                Text = group.ClassName,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = WindowsSystemTheme.PrimaryText(this)
            };
            Grid.SetColumn(classTitle, 2);
            headerGrid.Children.Add(classTitle);

            Border countPill = WindowsSystemTheme.MakePillBadge(group.Devices.Count.ToString(), this);
            Grid.SetColumn(countPill, 3);
            headerGrid.Children.Add(countPill);

            var groupBtn = new Button
            {
                Content = headerGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                BorderThickness = new Thickness(0),
                Background = WindowsSystemTheme.SubtleSurface(this)
            };
            string capturedClass = group.ClassName;
            groupBtn.Click += (_, _) =>
            {
                if (_collapsedClasses.Contains(capturedClass))
                {
                    _collapsedClasses.Remove(capturedClass);
                }
                else
                {
                    _collapsedClasses.Add(capturedClass);
                }
                RenderDeviceTree();
            };
            _deviceTreePanel.Children.Add(groupBtn);

            if (collapsed) continue;

            foreach (DeviceEntry device in group.Devices)
            {
                if (renderedRows >= maxRenderedRows)
                {
                    _deviceTreePanel.Children.Add(new TextBlock
                    {
                        Text = $"Showing first {maxRenderedRows} matching devices. Narrow by search or class filter to view more.",
                        FontSize = 11,
                        Margin = new Thickness(12, 6, 8, 4),
                        Foreground = WindowsSystemTheme.SecondaryText(this)
                    });
                    return;
                }

                bool isSelected = _selectedDevice is not null &&
                                  string.Equals(_selectedDevice.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase);

                var rowGrid = new Grid { ColumnSpacing = 8 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { Spacing = 1 };
                textStack.Children.Add(new TextBlock
                {
                    Text = device.FriendlyName,
                    FontSize = 12,
                    FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = WindowsSystemTheme.PrimaryText(this)
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = $"{device.Manufacturer} · Service: {device.Service}",
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = WindowsSystemTheme.SecondaryText(this)
                });
                Grid.SetColumn(textStack, 0);
                rowGrid.Children.Add(textStack);

                Border statusBadge = MakeDeviceStatusPill(device.Status);
                Grid.SetColumn(statusBadge, 1);
                rowGrid.Children.Add(statusBadge);

                var rowBtn = new Button
                {
                    Content = rowGrid,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(14, 0, 0, 0),
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderThickness = new Thickness(0),
                    Background = isSelected
                        ? WindowsSystemTheme.SelectedRowBackground(this)
                        : new SolidColorBrush(Colors.Transparent)
                };
                DeviceEntry captured = device;
                rowBtn.Click += (_, _) =>
                {
                    _selectedDevice = captured;
                    RenderDeviceTree();
                    RenderSelectedDeviceDetail();
                };
                _deviceTreePanel.Children.Add(rowBtn);
                renderedRows++;
            }
        }
    }

    private void RenderSelectedDeviceDetail()
    {
        _detailCardBody.Children.Clear();

        if (_selectedDevice is null)
        {
            _detailCardBody.Children.Add(new TextBlock
            {
                Text = "Select any hardware device to view its Instance ID, Manufacturer, Service, and Hardware ID.",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = WindowsSystemTheme.SecondaryText(this)
            });
            return;
        }

        DeviceEntry d = _selectedDevice;

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(WindowsSystemTheme.MakeIcon(GetClassGlyph(d.ClassName), 18, WindowsSystemTheme.AccentText(this)));
        titleRow.Children.Add(new TextBlock
        {
            Text = d.FriendlyName,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        });
        _detailCardBody.Children.Add(titleRow);

        var pillStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pillStrip.Children.Add(WindowsSystemTheme.MakePillBadge(d.ClassName, this, WindowsSystemTheme.InfoForeground(this), WindowsSystemTheme.InfoBackground(this)));
        pillStrip.Children.Add(MakeDeviceStatusPill(d.Status));
        _detailCardBody.Children.Add(pillStrip);

        AddDetailRow("Manufacturer", d.Manufacturer);
        AddDetailRow("Driver / Service", d.Service);
        AddDetailRow("Instance ID", d.InstanceId, monospace: true);
        if (!string.IsNullOrWhiteSpace(d.HardwareId))
        {
            AddDetailRow("Hardware ID", d.HardwareId, monospace: true);
        }
        if (!string.IsNullOrWhiteSpace(d.DeviceDesc) && !string.Equals(d.DeviceDesc, d.FriendlyName, StringComparison.OrdinalIgnoreCase))
        {
            AddDetailRow("Device Description", d.DeviceDesc);
        }

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        Button copyIdBtn = WindowsSystemTheme.MakeIconTextButton("\uE8C8", "Copy Instance ID", accent: false, "Copy PnP Instance ID");
        copyIdBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(d.InstanceId);
            _context.Workbench.ShowNotification("Copied", d.InstanceId, NotificationLevel.Info);
        };
        actionsRow.Children.Add(copyIdBtn);

        if (_onJumpToRegistry is not null)
        {
            Button openRegBtn = WindowsSystemTheme.MakeIconTextButton("\uE8F1", "Inspect in Registry", accent: false, "Open this device's HKLM\\SYSTEM\\CurrentControlSet\\Enum key");
            openRegBtn.Click += (_, _) =>
                _onJumpToRegistry(RegistryHiveKind.HKLM, $@"SYSTEM\CurrentControlSet\Enum\{d.InstanceId}");
            actionsRow.Children.Add(openRegBtn);
        }

        _detailCardBody.Children.Add(actionsRow);
    }

    private void AddDetailRow(string label, string value, bool monospace = false)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(WindowsSystemTheme.MakeSectionLabel(label, this));
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = monospace ? WindowsSystemTheme.MonospaceFont : FontFamily.XamlAutoFontFamily,
            FontSize = monospace ? 11.5 : 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = WindowsSystemTheme.PrimaryText(this)
        });
        _detailCardBody.Children.Add(stack);
    }

    private Border MakeDeviceStatusPill(string status)
    {
        return status switch
        {
            "OK" => WindowsSystemTheme.MakePillBadge(status, this, WindowsSystemTheme.SuccessForeground(this), WindowsSystemTheme.SuccessBackground(this)),
            "Disabled" or "Failed Install" => WindowsSystemTheme.MakePillBadge(status, this, WindowsSystemTheme.ErrorForeground(this), WindowsSystemTheme.ErrorBackground(this)),
            "Reinstall Needed" => WindowsSystemTheme.MakePillBadge(status, this, WindowsSystemTheme.WarningForeground(this), WindowsSystemTheme.WarningBackground(this)),
            _ => WindowsSystemTheme.MakePillBadge(status, this)
        };
    }

    private static string GetClassGlyph(string className) => className.ToLowerInvariant() switch
    {
        "display" or "monitor" => "\uE7F4",
        "diskdrive" or "storage controllers" or "volume" => "\uEDA2",
        "net" => "\uE839",
        "usb" => "\uE88E",
        "processor" => "\uE950",
        "ports (com & lpt)" => "\uE964",
        "media" or "audio" => "\uE767",
        "bluetooth" => "\uE702",
        "keyboard" => "\uE765",
        "mouse" or "hid" => "\uE962",
        "camera" => "\uE722",
        "battery" => "\uE83F",
        _ => "\uE950"
    };

    public void ApplyTheme()
    {
        RenderSummaryStrip();
        RenderDeviceTree();
        RenderSelectedDeviceDetail();
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.HostsServices.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.HostsServices.UI;

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Hosts File Editor, Windows Services,
/// and Scheduled Tasks.
/// </summary>
internal sealed class HostsServicesTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string> _updateStatusBar;
    private readonly Action<int, int, int>? _onHostsStatsChanged;

    private HostsServicesMode _mode = HostsServicesMode.HostsEditor;

    // Root layout
    private readonly Grid _rootGrid;
    private readonly StackPanel _modeTabBar;
    private readonly Grid _contentHost;

    // Hosts Editor state & UI
    private List<HostsEntry> _hostsEntries = [];
    private List<HostsValidationIssue> _hostsIssues = [];
    private string _hostsSearch = string.Empty;
    private bool _showRawPreview;
    private bool _needsAdminBanner;
    private string _adminBannerMessage = string.Empty;

    private Grid? _hostsRoot;
    private StackPanel? _hostsRulesPanel;
    private Border? _hostsIssuesBanner;
    private TextBlock? _hostsIssuesText;
    private InfoBar? _adminInfoBar;
    private TextBox? _rawPreviewBox;
    private Border? _rawPreviewContainer;
    private TextBox? _addIpBox;
    private TextBox? _addHostsBox;
    private TextBox? _addCommentBox;

    // Windows Services state & UI
    private List<WindowsServiceItem> _allServices = [];
    private string _serviceSearch = string.Empty;
    private ServiceStatusFilter _serviceFilter = ServiceStatusFilter.All;
    private ServiceSortColumn _serviceSort = ServiceSortColumn.DisplayName;
    private bool _serviceSortAsc = true;
    private bool _servicesLoaded;
    private bool _servicesLoading;

    private Grid? _servicesRoot;
    private StackPanel? _servicesListPanel;
    private TextBlock? _servicesCountText;
    private TextBlock? _serviceDetailText;

    // Scheduled Tasks state & UI
    private List<ScheduledTaskItem> _allTasks = [];
    private string _taskSearch = string.Empty;
    private TaskStatusFilter _taskFilter = TaskStatusFilter.All;
    private bool _tasksLoaded;
    private bool _tasksLoading;

    private Grid? _tasksRoot;
    private StackPanel? _tasksListPanel;
    private TextBlock? _tasksCountText;

    public HostsServicesTabView(
        IExtensionContext context,
        Action<string> updateStatusBar,
        Action<int, int, int>? onHostsStatsChanged = null)
    {
        _context = context;
        _updateStatusBar = updateStatusBar;
        _onHostsStatsChanged = onHostsStatsChanged;

        _rootGrid = new Grid
        {
            Background = HostsServicesTheme.PageBackground(this)
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _modeTabBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Padding = new Thickness(14, 10, 14, 10),
            BorderBrush = HostsServicesTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        _rootGrid.Children.Add(_modeTabBar);

        _contentHost = new Grid
        {
            Padding = new Thickness(14)
        };
        Grid.SetRow(_contentHost, 1);
        _rootGrid.Children.Add(_contentHost);

        Content = _rootGrid;

        LoadHostsFromDisk();

        Loaded += (_, _) => RenderActiveMode();
        ActualThemeChanged += (_, _) =>
        {
            _rootGrid.Background = HostsServicesTheme.PageBackground(this);
            _modeTabBar.BorderBrush = HostsServicesTheme.DividerBrush(this);
            _hostsRoot = null;
            _servicesRoot = null;
            _tasksRoot = null;
            RenderActiveMode();
        };

        RenderActiveMode();
    }

    public string GetCurrentHostsRawText() => HostsFileService.Render(_hostsEntries);

    public void SwitchMode(HostsServicesMode mode)
    {
        _mode = mode;
        RenderActiveMode();
    }

    public void LoadProfileIntoEditor(HostsProfile profile)
    {
        HostsParseResult parsed = HostsFileService.Parse(profile.Content);
        _hostsEntries = parsed.Entries;
        foreach (HostsEntry entry in _hostsEntries.Where(e => !e.IsBlankOrCommentOnly))
        {
            entry.IsModified = true;
        }

        _hostsIssues = HostsFileService.Validate(_hostsEntries);
        _needsAdminBanner = false;
        _mode = HostsServicesMode.HostsEditor;
        RenderActiveMode();
        NotifyStats();
        _context.Workbench.ShowNotification("Profile Loaded", $"Loaded '{profile.Name}' into Hosts Editor. Click Save Hosts to apply.", NotificationLevel.Info);
    }

    private void RenderActiveMode()
    {
        RenderModeTabBar();
        _contentHost.Children.Clear();

        switch (_mode)
        {
            case HostsServicesMode.HostsEditor:
                _hostsRoot ??= BuildHostsEditorView();
                _contentHost.Children.Add(_hostsRoot);
                RenderHostsRules();
                break;

            case HostsServicesMode.WindowsServices:
                _servicesRoot ??= BuildServicesView();
                _contentHost.Children.Add(_servicesRoot);
                if (!_servicesLoaded && !_servicesLoading)
                {
                    _ = RefreshServicesAsync();
                }
                else
                {
                    RenderServicesRows();
                }
                break;

            case HostsServicesMode.ScheduledTasks:
                _tasksRoot ??= BuildTasksView();
                _contentHost.Children.Add(_tasksRoot);
                if (!_tasksLoaded && !_tasksLoading)
                {
                    _ = RefreshTasksAsync();
                }
                else
                {
                    RenderTasksRows();
                }
                break;
        }

        NotifyStats();
    }

    private void RenderModeTabBar()
    {
        _modeTabBar.Children.Clear();
        _modeTabBar.Children.Add(CreateModeTabButton("\uE977", "Hosts File Editor", HostsServicesMode.HostsEditor));
        _modeTabBar.Children.Add(CreateModeTabButton("\uE950", "Windows Services", HostsServicesMode.WindowsServices));
        _modeTabBar.Children.Add(CreateModeTabButton("\uE823", "Scheduled Tasks", HostsServicesMode.ScheduledTasks));
    }

    private Button CreateModeTabButton(string glyph, string label, HostsServicesMode targetMode)
    {
        bool isActive = _mode == targetMode;
        Button btn = isActive
            ? HostsServicesTheme.CreateAccentButton(glyph, label)
            : HostsServicesTheme.CreateIconButton(glyph, label);
        btn.Click += (_, _) => SwitchMode(targetMode);
        return btn;
    }

    // -------------------------------------------------------------------------
    // 1. HOSTS FILE EDITOR
    // -------------------------------------------------------------------------

    private void LoadHostsFromDisk()
    {
        HostsParseResult parsed = HostsFileService.LoadFromFile();
        _hostsEntries = parsed.Entries;
        _hostsIssues = parsed.Issues;
        _needsAdminBanner = false;
    }

    private Grid BuildHostsEditorView()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Add Entry bar
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Admin InfoBar
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Validation Banner
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Rules / Raw

        // Row 0: Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = "Search IP, hostname, or comment...",
            Text = _hostsSearch
        };
        searchBox.TextChanged += (_, _) =>
        {
            _hostsSearch = searchBox.Text;
            RenderHostsRules();
        };
        toolbar.Children.Add(searchBox);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var rawToggle = new ToggleButton
        {
            Content = "Raw Preview",
            IsChecked = _showRawPreview,
            Padding = new Thickness(10, 5, 10, 5)
        };
        rawToggle.Click += (_, _) =>
        {
            _showRawPreview = rawToggle.IsChecked == true;
            RenderHostsRules();
        };
        actions.Children.Add(rawToggle);

        var reloadBtn = HostsServicesTheme.CreateIconButton("\uE72C", "Reload", "Reload hosts file from disk");
        reloadBtn.Click += (_, _) =>
        {
            LoadHostsFromDisk();
            RenderHostsRules();
            NotifyStats();
        };
        actions.Children.Add(reloadBtn);

        var flushBtn = HostsServicesTheme.CreateIconButton("\uE968", "DNS Flush", "Run ipconfig /flushdns");
        flushBtn.Click += async (_, _) => await HandleFlushDnsAsync();
        actions.Children.Add(flushBtn);

        var exportBtn = HostsServicesTheme.CreateIconButton("\uE792", "Export .hosts", "Save a copy of the hosts file");
        exportBtn.Click += async (_, _) => await ExportTextFileAsync("hosts.hosts", ".hosts", "Hosts File", HostsFileService.Render(_hostsEntries));
        actions.Children.Add(exportBtn);

        var saveBtn = HostsServicesTheme.CreateAccentButton("\uE74E", "Save Hosts", "Write changes to Windows hosts file");
        saveBtn.Click += (_, _) => HandleSaveHosts();
        actions.Children.Add(saveBtn);

        Grid.SetColumn(actions, 1);
        toolbar.Children.Add(actions);
        grid.Children.Add(toolbar);

        // Row 1: + Add Entry form
        var addGrid = new Grid { ColumnSpacing = 8 };
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _addIpBox = new TextBox { PlaceholderText = "IP (e.g. 127.0.0.1)" };
        addGrid.Children.Add(_addIpBox);

        _addHostsBox = new TextBox { PlaceholderText = "Hostnames (e.g. app.local api.local)" };
        Grid.SetColumn(_addHostsBox, 1);
        addGrid.Children.Add(_addHostsBox);

        _addCommentBox = new TextBox { PlaceholderText = "Optional comment" };
        Grid.SetColumn(_addCommentBox, 2);
        addGrid.Children.Add(_addCommentBox);

        var addBtn = HostsServicesTheme.CreateAccentButton("\uE710", "Add Entry");
        addBtn.Click += (_, _) => HandleAddEntry();
        Grid.SetColumn(addBtn, 3);
        addGrid.Children.Add(addBtn);

        Border addCard = HostsServicesTheme.CreateCard(this, addGrid, new Thickness(10));
        Grid.SetRow(addCard, 1);
        grid.Children.Add(addCard);

        // Row 2: Admin InfoBar
        _adminInfoBar = new InfoBar
        {
            Title = "Administrator Privileges Required",
            Severity = InfoBarSeverity.Warning,
            IsClosable = true,
            IsOpen = _needsAdminBanner
        };
        var adminActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 6) };
        var exportCopyBtn = HostsServicesTheme.CreateIconButton("\uE792", "Save Copy / Export");
        exportCopyBtn.Click += async (_, _) => await ExportTextFileAsync("hosts.hosts", ".hosts", "Hosts File", HostsFileService.Render(_hostsEntries));
        adminActions.Children.Add(exportCopyBtn);

        var elevatedBtn = HostsServicesTheme.CreateAccentButton("\uE7EF", "Launch Elevated Helper");
        elevatedBtn.Click += async (_, _) => await HandleElevatedSaveAsync();
        adminActions.Children.Add(elevatedBtn);

        _adminInfoBar.Content = adminActions;
        _adminInfoBar.Closed += (_, _) => _needsAdminBanner = false;
        Grid.SetRow(_adminInfoBar, 2);
        grid.Children.Add(_adminInfoBar);

        // Row 3: Validation Issues Banner
        _hostsIssuesText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = HostsServicesTheme.WarningForeground(this)
        };
        _hostsIssuesBanner = new Border
        {
            Background = HostsServicesTheme.WarningBackground(this),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Visibility = Visibility.Collapsed,
            Child = _hostsIssuesText
        };
        Grid.SetRow(_hostsIssuesBanner, 3);
        grid.Children.Add(_hostsIssuesBanner);

        // Row 4: Rules list OR Raw Preview
        var bodyGrid = new Grid();
        _hostsRulesPanel = new StackPanel { Spacing = 6 };
        var rulesScroll = new ScrollViewer { Content = _hostsRulesPanel };
        bodyGrid.Children.Add(rulesScroll);

        // IMPORTANT WinUI 3 rule: set AcceptsReturn = true BEFORE .Text
        _rawPreviewBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            FontFamily = HostsServicesTheme.MonospaceFont,
            FontSize = 12.5,
            Background = HostsServicesTheme.CodeSurface(this),
            TextWrapping = TextWrapping.NoWrap
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_rawPreviewBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_rawPreviewBox, ScrollBarVisibility.Auto);

        _rawPreviewContainer = new Border
        {
            Visibility = Visibility.Collapsed,
            BorderBrush = HostsServicesTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = _rawPreviewBox
        };
        bodyGrid.Children.Add(_rawPreviewContainer);

        Grid.SetRow(bodyGrid, 4);
        grid.Children.Add(bodyGrid);

        return grid;
    }

    private void RenderHostsRules()
    {
        if (_hostsRulesPanel is null || _rawPreviewBox is null || _rawPreviewContainer is null || _hostsIssuesBanner is null || _hostsIssuesText is null || _adminInfoBar is null)
        {
            return;
        }

        _hostsIssues = HostsFileService.Validate(_hostsEntries);
        _adminInfoBar.Message = _adminBannerMessage;
        _adminInfoBar.IsOpen = _needsAdminBanner;

        if (_hostsIssues.Count > 0)
        {
            _hostsIssuesText.Text = string.Join(Environment.NewLine, _hostsIssues.Take(5).Select(i => $"• {i.Message}")) +
                (_hostsIssues.Count > 5 ? $"{Environment.NewLine}...and {_hostsIssues.Count - 5} more." : string.Empty);
            _hostsIssuesBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _hostsIssuesBanner.Visibility = Visibility.Collapsed;
        }

        if (_showRawPreview)
        {
            _hostsRulesPanel.Visibility = Visibility.Collapsed;
            _rawPreviewContainer.Visibility = Visibility.Visible;
            _rawPreviewBox.Text = HostsFileService.Render(_hostsEntries);
            return;
        }

        _rawPreviewContainer.Visibility = Visibility.Collapsed;
        _hostsRulesPanel.Visibility = Visibility.Visible;
        _hostsRulesPanel.Children.Clear();

        string query = _hostsSearch.Trim();
        List<HostsEntry> visibleRules = _hostsEntries
            .Where(e => !e.IsBlankOrCommentOnly)
            .Where(e => string.IsNullOrEmpty(query) ||
                        e.IpAddress.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        e.HostnamesDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        e.Comment.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (visibleRules.Count == 0)
        {
            _hostsRulesPanel.Children.Add(HostsServicesTheme.CreateCard(this, new TextBlock
            {
                Text = string.IsNullOrEmpty(query)
                    ? "No host rules found in the current file. Use '+ Add Entry' above to create one."
                    : $"No host rules match '{query}'.",
                Foreground = HostsServicesTheme.SecondaryText(this),
                FontSize = 13
            }));
            return;
        }

        var issueLines = _hostsIssues.Select(i => i.LineNumber).ToHashSet();

        foreach (HostsEntry entry in visibleRules)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Toggle
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); // IP
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Hostnames + comment
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Badge + delete

            var toggle = new ToggleSwitch
            {
                IsOn = entry.IsEnabled,
                OnContent = "Active",
                OffContent = "Disabled",
                MinWidth = 0
            };
            toggle.Toggled += (_, _) =>
            {
                entry.IsEnabled = toggle.IsOn;
                entry.IsModified = true;
                RenderHostsRules();
                NotifyStats();
            };
            row.Children.Add(toggle);

            var ipText = new TextBlock
            {
                Text = entry.IpAddress,
                FontFamily = HostsServicesTheme.MonospaceFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = HostsFileService.IsValidIpAddress(entry.IpAddress)
                    ? HostsServicesTheme.PrimaryText(this)
                    : HostsServicesTheme.ErrorForeground(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(ipText, 1);
            row.Children.Add(ipText);

            var hostStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            hostStack.Children.Add(new TextBlock
            {
                Text = entry.HostnamesDisplay,
                FontFamily = HostsServicesTheme.MonospaceFont,
                FontSize = 13,
                Foreground = HostsServicesTheme.PrimaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(entry.Comment))
            {
                hostStack.Children.Add(new TextBlock
                {
                    Text = $"# {entry.Comment}",
                    FontSize = 11.5,
                    Foreground = HostsServicesTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(hostStack, 2);
            row.Children.Add(hostStack);

            var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (issueLines.Contains(entry.LineNumber))
            {
                rightPanel.Children.Add(HostsServicesTheme.CreatePill(
                    HostsServicesTheme.WarningBackground(this),
                    HostsServicesTheme.WarningForeground(this),
                    "Check"));
            }

            var delBtn = HostsServicesTheme.CreateIconButton("\uE74D", "Remove");
            delBtn.Click += (_, _) =>
            {
                _hostsEntries.Remove(entry);
                RenderHostsRules();
                NotifyStats();
            };
            rightPanel.Children.Add(delBtn);

            Grid.SetColumn(rightPanel, 3);
            row.Children.Add(rightPanel);

            _hostsRulesPanel.Children.Add(HostsServicesTheme.CreateCard(this, row, new Thickness(10, 6, 10, 6)));
        }
    }

    private void HandleAddEntry()
    {
        if (_addIpBox is null || _addHostsBox is null || _addCommentBox is null)
        {
            return;
        }

        string ip = _addIpBox.Text.Trim();
        string hostsRaw = _addHostsBox.Text.Trim();
        string comment = _addCommentBox.Text.Trim();

        if (!HostsFileService.IsValidIpAddress(ip))
        {
            _context.Workbench.ShowNotification("Invalid IP Address", $"'{ip}' is not a valid IPv4 or IPv6 address.", NotificationLevel.Warning);
            return;
        }

        List<string> hostnames = hostsRaw.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (hostnames.Count == 0)
        {
            _context.Workbench.ShowNotification("Hostname Required", "Enter at least one hostname (e.g. app.local).", NotificationLevel.Warning);
            return;
        }

        _hostsEntries.Add(new HostsEntry
        {
            LineNumber = _hostsEntries.Count + 1,
            IsBlankOrCommentOnly = false,
            IsEnabled = true,
            IpAddress = ip,
            Hostnames = hostnames,
            Comment = comment,
            IsModified = true
        });

        _addIpBox.Text = string.Empty;
        _addHostsBox.Text = string.Empty;
        _addCommentBox.Text = string.Empty;

        RenderHostsRules();
        NotifyStats();
    }

    private void HandleSaveHosts()
    {
        HostsSaveResult result = HostsFileService.SaveToFile(HostsFileService.DefaultHostsPath, _hostsEntries);
        switch (result.Status)
        {
            case HostsSaveStatus.Success:
                _needsAdminBanner = false;
                _context.Workbench.ShowNotification("Hosts Saved", result.Message, NotificationLevel.Success);
                RenderHostsRules();
                break;

            case HostsSaveStatus.AccessDeniedRequiresAdmin:
                _needsAdminBanner = true;
                _adminBannerMessage = result.Message;
                RenderHostsRules();
                _context.Workbench.ShowNotification("Admin Required", "Standard user cannot write directly to System32\\drivers\\etc\\hosts.", NotificationLevel.Warning);
                break;

            default:
                _context.Workbench.ShowNotification("Save Failed", result.Message, NotificationLevel.Error);
                break;
        }
    }

    private async Task HandleElevatedSaveAsync()
    {
        (bool success, string message) = await HostsFileService.LaunchElevatedSaveAsync(_hostsEntries, HostsFileService.DefaultHostsPath);
        if (success)
        {
            _needsAdminBanner = false;
            RenderHostsRules();
            _context.Workbench.ShowNotification("Hosts Saved (Elevated)", message, NotificationLevel.Success);
        }
        else
        {
            _context.Workbench.ShowNotification("Elevated Save", message, NotificationLevel.Warning);
        }
    }

    private async Task HandleFlushDnsAsync()
    {
        DnsFlushResult res = await HostsFileService.FlushDnsAsync();
        _context.Workbench.ShowNotification(
            res.Success ? "DNS Cache Flushed" : "DNS Flush Failed",
            res.Output,
            res.Success ? NotificationLevel.Success : NotificationLevel.Error);
    }

    // -------------------------------------------------------------------------
    // 2. WINDOWS SERVICES
    // -------------------------------------------------------------------------

    private Grid BuildServicesView()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter bar
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Sortable header
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Rows
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Detail footer

        // Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = "Search service display name or service name...",
            Text = _serviceSearch
        };
        searchBox.TextChanged += (_, _) =>
        {
            _serviceSearch = searchBox.Text;
            RenderServicesRows();
        };
        toolbar.Children.Add(searchBox);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var statusCombo = new ComboBox
        {
            ItemsSource = new[] { "All", "Running", "Stopped", "Paused" },
            SelectedIndex = (int)_serviceFilter,
            MinWidth = 110
        };
        statusCombo.SelectionChanged += (_, _) =>
        {
            _serviceFilter = (ServiceStatusFilter)Math.Max(0, statusCombo.SelectedIndex);
            RenderServicesRows();
        };
        right.Children.Add(statusCombo);

        var refreshBtn = HostsServicesTheme.CreateIconButton("\uE72C", "Refresh");
        refreshBtn.Click += async (_, _) => await RefreshServicesAsync();
        right.Children.Add(refreshBtn);

        var csvBtn = HostsServicesTheme.CreateIconButton("\uE792", "Export CSV");
        csvBtn.Click += async (_, _) => await ExportTextFileAsync("windows-services.csv", ".csv", "CSV File", WindowsServicesService.ExportServicesCsv(GetFilteredServices()));
        right.Children.Add(csvBtn);

        var jsonBtn = HostsServicesTheme.CreateIconButton("\uE943", "Export JSON");
        jsonBtn.Click += async (_, _) => await ExportTextFileAsync("windows-services.json", ".json", "JSON File", WindowsServicesService.ExportServicesJson(GetFilteredServices()));
        right.Children.Add(jsonBtn);

        Grid.SetColumn(right, 1);
        toolbar.Children.Add(right);
        grid.Children.Add(toolbar);

        // Sortable header
        var headerGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 4, 10, 4) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        headerGrid.Children.Add(CreateSortButton("Display Name", ServiceSortColumn.DisplayName));
        Button svcColBtn = CreateSortButton("Service Name", ServiceSortColumn.ServiceName);
        Grid.SetColumn(svcColBtn, 1);
        headerGrid.Children.Add(svcColBtn);
        Button statusColBtn = CreateSortButton("Status", ServiceSortColumn.Status);
        Grid.SetColumn(statusColBtn, 2);
        headerGrid.Children.Add(statusColBtn);

        _servicesCountText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = HostsServicesTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_servicesCountText, 3);
        headerGrid.Children.Add(_servicesCountText);

        Grid.SetRow(headerGrid, 1);
        grid.Children.Add(headerGrid);

        // List
        _servicesListPanel = new StackPanel { Spacing = 4 };
        var scroll = new ScrollViewer { Content = _servicesListPanel };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);

        // Detail footer
        _serviceDetailText = new TextBlock
        {
            Text = "Select a service to inspect StartType & BinaryPath (sc.exe qc).",
            FontSize = 11.5,
            FontFamily = HostsServicesTheme.MonospaceFont,
            Foreground = HostsServicesTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap
        };
        Border detailCard = HostsServicesTheme.CreateCard(this, _serviceDetailText, new Thickness(10, 6, 10, 6));
        Grid.SetRow(detailCard, 3);
        grid.Children.Add(detailCard);

        return grid;
    }

    private Button CreateSortButton(string title, ServiceSortColumn col)
    {
        string suffix = _serviceSort == col ? (_serviceSortAsc ? " ▲" : " ▼") : string.Empty;
        var btn = new Button
        {
            Content = $"{title}{suffix}",
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12
        };
        btn.Click += (_, _) =>
        {
            if (_serviceSort == col)
            {
                _serviceSortAsc = !_serviceSortAsc;
            }
            else
            {
                _serviceSort = col;
                _serviceSortAsc = true;
            }
            _servicesRoot = null;
            RenderActiveMode();
        };
        return btn;
    }

    private async Task RefreshServicesAsync()
    {
        _servicesLoading = true;
        try
        {
            _allServices = await WindowsServicesService.QueryServicesAsync();
            _servicesLoaded = true;
        }
        catch (Exception ex)
        {
            _context.Logger.Error("HostsServices", "Failed to query Windows services.", ex);
            _context.Workbench.ShowNotification("Services Query Failed", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _servicesLoading = false;
        }

        RenderServicesRows();
        NotifyStats();
    }

    private List<WindowsServiceItem> GetFilteredServices()
    {
        string q = _serviceSearch.Trim();
        IEnumerable<WindowsServiceItem> query = _allServices.Where(s =>
            (_serviceFilter == ServiceStatusFilter.All ||
             string.Equals(s.Status, _serviceFilter.ToString(), StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(q) ||
             s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             s.ServiceName.Contains(q, StringComparison.OrdinalIgnoreCase)));

        query = (_serviceSort, _serviceSortAsc) switch
        {
            (ServiceSortColumn.ServiceName, true) => query.OrderBy(s => s.ServiceName, StringComparer.OrdinalIgnoreCase),
            (ServiceSortColumn.ServiceName, false) => query.OrderByDescending(s => s.ServiceName, StringComparer.OrdinalIgnoreCase),
            (ServiceSortColumn.Status, true) => query.OrderBy(s => s.Status, StringComparer.OrdinalIgnoreCase),
            (ServiceSortColumn.Status, false) => query.OrderByDescending(s => s.Status, StringComparer.OrdinalIgnoreCase),
            (_, true) => query.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase),
            (_, false) => query.OrderByDescending(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
        };

        return query.ToList();
    }

    private void RenderServicesRows()
    {
        if (_servicesListPanel is null || _servicesCountText is null)
        {
            return;
        }

        List<WindowsServiceItem> filtered = GetFilteredServices();
        _servicesCountText.Text = $"{filtered.Count} / {_allServices.Count}";
        _servicesListPanel.Children.Clear();

        if (_servicesLoading)
        {
            _servicesListPanel.Children.Add(new TextBlock
            {
                Text = "Querying Windows services via sc.exe...",
                Foreground = HostsServicesTheme.SecondaryText(this)
            });
            return;
        }

        foreach (WindowsServiceItem svc in filtered.Take(350))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = svc.DisplayName,
                FontSize = 12.5,
                Foreground = HostsServicesTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var nameText = new TextBlock
            {
                Text = svc.ServiceName,
                FontFamily = HostsServicesTheme.MonospaceFont,
                FontSize = 12,
                Foreground = HostsServicesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);

            bool isRunning = string.Equals(svc.Status, "Running", StringComparison.OrdinalIgnoreCase);
            Border pill = HostsServicesTheme.CreatePill(
                isRunning ? HostsServicesTheme.SuccessBackground(this) : HostsServicesTheme.NeutralPillBackground(this),
                isRunning ? HostsServicesTheme.SuccessForeground(this) : HostsServicesTheme.SecondaryText(this),
                svc.Status);
            Grid.SetColumn(pill, 2);
            row.Children.Add(pill);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var copyBtn = HostsServicesTheme.CreateIconButton("\uE8C8", "Copy", "Copy service name");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(svc.ServiceName);
                _context.Workbench.ShowNotification("Copied", $"Copied '{svc.ServiceName}' to clipboard.", NotificationLevel.Info);
            };
            btns.Children.Add(copyBtn);

            var inspectBtn = HostsServicesTheme.CreateIconButton("\uE946", "Info", "Inspect StartType & BinaryPath");
            inspectBtn.Click += async (_, _) => await InspectServiceAsync(svc);
            btns.Children.Add(inspectBtn);

            Grid.SetColumn(btns, 3);
            row.Children.Add(btns);

            _servicesListPanel.Children.Add(HostsServicesTheme.CreateCard(this, row, new Thickness(10, 6, 10, 6)));
        }
    }

    private async Task InspectServiceAsync(WindowsServiceItem svc)
    {
        if (_serviceDetailText is null)
        {
            return;
        }

        _serviceDetailText.Text = $"Querying config for '{svc.ServiceName}'...";
        (string startType, string binaryPath) = await WindowsServicesService.QueryServiceConfigAsync(svc.ServiceName);
        svc.StartType = startType;
        svc.BinaryPath = binaryPath;
        _serviceDetailText.Text = $"{svc.DisplayName} ({svc.ServiceName})  |  Start: {startType}  |  Bin: {binaryPath}";
    }

    // -------------------------------------------------------------------------
    // 3. SCHEDULED TASKS
    // -------------------------------------------------------------------------

    private Grid BuildTasksView()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = "Search task name, path, or author...",
            Text = _taskSearch
        };
        searchBox.TextChanged += (_, _) =>
        {
            _taskSearch = searchBox.Text;
            RenderTasksRows();
        };
        toolbar.Children.Add(searchBox);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var statusCombo = new ComboBox
        {
            ItemsSource = new[] { "All", "Ready", "Running", "Disabled" },
            SelectedIndex = (int)_taskFilter,
            MinWidth = 110
        };
        statusCombo.SelectionChanged += (_, _) =>
        {
            _taskFilter = (TaskStatusFilter)Math.Max(0, statusCombo.SelectedIndex);
            RenderTasksRows();
        };
        right.Children.Add(statusCombo);

        var refreshBtn = HostsServicesTheme.CreateIconButton("\uE72C", "Refresh");
        refreshBtn.Click += async (_, _) => await RefreshTasksAsync();
        right.Children.Add(refreshBtn);

        var csvBtn = HostsServicesTheme.CreateIconButton("\uE792", "Export CSV");
        csvBtn.Click += async (_, _) => await ExportTextFileAsync("scheduled-tasks.csv", ".csv", "CSV File", WindowsServicesService.ExportTasksCsv(GetFilteredTasks()));
        right.Children.Add(csvBtn);

        Grid.SetColumn(right, 1);
        toolbar.Children.Add(right);
        grid.Children.Add(toolbar);

        // Header
        var headerGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 4, 10, 4) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        headerGrid.Children.Add(HostsServicesTheme.CreateSectionHeader(this, "TASK NAME"));
        TextBlock stH = HostsServicesTheme.CreateSectionHeader(this, "STATUS");
        Grid.SetColumn(stH, 1);
        headerGrid.Children.Add(stH);
        TextBlock nrH = HostsServicesTheme.CreateSectionHeader(this, "NEXT RUN");
        Grid.SetColumn(nrH, 2);
        headerGrid.Children.Add(nrH);
        TextBlock auH = HostsServicesTheme.CreateSectionHeader(this, "AUTHOR");
        Grid.SetColumn(auH, 3);
        headerGrid.Children.Add(auH);

        _tasksCountText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = HostsServicesTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_tasksCountText, 4);
        headerGrid.Children.Add(_tasksCountText);

        Grid.SetRow(headerGrid, 1);
        grid.Children.Add(headerGrid);

        _tasksListPanel = new StackPanel { Spacing = 4 };
        var scroll = new ScrollViewer { Content = _tasksListPanel };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);

        return grid;
    }

    private async Task RefreshTasksAsync()
    {
        _tasksLoading = true;
        try
        {
            _allTasks = await WindowsServicesService.QueryScheduledTasksAsync();
            _tasksLoaded = true;
        }
        catch (Exception ex)
        {
            _context.Logger.Error("HostsServices", "Failed to query scheduled tasks.", ex);
            _context.Workbench.ShowNotification("Tasks Query Failed", ex.Message, NotificationLevel.Error);
        }
        finally
        {
            _tasksLoading = false;
        }

        RenderTasksRows();
    }

    private List<ScheduledTaskItem> GetFilteredTasks()
    {
        string q = _taskSearch.Trim();
        return _allTasks
            .Where(t =>
                (_taskFilter == TaskStatusFilter.All ||
                 string.Equals(t.Status, _taskFilter.ToString(), StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(q) ||
                 t.TaskName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 t.TaskPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 t.Author.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void RenderTasksRows()
    {
        if (_tasksListPanel is null || _tasksCountText is null)
        {
            return;
        }

        List<ScheduledTaskItem> filtered = GetFilteredTasks();
        _tasksCountText.Text = $"{filtered.Count} / {_allTasks.Count}";
        _tasksListPanel.Children.Clear();

        if (_tasksLoading)
        {
            _tasksListPanel.Children.Add(new TextBlock
            {
                Text = "Querying scheduled tasks via schtasks.exe...",
                Foreground = HostsServicesTheme.SecondaryText(this)
            });
            return;
        }

        foreach (ScheduledTaskItem task in filtered.Take(300))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });

            var nameStack = new StackPanel { Spacing = 1 };
            nameStack.Children.Add(new TextBlock
            {
                Text = task.TaskName,
                FontSize = 12.5,
                Foreground = HostsServicesTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = task.TaskPath,
                FontSize = 10.5,
                FontFamily = HostsServicesTheme.MonospaceFont,
                Foreground = HostsServicesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            row.Children.Add(nameStack);

            bool isActive = string.Equals(task.Status, "Running", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(task.Status, "Ready", StringComparison.OrdinalIgnoreCase);
            Border pill = HostsServicesTheme.CreatePill(
                isActive ? HostsServicesTheme.SuccessBackground(this) : HostsServicesTheme.NeutralPillBackground(this),
                isActive ? HostsServicesTheme.SuccessForeground(this) : HostsServicesTheme.SecondaryText(this),
                string.IsNullOrWhiteSpace(task.Status) ? "Unknown" : task.Status);
            Grid.SetColumn(pill, 1);
            row.Children.Add(pill);

            var nextRun = new TextBlock
            {
                Text = task.NextRunTime,
                FontSize = 12,
                Foreground = HostsServicesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nextRun, 2);
            row.Children.Add(nextRun);

            var author = new TextBlock
            {
                Text = task.Author,
                FontSize = 12,
                Foreground = HostsServicesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(author, 3);
            row.Children.Add(author);

            _tasksListPanel.Children.Add(HostsServicesTheme.CreateCard(this, row, new Thickness(10, 6, 10, 6)));
        }
    }

    // -------------------------------------------------------------------------
    // HELPERS
    // -------------------------------------------------------------------------

    private void NotifyStats()
    {
        int activeRules = _hostsEntries.Count(e => !e.IsBlankOrCommentOnly && e.IsEnabled);
        int disabledRules = _hostsEntries.Count(e => !e.IsBlankOrCommentOnly && !e.IsEnabled);
        _onHostsStatsChanged?.Invoke(activeRules, disabledRules, _hostsIssues.Count);

        string servicesSummary = _servicesLoaded ? $"{_allServices.Count} services" : "ready";
        _updateStatusBar($"Hosts: {activeRules} rules · {servicesSummary}");
    }

    private async Task ExportTextFileAsync(string suggestedName, string singleDotExt, string fileTypeLabel, string content)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName)
        };
        // CRITICAL WinUI 3 rule: single-dot extension only!
        picker.FileTypeChoices.Add(fileTypeLabel, [singleDotExt]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        await File.WriteAllTextAsync(file.Path, content);
        _context.Workbench.ShowNotification("Exported", $"Saved '{Path.GetFileName(file.Path)}'.", NotificationLevel.Success);
    }
}

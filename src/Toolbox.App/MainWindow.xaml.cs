using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.App.Services;
using Toolbox.App.Views;
using Toolbox.Contracts;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace Toolbox.App;

public sealed partial class MainWindow : Window, IWorkbenchService
{
    private const string ExtensionsActivityId = "__host.extensions";
    private const string WelcomeTabId = "__host.welcome";
    private const string SettingsTabId = "__host.settings";
    private const string KeybindingsTabId = "__host.keybindings";
    private const string ActionConsoleTabId = "__host.actionConsole";

    private const string ThemeSettingKey = "theme";
    private const string EditorFontSizeKey = "editorFontSize";
    private const string SidebarPositionKey = "sidebarPosition";
    private const string AutoRestoreLayoutKey = "autoRestoreLayout";
    private const string SidebarVisibleKey = "sidebarVisible";
    private const string SidebarWidthKey = "sidebarWidth";
    private const string OutputVisibleKey = "outputPanelVisible";
    private const string SplitOpenKey = "splitOpen";
    private const string ActiveActivityKey = "activeActivityId";

    private readonly ExtensionLogger _logger = new();
    private readonly JsonSettingsStore _settings = new();
    private readonly NotificationHistoryService _notificationHistory = new();
    private readonly ActionHistoryService _actionHistory = new();
    private readonly EventBus _eventBus;
    private readonly CommandRegistry _commandRegistry;
    private readonly FileActionRegistry _fileActionRegistry;
    private readonly ExtensionScaffoldService _scaffoldService = new();
    private readonly ExtensionPackageService _packageService = new();
    private readonly WorkspaceProfileService _profileService;
    private readonly ExtensionManager _extensionManager;
    private readonly IntPtr _hwnd;

    private readonly List<ActivityBarContribution> _activities = new();
    private readonly Dictionary<string, UIElement> _cachedSidebarViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StatusBarItem> _statusBarItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _tabExtensionMap = new(StringComparer.OrdinalIgnoreCase);

    private readonly CommandPaletteOverlay _commandPalette;
    private readonly BottomPanelView _bottomPanelView;
    private readonly ExtensionsManagerView _extensionsManagerView;
    private readonly WelcomeView _welcomeView;
    private readonly SettingsStudioView _settingsStudioView;
    private readonly KeybindingsView _keybindingsView;
    private readonly ActionConsoleView _actionConsoleView;

    private FluentPalette _currentPalette = FluentPalette.DarkFluent;
    private string? _activeActivityId;
    private bool _sidebarVisible = true;
    private bool _sidebarOnRight;
    private bool _autoRestoreLayout = true;
    private double _lastSidebarWidth = 300;
    private bool _outputPanelVisible;
    private bool _splitOpen;
    private double _splitRatio = 0.5;
    private int _editorFontSize = 12;
    private int _errorLogCount;
    private int _warningLogCount;

    private bool _zenModeActive;
    private bool _preZenSidebarVisible = true;
    private bool _preZenOutputVisible;
    private bool _pendingChordCtrlK;
    private DateTimeOffset _chordCtrlKExpiresAt;

    private bool _isDraggingSidebarSplitter;
    private double _sidebarSplitterStartX;
    private double _sidebarSplitterStartWidth;

    private bool _isDraggingSplitSplitter;
    private double _splitSplitterStartX;
    private double _splitSplitterStartLeftWidth;

    public MainWindow()
    {
        InitializeComponent();

        _eventBus = new EventBus(_logger);
        _commandRegistry = new CommandRegistry(_logger, _actionHistory);
        _fileActionRegistry = new FileActionRegistry(_logger);
        _profileService = new WorkspaceProfileService(_settings);

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _extensionManager = new ExtensionManager(
            this,
            _commandRegistry,
            _eventBus,
            _settings,
            _logger,
            _hwnd,
            _fileActionRegistry,
            CleanupExtensionWorkbench);

        ConfigureWindowChrome();

        // Splitter resize cursors
        SidebarSplitter.Child = new ResizeSplitter { Background = new SolidColorBrush(Colors.Transparent) };
        SplitWorkbenchSplitter.Child = new ResizeSplitter { Background = new SolidColorBrush(Colors.Transparent) };

        // Host Views
        _commandPalette = new CommandPaletteOverlay(
            _commandRegistry,
            GetOpenTabQuickItems,
            () => _currentPalette,
            ExecuteCommandFromPalette,
            FocusTab);
        OverlayHost.Children.Add(_commandPalette);

        _bottomPanelView = new BottomPanelView(
            _logger,
            _notificationHistory,
            () => _currentPalette,
            () => SetOutputPanelVisible(false));
        OutputPanelContainer.Child = _bottomPanelView;

        _extensionsManagerView = new ExtensionsManagerView(
            _extensionManager,
            _commandRegistry,
            _packageService,
            _profileService,
            () => _currentPalette,
            OpenExtensionsFolder,
            ReloadExtensionsLive,
            LaunchExtensionScaffoldWizard,
            InstallExtensionPackageFromPicker,
            ExportExtensionPackageToPicker,
            UninstallUserExtensionLive,
            MoveExtensionOrder);

        _welcomeView = new WelcomeView(
            () => _extensionManager.Extensions,
            () => _activities.AsReadOnly(),
            _profileService,
            () => _currentPalette,
            _extensionManager.PrimaryExtensionsFolder,
            LaunchActivityFromWelcome,
            () => _commandPalette.Show(commandMode: true),
            () => OpenSidebar(ExtensionsActivityId),
            OpenSettingsStudioTab,
            OpenKeybindingsTab,
            LaunchExtensionScaffoldWizard,
            InstallExtensionPackageFromPicker,
            ShowProfileSwitcherDialog,
            OpenExtensionsFolder,
            ReloadExtensionsLive);

        _keybindingsView = new KeybindingsView(
            _commandRegistry,
            () => _currentPalette,
            ExecuteCommandFromPalette);

        _actionConsoleView = new ActionConsoleView(
            _commandRegistry,
            _actionHistory,
            () => _currentPalette);

        _settingsStudioView = new SettingsStudioView(
            _settings,
            _extensionManager,
            _profileService,
            () => _currentPalette,
            () => _editorFontSize,
            () => _sidebarOnRight,
            () => _autoRestoreLayout,
            themeId => ApplyTheme(themeId, persist: true),
            size =>
            {
                _editorFontSize = size;
                _bottomPanelView.SetFontSize(size);
                _settings.Set(ExtensionManager.HostSettingsId, EditorFontSizeKey, size);
            },
            onRight => ApplySidebarPosition(onRight, persist: true),
            autoRestore =>
            {
                _autoRestoreLayout = autoRestore;
                _settings.Set(ExtensionManager.HostSettingsId, AutoRestoreLayoutKey, autoRestore);
            },
            () => SetSplitPaneOpen(!_splitOpen, persist: true),
            ReloadExtensionsLive,
            OpenExtensionsFolder,
            InstallExtensionPackageFromPicker);

        // Live event subscriptions
        _logger.EntryLogged += OnLoggerEntryLogged;
        _notificationHistory.NotificationRecorded += OnNotificationRecorded;
        _notificationHistory.Cleared += OnNotificationsCleared;
        _extensionManager.ExtensionsChanged += OnExtensionsChanged;
        _commandRegistry.CommandsChanged += OnCommandsChanged;
        _profileService.ProfileOrLayoutChanged += OnProfileOrLayoutChanged;
        _actionHistory.EntryRecorded += OnActionHistoryChanged;
        _actionHistory.HistoryCleared += OnActionHistoryCleared;

        RegisterKeyboardShortcuts();

        // Restore persisted preferences & session layout
        _autoRestoreLayout = _settings.Get(ExtensionManager.HostSettingsId, AutoRestoreLayoutKey, true);
        _editorFontSize = Math.Clamp(_settings.Get(ExtensionManager.HostSettingsId, EditorFontSizeKey, 12), 10, 20);
        _bottomPanelView.SetFontSize(_editorFontSize);

        var savedTheme = _settings.Get(ExtensionManager.HostSettingsId, ThemeSettingKey, "Dark Fluent");
        ApplyTheme(FluentPalette.ParseThemeId(savedTheme), persist: false);

        var savedSide = _settings.Get(ExtensionManager.HostSettingsId, SidebarPositionKey, "Left");
        _sidebarOnRight = string.Equals(savedSide, "Right", StringComparison.OrdinalIgnoreCase);

        if (_autoRestoreLayout)
        {
            _sidebarVisible = _settings.Get(ExtensionManager.HostSettingsId, SidebarVisibleKey, true);
            _lastSidebarWidth = Math.Clamp(_settings.Get(ExtensionManager.HostSettingsId, SidebarWidthKey, 300.0), 220, 560);
            _outputPanelVisible = _settings.Get(ExtensionManager.HostSettingsId, OutputVisibleKey, false);
            _splitOpen = _settings.Get(ExtensionManager.HostSettingsId, SplitOpenKey, false);
        }

        RegisterHostCommands();

        _logger.Info("Host", "WinUI Toolbox starting...");
        _extensionManager.DiscoverAndLoadAll();

        ApplySidebarPosition(_sidebarOnRight, persist: false);
        RebuildActivityBar();
        UpdateExtensionsStatusBadge();

        OpenWelcomeTab();

        var savedActivity = _autoRestoreLayout
            ? _settings.Get<string>(ExtensionManager.HostSettingsId, ActiveActivityKey)
            : null;

        if (!string.IsNullOrWhiteSpace(savedActivity) &&
            (string.Equals(savedActivity, ExtensionsActivityId, StringComparison.OrdinalIgnoreCase) ||
             _activities.Any(a => string.Equals(a.Id, savedActivity, StringComparison.OrdinalIgnoreCase))))
        {
            SelectActivity(savedActivity, ensureSidebarOpen: _sidebarVisible);
        }
        else if (_activities.Count > 0)
        {
            SelectActivity(_activities[0].Id, ensureSidebarOpen: _sidebarVisible);
        }
        else
        {
            SelectActivity(ExtensionsActivityId, ensureSidebarOpen: _sidebarVisible);
        }

        SetSidebarVisible(_sidebarVisible, persist: false);
        SetOutputPanelVisible(_outputPanelVisible, persist: false);
        SetSplitPaneOpen(_splitOpen, persist: false);

        TitleBarContainer.SizeChanged += (_, _) => UpdateTitleBarInteractiveRegions();
        TitleBarRightControls.SizeChanged += (_, _) => UpdateTitleBarInteractiveRegions();
        RootGrid.Loaded += (_, _) => UpdateTitleBarInteractiveRegions();
        Closed += OnWindowClosed;

        _logger.Info("Host", "WinUI Toolbox ready.");
    }

    // =========================================================================
    // IWorkbenchService Implementation
    // =========================================================================

    public void RegisterActivityBarItem(ActivityBarContribution item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            throw new ArgumentException("ActivityBarContribution.Id cannot be empty.", nameof(item));
        }

        DispatchOnUIThread(() =>
        {
            _activities.RemoveAll(a => string.Equals(a.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            _activities.Add(item);
            _activities.Sort((a, b) =>
            {
                var orderCmp = a.Order.CompareTo(b.Order);
                return orderCmp != 0 ? orderCmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            _cachedSidebarViews.Remove(item.Id);
            RebuildActivityBar();
            _welcomeView.Refresh();
            _logger.Info("Workbench", $"Registered Activity Bar item '{item.Title}' ({item.Id}, order {item.Order}).");
        });
    }

    public void OpenTab(TabDescriptor tab) => OpenTabCore(tab, inSplitPane: false);

    public void OpenTabInSplit(TabDescriptor tab) => OpenTabCore(tab, inSplitPane: true);

    public void CloseTab(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            return;
        }

        DispatchOnUIThread(() =>
        {
            RemoveTabFromView(MainTabView, tabId);
            RemoveTabFromView(SplitTabView, tabId);
            _tabExtensionMap.Remove(tabId);
            UpdateEmptyTabsOverlays();
        });
    }

    public void UpdateTabTitle(string tabId, string title, string? tooltip = null)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            return;
        }

        DispatchOnUIThread(() =>
        {
            var match = FindTabItem(tabId);
            if (match is null)
            {
                return;
            }

            match.Value.Tab.Header = title;
            if (!string.IsNullOrWhiteSpace(tooltip))
            {
                ToolTipService.SetToolTip(match.Value.Tab, tooltip);
            }
        });
    }

    public void FocusTab(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
        {
            return;
        }

        DispatchOnUIThread(() =>
        {
            var match = FindTabItem(tabId);
            if (match is null)
            {
                return;
            }

            if (ReferenceEquals(match.Value.Host, SplitTabView) && !_splitOpen)
            {
                SetSplitPaneOpen(true, persist: true);
            }

            match.Value.Host.SelectedItem = match.Value.Tab;
            UpdateEmptyTabsOverlays();
        });
    }

    public IReadOnlyList<string> GetOpenTabIds()
    {
        var ids = new List<string>();
        foreach (var item in MainTabView.TabItems.OfType<TabViewItem>())
        {
            if (item.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }
        foreach (var item in SplitTabView.TabItems.OfType<TabViewItem>())
        {
            if (item.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }
        return ids;
    }

    public void CopyToClipboard(string text)
    {
        DispatchOnUIThread(() =>
        {
            try
            {
                var dp = new DataPackage();
                dp.SetText(text ?? string.Empty);
                Clipboard.SetContent(dp);
            }
            catch (Exception ex)
            {
                _logger.Warning("Clipboard", $"Failed to copy text to clipboard: {ex.Message}");
            }
        });
    }

    public string GetActiveThemeName() => _currentPalette.DisplayName;

    public void ShowNotification(string title, string message, NotificationLevel level = NotificationLevel.Info)
    {
        _notificationHistory.Record(title, message, level);

        DispatchOnUIThread(() =>
        {
            var severity = level switch
            {
                NotificationLevel.Success => InfoBarSeverity.Success,
                NotificationLevel.Warning => InfoBarSeverity.Warning,
                NotificationLevel.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational
            };

            var infoBar = new InfoBar
            {
                Title = title,
                Message = message,
                Severity = severity,
                IsOpen = true,
                IsClosable = true
            };

            infoBar.Closed += (_, _) =>
            {
                NotificationHost.Children.Remove(infoBar);
                if (NotificationHost.Children.Count == 0)
                {
                    NotificationHost.Visibility = Visibility.Collapsed;
                }
            };

            while (NotificationHost.Children.Count >= 4)
            {
                NotificationHost.Children.RemoveAt(0);
            }

            NotificationHost.Children.Add(infoBar);
            NotificationHost.Visibility = Visibility.Visible;

            if (level is NotificationLevel.Info or NotificationLevel.Success)
            {
                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromSeconds(5);
                timer.IsRepeating = false;
                timer.Tick += (_, _) => infoBar.IsOpen = false;
                timer.Start();
            }
        });
    }

    public void SetStatusBarItem(StatusBarItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            return;
        }

        DispatchOnUIThread(() =>
        {
            _statusBarItems[item.Id] = item;
            RebuildStatusBarItems();
        });
    }

    public void RemoveStatusBarItem(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        DispatchOnUIThread(() =>
        {
            if (_statusBarItems.Remove(id))
            {
                RebuildStatusBarItems();
            }
        });
    }

    public void OpenSidebar(string activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId))
        {
            return;
        }

        DispatchOnUIThread(() => SelectActivity(activityId, ensureSidebarOpen: true));
    }

    public void DispatchOnUIThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => action());
        }
    }

    // =========================================================================
    // Hot-Unload Cleanup & Extension Lifecycle
    // =========================================================================

    private void CleanupExtensionWorkbench(string extensionId)
    {
        DispatchOnUIThread(() =>
        {
            var removedActivities = _activities
                .Where(a => string.Equals(a.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.Id)
                .ToList();

            foreach (var actId in removedActivities)
            {
                _cachedSidebarViews.Remove(actId);
            }

            _activities.RemoveAll(a => string.Equals(a.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase));

            var statusKeys = _statusBarItems
                .Where(kvp => string.Equals(kvp.Value.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase))
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var key in statusKeys)
            {
                _statusBarItems.Remove(key);
            }

            var tabIds = _tabExtensionMap
                .Where(kvp => string.Equals(kvp.Value, extensionId, StringComparison.OrdinalIgnoreCase))
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var tabId in tabIds)
            {
                RemoveTabFromView(MainTabView, tabId);
                RemoveTabFromView(SplitTabView, tabId);
                _tabExtensionMap.Remove(tabId);
            }

            if (removedActivities.Contains(_activeActivityId ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                SelectActivity(ExtensionsActivityId, ensureSidebarOpen: _sidebarVisible);
            }

            RebuildActivityBar();
            RebuildStatusBarItems();
            UpdateEmptyTabsOverlays();
        });
    }

    private void OnExtensionsChanged()
    {
        DispatchOnUIThread(() =>
        {
            RebuildActivityBar();
            UpdateExtensionsStatusBadge();
            _extensionsManagerView.Refresh();
            _welcomeView.Refresh();
            _settingsStudioView.Refresh();
        });
    }

    private void ReloadExtensionsLive()
    {
        try
        {
            _extensionManager.ReloadAll();
            var loaded = _extensionManager.Extensions.Count(e => e.Status == ExtensionLoadStatus.Loaded);
            ShowNotification("Extensions Reloaded", $"Hot-reloaded {loaded} active extension(s) live.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _logger.Error("Host", "Live extension reload failed.", ex);
            ShowNotification("Reload Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async void LaunchExtensionScaffoldWizard()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        await ExtensionScaffoldDialog.ShowAsync(
            RootGrid.XamlRoot,
            _currentPalette.BaseElementTheme,
            _scaffoldService,
            ReloadExtensionsLive,
            ShowNotification);
    }

    private async void InstallExtensionPackageFromPicker()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                CommitButtonText = "Install Extension"
            };
            picker.FileTypeFilter.Add(".tbx");
            picker.FileTypeFilter.Add(".zip");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            var result = _packageService.InstallExtensionPackage(file.Path, overwriteExisting: true);
            if (!result.Success)
            {
                _logger.Error("PackageInstaller", result.ErrorMessage ?? "Install failed.");
                ShowNotification("Install Failed", result.ErrorMessage ?? "Could not install extension package.", NotificationLevel.Error);
                return;
            }

            _logger.Info("PackageInstaller",
                $"Installed '{result.Manifest!.Name}' ({result.Manifest.Id}) v{result.Manifest.Version} ({result.FileCount} file(s)) to '{result.TargetPath}'.");

            // Ensure enabled and hot-reload live with zero restart!
            _extensionManager.SetExtensionEnabled(result.Manifest.Id, enabled: true);
            _extensionManager.ReloadAll();

            ShowNotification(
                "Extension Installed & Activated",
                $"Hot-installed '{result.Manifest.Name}' v{result.Manifest.Version} with zero restart.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _logger.Error("PackageInstaller", "Error installing .tbx/.zip package.", ex);
            ShowNotification("Install Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async void ExportExtensionPackageToPicker(ExtensionDescriptor ext)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{ExtensionPackageService.SanitizeFolderName(ext.Manifest.Id)}-{ext.Manifest.Version}"
            };
            picker.FileTypeChoices.Add("WinUI Toolbox Extension (.tbx)", new List<string> { ".tbx" });
            picker.FileTypeChoices.Add("ZIP Archive (.zip)", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var result = _packageService.ExportExtensionPackage(ext.Directory, file.Path);
            if (!result.Success)
            {
                _logger.Error("PackageExporter", result.ErrorMessage ?? "Export failed.");
                ShowNotification("Export Failed", result.ErrorMessage ?? "Could not export extension.", NotificationLevel.Error);
                return;
            }

            _logger.Info("PackageExporter", $"Exported '{ext.Manifest.Name}' ({result.FileCount} file(s)) to '{result.TargetPath}'.");
            ShowNotification(
                "Extension Exported",
                $"Saved {ext.Manifest.Name} ({result.FileCount} files) to {Path.GetFileName(result.TargetPath)}.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _logger.Error("PackageExporter", $"Error exporting '{ext.Manifest.Id}'.", ex);
            ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void UninstallUserExtensionLive(ExtensionDescriptor ext)
    {
        try
        {
            _extensionManager.SetExtensionEnabledLive(ext.Manifest.Id, enabled: false);
            var result = _packageService.UninstallUserExtension(ext.Directory);
            if (!result.Success)
            {
                ShowNotification("Uninstall Failed", result.ErrorMessage ?? "Could not uninstall extension.", NotificationLevel.Error);
                return;
            }

            _extensionManager.SetExtensionEnabled(ext.Manifest.Id, enabled: true);
            _extensionManager.ReloadAll();
            ShowNotification("Extension Uninstalled", $"Removed '{ext.Manifest.Name}' from user extensions.", NotificationLevel.Info);
        }
        catch (Exception ex)
        {
            _logger.Error("PackageInstaller", $"Failed to uninstall '{ext.Manifest.Id}'.", ex);
            ShowNotification("Uninstall Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void MoveExtensionOrder(string extensionId, int delta)
    {
        _profileService.MoveExtensionOrder(extensionId, delta, _activities);
    }

    private void OnProfileOrLayoutChanged()
    {
        DispatchOnUIThread(() =>
        {
            RebuildActivityBar();
            UpdateExtensionsStatusBadge();
            _extensionsManagerView.Refresh();
            _welcomeView.Refresh();
            _settingsStudioView.Refresh();
        });
    }

    private async void ShowProfileSwitcherDialog()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        var palette = _currentPalette;
        var loadedCount = _extensionManager.Extensions.Count(e => e.Status == ExtensionLoadStatus.Loaded);
        var stack = new StackPanel { Spacing = 8, MinWidth = 420 };
        stack.Children.Add(new TextBlock
        {
            Text = "Choose a Workspace Profile to focus the Activity Bar rail (all extension commands remain available in Command Palette):",
            FontSize = 12.5,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        });

        ContentDialog? dialog = null;

        foreach (var profile in WorkspaceProfileService.BuiltInProfiles)
        {
            var isActive = string.Equals(profile.Id, _profileService.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
            var itemBorder = new Border
            {
                Background = palette.CardBackground,
                BorderBrush = isActive ? palette.AccentBrush : palette.CardBorder,
                BorderThickness = new Thickness(isActive ? 2 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9)
            };

            var bStack = new StackPanel { Spacing = 3 };
            bStack.Children.Add(new TextBlock
            {
                Text = (profile.IncludesAll ? $"{profile.Name} ({loadedCount})" : profile.Name) + (isActive ? "  ✓ Active" : ""),
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = isActive ? palette.AccentBrush : palette.TextPrimary
            });
            bStack.Children.Add(new TextBlock
            {
                Text = profile.Description,
                FontSize = 11.5,
                Foreground = palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            itemBorder.Child = bStack;

            var btn = new Button
            {
                Content = itemBorder,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var capturedId = profile.Id;
            var capturedName = profile.Name;
            btn.Click += (_, _) =>
            {
                _profileService.SetActiveProfile(capturedId);
                ShowNotification("Workspace Profile", $"Switched Activity Bar profile to '{capturedName}'.", NotificationLevel.Info);
                dialog?.Hide();
            };
            stack.Children.Add(btn);
        }

        dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = _currentPalette.BaseElementTheme,
            Title = "Switch Workspace Profile",
            CloseButtonText = "Close",
            Content = stack
        };

        await dialog.ShowAsync();
    }

    // =========================================================================
    // Tab & Split Workbench Engine
    // =========================================================================

    private void OpenTabCore(TabDescriptor tab, bool inSplitPane)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (string.IsNullOrWhiteSpace(tab.Id))
        {
            tab.Id = Guid.NewGuid().ToString("N");
        }

        DispatchOnUIThread(() =>
        {
            if (inSplitPane && !_splitOpen)
            {
                SetSplitPaneOpen(true, persist: true);
            }

            if (tab.ReuseExisting)
            {
                var existing = FindTabItem(tab.Id);
                if (existing is not null)
                {
                    existing.Value.Tab.Header = tab.Title;
                    if (!string.IsNullOrWhiteSpace(tab.Tooltip))
                    {
                        ToolTipService.SetToolTip(existing.Value.Tab, tab.Tooltip);
                    }

                    if (inSplitPane && ReferenceEquals(existing.Value.Host, MainTabView))
                    {
                        MoveTabItem(existing.Value.Tab, MainTabView, SplitTabView);
                    }
                    else
                    {
                        existing.Value.Host.SelectedItem = existing.Value.Tab;
                    }

                    UpdateEmptyTabsOverlays();
                    return;
                }
            }

            UIElement content;
            try
            {
                content = tab.ContentFactory?.Invoke()
                    ?? new TextBlock { Text = "Empty tab content", Margin = new Thickness(16) };
            }
            catch (Exception ex)
            {
                _logger.Error("Workbench", $"Failed to create content for tab '{tab.Title}' ({tab.Id}).", ex);
                ShowNotification("Tab Error", $"Could not open '{tab.Title}': {ex.Message}", NotificationLevel.Error);
                return;
            }

            var tabItem = new TabViewItem
            {
                Header = tab.Title,
                Tag = tab.Id,
                IsClosable = tab.CanClose,
                Content = content
            };

            if (!string.IsNullOrWhiteSpace(tab.IconGlyph))
            {
                tabItem.IconSource = new FontIconSource
                {
                    FontFamily = ThemeHelper.IconFont,
                    Glyph = tab.IconGlyph
                };
            }

            if (!string.IsNullOrWhiteSpace(tab.Tooltip))
            {
                ToolTipService.SetToolTip(tabItem, tab.Tooltip);
            }

            _tabExtensionMap[tab.Id] = tab.ExtensionId;

            var targetView = inSplitPane ? SplitTabView : MainTabView;
            targetView.TabItems.Add(tabItem);
            targetView.SelectedItem = tabItem;
            UpdateEmptyTabsOverlays();
        });
    }

    private (TabView Host, TabViewItem Tab)? FindTabItem(string tabId)
    {
        foreach (var item in MainTabView.TabItems.OfType<TabViewItem>())
        {
            if (string.Equals(item.Tag as string, tabId, StringComparison.OrdinalIgnoreCase))
            {
                return (MainTabView, item);
            }
        }
        foreach (var item in SplitTabView.TabItems.OfType<TabViewItem>())
        {
            if (string.Equals(item.Tag as string, tabId, StringComparison.OrdinalIgnoreCase))
            {
                return (SplitTabView, item);
            }
        }
        return null;
    }

    private static void RemoveTabFromView(TabView view, string tabId)
    {
        var match = view.TabItems
            .OfType<TabViewItem>()
            .FirstOrDefault(t => string.Equals(t.Tag as string, tabId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            view.TabItems.Remove(match);
        }
    }

    private void MoveTabItem(TabViewItem tab, TabView source, TabView target)
    {
        source.TabItems.Remove(tab);
        target.TabItems.Add(tab);
        target.SelectedItem = tab;
        UpdateEmptyTabsOverlays();
    }

    private void SetSplitPaneOpen(bool open, bool persist = true)
    {
        _splitOpen = open;
        if (open)
        {
            PrimaryEditorColumn.Width = new GridLength(_splitRatio, GridUnitType.Star);
            SplitDividerColumn.Width = new GridLength(4);
            SplitEditorColumn.Width = new GridLength(1.0 - _splitRatio, GridUnitType.Star);
            SplitWorkbenchSplitter.Visibility = Visibility.Visible;
            SplitPaneContainer.Visibility = Visibility.Visible;
            StatusSplitText.Text = "Split: On";
        }
        else
        {
            // Migrate any tabs from split pane back into primary pane so nothing is lost
            var splitTabs = SplitTabView.TabItems.OfType<TabViewItem>().ToList();
            foreach (var tab in splitTabs)
            {
                SplitTabView.TabItems.Remove(tab);
                MainTabView.TabItems.Add(tab);
                MainTabView.SelectedItem = tab;
            }

            PrimaryEditorColumn.Width = new GridLength(1, GridUnitType.Star);
            SplitDividerColumn.Width = new GridLength(0);
            SplitEditorColumn.Width = new GridLength(0);
            SplitWorkbenchSplitter.Visibility = Visibility.Collapsed;
            SplitPaneContainer.Visibility = Visibility.Collapsed;
            StatusSplitText.Text = "Split";
        }

        UpdateEmptyTabsOverlays();

        if (persist)
        {
            _settings.Set(ExtensionManager.HostSettingsId, SplitOpenKey, open);
        }
    }

    private void MoveActiveTabBetweenPanes()
    {
        if (MainTabView.SelectedItem is TabViewItem primaryTab)
        {
            if (!_splitOpen)
            {
                SetSplitPaneOpen(true, persist: true);
            }
            MoveTabItem(primaryTab, MainTabView, SplitTabView);
        }
        else if (_splitOpen && SplitTabView.SelectedItem is TabViewItem splitTab)
        {
            MoveTabItem(splitTab, SplitTabView, MainTabView);
        }
    }

    private IReadOnlyList<OpenTabQuickItem> GetOpenTabQuickItems()
    {
        var items = new List<OpenTabQuickItem>();
        void Collect(TabView view, string paneLabel)
        {
            foreach (var t in view.TabItems.OfType<TabViewItem>())
            {
                var id = t.Tag as string ?? string.Empty;
                var title = t.Header?.ToString() ?? id;
                var glyph = (t.IconSource as FontIconSource)?.Glyph;
                items.Add(new OpenTabQuickItem(id, title, paneLabel, glyph));
            }
        }
        Collect(MainTabView, "Primary");
        if (_splitOpen)
        {
            Collect(SplitTabView, "Split");
        }
        return items;
    }

    // =========================================================================
    // Window Chrome, 4-Theme Engine, Sidebar Position, Shortcuts
    // =========================================================================

    private void ConfigureWindowChrome()
    {
        Title = "WinUI Toolbox";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);

        AppWindow.Title = "WinUI Toolbox";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Toolbox.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
        AppWindow.Resize(new SizeInt32(1400, 880));

        try
        {
            var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            if (displayArea is not null)
            {
                var work = displayArea.WorkArea;
                var x = work.X + Math.Max(0, (work.Width - AppWindow.Size.Width) / 2);
                var y = work.Y + Math.Max(0, (work.Height - AppWindow.Size.Height) / 2);
                AppWindow.Move(new PointInt32(x, y));
            }
        }
        catch
        {
            // Ignore centering failures on unusual displays.
        }
    }

    private void UpdateTitleBarInteractiveRegions()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        try
        {
            var scale = RootGrid.XamlRoot.RasterizationScale;

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var rightInsetDip = AppWindow.TitleBar.RightInset / scale;
                TitleBarRightControls.Margin = new Thickness(0, 0, Math.Max(140, rightInsetDip + 8), 0);
            }

            var rects = new List<RectInt32>();
            AddPassthroughRect(CommandPaletteTriggerButton, scale, rects);
            AddPassthroughRect(TitleBarRightControls, scale, rects);

            if (rects.Count > 0)
            {
                var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
                nonClient.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
            }
        }
        catch
        {
            // Ignore transient layout measurements.
        }
    }

    private static void AddPassthroughRect(FrameworkElement element, double scale, List<RectInt32> target)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || element.Visibility != Visibility.Visible)
        {
            return;
        }

        var transform = element.TransformToVisual(null);
        var bounds = transform.TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        target.Add(new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale)));
    }

    private void ApplyTheme(WorkbenchThemeId themeId, bool persist)
    {
        var palette = FluentPalette.ForThemeId(themeId);
        _currentPalette = palette;

        RootGrid.RequestedTheme = palette.BaseElementTheme;
        RootGrid.Background = palette.RootBackground;

        try
        {
            SystemBackdrop = palette.UseMicaBackdrop ? new MicaBackdrop() : null;
        }
        catch
        {
            SystemBackdrop = null;
        }

        ActivityBarBorder.Background = palette.ActivityBarBackground;
        ActivityBarBorder.BorderBrush = palette.DividerBrush;
        SidebarContainer.Background = palette.SidebarBackground;
        SidebarContainer.BorderBrush = palette.DividerBrush;
        SidebarHeaderBorder.BorderBrush = palette.DividerBrush;
        WorkbenchGrid.BorderBrush = palette.DividerBrush;
        SplitPaneContainer.BorderBrush = palette.DividerBrush;
        OutputPanelContainer.Background = palette.ActivityBarBackground;
        OutputPanelContainer.BorderBrush = palette.DividerBrush;
        StatusBarBorder.Background = palette.StatusBarBackground;
        StatusBarBorder.BorderBrush = palette.DividerBrush;
        ExtensionsActiveIndicator.Background = palette.AccentBrush;

        var isDark = palette.BaseElementTheme == ElementTheme.Dark;
        ThemeToggleIcon.Glyph = isDark ? "\uE706" : "\uE708";
        StatusThemeIcon.Glyph = isDark ? "\uE708" : "\uE706";
        StatusThemeText.Text = palette.DisplayName;

        UpdateCaptionButtonColors(isDark);
        RebuildActivityBar();
        _welcomeView.Refresh();
        _extensionsManagerView.Refresh();
        _settingsStudioView.Refresh();
        _keybindingsView.Refresh();
        _actionConsoleView.Refresh();
        _bottomPanelView.RefreshTheme();

        if (persist)
        {
            _settings.Set(ExtensionManager.HostSettingsId, ThemeSettingKey, palette.DisplayName);
        }
    }

    private void CycleTheme()
    {
        var next = (WorkbenchThemeId)(((int)_currentPalette.ThemeId + 1) % FluentPalette.AllThemes.Count);
        ApplyTheme(next, persist: true);
    }

    private void ApplySidebarPosition(bool onRight, bool persist)
    {
        _sidebarOnRight = onRight;

        if (!onRight)
        {
            // Col0=ActivityBar, Col1=Sidebar, Col2=Splitter, Col3=Main
            Grid.SetColumn(ActivityBarBorder, 0);
            Grid.SetColumn(SidebarContainer, 1);
            Grid.SetColumn(SidebarSplitter, 2);
            Grid.SetColumn(MainAreaGrid, 3);

            ActivityBarBorder.BorderThickness = new Thickness(0, 0, 1, 0);
            SidebarContainer.BorderThickness = new Thickness(0, 0, 1, 0);
            ExtensionsActiveIndicator.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            // Col0=Main, Col1=Splitter, Col2=Sidebar, Col3=ActivityBar
            Grid.SetColumn(MainAreaGrid, 0);
            Grid.SetColumn(SidebarSplitter, 1);
            Grid.SetColumn(SidebarContainer, 2);
            Grid.SetColumn(ActivityBarBorder, 3);

            ActivityBarBorder.BorderThickness = new Thickness(1, 0, 0, 0);
            SidebarContainer.BorderThickness = new Thickness(1, 0, 0, 0);
            ExtensionsActiveIndicator.HorizontalAlignment = HorizontalAlignment.Right;
        }

        UpdateWorkbenchColumnWidths();
        RebuildActivityBar();

        if (persist)
        {
            _settings.Set(ExtensionManager.HostSettingsId, SidebarPositionKey, onRight ? "Right" : "Left");
        }
    }

    private void UpdateWorkbenchColumnWidths()
    {
        var sideW = _sidebarVisible ? new GridLength(Math.Clamp(_lastSidebarWidth, 220, 560)) : new GridLength(0);
        var splitW = _sidebarVisible ? new GridLength(4) : new GridLength(0);

        if (!_sidebarOnRight)
        {
            Col0.Width = new GridLength(48);
            Col1.Width = sideW;
            Col2.Width = splitW;
            Col3.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            Col0.Width = new GridLength(1, GridUnitType.Star);
            Col1.Width = splitW;
            Col2.Width = sideW;
            Col3.Width = new GridLength(48);
        }
    }

    private void UpdateCaptionButtonColors(bool isDark)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0xF0, 0xF0, 0xF0);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x16, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x28, 0x00, 0x00, 0x00);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x77, 0x00, 0x00, 0x00);
        }
    }

    private void RegisterKeyboardShortcuts()
    {
        AddAccelerator(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _commandPalette.Toggle(commandMode: true));
        AddAccelerator(VirtualKey.P, VirtualKeyModifiers.Control, () => _commandPalette.Toggle(commandMode: false));
        AddAccelerator(VirtualKey.F1, VirtualKeyModifiers.None, () => _commandPalette.Toggle(commandMode: true));
        AddAccelerator(VirtualKey.B, VirtualKeyModifiers.Control, () => SetSidebarVisible(!_sidebarVisible, persist: true));
        AddAccelerator(VirtualKey.J, VirtualKeyModifiers.Control, () => SetOutputPanelVisible(!_outputPanelVisible, persist: true));
        AddAccelerator(VirtualKey.X, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => OpenSidebar(ExtensionsActivityId));
        AddAccelerator(VirtualKey.W, VirtualKeyModifiers.Control, CloseActiveClosableTab);
        AddAccelerator((VirtualKey)220, VirtualKeyModifiers.Control, () => SetSplitPaneOpen(!_splitOpen, persist: true)); // Ctrl+\
        AddAccelerator((VirtualKey)188, VirtualKeyModifiers.Control, OpenSettingsStudioTab); // Ctrl+,
        AddAccelerator(VirtualKey.K, VirtualKeyModifiers.Control, BeginCtrlKChord);

        RootGrid.PreviewKeyDown += (_, e) =>
        {
            if (_pendingChordCtrlK)
            {
                if (DateTimeOffset.UtcNow <= _chordCtrlKExpiresAt)
                {
                    if (e.Key == VirtualKey.Z)
                    {
                        _pendingChordCtrlK = false;
                        SetZenMode(!_zenModeActive);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == VirtualKey.S)
                    {
                        _pendingChordCtrlK = false;
                        OpenKeybindingsTab();
                        e.Handled = true;
                        return;
                    }
                }
                if (e.Key != VirtualKey.Control && e.Key != VirtualKey.LeftControl && e.Key != VirtualKey.RightControl && e.Key != VirtualKey.K)
                {
                    _pendingChordCtrlK = false;
                }
            }

            if (e.Key == VirtualKey.Escape)
            {
                if (_commandPalette.IsOpen)
                {
                    _commandPalette.Hide();
                    e.Handled = true;
                }
                else if (_zenModeActive)
                {
                    SetZenMode(false);
                    e.Handled = true;
                }
            }
        };
    }

    private void BeginCtrlKChord()
    {
        _pendingChordCtrlK = true;
        _chordCtrlKExpiresAt = DateTimeOffset.UtcNow.AddSeconds(2);
    }

    private void SetZenMode(bool active)
    {
        if (_zenModeActive == active)
        {
            return;
        }

        _zenModeActive = active;

        if (active)
        {
            _preZenSidebarVisible = _sidebarVisible;
            _preZenOutputVisible = _outputPanelVisible;

            SetSidebarVisible(false, persist: false);
            SetOutputPanelVisible(false, persist: false);
            StatusBarRow.Height = new GridLength(0);
            StatusBarBorder.Visibility = Visibility.Collapsed;
            ExitZenModeButton.Visibility = Visibility.Visible;
            TitleToggleZenIcon.Glyph = "\uE73F";
            _logger.Info("Workbench", "Entered Zen / Focus Mode (press Esc or Ctrl+K Z to exit).");
        }
        else
        {
            StatusBarRow.Height = new GridLength(26);
            StatusBarBorder.Visibility = Visibility.Visible;
            ExitZenModeButton.Visibility = Visibility.Collapsed;
            TitleToggleZenIcon.Glyph = "\uE740";

            SetSidebarVisible(_preZenSidebarVisible, persist: false);
            SetOutputPanelVisible(_preZenOutputVisible, persist: false);
            _logger.Info("Workbench", "Exited Zen / Focus Mode and restored workbench panels.");
        }

        // Recompute title bar passthrough rects so ExitZenModeButton is immediately clickable
        DispatcherQueue.TryEnqueue(UpdateTitleBarInteractiveRegions);
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action callback)
    {
        var acc = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        acc.Invoked += (_, args) =>
        {
            args.Handled = true;
            callback();
        };
        RootGrid.KeyboardAccelerators.Add(acc);
    }

    private void RegisterHostCommands()
    {
        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.showWelcome",
            Title = "Show Welcome",
            Category = "Workbench",
            IconGlyph = "\uE80F"
        }, _ => { OpenWelcomeTab(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.openSettings",
            Title = "Open Settings & Theme Studio",
            Category = "Preferences",
            ShortcutHint = "Ctrl+,",
            IconGlyph = "\uE713"
        }, _ => { OpenSettingsStudioTab(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.showKeybindings",
            Title = "Keyboard Shortcuts & Commands Reference",
            Category = "Preferences",
            ShortcutHint = "Ctrl+K S",
            IconGlyph = "\uE765"
        }, _ => { OpenKeybindingsTab(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.openActionConsole",
            Title = "Open Action Console",
            Category = "Workbench",
            IconGlyph = "\uE756"
        }, _ => { OpenActionConsoleTab(mode: 0); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.openActionHistory",
            Title = "Open Action History (500-Entry Log)",
            Category = "Workbench",
            IconGlyph = "\uE81C"
        }, _ => { OpenActionConsoleTab(mode: 1); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleZenMode",
            Title = "Toggle Zen / Focus Mode",
            Category = "View",
            ShortcutHint = "Ctrl+K Z",
            IconGlyph = "\uE740"
        }, _ => { SetZenMode(!_zenModeActive); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleSplit",
            Title = "Toggle Side-by-Side Split Workbench",
            Category = "View",
            ShortcutHint = "Ctrl+\\",
            IconGlyph = "\uE8A1"
        }, _ => { SetSplitPaneOpen(!_splitOpen, persist: true); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.moveTabToSplit",
            Title = "Move Active Tab Between Primary & Split",
            Category = "View",
            IconGlyph = "\uE8A1"
        }, _ => { MoveActiveTabBetweenPanes(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleSidebar",
            Title = "Toggle Sidebar",
            Category = "View",
            ShortcutHint = "Ctrl+B",
            IconGlyph = "\uE8A0"
        }, _ => { SetSidebarVisible(!_sidebarVisible, persist: true); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleSidebarPosition",
            Title = "Move Sidebar Left / Right",
            Category = "View",
            IconGlyph = "\uE8A0"
        }, _ => { ApplySidebarPosition(!_sidebarOnRight, persist: true); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleOutputPanel",
            Title = "Toggle Output & Activity Panel",
            Category = "View",
            ShortcutHint = "Ctrl+J",
            IconGlyph = "\uE756"
        }, _ => { SetOutputPanelVisible(!_outputPanelVisible, persist: true); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.showNotifications",
            Title = "Show Activity & Notifications",
            Category = "View",
            IconGlyph = "\uEA8F"
        }, _ =>
        {
            SetOutputPanelVisible(true, persist: true);
            _bottomPanelView.SwitchTab(1);
            return Task.CompletedTask;
        });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.showExtensions",
            Title = "Show Extensions Manager",
            Category = "Extensions",
            ShortcutHint = "Ctrl+Shift+X",
            IconGlyph = "\uEA86"
        }, _ => { OpenSidebar(ExtensionsActivityId); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.reloadExtensions",
            Title = "Reload All Extensions Live",
            Category = "Extensions",
            IconGlyph = "\uE72C"
        }, _ => { ReloadExtensionsLive(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.createExtension",
            Title = "Create New Extension Wizard...",
            Category = "Extensions",
            IconGlyph = "\uE710"
        }, _ => { LaunchExtensionScaffoldWizard(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.installExtensionPackage",
            Title = "Install Extension from .tbx / .zip...",
            Category = "Extensions",
            IconGlyph = "\uE896"
        }, _ => { InstallExtensionPackageFromPicker(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.switchProfile",
            Title = "Switch Workspace Profile...",
            Category = "Workbench",
            IconGlyph = "\uE77B"
        }, _ => { ShowProfileSwitcherDialog(); return Task.CompletedTask; });

        foreach (var profile in WorkspaceProfileService.BuiltInProfiles)
        {
            var capturedProfile = profile;
            _commandRegistry.RegisterCommand(new CommandContribution
            {
                Id = $"workbench.profile.{capturedProfile.Id}",
                Title = $"Apply Profile: {capturedProfile.Name}",
                Category = "Profiles",
                IconGlyph = "\uE77B"
            }, _ =>
            {
                _profileService.SetActiveProfile(capturedProfile.Id);
                ShowNotification("Workspace Profile", $"Switched Activity Bar profile to '{capturedProfile.Name}'.", NotificationLevel.Info);
                return Task.CompletedTask;
            });
        }

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.resetActivityBar",
            Title = "Reset Activity Bar Pins & Order",
            Category = "View",
            IconGlyph = "\uE72C"
        }, _ =>
        {
            _profileService.ResetOrderAndPins();
            ShowNotification("Activity Bar Reset", "Restored all Activity Bar pins, order, and All Tools profile.", NotificationLevel.Info);
            return Task.CompletedTask;
        });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.openExtensionsFolder",
            Title = "Open Extensions Folder",
            Category = "Extensions",
            IconGlyph = "\uE8B7"
        }, _ => { OpenExtensionsFolder(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.toggleTheme",
            Title = "Cycle Theme (Dark / Light / Midnight / High Contrast)",
            Category = "Preferences",
            IconGlyph = "\uE706"
        }, _ => { CycleTheme(); return Task.CompletedTask; });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.clearOutput",
            Title = "Clear Output Log",
            Category = "Output",
            IconGlyph = "\uE74D"
        }, _ =>
        {
            _bottomPanelView.ClearOutput();
            _errorLogCount = 0;
            _warningLogCount = 0;
            UpdateOutputStatusBadge();
            return Task.CompletedTask;
        });

        _commandRegistry.RegisterCommand(new CommandContribution
        {
            Id = "workbench.closeActiveTab",
            Title = "Close Active Tab",
            Category = "View",
            ShortcutHint = "Ctrl+W",
            IconGlyph = "\uE711"
        }, _ => { CloseActiveClosableTab(); return Task.CompletedTask; });
    }

    // =========================================================================
    // Activity Bar & Sidebar Management
    // =========================================================================

    private void RebuildActivityBar()
    {
        ActivityBarItemsPanel.Children.Clear();

        var visibleActivities = _profileService.GetVisibleOrderedActivities(_activities);
        foreach (var activity in visibleActivities)
        {
            var isActive = _sidebarVisible &&
                string.Equals(_activeActivityId, activity.Id, StringComparison.OrdinalIgnoreCase);

            var row = new Grid { Height = 44 };

            var indicator = new Border
            {
                Width = 3,
                Height = 22,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = _sidebarOnRight ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Background = _currentPalette.AccentBrush,
                Visibility = isActive ? Visibility.Visible : Visibility.Collapsed
            };
            row.Children.Add(indicator);

            var btn = new Button
            {
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Content = new FontIcon
                {
                    FontFamily = ThemeHelper.IconFont,
                    Glyph = string.IsNullOrWhiteSpace(activity.IconGlyph) ? "\uE74C" : activity.IconGlyph,
                    FontSize = 18
                }
            };
            ToolTipService.SetToolTip(btn, activity.Title);

            var captured = activity;
            btn.Click += (_, _) => OnActivityBarItemClicked(captured);
            row.Children.Add(btn);

            ActivityBarItemsPanel.Children.Add(row);
        }

        ExtensionsActiveIndicator.Visibility = _sidebarVisible &&
            string.Equals(_activeActivityId, ExtensionsActivityId, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnActivityBarItemClicked(ActivityBarContribution activity)
    {
        if (activity.CreateSidebarView is null)
        {
            OpenDefaultMainForActivity(activity, inSplitPane: false);
            return;
        }

        if (string.Equals(_activeActivityId, activity.Id, StringComparison.OrdinalIgnoreCase) && _sidebarVisible)
        {
            SetSidebarVisible(false, persist: true);
            return;
        }

        SelectActivity(activity.Id, ensureSidebarOpen: true);
    }

    private void SelectActivity(string activityId, bool ensureSidebarOpen)
    {
        _activeActivityId = activityId;
        _settings.Set(ExtensionManager.HostSettingsId, ActiveActivityKey, activityId);

        if (string.Equals(activityId, ExtensionsActivityId, StringComparison.OrdinalIgnoreCase))
        {
            SidebarHeaderTitle.Text = "EXTENSIONS";
            SidebarOpenMainTabButton.Visibility = Visibility.Collapsed;
            _extensionsManagerView.Refresh();
            SidebarContentHost.Content = _extensionsManagerView;
        }
        else
        {
            var contribution = _activities.FirstOrDefault(a =>
                string.Equals(a.Id, activityId, StringComparison.OrdinalIgnoreCase));

            if (contribution is null)
            {
                return;
            }

            SidebarHeaderTitle.Text = contribution.Title.ToUpperInvariant();
            SidebarOpenMainTabButton.Visibility =
                (contribution.CreateDefaultMainView is not null || !string.IsNullOrWhiteSpace(contribution.DefaultCommandId))
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            if (contribution.CreateSidebarView is not null)
            {
                if (!_cachedSidebarViews.TryGetValue(contribution.Id, out var view))
                {
                    try
                    {
                        view = contribution.CreateSidebarView();
                        _cachedSidebarViews[contribution.Id] = view;
                    }
                    catch (Exception ex)
                    {
                        _logger.Error("Workbench", $"Failed to build sidebar view for '{contribution.Title}'.", ex);
                        ShowNotification("Extension Error", $"Could not load '{contribution.Title}' sidebar: {ex.Message}", NotificationLevel.Error);
                        view = new TextBlock
                        {
                            Text = $"Error loading sidebar view:\n{ex.Message}",
                            Margin = new Thickness(12),
                            TextWrapping = TextWrapping.Wrap
                        };
                    }
                }

                SidebarContentHost.Content = view;
            }
            else
            {
                SidebarContentHost.Content = null;
            }
        }

        if (ensureSidebarOpen)
        {
            SetSidebarVisible(true, persist: true);
        }
        else
        {
            RebuildActivityBar();
        }
    }

    private void LaunchActivityFromWelcome(ActivityBarContribution activity, bool inSplitPane)
    {
        if (activity.CreateSidebarView is not null)
        {
            SelectActivity(activity.Id, ensureSidebarOpen: true);
        }

        OpenDefaultMainForActivity(activity, inSplitPane);
    }

    private async void OpenDefaultMainForActivity(ActivityBarContribution activity, bool inSplitPane)
    {
        if (!inSplitPane &&
            !string.IsNullOrWhiteSpace(activity.DefaultCommandId) &&
            _commandRegistry.HasCommand(activity.DefaultCommandId))
        {
            try
            {
                await _commandRegistry.ExecuteCommandAsync(activity.DefaultCommandId);
            }
            catch (Exception ex)
            {
                ShowNotification("Command Error", ex.Message, NotificationLevel.Error);
            }
            return;
        }

        if (activity.CreateDefaultMainView is not null)
        {
            var descriptor = new TabDescriptor
            {
                Id = inSplitPane ? $"activity.split.{activity.Id}" : $"activity.main.{activity.Id}",
                Title = activity.Title,
                IconGlyph = activity.IconGlyph,
                ContentFactory = activity.CreateDefaultMainView,
                CanClose = true,
                ReuseExisting = true,
                ExtensionId = activity.ExtensionId
            };

            if (inSplitPane) OpenTabInSplit(descriptor);
            else OpenTab(descriptor);
        }
    }

    private void SetSidebarVisible(bool visible, bool persist)
    {
        _sidebarVisible = visible;
        SidebarContainer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SidebarSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        UpdateWorkbenchColumnWidths();
        RebuildActivityBar();

        if (persist)
        {
            _settings.Set(ExtensionManager.HostSettingsId, SidebarVisibleKey, visible);
        }
    }

    private void SetOutputPanelVisible(bool visible, bool persist = true)
    {
        _outputPanelVisible = visible;
        OutputPanelRow.Height = visible ? new GridLength(220) : new GridLength(0);
        OutputPanelContainer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        if (persist)
        {
            _settings.Set(ExtensionManager.HostSettingsId, OutputVisibleKey, visible);
        }
    }

    // =========================================================================
    // Host Tabs, Status Bar & Helpers
    // =========================================================================

    private void OpenWelcomeTab()
    {
        _welcomeView.Refresh();
        OpenTab(new TabDescriptor
        {
            Id = WelcomeTabId,
            Title = "Welcome",
            Tooltip = "WinUI Toolbox — Welcome",
            IconGlyph = "\uE80F",
            ContentFactory = () => _welcomeView,
            CanClose = true,
            ReuseExisting = true
        });
    }

    private void OpenSettingsStudioTab()
    {
        _settingsStudioView.Refresh();
        OpenTab(new TabDescriptor
        {
            Id = SettingsTabId,
            Title = "Settings",
            Tooltip = "Settings & Theme Studio (Ctrl+,)",
            IconGlyph = "\uE713",
            ContentFactory = () => _settingsStudioView,
            CanClose = true,
            ReuseExisting = true
        });
    }

    private void OpenKeybindingsTab()
    {
        _keybindingsView.Refresh();
        OpenTab(new TabDescriptor
        {
            Id = KeybindingsTabId,
            Title = "Keybindings",
            Tooltip = "Keyboard Shortcuts & Commands Reference (Ctrl+K S)",
            IconGlyph = "\uE765",
            ContentFactory = () => _keybindingsView,
            CanClose = true,
            ReuseExisting = true
        });
    }

    private void OpenActionConsoleTab(int mode = 0)
    {
        _actionConsoleView.Refresh();
        _actionConsoleView.SwitchMode(mode);
        OpenTab(new TabDescriptor
        {
            Id = ActionConsoleTabId,
            Title = mode == 1 ? "Action History" : "Action Console",
            Tooltip = "Action Console & 500-Entry Action History",
            IconGlyph = mode == 1 ? "\uE81C" : "\uE756",
            ContentFactory = () => _actionConsoleView,
            CanClose = true,
            ReuseExisting = true
        });
    }

    private void OnCommandsChanged()
    {
        DispatchOnUIThread(() =>
        {
            _keybindingsView.Refresh();
            _actionConsoleView.Refresh();
        });
    }

    private void OnActionHistoryChanged(ActionHistoryEntry _) =>
        DispatchOnUIThread(() => _actionConsoleView.RefreshHistoryOnly());

    private void OnActionHistoryCleared() =>
        DispatchOnUIThread(() => _actionConsoleView.RefreshHistoryOnly());

    private void CloseActiveClosableTab()
    {
        if (MainTabView.SelectedItem is TabViewItem { IsClosable: true } item)
        {
            MainTabView.TabItems.Remove(item);
            if (item.Tag is string id) _tabExtensionMap.Remove(id);
            UpdateEmptyTabsOverlays();
        }
        else if (_splitOpen && SplitTabView.SelectedItem is TabViewItem { IsClosable: true } splitItem)
        {
            SplitTabView.TabItems.Remove(splitItem);
            if (splitItem.Tag is string id) _tabExtensionMap.Remove(id);
            UpdateEmptyTabsOverlays();
        }
    }

    private void UpdateEmptyTabsOverlays()
    {
        EmptyTabsOverlay.Visibility = MainTabView.TabItems.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        EmptySplitOverlay.Visibility = _splitOpen && SplitTabView.TabItems.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RebuildStatusBarItems()
    {
        StatusBarLeftPanel.Children.Clear();
        StatusBarRightPanel.Children.Clear();

        var ordered = _statusBarItems.Values
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var item in ordered)
        {
            var label = new TextBlock
            {
                Text = item.Text,
                FontSize = 11,
                MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            UIElement element;
            if (!string.IsNullOrWhiteSpace(item.CommandId))
            {
                var btn = new Button
                {
                    Height = 22,
                    Padding = new Thickness(5, 0, 5, 0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Content = label
                };
                var cmdId = item.CommandId;
                btn.Click += async (_, _) =>
                {
                    try
                    {
                        await _commandRegistry.ExecuteCommandAsync(cmdId);
                    }
                    catch (Exception ex)
                    {
                        ShowNotification("Command Error", ex.Message, NotificationLevel.Error);
                    }
                };
                element = btn;
            }
            else
            {
                label.Opacity = 0.88;
                element = new Border
                {
                    Padding = new Thickness(5, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = label
                };
            }

            var tooltip = !string.IsNullOrWhiteSpace(item.Tooltip) ? item.Tooltip : item.Text;
            ToolTipService.SetToolTip(element, tooltip);

            if (item.Alignment == StatusBarAlignment.Left)
            {
                StatusBarLeftPanel.Children.Add(element);
            }
            else
            {
                StatusBarRightPanel.Children.Add(element);
            }
        }
    }

    private void UpdateExtensionsStatusBadge()
    {
        var loaded = _extensionManager.Extensions.Count(e => e.Status == ExtensionLoadStatus.Loaded);
        var failed = _extensionManager.Extensions.Count(e => e.Status == ExtensionLoadStatus.Failed);
        StatusExtensionsText.Text = failed > 0
            ? $"{loaded} extension{(loaded == 1 ? "" : "s")} ({failed} failed)"
            : $"{loaded} extension{(loaded == 1 ? "" : "s")}";
        StatusProfileText.Text = _profileService.FormatProfileLabel(loaded);
    }

    private void UpdateOutputStatusBadge()
    {
        StatusOutputText.Text = (_errorLogCount > 0 || _warningLogCount > 0)
            ? $"Output ({_errorLogCount}E/{_warningLogCount}W)"
            : "Output";
    }

    private void OnLoggerEntryLogged(LogEntry entry)
    {
        DispatchOnUIThread(() =>
        {
            if (entry.Level == LogLevel.Error) _errorLogCount++;
            else if (entry.Level == LogLevel.Warning) _warningLogCount++;

            _bottomPanelView.AppendLogEntry(entry);
            UpdateOutputStatusBadge();
        });
    }

    private void OnNotificationRecorded(NotificationRecord record)
    {
        DispatchOnUIThread(() =>
        {
            StatusNotificationsText.Text = _notificationHistory.Count.ToString();
            _bottomPanelView.AppendNotification(record);
        });
    }

    private void OnNotificationsCleared()
    {
        DispatchOnUIThread(() =>
        {
            StatusNotificationsText.Text = "0";
            _bottomPanelView.RefreshNotifications();
        });
    }

    private async void ExecuteCommandFromPalette(CommandContribution cmd)
    {
        try
        {
            await _commandRegistry.ExecuteCommandAsync(cmd.Id);
        }
        catch (Exception ex)
        {
            ShowNotification("Command Failed", $"'{cmd.Title}' failed: {ex.Message}", NotificationLevel.Error);
        }
    }

    private void OpenExtensionsFolder()
    {
        try
        {
            var folder = _extensionManager.PrimaryExtensionsFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Error("Host", "Could not open extensions folder.", ex);
            ShowNotification("Error", $"Could not open extensions folder: {ex.Message}", NotificationLevel.Error);
        }
    }

    // =========================================================================
    // UI Event Handlers & Splitters
    // =========================================================================

    private void OnCommandPaletteTriggerClick(object sender, RoutedEventArgs e) => _commandPalette.Show(commandMode: true);

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e) => SetSidebarVisible(!_sidebarVisible, persist: true);

    private void OnToggleSplitClick(object sender, RoutedEventArgs e) => SetSplitPaneOpen(!_splitOpen, persist: true);

    private void OnToggleZenModeClick(object sender, RoutedEventArgs e) => SetZenMode(!_zenModeActive);

    private void OnToggleOutputClick(object sender, RoutedEventArgs e)
    {
        if (!_outputPanelVisible)
        {
            _bottomPanelView.SwitchTab(0);
            SetOutputPanelVisible(true, persist: true);
        }
        else
        {
            SetOutputPanelVisible(false, persist: true);
        }
    }

    private void OnShowNotificationsClick(object sender, RoutedEventArgs e)
    {
        _bottomPanelView.SwitchTab(1);
        SetOutputPanelVisible(true, persist: true);
    }

    private void OnOpenWelcomeClick(object sender, RoutedEventArgs e) => OpenWelcomeTab();

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsStudioTab();

    private void OnSwitchProfileClick(object sender, RoutedEventArgs e) => ShowProfileSwitcherDialog();

    private void OnThemeToggleClick(object sender, RoutedEventArgs e) => CycleTheme();

    private void OnMoveActiveTabToSplitClick(object sender, RoutedEventArgs e)
    {
        if (MainTabView.SelectedItem is TabViewItem tab)
        {
            if (!_splitOpen) SetSplitPaneOpen(true, persist: true);
            MoveTabItem(tab, MainTabView, SplitTabView);
        }
        else if (!_splitOpen)
        {
            SetSplitPaneOpen(true, persist: true);
        }
    }

    private void OnMoveSplitTabToPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (SplitTabView.SelectedItem is TabViewItem tab)
        {
            MoveTabItem(tab, SplitTabView, MainTabView);
        }
    }

    private void OnCloseSplitPaneClick(object sender, RoutedEventArgs e) => SetSplitPaneOpen(false, persist: true);

    private void OnExtensionsActivityClick(object sender, RoutedEventArgs e)
    {
        if (string.Equals(_activeActivityId, ExtensionsActivityId, StringComparison.OrdinalIgnoreCase) && _sidebarVisible)
        {
            SetSidebarVisible(false, persist: true);
        }
        else
        {
            SelectActivity(ExtensionsActivityId, ensureSidebarOpen: true);
        }
    }

    private void OnSidebarOpenMainTabClick(object sender, RoutedEventArgs e)
    {
        var activity = _activities.FirstOrDefault(a =>
            string.Equals(a.Id, _activeActivityId, StringComparison.OrdinalIgnoreCase));
        if (activity is not null)
        {
            OpenDefaultMainForActivity(activity, inSplitPane: false);
        }
    }

    private void OnPrimaryTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        sender.TabItems.Remove(args.Tab);
        if (args.Tab.Tag is string id) _tabExtensionMap.Remove(id);
        UpdateEmptyTabsOverlays();
    }

    private void OnSplitTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        sender.TabItems.Remove(args.Tab);
        if (args.Tab.Tag is string id) _tabExtensionMap.Remove(id);
        UpdateEmptyTabsOverlays();
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEmptyTabsOverlays();

    // Sidebar Splitter Drag Handling
    private void OnSplitterPointerEntered(object sender, PointerRoutedEventArgs e) =>
        SidebarSplitter.Background = _currentPalette.AccentSubtleBackground;

    private void OnSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSidebarSplitter)
        {
            SidebarSplitter.Background = new SolidColorBrush(Colors.Transparent);
        }
    }

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSidebarSplitter = true;
        _sidebarSplitterStartX = e.GetCurrentPoint(RootGrid).Position.X;
        _sidebarSplitterStartWidth = _lastSidebarWidth;
        SidebarSplitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSidebarSplitter) return;

        var delta = e.GetCurrentPoint(RootGrid).Position.X - _sidebarSplitterStartX;
        if (_sidebarOnRight) delta = -delta;

        _lastSidebarWidth = Math.Clamp(_sidebarSplitterStartWidth + delta, 220, 560);
        UpdateWorkbenchColumnWidths();
        e.Handled = true;
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSidebarSplitter) return;

        _isDraggingSidebarSplitter = false;
        SidebarSplitter.ReleasePointerCapture(e.Pointer);
        SidebarSplitter.Background = new SolidColorBrush(Colors.Transparent);
        _settings.Set(ExtensionManager.HostSettingsId, SidebarWidthKey, _lastSidebarWidth);
        e.Handled = true;
    }

    // Split Workbench Splitter Drag Handling
    private void OnSplitSplitterPointerEntered(object sender, PointerRoutedEventArgs e) =>
        SplitWorkbenchSplitter.Background = _currentPalette.AccentSubtleBackground;

    private void OnSplitSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitSplitter)
        {
            SplitWorkbenchSplitter.Background = new SolidColorBrush(Colors.Transparent);
        }
    }

    private void OnSplitSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitSplitter = true;
        _splitSplitterStartX = e.GetCurrentPoint(EditorSplitGrid).Position.X;
        _splitSplitterStartLeftWidth = PrimaryEditorColumn.ActualWidth;
        SplitWorkbenchSplitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitSplitter) return;

        var totalWidth = Math.Max(400, EditorSplitGrid.ActualWidth - 4);
        var delta = e.GetCurrentPoint(EditorSplitGrid).Position.X - _splitSplitterStartX;
        var newLeft = Math.Clamp(_splitSplitterStartLeftWidth + delta, totalWidth * 0.2, totalWidth * 0.8);
        _splitRatio = newLeft / totalWidth;

        PrimaryEditorColumn.Width = new GridLength(_splitRatio, GridUnitType.Star);
        SplitEditorColumn.Width = new GridLength(1.0 - _splitRatio, GridUnitType.Star);
        e.Handled = true;
    }

    private void OnSplitSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitSplitter) return;

        _isDraggingSplitSplitter = false;
        SplitWorkbenchSplitter.ReleasePointerCapture(e.Pointer);
        SplitWorkbenchSplitter.Background = new SolidColorBrush(Colors.Transparent);
        e.Handled = true;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _logger.EntryLogged -= OnLoggerEntryLogged;
        _notificationHistory.NotificationRecorded -= OnNotificationRecorded;
        _notificationHistory.Cleared -= OnNotificationsCleared;
        _extensionManager.ExtensionsChanged -= OnExtensionsChanged;
        _commandRegistry.CommandsChanged -= OnCommandsChanged;
        _profileService.ProfileOrLayoutChanged -= OnProfileOrLayoutChanged;
        _actionHistory.EntryRecorded -= OnActionHistoryChanged;
        _actionHistory.HistoryCleared -= OnActionHistoryCleared;
        _extensionManager.DeactivateAll();
    }
}

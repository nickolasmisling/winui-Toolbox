using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.SnippetVault.Core;
using Toolbox.Extension.SnippetVault.UI;
using Windows.ApplicationModel.DataTransfer;

namespace Toolbox.Extension.SnippetVault;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #13: Snippet Vault, Smart Clipboard &amp; Text Pipeline.
/// Provides persistent reusable developer snippets with live <c>{{placeholder}}</c> expansion,
/// auto-classifying smart clipboard history with contextual cross-extension actions, and a
/// CyberChef-lite composable 19-step text transformation pipeline.
/// </summary>
public sealed class SnippetVaultExtension : IToolboxExtension, ISmartClipboardController
{
    public const string ExtensionId = "toolbox.snippet-vault";
    public const string ActivityId = "toolbox.snippet-vault.activity";
    public const string StatusBarItemId = "toolbox.snippet-vault.status";

    public const string CmdOpenSnippets = "snippetVault.openSnippets";
    public const string CmdOpenClipboard = "snippetVault.openClipboard";
    public const string CmdOpenPipeline = "snippetVault.openPipeline";
    public const string CmdNewSnippet = "snippetVault.newSnippet";

    private const string SettingCaptureEnabled = "clipboardCaptureEnabled";

    private IExtensionContext? _context;
    private SnippetVaultStore? _store;
    private ClipboardContentDetector _clipboardHistory = new(maxCapacity: 100);
    private DispatcherTimer? _clipboardPollTimer;
    private bool _isCaptureEnabled = true;
    private bool _pollInFlight;
    private string? _lastObservedClipboardText;
    private volatile bool _disposed;

    private SnippetSidebarView? _sidebarView;
    private SnippetVaultTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;

    // ISmartClipboardController implementation
    ClipboardContentDetector ISmartClipboardController.History => _clipboardHistory;

    bool ISmartClipboardController.IsCaptureEnabled => _isCaptureEnabled;

    private event Action? _clipboardStateChanged;

    event Action? ISmartClipboardController.StateChanged
    {
        add => _clipboardStateChanged += value;
        remove => _clipboardStateChanged -= value;
    }

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _disposed = false;

        _store = new SnippetVaultStore(
            loadSetting: key => context.Settings.Get<string>(ExtensionId, key, null),
            saveSetting: (key, val) => context.Settings.Set(ExtensionId, key, val));
        _store.StateChanged += HandleStoreStateChanged;

        _isCaptureEnabled = context.Settings.Get(ExtensionId, SettingCaptureEnabled, true);

        // Seed starter smart clipboard examples so users immediately see color-coded badges & smart actions.
        _clipboardHistory = new ClipboardContentDetector(maxCapacity: 100);
        _clipboardHistory.LoadEntries(ClipboardContentDetector.CreateDemoEntries());

        // 1. Register Activity Bar item (Order 130, Paste/Clipboard glyph \uE77F — distinct from all 12 other extensions).
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Snippets & Pipeline",
            IconGlyph = "\uE77F",
            Order = 130,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenSnippets
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenSnippets,
                Title = "Open Snippet Vault",
                Category = "Snippets & Pipeline",
                IconGlyph = "\uE8F1",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(SnippetVaultMode.Snippets);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenClipboard,
                Title = "Open Smart Clipboard History",
                Category = "Snippets & Pipeline",
                IconGlyph = "\uE77F",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(SnippetVaultMode.Clipboard);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenPipeline,
                Title = "Open Text Transform Pipeline",
                Category = "Snippets & Pipeline",
                IconGlyph = "\uE8AB",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(SnippetVaultMode.Pipeline);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewSnippet,
                Title = "New Developer Snippet",
                Category = "Snippets & Pipeline",
                IconGlyph = "\uE710",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                SnippetVaultTabView view = OpenOrSwitchTab(SnippetVaultMode.Snippets);
                view.StartNewSnippetDraft();
                return Task.CompletedTask;
            }));

        // 3. Start lightweight UI-thread clipboard poll timer (cleanly stopped in Deactivate).
        //    In headless hosts/tests where WinUI XAML runtime isn't bootstrapped, defer lazily until first view Loaded.
        try
        {
            context.Workbench.DispatchOnUIThread(StartClipboardTimer);
        }
        catch (Exception ex)
        {
            _clipboardPollTimer = null;
            context.Logger.Warning(
                "SnippetVault",
                $"Deferred clipboard polling timer startup because UI thread dispatch is unavailable ({ex.GetType().Name}: {ex.Message}).");
        }

        // 4. Register Status Bar indicator
        UpdateStatusBar();

        context.Logger.Info(
            "SnippetVault",
            $"Activated Snippets & Pipeline extension ({_store.Snippets.Count} snippets, {_store.Recipes.Count} pipeline recipes).");
    }

    public void Deactivate()
    {
        _disposed = true;

        StopClipboardTimer();

        if (_store is not null)
        {
            _store.StateChanged -= HandleStoreStateChanged;
        }

        try
        {
            _sidebarView?.Dispose();
        }
        catch
        {
            // Ignore UI teardown races.
        }

        try
        {
            _activeTab?.Dispose();
        }
        catch
        {
            // Ignore UI teardown races.
        }

        if (_context is not null)
        {
            try
            {
                _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            }
            catch
            {
                // Ignore if host already tore down status bar.
            }

            _context.Logger.Info("SnippetVault", "Deactivated Snippets & Pipeline extension.");
        }

        _clipboardStateChanged = null;
        _sidebarView = null;
        _activeTab = null;
        _activeTabId = null;
        _store = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView?.Dispose();
        _sidebarView = new SnippetSidebarView(
            store: _store,
            onOpenSnippets: () => OpenOrSwitchTab(SnippetVaultMode.Snippets),
            onOpenClipboard: () => OpenOrSwitchTab(SnippetVaultMode.Clipboard),
            onOpenPipeline: () => OpenOrSwitchTab(SnippetVaultMode.Pipeline),
            onNewSnippet: () =>
            {
                SnippetVaultTabView view = OpenOrSwitchTab(SnippetVaultMode.Snippets);
                view.StartNewSnippetDraft();
            },
            onSnippetSelected: snippet =>
            {
                SnippetVaultTabView view = OpenOrSwitchTab(SnippetVaultMode.Snippets);
                view.OpenSnippetById(snippet.Id);
            },
            onQuickCopySnippet: snippet =>
            {
                if (_context is null) return;
                string expanded = SnippetPlaceholderEngine.Expand(snippet.Code, values: null, keepUnresolvedTokens: true);
                _context.Workbench.CopyToClipboard(expanded);
                _context.Workbench.ShowNotification(
                    "Snippet Copied",
                    $"Copied '{snippet.Title}' (defaults applied) to clipboard.",
                    NotificationLevel.Success);
            });

        AttachDeferredClipboardTimerRetry(_sidebarView);
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null || _store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _activeTab?.Dispose();
        var view = new SnippetVaultTabView(_context, _store, this, UpdateStatusBar);
        _activeTab = view;
        AttachDeferredClipboardTimerRetry(view);
        return view;
    }

    private SnippetVaultTabView OpenOrSwitchTab(SnippetVaultMode mode)
    {
        if (_context is null || _store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                AttachDeferredClipboardTimerRetry(_activeTab);
                return _activeTab;
            }
        }

        _tabCounter++;
        string tabId = $"snippetVault.workspace.{_tabCounter}";
        string title = _tabCounter == 1 ? "Snippets & Pipeline" : $"Snippets & Pipeline {_tabCounter}";

        _activeTab?.Dispose();
        var view = new SnippetVaultTabView(_context, _store, this, UpdateStatusBar);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;
        AttachDeferredClipboardTimerRetry(view);

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Snippet Vault, Smart Clipboard & Text Pipeline",
            IconGlyph = "\uE77F",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        UpdateStatusBar();
        return view;
    }

    // ==================== CLIPBOARD MONITORING ====================

    private void AttachDeferredClipboardTimerRetry(FrameworkElement view)
    {
        if (_disposed || _clipboardPollTimer is not null)
        {
            return;
        }

        if (view.IsLoaded)
        {
            StartClipboardTimer();
            return;
        }

        RoutedEventHandler? onLoaded = null;
        onLoaded = (sender, _) =>
        {
            if (sender is FrameworkElement fe && onLoaded is not null)
            {
                fe.Loaded -= onLoaded;
            }

            if (!_disposed && _clipboardPollTimer is null)
            {
                StartClipboardTimer();
            }
        };
        view.Loaded += onLoaded;
    }

    private void StartClipboardTimer()
    {
        if (_disposed || _clipboardPollTimer is not null)
        {
            return;
        }

        DispatcherTimer? timer = null;
        try
        {
            timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1500)
            };
            timer.Tick += OnClipboardPollTick;
            if (_isCaptureEnabled)
            {
                timer.Start();
            }

            _clipboardPollTimer = timer;
        }
        catch (Exception ex)
        {
            if (timer is not null)
            {
                try
                {
                    timer.Stop();
                    timer.Tick -= OnClipboardPollTick;
                }
                catch
                {
                    // Ignore cleanup errors when WinUI XAML runtime is unavailable.
                }
            }

            _clipboardPollTimer = null;
            _context?.Logger.Warning(
                "SnippetVault",
                $"WinUI DispatcherTimer is unavailable in the current context; deferring clipboard polling until a UI view loads ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private void StopClipboardTimer()
    {
        if (_clipboardPollTimer is null) return;
        try
        {
            _clipboardPollTimer.Stop();
            _clipboardPollTimer.Tick -= OnClipboardPollTick;
        }
        catch
        {
            // Ignore teardown races.
        }
        finally
        {
            _clipboardPollTimer = null;
        }
    }

    private async void OnClipboardPollTick(object? sender, object e)
    {
        if (_disposed || !_isCaptureEnabled || _pollInFlight)
        {
            return;
        }

        _pollInFlight = true;
        try
        {
            await CaptureClipboardCoreAsync(showFeedback: false, forceAddIfUnchanged: false);
        }
        catch
        {
            // Silently ignore background clipboard read errors (e.g., when window is inactive or locked).
        }
        finally
        {
            _pollInFlight = false;
        }
    }

    void ISmartClipboardController.SetCaptureEnabled(bool enabled)
    {
        _isCaptureEnabled = enabled;
        _context?.Settings.Set(ExtensionId, SettingCaptureEnabled, enabled);

        if (enabled)
        {
            if (_clipboardPollTimer is null)
            {
                StartClipboardTimer();
            }
            else
            {
                try
                {
                    _clipboardPollTimer.Start();
                }
                catch (Exception ex)
                {
                    _context?.Logger.Warning(
                        "SnippetVault",
                        $"Unable to start clipboard polling timer ({ex.GetType().Name}: {ex.Message}).");
                }
            }
        }
        else if (_clipboardPollTimer is not null)
        {
            try
            {
                _clipboardPollTimer.Stop();
            }
            catch
            {
                // Ignore timer stop races.
            }
        }

        UpdateStatusBar();
        _clipboardStateChanged?.Invoke();
    }

    Task<ClipboardEntry?> ISmartClipboardController.CaptureNowAsync(bool showFeedback) =>
        CaptureClipboardCoreAsync(showFeedback: showFeedback, forceAddIfUnchanged: true);

    void ISmartClipboardController.LoadDemoEntries()
    {
        foreach (ClipboardEntry demo in ClipboardContentDetector.CreateDemoEntries().Reverse())
        {
            ClipboardEntry? added = _clipboardHistory.Add(demo.Text, demo.CapturedUtc);
            if (added is not null && demo.IsPinned)
            {
                _clipboardHistory.SetPinned(added.Id, true);
            }
        }
        UpdateStatusBar();
        _clipboardStateChanged?.Invoke();
    }

    void ISmartClipboardController.TogglePin(string id)
    {
        _clipboardHistory.TogglePin(id);
        _clipboardStateChanged?.Invoke();
    }

    void ISmartClipboardController.RemoveEntry(string id)
    {
        _clipboardHistory.Remove(id);
        UpdateStatusBar();
        _clipboardStateChanged?.Invoke();
    }

    int ISmartClipboardController.ClearUnpinned()
    {
        int removed = _clipboardHistory.ClearUnpinned();
        UpdateStatusBar();
        _clipboardStateChanged?.Invoke();
        return removed;
    }

    private async Task<ClipboardEntry?> CaptureClipboardCoreAsync(bool showFeedback, bool forceAddIfUnchanged)
    {
        if (_disposed || _context is null)
        {
            return null;
        }

        string? text = null;
        try
        {
            DataPackageView content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
            {
                text = await content.GetTextAsync();
            }
        }
        catch (Exception ex)
        {
            if (showFeedback)
            {
                _context.Workbench.ShowNotification("Clipboard Unavailable", ex.Message, NotificationLevel.Warning);
            }
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            if (showFeedback)
            {
                _context.Workbench.ShowNotification("Clipboard Empty", "No text is currently on the Windows clipboard.", NotificationLevel.Info);
            }
            return null;
        }

        if (!forceAddIfUnchanged && string.Equals(text, _lastObservedClipboardText, StringComparison.Ordinal))
        {
            return null;
        }

        _lastObservedClipboardText = text;
        ClipboardEntry? entry = _clipboardHistory.Add(text);
        if (entry is not null)
        {
            UpdateStatusBar();
            _clipboardStateChanged?.Invoke();
            if (showFeedback)
            {
                string kind = ClipboardContentDetector.GetBadgeLabel(entry.DetectedKind);
                _context.Workbench.ShowNotification(
                    "Clipboard Captured",
                    $"Classified as {kind} ({entry.CharCount:N0} chars, {entry.LineCount} lines).",
                    NotificationLevel.Success);
            }
        }

        return entry;
    }

    private void HandleStoreStateChanged()
    {
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        if (_disposed || _context is null || _store is null)
        {
            return;
        }

        string clipStatus = _isCaptureEnabled ? "Ready" : "Paused";
        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"Snippets: {_store.Snippets.Count} · Clipboard: {clipStatus}",
            Tooltip = $"Snippet Vault ({_store.Snippets.Count} snippets, {_store.Recipes.Count} pipeline recipes)\nSmart Clipboard: {clipStatus} ({_clipboardHistory.Count} entries)\nClick to open Snippet Vault",
            Alignment = StatusBarAlignment.Right,
            Priority = 130,
            CommandId = CmdOpenSnippets,
            ExtensionId = ExtensionId
        });
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}

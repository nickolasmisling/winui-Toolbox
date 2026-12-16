using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.HexCompression.Core;
using Toolbox.Extension.HexCompression.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.HexCompression;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #22: Hex Inspector &amp; Compression Lab.
/// </summary>
public sealed class HexCompressionExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.hex-compression";
    public const string ActivityId = "toolbox.hex-compression.activity";
    public const string StatusBarItemId = "toolbox.hex-compression.status";
    private const string RecentFilesSettingKey = "recentFiles";
    private const int MaxRecentFiles = 8;

    public const string CmdOpenHex = "hexLab.openHex";
    public const string CmdOpenFile = "hexLab.openFile";
    public const string CmdOpenCompression = "hexLab.openCompression";

    public const string FileActionInspectHex = "toolbox.hex-compression.action.inspectHex";

    private IExtensionContext? _context;
    private int _tabCounter;
    private HexCompressionTabView? _activeTab;
    private string? _activeTabId;
    private HexSidebarView? _sidebarView;
    private readonly Dictionary<string, HexCompressionTabView> _fileTabs = new(StringComparer.OrdinalIgnoreCase);

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Activity Bar (Order 220, distinct icon \uE946)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Hex & Compression",
            IconGlyph = "\uE946",
            Order = 220,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenHex
        });

        // 2. Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenHex,
                Title = "Open Hex Inspector",
                Category = "Hex & Compression",
                IconGlyph = "\uE946",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(HexLabMode.HexInspector);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenCompression,
                Title = "Open Compression Lab",
                Category = "Hex & Compression",
                IconGlyph = "\uE7B8",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(HexLabMode.CompressionLab);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Inspect File in Hex Inspector",
                Category = "Hex & Compression",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        // 3. Dynamic File Context Action
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionInspectHex,
            Title = "Inspect Hex & Signature",
            IconGlyph = "\uE946",
            Extensions = ["*"],
            CommandId = CmdOpenFile,
            Priority = 55,
            Category = "Hex & Compression",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        UpdateStatusBar("Hex: Ready");
        context.Logger.Info("HexCompression", "Activated Hex Inspector & Compression Lab extension.");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("HexCompression", "Deactivated Hex Inspector & Compression Lab extension.");
        }

        _fileTabs.Clear();
        _activeTab = null;
        _activeTabId = null;
        _sidebarView = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new HexSidebarView(
            onOpenHex: () => OpenOrSwitchActiveTab(HexLabMode.HexInspector),
            onOpenCompression: () => OpenOrSwitchActiveTab(HexLabMode.CompressionLab),
            onOpenFilePicker: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onOpenRecentFile: path => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile, path),
            onOpenSample: OpenSampleInTab,
            getRecentFiles: GetRecentFiles);

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new HexCompressionTabView(_context, UpdateStatusBar);
        _activeTab = view;
        return view;
    }

    private void OpenWorkspaceTab(HexLabMode mode)
    {
        if (_context is null) return;

        _tabCounter++;
        string tabId = $"hexLab.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Hex & Compression" : $"Hex & Compression {_tabCounter}";

        var view = new HexCompressionTabView(_context, UpdateStatusBar);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Hex Inspector & Compression Lab",
            IconGlyph = "\uE946",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenOrSwitchActiveTab(HexLabMode mode)
    {
        if (_context is null) return;

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId) &&
            _context.Workbench.GetOpenTabIds().Contains(_activeTabId, StringComparer.Ordinal))
        {
            _context.Workbench.FocusTab(_activeTabId);
            _activeTab.SwitchMode(mode);
            return;
        }

        OpenWorkspaceTab(mode);
    }

    private void OpenSampleInTab(BinarySamplePreset sample)
    {
        if (_context is null) return;

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId) &&
            _context.Workbench.GetOpenTabIds().Contains(_activeTabId, StringComparer.Ordinal))
        {
            _context.Workbench.FocusTab(_activeTabId);
            _activeTab.LoadSamplePreset(sample);
            _activeTab.SwitchMode(HexLabMode.HexInspector);
            return;
        }

        _tabCounter++;
        string tabId = $"hexLab.sample.{sample.Id}.{_tabCounter}";
        var view = new HexCompressionTabView(_context, UpdateStatusBar);
        view.LoadSamplePreset(sample);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = $"Hex: {sample.Name}",
            Tooltip = sample.Description,
            IconGlyph = "\uE946",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null) return;

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath) && argument is IEnumerable<string> many)
        {
            filePath = many.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add("*");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath)) return;

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        AddRecentFile(filePath);
        string fileName = Path.GetFileName(filePath);
        string tabId = $"hexLab.file.{filePath.ToLowerInvariant()}";

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            HexCompressionTabView CreateFileView()
            {
                createdNew = true;
                var view = new HexCompressionTabView(_context, UpdateStatusBar);
                view.LoadFile(filePath);
                _fileTabs[filePath] = view;
                _activeTab = view;
                _activeTabId = tabId;
                return view;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = $"Hex: {fileName}",
                Tooltip = filePath,
                IconGlyph = "\uE946",
                ExtensionId = ExtensionId,
                ContentFactory = CreateFileView,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileTabs.TryGetValue(filePath, out HexCompressionTabView? existing))
            {
                existing.LoadFile(filePath);
                _activeTab = existing;
                _activeTabId = tabId;
            }

            _sidebarView?.RefreshRecentFiles();
            return Task.CompletedTask;
        });
    }

    private IReadOnlyList<string> GetRecentFiles()
    {
        if (_context is null) return Array.Empty<string>();
        List<string>? list = _context.Settings.Get<List<string>>(ExtensionId, RecentFilesSettingKey);
        return list?.Where(File.Exists).ToList() ?? [];
    }

    private void AddRecentFile(string filePath)
    {
        if (_context is null) return;
        List<string> current = _context.Settings.Get<List<string>>(ExtensionId, RecentFilesSettingKey) ?? new List<string>();
        current.RemoveAll(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
        current.Insert(0, filePath);
        if (current.Count > MaxRecentFiles)
        {
            current.RemoveRange(MaxRecentFiles, current.Count - MaxRecentFiles);
        }
        _context.Settings.Set(ExtensionId, RecentFilesSettingKey, current);
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null) return;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Hex Inspector & Compression Lab — click to open",
            Alignment = StatusBarAlignment.Right,
            Priority = 220,
            CommandId = CmdOpenHex,
            ExtensionId = ExtensionId
        });
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null) return Task.CompletedTask;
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

    private Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        if (_context is null) return Task.FromResult(default(T)!);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                T result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}

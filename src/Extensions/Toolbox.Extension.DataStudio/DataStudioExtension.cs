using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.DataStudio.Core;
using Toolbox.Extension.DataStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DataStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #9: Data Format &amp; Query Studio.
/// Provides universal JSON ↔ YAML ↔ XML ↔ TOML ↔ CSV conversion, an interactive
/// JSON Tree &amp; JSONPath query engine, and a filterable Tabular Data Grid with
/// column profiling and SQL INSERT / Markdown / CSV / JSON export.
/// </summary>
public sealed class DataStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.data-studio";
    public const string ActivityId = "toolbox.data-studio.activity";
    public const string StatusBarItemId = "toolbox.data-studio.status";

    public const string CmdOpenConverter = "dataStudio.openConverter";
    public const string CmdOpenJsonPath = "dataStudio.openJsonPath";
    public const string CmdOpenTable = "dataStudio.openTable";
    public const string CmdOpenFile = "dataStudio.openFile";

    public const string FileActionOpenData = "toolbox.data-studio.action.openData";
    public const string FileActionOpenJson = "toolbox.data-studio.action.openJson";

    private IExtensionContext? _context;
    private int _tabCounter;
    private DataStudioTabView? _activeTab;
    private string? _activeTabId;
    private readonly Dictionary<string, DataStudioTabView> _fileTabs = new(StringComparer.OrdinalIgnoreCase);

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Register Activity Bar item (Order 90, Data Studio icon \uE9D2)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Data Studio",
            IconGlyph = "\uE9D2",
            Order = 90,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenConverter
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenConverter,
                Title = "New Format Converter Tab",
                Category = "Data Studio",
                IconGlyph = "\uE8AB",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenWorkspaceTab(DataStudioMode.Converter, inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenJsonPath,
                Title = "Open JSONPath & Tree Explorer",
                Category = "Data Studio",
                IconGlyph = "\uE721",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(DataStudioMode.JsonPath);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTable,
                Title = "Open Table & SQL Export",
                Category = "Data Studio",
                IconGlyph = "\uE8EC",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(DataStudioMode.TableExport);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open Data File in Data Studio",
                Category = "Data Studio",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        // 3. Register Dynamic File Context Actions
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenData,
            Title = "Open in Data Studio",
            IconGlyph = "\uE9D2",
            Extensions = [".yaml", ".yml", ".xml", ".toml", ".csv"],
            CommandId = CmdOpenFile,
            Priority = 95,
            Category = "Data Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenJson,
            Title = "Convert / Query in Data Studio",
            IconGlyph = "\uE9D2",
            Extensions = [".json"],
            CommandId = CmdOpenFile,
            Priority = 70,
            Category = "Data Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar indicator
        UpdateStatusBar("Data: JSON → YAML · Ready");

        context.Logger.Info("DataStudio", "Activated Data Format & Query Studio extension (5 formats, JSONPath engine, Table/SQL export, 2 file actions).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("DataStudio", "Deactivated Data Format & Query Studio extension.");
        }

        _fileTabs.Clear();
        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        return new DataStudioSidebarView(
            onNewConverter: () => OpenWorkspaceTab(DataStudioMode.Converter, inSplit: false),
            onOpenJsonPath: () => OpenOrSwitchActiveTab(DataStudioMode.JsonPath),
            onOpenTable: () => OpenOrSwitchActiveTab(DataStudioMode.TableExport),
            onOpenFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onQuickConversion: OpenQuickConversionPreset,
            onPresetSelected: (preset, inSplit) => OpenPresetTab(preset, inSplit));
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new DataStudioTabView(_context, UpdateStatusBar);
        _activeTab = view;
        return view;
    }

    private void OpenWorkspaceTab(DataStudioMode mode, bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        _tabCounter++;
        string tabId = $"dataStudio.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Data Studio" : $"Data Studio {_tabCounter}";

        var view = new DataStudioTabView(_context, UpdateStatusBar);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Data Format & Query Studio",
            IconGlyph = "\uE9D2",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (inSplit) _context.Workbench.OpenTabInSplit(descriptor);
        else _context.Workbench.OpenTab(descriptor);
    }

    private void OpenOrSwitchActiveTab(DataStudioMode mode)
    {
        if (_context is null)
        {
            return;
        }

        if (_activeTab is null || string.IsNullOrEmpty(_activeTabId))
        {
            OpenWorkspaceTab(mode, inSplit: false);
            return;
        }

        IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
        if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
        {
            _context.Workbench.FocusTab(_activeTabId);
            _activeTab.SwitchMode(mode);
            return;
        }

        OpenWorkspaceTab(mode, inSplit: false);
    }

    private void OpenQuickConversionPreset(QuickConversionPreset quick)
    {
        if (_context is null)
        {
            return;
        }

        DataStudioPreset sample = DataStudioPresets.FindById(quick.SamplePresetId);
        _tabCounter++;
        string tabId = $"dataStudio.quick.{quick.Id}.{_tabCounter}";

        var view = new DataStudioTabView(_context, UpdateStatusBar);
        view.LoadPreset(sample, DataStudioMode.Converter, overrideTargetFormat: quick.TargetFormat);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = $"Data: {quick.Label}",
            Tooltip = $"Quick Conversion: {quick.Label} ({sample.Name})",
            IconGlyph = "\uE8AB",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenPresetTab(DataStudioPreset preset, bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        _tabCounter++;
        string tabId = $"dataStudio.preset.{preset.Id}.{_tabCounter}";

        var view = new DataStudioTabView(_context, UpdateStatusBar);
        view.LoadPreset(preset, DataStudioMode.Converter);
        _activeTab = view;
        _activeTabId = tabId;

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = preset.Name,
            Tooltip = preset.Description,
            IconGlyph = "\uE9D2",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (inSplit) _context.Workbench.OpenTabInSplit(descriptor);
        else _context.Workbench.OpenTab(descriptor);
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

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
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add(".yaml");
                picker.FileTypeFilter.Add(".yml");
                picker.FileTypeFilter.Add(".xml");
                picker.FileTypeFilter.Add(".toml");
                picker.FileTypeFilter.Add(".csv");
                picker.FileTypeFilter.Add("*");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(filePath);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DataStudio", $"Failed to read data file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Read Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string fileName = Path.GetFileName(filePath);
        string tabId = $"dataStudio.file.{filePath.ToLowerInvariant()}";
        DataFormat detected = DataFormatDetector.Detect(content, fileName);

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            DataStudioTabView CreateFileView()
            {
                createdNew = true;
                var view = new DataStudioTabView(_context, UpdateStatusBar);
                view.LoadFileContent(filePath, content, DataStudioMode.Converter);
                _fileTabs[filePath] = view;
                _activeTab = view;
                _activeTabId = tabId;
                return view;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = $"Data: {fileName}",
                Tooltip = filePath,
                IconGlyph = "\uE9D2",
                ExtensionId = ExtensionId,
                ContentFactory = CreateFileView,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileTabs.TryGetValue(filePath, out DataStudioTabView? existing))
            {
                existing.LoadFileContent(filePath, content, DataStudioMode.Converter);
                _activeTab = existing;
                _activeTabId = tabId;
            }

            _context.Workbench.ShowNotification(
                "Data File Loaded",
                $"Opened '{fileName}' as {detected.GetDisplayName()}.",
                NotificationLevel.Success);

            return Task.CompletedTask;
        });
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null)
        {
            return;
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Data Format & Query Studio — click to open Converter",
            Alignment = StatusBarAlignment.Right,
            Priority = 90,
            CommandId = CmdOpenConverter,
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

    private Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        if (_context is null)
        {
            return Task.FromResult(default(T)!);
        }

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

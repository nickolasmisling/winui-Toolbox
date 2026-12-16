using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.ApiClient.Core;
using Toolbox.Extension.ApiClient.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.ApiClient;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension providing a native REST &amp; HTTP API Studio
/// (Thunder Client / Postman experience built in 100% pure C# WinUI 3 code).
/// </summary>
public sealed class ApiClientExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.api-client";
    public const string ActivityId = "toolbox.api-client.activity";
    public const string StatusBarItemId = "toolbox.api-client.status";

    public const string CmdNewRequest = "apiClient.newRequest";
    public const string CmdImportCurl = "apiClient.importCurl";
    public const string CmdOpenPreset = "apiClient.openPreset";
    public const string CmdOpenHttpFile = "apiClient.openHttpFile";
    public const string CmdManageEnvironments = "apiClient.manageEnvironments";

    private IExtensionContext? _context;
    private ApiStateStore? _store;
    private ApiRequestExecutor? _executor;
    private ApiSidebarView? _sidebarView;
    private FrameworkElement? _lastHostElement;
    private ApiResponseModel? _lastResponse;
    private readonly List<WeakReference<ApiRequestTabView>> _openTabs = new();
    private int _requestCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _executor = new ApiRequestExecutor();
        _store = new ApiStateStore(
            loadSetting: key => context.Settings.Get<string>(ExtensionId, key, null),
            saveSetting: (key, val) => context.Settings.Set(ExtensionId, key, val));
        _store.StateChanged += HandleStoreStateChanged;

        // Register Activity Bar Item (Order 30, Globe/Network glyph \uE774)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "API Studio",
            IconGlyph = "\uE774",
            Order = 30,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdNewRequest
        });

        // Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewRequest,
                Title = "New HTTP Request",
                Category = "API Studio",
                IconGlyph = "\uE774"
            },
            arg => RunOnUiThreadAsync(() =>
            {
                HttpRequestDefinition initial = arg is HttpRequestDefinition provided
                    ? provided.Clone(preserveId: false)
                    : CreateBlankRequest();
                OpenRequestTab(initial, openInSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdImportCurl,
                Title = "Import cURL Command...",
                Category = "API Studio",
                IconGlyph = "\uE8B5"
            },
            HandleImportCurlCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenPreset,
                Title = "Open Sample API Preset",
                Category = "API Studio",
                IconGlyph = "\uE768"
            },
            arg => RunOnUiThreadAsync(() =>
            {
                HttpRequestDefinition preset = arg is string presetId
                    ? ApiPresets.FindPresetById(presetId) ?? ApiPresets.GetBuiltInPresets()[0].Clone(preserveId: false)
                    : ApiPresets.GetBuiltInPresets()[0].Clone(preserveId: false);

                OpenRequestTab(preset, openInSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenHttpFile,
                Title = "Open .http File in API Studio",
                Category = "API Studio",
                IconGlyph = "\uE8E5"
            },
            HandleOpenHttpFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdManageEnvironments,
                Title = "Manage API Environments & Variables",
                Category = "API Studio",
                IconGlyph = "\uE713"
            },
            _ => RunOnUiThreadAsync(async () =>
            {
                FrameworkElement? host = ResolveDialogHost();
                if (host is not null && _store is not null)
                {
                    await ShowManageEnvironmentsAsync(host);
                }
            }));

        // Register Dynamic File Context Action for .http / .rest files
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = "toolbox.api-client.fileAction.openHttp",
            Title = "Open in API Studio",
            IconGlyph = "\uE774",
            Extensions = new[] { ".http", ".rest" },
            CommandId = CmdOpenHttpFile,
            Priority = 80,
            Category = "API Studio"
        });

        UpdateStatusBar();
        context.Logger.Info("ApiClient", $"Activated API Studio extension (env: {_store.ActiveEnvironment.Name}).");
    }

    public void Deactivate()
    {
        foreach (WeakReference<ApiRequestTabView> weakRef in _openTabs)
        {
            if (weakRef.TryGetTarget(out ApiRequestTabView? tab))
            {
                tab.CancelInFlightRequest();
            }
        }
        _openTabs.Clear();

        if (_store is not null)
        {
            _store.StateChanged -= HandleStoreStateChanged;
        }

        _executor?.Dispose();
        _executor = null;

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("ApiClient", "Deactivated API Studio extension.");
        }

        _sidebarView = null;
        _lastHostElement = null;
        _lastResponse = null;
        _store = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_store is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _sidebarView = new ApiSidebarView(
            store: _store,
            onNewRequest: () => OpenRequestTab(CreateBlankRequest(), openInSplit: false),
            onImportCurl: () => _ = _context?.Commands.ExecuteCommandAsync(CmdImportCurl),
            onOpenHttpFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenHttpFile),
            onOpenRequest: (req, inSplit) => OpenRequestTab(req, inSplit),
            onCopyAsCurl: CopyRequestAsCurl,
            onManageEnvironments: ShowManageEnvironmentsAsync);

        _lastHostElement = _sidebarView;
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        HttpRequestDefinition starter = ApiPresets.GetBuiltInPresets()[0].Clone(preserveId: false);
        ApiRequestTabView view = CreateRequestTabView(starter, tabId: null);
        return view;
    }

    private ApiRequestTabView CreateRequestTabView(HttpRequestDefinition request, string? tabId)
    {
        if (_context is null || _store is null || _executor is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new ApiRequestTabView(
            context: _context,
            store: _store,
            executor: _executor,
            initialRequest: request,
            tabId: tabId,
            onResponseReceived: response =>
            {
                _lastResponse = response;
                UpdateStatusBar();
            },
            onManageEnvironments: ShowManageEnvironmentsAsync);

        _lastHostElement = view;
        PruneDeadTabRefs();
        _openTabs.Add(new WeakReference<ApiRequestTabView>(view));
        return view;
    }

    private void OpenRequestTab(HttpRequestDefinition request, bool openInSplit)
    {
        if (_context is null)
        {
            return;
        }

        _requestCounter++;
        string tabId = $"apiClient.req.{_requestCounter}";
        string method = string.IsNullOrWhiteSpace(request.Method) ? "GET" : request.Method.Trim().ToUpperInvariant();
        string label = string.IsNullOrWhiteSpace(request.Name) ? $"Request {_requestCounter}" : request.Name.Trim();
        if (label.Length > 26)
        {
            label = label[..26] + "…";
        }

        string tabTitle = label.StartsWith(method + " ", StringComparison.OrdinalIgnoreCase)
            ? label
            : $"{method} {label}";

        ApiRequestTabView view = CreateRequestTabView(request, tabId);

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = tabTitle,
            Tooltip = $"{method} {request.Url}",
            IconGlyph = "\uE774",
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (openInSplit)
        {
            _context.Workbench.OpenTabInSplit(descriptor);
        }
        else
        {
            _context.Workbench.OpenTab(descriptor);
        }
    }

    private async Task HandleImportCurlCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        // Direct string argument -> parse immediately without dialog
        if (argument is string rawCurl && !string.IsNullOrWhiteSpace(rawCurl))
        {
            if (CurlConverter.TryParse(rawCurl, out HttpRequestDefinition? parsed, out string? error) && parsed is not null)
            {
                await RunOnUiThreadAsync(() =>
                {
                    OpenRequestTab(parsed, openInSplit: false);
                    _context.Workbench.ShowNotification("cURL Imported", $"Opened '{parsed.Name}'.", NotificationLevel.Success);
                    return Task.CompletedTask;
                });
            }
            else
            {
                _context.Workbench.ShowNotification("cURL Parse Failed", error ?? "Invalid cURL command.", NotificationLevel.Error);
            }

            return;
        }

        await RunOnUiThreadAsync(async () =>
        {
            FrameworkElement? host = ResolveDialogHost();
            if (host is null)
            {
                _context.Workbench.OpenSidebar(ActivityId);
                OpenRequestTab(CreateBlankRequest(), openInSplit: false);
                _context.Workbench.ShowNotification(
                    "Open API Studio First",
                    "API Studio is now open — click Import cURL again to paste your command.",
                    NotificationLevel.Info);
                return;
            }

            HttpRequestDefinition? imported = await ApiDialogs.ShowImportCurlDialogAsync(host);
            if (imported is not null)
            {
                OpenRequestTab(imported, openInSplit: false);
                _context.Workbench.ShowNotification("cURL Imported", $"Imported '{imported.Name}'.", NotificationLevel.Success);
            }
        });
    }

    private async Task HandleOpenHttpFileCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".http");
                picker.FileTypeFilter.Add(".rest");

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
            _context.Logger.Error("ApiClient", $"Failed to read .http file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Read Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        HttpFileParser.ParsedHttpFile parsed = HttpFileParser.Parse(content);
        string fileName = Path.GetFileName(filePath);

        if (parsed.Requests.Count == 0)
        {
            _context.Workbench.ShowNotification(
                "No HTTP Requests Found",
                $"'{fileName}' did not contain any recognizable HTTP requests.",
                NotificationLevel.Warning);
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            // Open up to 5 requests from the .http file so large files don't flood the tab strip.
            int toOpen = Math.Min(parsed.Requests.Count, 5);
            for (int i = 0; i < toOpen; i++)
            {
                HttpRequestDefinition req = parsed.Requests[i];
                if (string.IsNullOrWhiteSpace(req.Name))
                {
                    req.Name = toOpen == 1 ? Path.GetFileNameWithoutExtension(fileName) : $"{fileName} #{i + 1}";
                }

                OpenRequestTab(req, openInSplit: false);
            }

            string summary = parsed.Requests.Count == 1
                ? $"Opened '{parsed.Requests[0].Name}' from '{fileName}'."
                : $"Opened {toOpen} of {parsed.Requests.Count} requests from '{fileName}'.";
            _context.Workbench.ShowNotification(".http File Loaded", summary, NotificationLevel.Success);
            return Task.CompletedTask;
        });
    }

    private async Task ShowManageEnvironmentsAsync(FrameworkElement host)
    {
        if (_store is null || _context is null)
        {
            return;
        }

        bool saved = await ApiDialogs.ShowManageEnvironmentsDialogAsync(host, _store);
        if (saved)
        {
            _context.Workbench.ShowNotification(
                "Environments Updated",
                $"Active environment: '{_store.ActiveEnvironment.Name}' ({_store.ActiveEnvironment.Variables.Count} variables).",
                NotificationLevel.Success);
        }
    }

    private void CopyRequestAsCurl(HttpRequestDefinition request)
    {
        if (_context is null || _store is null)
        {
            return;
        }

        string curl = CurlConverter.ToCurl(request, _store.ActiveEnvironment.Variables, multiLine: true);
        _context.Workbench.CopyToClipboard(curl);
        _context.Workbench.ShowNotification("Copied as cURL", $"Copied '{request.Name}' as cURL.", NotificationLevel.Success);
    }

    private void HandleStoreStateChanged()
    {
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        if (_context is null || _store is null)
        {
            return;
        }

        string envName = _store.ActiveEnvironment.Name;
        string text;
        string tooltip;

        if (_lastResponse is not null)
        {
            text = $"API: {envName} • {_lastResponse.StatusDisplay} ({_lastResponse.ElapsedMs} ms)";
            tooltip = $"Active API Environment: {envName}\nLast Request: {_lastResponse.Method} {_lastResponse.ResolvedUrl}\nStatus: {_lastResponse.StatusDisplay} in {_lastResponse.ElapsedMs} ms\nClick to open a new HTTP request.";
        }
        else
        {
            text = $"API: {envName}";
            tooltip = $"Active API Environment: {envName} ({_store.ActiveEnvironment.Variables.Count} variables). Click to open a new HTTP request.";
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = tooltip,
            Alignment = StatusBarAlignment.Right,
            Priority = 30,
            CommandId = CmdNewRequest
        });
    }

    private FrameworkElement? ResolveDialogHost()
    {
        if (_sidebarView?.XamlRoot is not null)
        {
            return _sidebarView;
        }

        if (_lastHostElement?.XamlRoot is not null)
        {
            return _lastHostElement;
        }

        foreach (WeakReference<ApiRequestTabView> weakRef in _openTabs)
        {
            if (weakRef.TryGetTarget(out ApiRequestTabView? tab) && tab.XamlRoot is not null)
            {
                return tab;
            }
        }

        return null;
    }

    private void PruneDeadTabRefs()
    {
        _openTabs.RemoveAll(wr => !wr.TryGetTarget(out _));
    }

    private static HttpRequestDefinition CreateBlankRequest() => new()
    {
        Name = "New Request",
        Method = "GET",
        Url = "{{baseUrl}}/posts?_limit=5",
        QueryParams = new List<KeyValueEntry> { new("_limit", "5") },
        Headers = new List<KeyValueEntry> { new("Accept", "application/json") }
    };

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

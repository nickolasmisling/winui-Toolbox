using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.RealtimeApi.Core;
using Toolbox.Extension.RealtimeApi.UI;

namespace Toolbox.Extension.RealtimeApi;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #23: WebSocket, SSE &amp; GraphQL Studio.
/// Provides pure-.NET BCL WebSocket streaming, Server-Sent Events parsing, and GraphQL
/// query execution + schema introspection in 100% pure-C# WinUI 3 UI.
/// </summary>
public sealed class RealtimeApiExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.realtime-api";
    public const string ActivityId = "toolbox.realtime-api.activity";
    public const string StatusBarItemId = "toolbox.realtime-api.status";

    public const string CmdOpenWebSocket = "realtimeApi.openWebSocket";
    public const string CmdOpenSse = "realtimeApi.openSse";
    public const string CmdOpenGraphQl = "realtimeApi.openGraphQl";

    private const string SavedEndpointsSettingKey = "savedEndpointsJson";

    private IExtensionContext? _context;
    private RealtimeSidebarView? _sidebarView;
    private readonly List<RealtimeApiTabView> _openTabs = new();
    private readonly List<SavedEndpointItem> _savedEndpoints = new();
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        LoadSavedEndpoints();

        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Realtime & GraphQL",
            IconGlyph = "\uEC05",
            Order = 230,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenWebSocket
        });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenWebSocket,
                Title = "Open WebSocket Client",
                Category = "Realtime & GraphQL",
                IconGlyph = "\uEC05",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenModeTab(RealtimeMode.WebSocket, inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenSse,
                Title = "Open SSE Event Streamer",
                Category = "Realtime & GraphQL",
                IconGlyph = "\uE95A",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenModeTab(RealtimeMode.Sse, inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenGraphQl,
                Title = "Open GraphQL Studio",
                Category = "Realtime & GraphQL",
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenModeTab(RealtimeMode.GraphQl, inSplit: false);
                return Task.CompletedTask;
            }));

        UpdateStatusBar("WS: Disconnected");
        context.Logger.Info("RealtimeApi", "Activated WebSocket, SSE & GraphQL Studio extension.");
    }

    public void Deactivate()
    {
        foreach (RealtimeApiTabView tab in _openTabs)
        {
            try
            {
                tab.DisposeSession();
            }
            catch
            {
                // Ignore cleanup errors during deactivation.
            }
        }

        _openTabs.Clear();

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.Logger.Info("RealtimeApi", "Deactivated WebSocket, SSE & GraphQL Studio extension.");
        }

        _sidebarView = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new RealtimeSidebarView(
            onOpenMode: mode => OpenModeTab(mode, inSplit: false),
            onOpenPreset: OpenPresetTab,
            onOpenSaved: OpenSavedTab,
            onRemoveSaved: RemoveSavedEndpoint,
            getSavedEndpoints: () => _savedEndpoints.ToList());
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new RealtimeApiTabView(_context, UpdateStatusBar, SaveEndpoint);
        _openTabs.Add(view);
        return view;
    }

    private void OpenModeTab(RealtimeMode mode, bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        _tabCounter++;
        string tabId = $"realtimeApi.tab.{_tabCounter}";
        string title = mode switch
        {
            RealtimeMode.WebSocket => $"WebSocket {_tabCounter}",
            RealtimeMode.Sse => $"SSE Stream {_tabCounter}",
            RealtimeMode.GraphQl => $"GraphQL {_tabCounter}",
            _ => $"Realtime {_tabCounter}"
        };

        var view = new RealtimeApiTabView(_context, UpdateStatusBar, SaveEndpoint);
        view.SwitchMode(mode);
        _openTabs.Add(view);

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Realtime & GraphQL Studio",
            IconGlyph = "\uEC05",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (inSplit) _context.Workbench.OpenTabInSplit(descriptor);
        else _context.Workbench.OpenTab(descriptor);
    }

    private void OpenPresetTab(RealtimePreset preset, bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        _tabCounter++;
        string tabId = $"realtimeApi.preset.{preset.Id}.{_tabCounter}";
        var view = new RealtimeApiTabView(_context, UpdateStatusBar, SaveEndpoint);
        view.LoadPreset(preset);
        _openTabs.Add(view);

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = preset.Name,
            Tooltip = preset.Description,
            IconGlyph = "\uEC05",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (inSplit) _context.Workbench.OpenTabInSplit(descriptor);
        else _context.Workbench.OpenTab(descriptor);
    }

    private void OpenSavedTab(SavedEndpointItem item)
    {
        if (_context is null)
        {
            return;
        }

        _tabCounter++;
        string tabId = $"realtimeApi.saved.{_tabCounter}";
        var view = new RealtimeApiTabView(_context, UpdateStatusBar, SaveEndpoint);
        view.LoadSavedEndpoint(item);
        _openTabs.Add(view);

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = item.Name,
            Tooltip = item.EndpointUrl,
            IconGlyph = "\uEC05",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void SaveEndpoint(SavedEndpointItem item)
    {
        _savedEndpoints.RemoveAll(s => string.Equals(s.Id, item.Id, StringComparison.OrdinalIgnoreCase));
        _savedEndpoints.Insert(0, item);
        if (_savedEndpoints.Count > 25)
        {
            _savedEndpoints.RemoveRange(25, _savedEndpoints.Count - 25);
        }

        PersistSavedEndpoints();
        _sidebarView?.RefreshSavedEndpoints();
    }

    private void RemoveSavedEndpoint(string id)
    {
        _savedEndpoints.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        PersistSavedEndpoints();
        _sidebarView?.RefreshSavedEndpoints();
    }

    private void LoadSavedEndpoints()
    {
        _savedEndpoints.Clear();
        if (_context is null)
        {
            return;
        }

        string? raw = _context.Settings.Get<string>(ExtensionId, SavedEndpointsSettingKey, null);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        try
        {
            List<SavedEndpointItem>? items = JsonSerializer.Deserialize<List<SavedEndpointItem>>(raw);
            if (items is not null)
            {
                _savedEndpoints.AddRange(items);
            }
        }
        catch
        {
            // Ignore corrupted settings payload.
        }
    }

    private void PersistSavedEndpoints()
    {
        if (_context is null)
        {
            return;
        }

        string json = JsonSerializer.Serialize(_savedEndpoints);
        _context.Settings.Set(ExtensionId, SavedEndpointsSettingKey, json);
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
            Tooltip = "Realtime & GraphQL Studio — click to open WebSocket Client",
            Alignment = StatusBarAlignment.Right,
            Priority = 230,
            CommandId = CmdOpenWebSocket,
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

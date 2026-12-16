using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.AiMcpStudio.Core;
using Toolbox.Extension.AiMcpStudio.UI;

namespace Toolbox.Extension.AiMcpStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #19: AI &amp; Automation Studio.
/// Provides Model Client, authenticated loopback HTTP API, compact 6-tool MCP server,
/// Action Console, and Workflow Profiles.
/// </summary>
public sealed class AiMcpStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.ai-mcp-studio";
    public const string ActivityId = "toolbox.ai-mcp-studio.activity";
    public const string StatusBarItemId = "toolbox.ai-mcp-studio.status";
    public const string MainTabId = "toolbox.ai-mcp-studio.main";
    private const string WorkflowsSettingsKey = "workflows.profiles.json";

    public const string CmdOpenModelClient = "aiStudio.openModelClient";
    public const string CmdOpenServer = "aiStudio.openServer";
    public const string CmdToggleServer = "aiStudio.toggleServer";
    public const string CmdOpenWorkflows = "aiStudio.openWorkflows";
    public const string CmdRunWorkflow = "aiStudio.runWorkflow";

    private IExtensionContext? _context;
    private SecurityPolicy? _policy;
    private AuditLogService? _auditLog;
    private ModelClientService? _modelClient;
    private LocalApiServer? _server;
    private WorkflowProfileService? _workflows;
    private ToolboxActionHost? _actionHost;

    private AiMcpStudioTabView? _tabView;
    private AiMcpStudioSidebarView? _sidebarView;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        _policy = new SecurityPolicy();
        _auditLog = new AuditLogService();
        _modelClient = new ModelClientService();
        _actionHost = new ToolboxActionHost(context);
        _server = new LocalApiServer(_actionHost, _policy, _auditLog);
        _server.StateChanged += UpdateStatusBarSafe;

        _workflows = new WorkflowProfileService(
            _actionHost,
            _policy,
            _auditLog,
            loadJson: () => context.Settings.Get<string>(ExtensionId, WorkflowsSettingsKey),
            saveJson: json => context.Settings.Set(ExtensionId, WorkflowsSettingsKey, json));

        // 1. Activity Bar (Order 190, glyph \uE99A)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "AI & Automation",
            IconGlyph = "\uE99A",
            Order = 190,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenModelClient
        });

        // 2. Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenModelClient,
                Title = "Open AI Model Client",
                Category = "AI & Automation",
                IconGlyph = "\uE8BD",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() => { OpenOrSwitchTab(AiStudioMode.ModelClient); return Task.CompletedTask; }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenServer,
                Title = "Open Local API & MCP Server",
                Category = "AI & Automation",
                IconGlyph = "\uE968",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() => { OpenOrSwitchTab(AiStudioMode.LocalApiMcp); return Task.CompletedTask; }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdToggleServer,
                Title = "Toggle Local API & MCP Server",
                Category = "AI & Automation",
                IconGlyph = "\uE768",
                ExtensionId = ExtensionId
            },
            _ =>
            {
                if (_server is not null)
                {
                    if (_server.IsRunning) _server.Stop();
                    else _server.Start(_server.Port);
                }
                return Task.CompletedTask;
            });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenWorkflows,
                Title = "Open Workflow Profiles",
                Category = "AI & Automation",
                IconGlyph = "\uE9D5",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() => { OpenOrSwitchTab(AiStudioMode.Workflows); return Task.CompletedTask; }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdRunWorkflow,
                Title = "Run Workflow Profile",
                Category = "AI & Automation",
                IconGlyph = "\uE768",
                ExtensionId = ExtensionId
            },
            arg => RunOnUiThreadAsync(async () =>
            {
                string? wfId = arg as string;
                if (string.IsNullOrWhiteSpace(wfId))
                {
                    wfId = _workflows?.GetProfiles().FirstOrDefault()?.Id;
                }
                if (!string.IsNullOrWhiteSpace(wfId))
                {
                    AiMcpStudioTabView tab = OpenOrSwitchTab(AiStudioMode.Workflows);
                    await tab.RunWorkflowByIdAsync(wfId);
                }
            }));

        // 3. Initial Status Bar (servers remain OFF by default)
        UpdateStatusBarSafe();
    }

    public void Deactivate()
    {
        if (_server is not null)
        {
            _server.StateChanged -= UpdateStatusBarSafe;
            _server.Dispose();
            _server = null;
        }

        _modelClient?.Dispose();
        _modelClient = null;

        try
        {
            _context?.Workbench.RemoveStatusBarItem(StatusBarItemId);
        }
        catch
        {
            // Ignore during shutdown.
        }
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new AiMcpStudioSidebarView(
            _context!,
            _server!,
            _workflows!,
            () => _tabView?.CurrentModelOptions ?? new ModelRequestOptions(
                LlmProviderKind.OpenAiCompatible,
                ModelClientService.GetDefaultBaseUrl(LlmProviderKind.OpenAiCompatible),
                ModelClientService.GetDefaultModel(LlmProviderKind.OpenAiCompatible),
                ModelClientService.GetDefaultEnvVarName(LlmProviderKind.OpenAiCompatible),
                string.Empty),
            mode => OpenOrSwitchTab(mode),
            wfId => _ = RunOnUiThreadAsync(async () =>
            {
                AiMcpStudioTabView tab = OpenOrSwitchTab(AiStudioMode.Workflows);
                await tab.RunWorkflowByIdAsync(wfId);
            }));
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        _tabView = new AiMcpStudioTabView(
            _context!,
            _actionHost!,
            _modelClient!,
            _server!,
            _policy!,
            _auditLog!,
            _workflows!,
            () => _sidebarView?.RefreshState(),
            AiStudioMode.ModelClient);
        return _tabView;
    }

    private AiMcpStudioTabView OpenOrSwitchTab(AiStudioMode mode)
    {
        _context!.Workbench.OpenTab(new TabDescriptor
        {
            Id = MainTabId,
            Title = "AI & Automation",
            IconGlyph = "\uE99A",
            ExtensionId = ExtensionId,
            ReuseExisting = true,
            ContentFactory = () =>
            {
                _tabView ??= (AiMcpStudioTabView)CreateDefaultMainView();
                return _tabView;
            }
        });

        _tabView ??= (AiMcpStudioTabView)CreateDefaultMainView();
        _tabView.SwitchMode(mode);
        return _tabView;
    }

    private void UpdateStatusBarSafe()
    {
        if (_context is null || _server is null) return;
        try
        {
            string text = _server.IsRunning
                ? $"API :{_server.Port} ON · {_server.CallCount} calls"
                : "AI: OFF";

            _context.Workbench.SetStatusBarItem(new StatusBarItem
            {
                Id = StatusBarItemId,
                Text = text,
                Tooltip = _server.IsRunning
                    ? $"Loopback API & MCP active on 127.0.0.1:{_server.Port}"
                    : "AI & Automation Studio (Local API & MCP OFF)",
                Alignment = StatusBarAlignment.Right,
                Priority = 15,
                CommandId = CmdOpenServer,
                ExtensionId = ExtensionId
            });
        }
        catch
        {
            // Safe in headless test activation.
        }
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context!.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult(null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private sealed class ToolboxActionHost : IActionHost
    {
        private readonly IExtensionContext _ctx;

        public ToolboxActionHost(IExtensionContext ctx)
        {
            _ctx = ctx;
        }

        public IReadOnlyList<ActionDescriptor> ListActions()
        {
            return _ctx.Commands.GetCommands()
                .Select(c => new ActionDescriptor(c.Id, c.Title, c.Category, c.ExtensionId, c.ShortcutHint, c.IconGlyph))
                .ToArray();
        }

        public ActionDescriptor? DescribeAction(string commandId)
        {
            return ListActions().FirstOrDefault(a => a.Id.Equals(commandId, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<ActionInvokeResult> InvokeAsync(string commandId, string? argJson, CancellationToken ct)
        {
            if (!_ctx.Commands.HasCommand(commandId))
            {
                return new ActionInvokeResult(false, "NotFound", 0, null, "action_not_found", $"Command '{commandId}' not found.");
            }

            object? parsedArg = null;
            if (!string.IsNullOrWhiteSpace(argJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(argJson);
                    parsedArg = doc.RootElement.ValueKind == JsonValueKind.String
                        ? doc.RootElement.GetString()
                        : doc.RootElement.Clone();
                }
                catch
                {
                    parsedArg = argJson;
                }
            }

            var sw = Stopwatch.StartNew();
            var tcs = new TaskCompletionSource<ActionInvokeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));

            _ctx.Workbench.DispatchOnUIThread(async () =>
            {
                try
                {
                    await _ctx.Commands.ExecuteCommandAsync(commandId, parsedArg);
                    sw.Stop();
                    tcs.TrySetResult(new ActionInvokeResult(true, "Succeeded", sw.ElapsedMilliseconds, "{\"ok\":true}"));
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    tcs.TrySetResult(new ActionInvokeResult(false, "Failed", sw.ElapsedMilliseconds, null, "execution_error", ex.Message));
                }
            });

            return await tcs.Task.ConfigureAwait(false);
        }

        public WorkspaceSnapshot GetWorkspaceSnapshot()
        {
            string theme = "Dark Fluent";
            IReadOnlyList<string> tabs = Array.Empty<string>();
            try { theme = _ctx.Workbench.GetActiveThemeName(); } catch { /* ignore */ }
            try { tabs = _ctx.Workbench.GetOpenTabIds(); } catch { /* ignore */ }

            string[] loaded = _ctx.Commands.GetCommands()
                .Select(c => c.ExtensionId)
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToArray();

            return new WorkspaceSnapshot(theme, tabs, ExtensionId, loaded);
        }
    }
}

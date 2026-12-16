using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.AiMcpStudio.Core;

namespace Toolbox.Extension.AiMcpStudio.UI;

public enum AiStudioMode
{
    ModelClient = 0,
    LocalApiMcp = 1,
    ActionConsole = 2,
    Workflows = 3
}

internal sealed class AiMcpStudioSidebarView : Grid
{
    private readonly IExtensionContext _context;
    private readonly LocalApiServer _server;
    private readonly WorkflowProfileService _workflows;
    private readonly Func<ModelRequestOptions> _getModelOptions;
    private readonly Action<AiStudioMode> _openMode;
    private readonly Action<string> _runWorkflow;

    private readonly Border _serverPill;
    private readonly TextBlock _serverPillText;
    private readonly TextBlock _serverPortText;
    private readonly Button _startStopBtn;
    private readonly Button _copyUrlBtn;
    private readonly Button _copyTokenBtn;

    private readonly TextBlock _providerSummaryText;
    private readonly TextBlock _keyStatusText;
    private readonly StackPanel _workflowsList;

    public AiMcpStudioSidebarView(
        IExtensionContext context,
        LocalApiServer server,
        WorkflowProfileService workflows,
        Func<ModelRequestOptions> getModelOptions,
        Action<AiStudioMode> openMode,
        Action<string> runWorkflow)
    {
        _context = context;
        _server = server;
        _workflows = workflows;
        _getModelOptions = getModelOptions;
        _openMode = openMode;
        _runWorkflow = runWorkflow;

        Padding = new Thickness(10);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(AiMcpStudioTheme.MakeIcon("\uE99A", 16, AiMcpStudioTheme.AccentText(this)));
        header.Children.Add(new TextBlock
        {
            Text = "AI & Automation",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        SetRow(header, 0);
        Children.Add(header);

        var scroll = new ScrollViewer();
        var body = new StackPanel { Spacing = 12 };

        // 1. Model Quick Status Card
        _providerSummaryText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        _keyStatusText = new TextBlock { FontSize = 11.5, Foreground = AiMcpStudioTheme.SecondaryText(this), TextWrapping = TextWrapping.Wrap };
        var openModelBtn = AiMcpStudioTheme.MakeIconTextButton("\uE8BD", "Open Model Client", accent: true);
        openModelBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        openModelBtn.Click += (_, _) => _openMode(AiStudioMode.ModelClient);

        var modelStack = new StackPanel { Spacing = 6 };
        modelStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Model Client", this));
        modelStack.Children.Add(_providerSummaryText);
        modelStack.Children.Add(_keyStatusText);
        modelStack.Children.Add(openModelBtn);
        body.Children.Add(AiMcpStudioTheme.MakeCard(this, modelStack));

        // 2. Local API & MCP Server Card
        _serverPillText = new TextBlock { Text = "OFF", FontSize = 11, FontWeight = FontWeights.Bold };
        _serverPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 2),
            Child = _serverPillText
        };
        _serverPortText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };

        var pillRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pillRow.Children.Add(_serverPill);
        pillRow.Children.Add(_serverPortText);

        _startStopBtn = AiMcpStudioTheme.MakeIconTextButton("\uE768", "Start Server");
        _startStopBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        _startStopBtn.Click += (_, _) =>
        {
            if (_server.IsRunning)
            {
                _server.Stop();
            }
            else
            {
                try
                {
                    _server.Start(_server.Port);
                }
                catch (Exception ex)
                {
                    _context.Workbench.ShowNotification("Server Error", ex.Message, NotificationLevel.Error);
                }
            }
            RefreshState();
        };

        _copyUrlBtn = AiMcpStudioTheme.MakeIconTextButton("\uE8C8", "Copy URL");
        _copyUrlBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard($"http://127.0.0.1:{_server.Port}");
            _context.Workbench.ShowNotification("Copied", "Loopback server URL copied.", NotificationLevel.Info);
        };

        _copyTokenBtn = AiMcpStudioTheme.MakeIconTextButton("\uE8D7", "Copy Token");
        _copyTokenBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_server.CurrentToken);
            _context.Workbench.ShowNotification("Copied", "Session bearer token copied.", NotificationLevel.Info);
        };

        var copyRow = new Grid { ColumnSpacing = 6 };
        copyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        copyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _copyUrlBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        _copyTokenBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetColumn(_copyUrlBtn, 0);
        SetColumn(_copyTokenBtn, 1);
        copyRow.Children.Add(_copyUrlBtn);
        copyRow.Children.Add(_copyTokenBtn);

        var serverStack = new StackPanel { Spacing = 6 };
        serverStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Local API & MCP", this));
        serverStack.Children.Add(pillRow);
        serverStack.Children.Add(_startStopBtn);
        serverStack.Children.Add(copyRow);
        body.Children.Add(AiMcpStudioTheme.MakeCard(this, serverStack));

        // 3. Mode Launchers
        var modesStack = new StackPanel { Spacing = 6 };
        modesStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Studio Modes", this));
        modesStack.Children.Add(MakeModeButton("\uE968", "Local API & MCP", AiStudioMode.LocalApiMcp));
        modesStack.Children.Add(MakeModeButton("\uE756", "Action Console", AiStudioMode.ActionConsole));
        modesStack.Children.Add(MakeModeButton("\uE9D5", "Workflows", AiStudioMode.Workflows));
        body.Children.Add(AiMcpStudioTheme.MakeCard(this, modesStack));

        // 4. Saved Workflows
        _workflowsList = new StackPanel { Spacing = 4 };
        var wfStack = new StackPanel { Spacing = 6 };
        wfStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Saved Workflows", this));
        wfStack.Children.Add(_workflowsList);
        body.Children.Add(AiMcpStudioTheme.MakeCard(this, wfStack));

        scroll.Content = body;
        SetRow(scroll, 1);
        Children.Add(scroll);

        _server.StateChanged += () => _context.Workbench.DispatchOnUIThread(RefreshState);
        Loaded += (_, _) => RefreshState();
        RefreshState();
    }

    private Button MakeModeButton(string glyph, string label, AiStudioMode mode)
    {
        var btn = AiMcpStudioTheme.MakeIconTextButton(glyph, label);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        btn.Click += (_, _) => _openMode(mode);
        return btn;
    }

    public void RefreshState()
    {
        ModelRequestOptions opts = _getModelOptions();
        _providerSummaryText.Text = $"{opts.Provider} · {opts.Model}";
        string keyStatus = opts.Provider == LlmProviderKind.FakeEcho
            ? "Offline echo (no key)"
            : $"{(string.IsNullOrWhiteSpace(opts.EnvVarName) ? "ENV" : opts.EnvVarName)}: {ModelClientService.GetEnvVarKeyStatus(opts.EnvVarName)}";
        _keyStatusText.Text = keyStatus;

        bool running = _server.IsRunning;
        _serverPillText.Text = running ? "ON" : "OFF";
        _serverPillText.Foreground = running ? AiMcpStudioTheme.SuccessForeground(this) : AiMcpStudioTheme.SecondaryText(this);
        _serverPill.Background = running ? AiMcpStudioTheme.SuccessBackground(this) : AiMcpStudioTheme.SubtleSurface(this);
        _serverPortText.Text = running
            ? $"127.0.0.1:{_server.Port} · {_server.CallCount} calls"
            : $"127.0.0.1:{_server.Port} (stopped)";

        if (_startStopBtn.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock tb)
        {
            tb.Text = running ? "Stop Server" : "Start Server";
        }

        _workflowsList.Children.Clear();
        IReadOnlyList<WorkflowProfile> profiles = _workflows.GetProfiles();
        foreach (WorkflowProfile p in profiles)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameTb = new TextBlock
            {
                Text = p.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var runBtn = new Button
            {
                Content = AiMcpStudioTheme.MakeIcon("\uE768", 11),
                Padding = new Thickness(6, 3, 6, 3)
            };
            ToolTipService.SetToolTip(runBtn, $"Run '{p.Name}'");
            string id = p.Id;
            runBtn.Click += (_, _) => _runWorkflow(id);

            SetColumn(nameTb, 0);
            SetColumn(runBtn, 1);
            row.Children.Add(nameTb);
            row.Children.Add(runBtn);
            _workflowsList.Children.Add(row);
        }
    }
}

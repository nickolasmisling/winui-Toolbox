using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.AiMcpStudio.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.AiMcpStudio.UI;

internal sealed class AiMcpStudioTabView : Grid
{
    private readonly IExtensionContext _context;
    private readonly IActionHost _actionHost;
    private readonly ModelClientService _modelClient;
    private readonly LocalApiServer _server;
    private readonly SecurityPolicy _policy;
    private readonly AuditLogService _auditLog;
    private readonly WorkflowProfileService _workflows;
    private readonly Action _onModelOptionsChanged;

    private AiStudioMode _currentMode = AiStudioMode.ModelClient;
    private readonly Button[] _modeButtons = new Button[4];
    private readonly Grid _contentHost = new();

    // Mode 1: Model Client
    private Grid _modelView = null!;
    private ComboBox _providerBox = null!;
    private TextBox _baseUrlBox = null!;
    private TextBox _modelNameBox = null!;
    private TextBox _envVarBox = null!;
    private TextBlock _keyStatusBadge = null!;
    private TextBox _systemPromptBox = null!;
    private TextBox _tempBox = null!;
    private TextBox _maxTokensBox = null!;
    private StackPanel _chatTranscript = null!;
    private ScrollViewer _chatScroll = null!;
    private TextBox _chatInputBox = null!;
    private Button _sendBtn = null!;
    private Button _cancelBtn = null!;
    private TextBlock _modelStatusText = null!;

    // Mode 2: Local API & MCP
    private Grid _serverView = null!;
    private TextBox _portBox = null!;
    private Button _serverToggleBtn = null!;
    private Border _serverStatusBadge = null!;
    private TextBlock _serverStatusBadgeText = null!;
    private TextBox _tokenBox = null!;
    private ToggleSwitch _allowInvokeToggle = null!;
    private Border _allowInvokeWarning = null!;
    private TextBox _denyListBox = null!;
    private TextBlock _toolsBytesText = null!;
    private TextBox _mcpSnippetBox = null!;
    private TextBlock _selfTestResultText = null!;
    private StackPanel _auditRowsPanel = null!;

    // Mode 3: Action Console
    private Grid _consoleView = null!;
    private TextBox _actionFilterBox = null!;
    private ListView _actionListView = null!;
    private TextBlock _selectedActionTitle = null!;
    private TextBlock _selectedActionMeta = null!;
    private TextBox _actionArgBox = null!;
    private TextBlock _actionResultText = null!;
    private ActionDescriptor? _selectedAction;

    // Mode 4: Workflows
    private Grid _workflowsView = null!;
    private ListView _workflowListView = null!;
    private TextBox _wfNameBox = null!;
    private TextBox _wfDescBox = null!;
    private TextBox _wfStepsBox = null!;
    private TextBlock _wfPreflightText = null!;
    private StackPanel _wfRunStepsPanel = null!;
    private WorkflowProfile? _selectedWorkflow;
    private CancellationTokenSource? _wfRunCts;

    public AiMcpStudioTabView(
        IExtensionContext context,
        IActionHost actionHost,
        ModelClientService modelClient,
        LocalApiServer server,
        SecurityPolicy policy,
        AuditLogService auditLog,
        WorkflowProfileService workflows,
        Action onModelOptionsChanged,
        AiStudioMode initialMode = AiStudioMode.ModelClient)
    {
        _context = context;
        _actionHost = actionHost;
        _modelClient = modelClient;
        _server = server;
        _policy = policy;
        _auditLog = auditLog;
        _workflows = workflows;
        _onModelOptionsChanged = onModelOptionsChanged;
        _currentMode = initialMode;

        Background = AiMcpStudioTheme.PageBackground(this);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        BuildHeader();
        BuildModelClientView();
        BuildLocalApiMcpView();
        BuildActionConsoleView();
        BuildWorkflowsView();

        SetRow(_contentHost, 1);
        Children.Add(_contentHost);

        _server.StateChanged += () => _context.Workbench.DispatchOnUIThread(RefreshServerView);
        _auditLog.EntryAdded += _ => _context.Workbench.DispatchOnUIThread(RefreshAuditLog);

        Loaded += (_, _) =>
        {
            RefreshCurrentMode();
        };
        Unloaded += (_, _) =>
        {
            _modelClient.CancelInFlight();
            _wfRunCts?.Cancel();
        };

        SwitchMode(initialMode);
    }

    public ModelRequestOptions CurrentModelOptions
    {
        get
        {
            var provider = (LlmProviderKind)(_providerBox?.SelectedIndex >= 0 ? _providerBox.SelectedIndex : 0);
            double temp = double.TryParse(_tempBox?.Text, out double t) ? Math.Clamp(t, 0.0, 2.0) : 0.7;
            int maxTok = int.TryParse(_maxTokensBox?.Text, out int m) ? Math.Clamp(m, 1, 32768) : 1024;
            return new ModelRequestOptions(
                Provider: provider,
                BaseUrl: _baseUrlBox?.Text?.Trim() ?? ModelClientService.GetDefaultBaseUrl(provider),
                Model: string.IsNullOrWhiteSpace(_modelNameBox?.Text) ? ModelClientService.GetDefaultModel(provider) : _modelNameBox.Text.Trim(),
                EnvVarName: _envVarBox?.Text?.Trim() ?? string.Empty,
                SystemPrompt: _systemPromptBox?.Text ?? string.Empty,
                Temperature: temp,
                MaxTokens: maxTok);
        }
    }

    public void SwitchMode(AiStudioMode mode)
    {
        _currentMode = mode;
        _contentHost.Children.Clear();
        UIElement active = mode switch
        {
            AiStudioMode.ModelClient => _modelView,
            AiStudioMode.LocalApiMcp => _serverView,
            AiStudioMode.ActionConsole => _consoleView,
            AiStudioMode.Workflows => _workflowsView,
            _ => _modelView
        };
        _contentHost.Children.Add(active);

        for (int i = 0; i < _modeButtons.Length; i++)
        {
            bool isSelected = i == (int)mode;
            _modeButtons[i].Background = isSelected ? AiMcpStudioTheme.AccentBrush(this) : AiMcpStudioTheme.SubtleSurface(this);
        }

        RefreshCurrentMode();
    }

    private void RefreshCurrentMode()
    {
        switch (_currentMode)
        {
            case AiStudioMode.ModelClient:
                RefreshKeyStatus();
                RenderChatTranscript();
                break;
            case AiStudioMode.LocalApiMcp:
                RefreshServerView();
                RefreshAuditLog();
                break;
            case AiStudioMode.ActionConsole:
                RefreshActionList();
                break;
            case AiStudioMode.Workflows:
                RefreshWorkflowList();
                break;
        }
    }

    private void BuildHeader()
    {
        var bar = new Border
        {
            Background = AiMcpStudioTheme.CardBackground(this),
            BorderBrush = AiMcpStudioTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(AiMcpStudioTheme.MakeIcon("\uE99A", 18, AiMcpStudioTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "AI & Automation Studio",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        SetColumn(titleStack, 0);
        row.Children.Add(titleStack);

        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        (string Glyph, string Label, AiStudioMode Mode)[] items =
        {
            ("\uE8BD", "Model Client", AiStudioMode.ModelClient),
            ("\uE968", "Local API & MCP", AiStudioMode.LocalApiMcp),
            ("\uE756", "Action Console", AiStudioMode.ActionConsole),
            ("\uE9D5", "Workflows", AiStudioMode.Workflows)
        };

        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var btn = AiMcpStudioTheme.MakeIconTextButton(item.Glyph, item.Label);
            btn.Click += (_, _) => SwitchMode(item.Mode);
            _modeButtons[i] = btn;
            tabs.Children.Add(btn);
        }

        SetColumn(tabs, 1);
        row.Children.Add(tabs);
        bar.Child = row;
        SetRow(bar, 0);
        Children.Add(bar);
    }

    // ==================== MODE 1: MODEL CLIENT ====================
    private void BuildModelClientView()
    {
        _modelView = new Grid { Padding = new Thickness(14), ColumnSpacing = 12 };
        _modelView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        _modelView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left config panel
        _providerBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _providerBox.Items.Add("OpenAI-compatible");
        _providerBox.Items.Add("Anthropic Messages");
        _providerBox.Items.Add("Google Gemini");
        _providerBox.Items.Add("FakeEchoProvider (Offline)");
        _providerBox.SelectedIndex = 0;

        _baseUrlBox = new TextBox { PlaceholderText = "https://api.openai.com/v1" };
        _baseUrlBox.Text = ModelClientService.GetDefaultBaseUrl(LlmProviderKind.OpenAiCompatible);

        _modelNameBox = new TextBox { PlaceholderText = "gpt-4o-mini" };
        _modelNameBox.Text = ModelClientService.GetDefaultModel(LlmProviderKind.OpenAiCompatible);

        _envVarBox = new TextBox { PlaceholderText = "OPENAI_API_KEY" };
        _envVarBox.Text = ModelClientService.GetDefaultEnvVarName(LlmProviderKind.OpenAiCompatible);
        _keyStatusBadge = new TextBlock { FontSize = 11.5, FontFamily = AiMcpStudioTheme.MonospaceFont };

        _providerBox.SelectionChanged += (_, _) =>
        {
            var p = (LlmProviderKind)Math.Max(0, _providerBox.SelectedIndex);
            _baseUrlBox.Text = ModelClientService.GetDefaultBaseUrl(p);
            _modelNameBox.Text = ModelClientService.GetDefaultModel(p);
            _envVarBox.Text = ModelClientService.GetDefaultEnvVarName(p);
            RefreshKeyStatus();
            _onModelOptionsChanged();
        };
        _envVarBox.TextChanged += (_, _) => { RefreshKeyStatus(); _onModelOptionsChanged(); };
        _modelNameBox.TextChanged += (_, _) => _onModelOptionsChanged();

        _tempBox = new TextBox { Text = "0.7" };
        _maxTokensBox = new TextBox { Text = "1024" };

        _systemPromptBox = AiMcpStudioTheme.MakeMonospaceEditor("Optional system prompt...", acceptsReturn: true, minHeight: 80);
        _systemPromptBox.Text = "You are a concise, accurate assistant for WinUI Toolbox.";

        var paramRow = new Grid { ColumnSpacing = 8 };
        paramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        paramRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tempPanel = new StackPanel { Spacing = 3 };
        tempPanel.Children.Add(new TextBlock { Text = "Temperature", FontSize = 11.5 });
        tempPanel.Children.Add(_tempBox);
        var tokPanel = new StackPanel { Spacing = 3 };
        tokPanel.Children.Add(new TextBlock { Text = "Max Tokens", FontSize = 11.5 });
        tokPanel.Children.Add(_maxTokensBox);
        SetColumn(tempPanel, 0);
        SetColumn(tokPanel, 1);
        paramRow.Children.Add(tempPanel);
        paramRow.Children.Add(tokPanel);

        var configStack = new StackPanel { Spacing = 8 };
        configStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Provider & Credentials", this));
        configStack.Children.Add(new TextBlock { Text = "Provider", FontSize = 11.5 });
        configStack.Children.Add(_providerBox);
        configStack.Children.Add(new TextBlock { Text = "Base URL (Ollama: http://localhost:11434/v1)", FontSize = 11.5 });
        configStack.Children.Add(_baseUrlBox);
        configStack.Children.Add(new TextBlock { Text = "Model", FontSize = 11.5 });
        configStack.Children.Add(_modelNameBox);
        configStack.Children.Add(new TextBlock { Text = "API Key Env Var Name (never stored)", FontSize = 11.5 });
        configStack.Children.Add(_envVarBox);
        configStack.Children.Add(_keyStatusBadge);
        configStack.Children.Add(paramRow);
        configStack.Children.Add(new TextBlock { Text = "System Prompt", FontSize = 11.5 });
        configStack.Children.Add(_systemPromptBox);

        var configScroll = new ScrollViewer { Content = AiMcpStudioTheme.MakeCard(this, configStack) };
        SetColumn(configScroll, 0);
        _modelView.Children.Add(configScroll);

        // Right chat panel
        var chatGrid = new Grid { RowSpacing = 8 };
        chatGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chatGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chatGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var chatToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var pasteBtn = AiMcpStudioTheme.MakeIconTextButton("\uE77F", "Use Clipboard Context");
        pasteBtn.Click += async (_, _) => await PasteClipboardAsContextAsync();
        var schemaBtn = AiMcpStudioTheme.MakeIconTextButton("\uE943", "Generate JSON Schema");
        schemaBtn.Click += (_, _) => GenerateJsonSchemaFromLastReply();
        var exportBtn = AiMcpStudioTheme.MakeIconTextButton("\uE74E", "Export .md");
        exportBtn.Click += async (_, _) => await ExportChatMarkdownAsync();
        var clearBtn = AiMcpStudioTheme.MakeIconTextButton("\uE74D", "Clear");
        clearBtn.Click += (_, _) => { _modelClient.ClearHistory(); RenderChatTranscript(); };
        _modelStatusText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Foreground = AiMcpStudioTheme.SecondaryText(this) };

        chatToolbar.Children.Add(pasteBtn);
        chatToolbar.Children.Add(schemaBtn);
        chatToolbar.Children.Add(exportBtn);
        chatToolbar.Children.Add(clearBtn);
        chatToolbar.Children.Add(_modelStatusText);
        SetRow(chatToolbar, 0);
        chatGrid.Children.Add(chatToolbar);

        _chatTranscript = new StackPanel { Spacing = 8, Padding = new Thickness(4) };
        _chatScroll = new ScrollViewer { Content = _chatTranscript };
        var transcriptCard = AiMcpStudioTheme.MakeCard(this, _chatScroll);
        SetRow(transcriptCard, 1);
        chatGrid.Children.Add(transcriptCard);

        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _chatInputBox = AiMcpStudioTheme.MakeMonospaceEditor("Enter prompt...", acceptsReturn: true, minHeight: 72);
        _chatInputBox.MaxHeight = 140;
        SetColumn(_chatInputBox, 0);
        inputGrid.Children.Add(_chatInputBox);

        var btnStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
        _sendBtn = AiMcpStudioTheme.MakeIconTextButton("\uE724", "Send", accent: true);
        _sendBtn.Click += async (_, _) => await SendChatAsync();
        _cancelBtn = AiMcpStudioTheme.MakeIconTextButton("\uE711", "Cancel");
        _cancelBtn.IsEnabled = false;
        _cancelBtn.Click += (_, _) => _modelClient.CancelInFlight();
        btnStack.Children.Add(_sendBtn);
        btnStack.Children.Add(_cancelBtn);
        SetColumn(btnStack, 1);
        inputGrid.Children.Add(btnStack);

        SetRow(inputGrid, 2);
        chatGrid.Children.Add(inputGrid);

        SetColumn(chatGrid, 1);
        _modelView.Children.Add(chatGrid);
    }

    private void RefreshKeyStatus()
    {
        if (_envVarBox is null || _keyStatusBadge is null) return;
        var provider = (LlmProviderKind)Math.Max(0, _providerBox.SelectedIndex);
        if (provider == LlmProviderKind.FakeEcho)
        {
            _keyStatusBadge.Text = "Key: offline FakeEchoProvider";
            _keyStatusBadge.Foreground = AiMcpStudioTheme.InfoForeground(this);
            return;
        }
        string status = ModelClientService.GetEnvVarKeyStatus(_envVarBox.Text);
        _keyStatusBadge.Text = $"Env status: {status}";
        _keyStatusBadge.Foreground = status == "not set"
            ? AiMcpStudioTheme.WarningForeground(this)
            : AiMcpStudioTheme.SuccessForeground(this);
    }

    private async Task SendChatAsync()
    {
        string prompt = _chatInputBox.Text;
        if (string.IsNullOrWhiteSpace(prompt)) return;

        _chatInputBox.Text = string.Empty;
        _sendBtn.IsEnabled = false;
        _cancelBtn.IsEnabled = true;
        _modelStatusText.Text = "Sending...";

        ModelRequestOptions opts = CurrentModelOptions;
        RenderChatTranscript();

        ModelSendResult result = await _modelClient.SendMessageAsync(opts, prompt);

        _sendBtn.IsEnabled = true;
        _cancelBtn.IsEnabled = false;
        _modelStatusText.Text = result.Succeeded
            ? $"Done ({result.AssistantMessage?.LatencyMs} ms)"
            : (result.ErrorMessage ?? "Failed");

        RenderChatTranscript();
    }

    private void RenderChatTranscript()
    {
        _chatTranscript.Children.Clear();
        IReadOnlyList<ChatMessage> history = _modelClient.GetHistory();
        if (history.Count == 0)
        {
            _chatTranscript.Children.Add(new TextBlock
            {
                Text = "No messages yet. Choose a provider (or FakeEchoProvider for offline testing) and send a prompt.",
                Foreground = AiMcpStudioTheme.SecondaryText(this),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (ChatMessage msg in history)
        {
            bool isUser = msg.Role.Equals("user", StringComparison.OrdinalIgnoreCase);
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock
            {
                Text = isUser ? "You" : $"Assistant · {msg.Provider} · {msg.Model}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isUser ? AiMcpStudioTheme.AccentText(this) : AiMcpStudioTheme.SuccessForeground(this)
            });
            stack.Children.Add(new TextBlock
            {
                Text = msg.Content,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });

            string meta = $"{msg.TimestampUtc:HH:mm:ss} UTC";
            if (msg.LatencyMs.HasValue) meta += $" · {msg.LatencyMs.Value} ms";
            if (msg.PromptTokens.HasValue || msg.CompletionTokens.HasValue)
            {
                meta += $" · {msg.PromptTokens ?? 0}→{msg.CompletionTokens ?? 0} tok";
            }
            stack.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 10.5,
                Foreground = AiMcpStudioTheme.SecondaryText(this)
            });

            var bubble = new Border
            {
                Background = isUser ? AiMcpStudioTheme.InfoBackground(this) : AiMcpStudioTheme.SubtleSurface(this),
                BorderBrush = AiMcpStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Child = stack
            };
            _chatTranscript.Children.Add(bubble);
        }

        _chatScroll.ChangeView(null, _chatScroll.ScrollableHeight, null);
    }

    private async Task PasteClipboardAsContextAsync()
    {
        try
        {
            DataPackageView pkg = Clipboard.GetContent();
            if (pkg.Contains(StandardDataFormats.Text))
            {
                string text = await pkg.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    _chatInputBox.Text = string.IsNullOrWhiteSpace(_chatInputBox.Text)
                        ? $"Context:\n```\n{text}\n```\n"
                        : $"{_chatInputBox.Text}\n\nContext:\n```\n{text}\n```";
                }
            }
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Clipboard", ex.Message, NotificationLevel.Warning);
        }
    }

    private void GenerateJsonSchemaFromLastReply()
    {
        ChatMessage? lastAssistant = _modelClient.GetHistory()
            .LastOrDefault(m => m.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase));
        if (lastAssistant is null)
        {
            _context.Workbench.ShowNotification("JSON Schema", "No assistant reply yet.", NotificationLevel.Info);
            return;
        }

        string raw = lastAssistant.Content.Trim();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonObject schema = InferJsonSchema(doc.RootElement);
            schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
            string schemaText = schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            _context.Workbench.CopyToClipboard(schemaText);
            _modelStatusText.Text = "Generated JSON Schema & copied to clipboard.";
            _context.Workbench.ShowNotification("JSON Schema", "Inferred JSON Schema copied to clipboard.", NotificationLevel.Success);
        }
        catch
        {
            _context.Workbench.ShowNotification("JSON Schema", "Last assistant reply is not valid JSON.", NotificationLevel.Warning);
        }
    }

    private static JsonObject InferJsonSchema(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var props = new JsonObject();
                var req = new JsonArray();
                foreach (JsonProperty p in el.EnumerateObject())
                {
                    props[p.Name] = InferJsonSchema(p.Value);
                    req.Add(p.Name);
                }
                return new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props,
                    ["required"] = req
                };
            }
            case JsonValueKind.Array:
            {
                JsonNode items = el.GetArrayLength() > 0 ? InferJsonSchema(el[0]) : new JsonObject();
                return new JsonObject { ["type"] = "array", ["items"] = items };
            }
            case JsonValueKind.String: return new JsonObject { ["type"] = "string" };
            case JsonValueKind.Number: return new JsonObject { ["type"] = el.TryGetInt64(out _) ? "integer" : "number" };
            case JsonValueKind.True:
            case JsonValueKind.False: return new JsonObject { ["type"] = "boolean" };
            default: return new JsonObject { ["type"] = "null" };
        }
    }

    private async Task ExportChatMarkdownAsync()
    {
        string md = _modelClient.ExportMarkdown();
        try
        {
            var picker = new FileSavePicker();
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            picker.SuggestedFileName = "ai-chat-transcript";
            picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                await FileIO.WriteTextAsync(file, md);
                _context.Workbench.ShowNotification("Exported", $"Saved {file.Name}", NotificationLevel.Success);
            }
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    // ==================== MODE 2: LOCAL API & MCP ====================
    private void BuildLocalApiMcpView()
    {
        _serverView = new Grid { Padding = new Thickness(14) };
        var scroll = new ScrollViewer();
        var root = new StackPanel { Spacing = 12 };

        // Server Control Card
        _portBox = new TextBox { Text = _server.Port.ToString(), Width = 100 };
        _serverToggleBtn = AiMcpStudioTheme.MakeIconTextButton("\uE768", "Start Server", accent: true);
        _serverToggleBtn.Click += (_, _) =>
        {
            if (_server.IsRunning)
            {
                _server.Stop();
            }
            else
            {
                int port = int.TryParse(_portBox.Text, out int p) ? p : LocalApiServer.DefaultPort;
                try
                {
                    _server.Start(port);
                }
                catch (Exception ex)
                {
                    _context.Workbench.ShowNotification("Server Error", ex.Message, NotificationLevel.Error);
                }
            }
            RefreshServerView();
        };

        _serverStatusBadgeText = new TextBlock { Text = "OFF", FontSize = 11.5, FontWeight = FontWeights.Bold };
        _serverStatusBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            Child = _serverStatusBadgeText
        };

        var selfTestBtn = AiMcpStudioTheme.MakeIconTextButton("\uE9D9", "Run Self-Test");
        selfTestBtn.Click += async (_, _) => await RunServerSelfTestAsync();
        _selfTestResultText = new TextBlock { FontSize = 12, FontFamily = AiMcpStudioTheme.MonospaceFont, TextWrapping = TextWrapping.Wrap };

        var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        ctrlRow.Children.Add(new TextBlock { Text = "Loopback Port (127.0.0.1):", VerticalAlignment = VerticalAlignment.Center });
        ctrlRow.Children.Add(_portBox);
        ctrlRow.Children.Add(_serverToggleBtn);
        ctrlRow.Children.Add(_serverStatusBadge);
        ctrlRow.Children.Add(selfTestBtn);

        _tokenBox = new TextBox { IsReadOnly = true, FontFamily = AiMcpStudioTheme.MonospaceFont };
        _tokenBox.Text = _server.CurrentToken;
        var copyTokenBtn = AiMcpStudioTheme.MakeIconTextButton("\uE8C8", "Copy Token");
        copyTokenBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_server.CurrentToken);
            _context.Workbench.ShowNotification("Copied", "Bearer token copied.", NotificationLevel.Info);
        };
        var regenBtn = AiMcpStudioTheme.MakeIconTextButton("\uE72C", "Regenerate");
        regenBtn.Click += (_, _) => { _server.RegenerateToken(); RefreshServerView(); };

        var tokenRow = new Grid { ColumnSpacing = 8 };
        tokenRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokenRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tokenRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_tokenBox, 0);
        SetColumn(copyTokenBtn, 1);
        SetColumn(regenBtn, 2);
        tokenRow.Children.Add(_tokenBox);
        tokenRow.Children.Add(copyTokenBtn);
        tokenRow.Children.Add(regenBtn);

        var serverCardStack = new StackPanel { Spacing = 8 };
        serverCardStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Loopback HTTP API & MCP Server", this));
        serverCardStack.Children.Add(ctrlRow);
        serverCardStack.Children.Add(new TextBlock { Text = "Session 256-bit Bearer Token (Authorization: Bearer <token> or X-Studio-Token)", FontSize = 11.5 });
        serverCardStack.Children.Add(tokenRow);
        serverCardStack.Children.Add(_selfTestResultText);
        root.Children.Add(AiMcpStudioTheme.MakeCard(this, serverCardStack));

        // Security & Deny-List Card
        _allowInvokeToggle = new ToggleSwitch
        {
            Header = "Remote Invoke Permission",
            OffContent = "Read-only (list/describe/history/info only)",
            OnContent = "Allow invoke (remote callers can run non-denied commands)",
            IsOn = _policy.Mode == InvokePermissionMode.AllowInvoke
        };
        _allowInvokeWarning = new Border
        {
            Background = AiMcpStudioTheme.WarningBackground(this),
            BorderBrush = AiMcpStudioTheme.WarningForeground(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "Warning: Allow-invoke mode is enabled. Remote API and MCP clients can invoke registered commands not on the deny-list.",
                Foreground = AiMcpStudioTheme.WarningForeground(this),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            }
        };
        _allowInvokeToggle.Toggled += (_, _) =>
        {
            _policy.Mode = _allowInvokeToggle.IsOn ? InvokePermissionMode.AllowInvoke : InvokePermissionMode.ReadOnly;
            _allowInvokeWarning.Visibility = _allowInvokeToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        };

        _denyListBox = AiMcpStudioTheme.MakeMonospaceEditor("One wildcard pattern per line...", acceptsReturn: true, minHeight: 90);
        _denyListBox.Text = string.Join(Environment.NewLine, _policy.GetDenyPatterns());
        var applyDenyBtn = AiMcpStudioTheme.MakeIconTextButton("\uE73E", "Apply Deny-List");
        applyDenyBtn.Click += (_, _) =>
        {
            _policy.SetDenyPatterns(_denyListBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            _context.Workbench.ShowNotification("Security Policy", "Deny-list updated.", NotificationLevel.Success);
        };
        var resetDenyBtn = AiMcpStudioTheme.MakeIconTextButton("\uE777", "Reset Defaults");
        resetDenyBtn.Click += (_, _) =>
        {
            _policy.SetDenyPatterns(SecurityPolicy.DefaultDenyPatterns);
            _denyListBox.Text = string.Join(Environment.NewLine, _policy.GetDenyPatterns());
        };
        var denyBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        denyBtns.Children.Add(applyDenyBtn);
        denyBtns.Children.Add(resetDenyBtn);

        var secStack = new StackPanel { Spacing = 8 };
        secStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Security Policy & Deny-List", this));
        secStack.Children.Add(_allowInvokeToggle);
        secStack.Children.Add(_allowInvokeWarning);
        secStack.Children.Add(new TextBlock { Text = "Command Deny-List (always blocked, even in Allow-invoke mode)", FontSize = 11.5 });
        secStack.Children.Add(_denyListBox);
        secStack.Children.Add(denyBtns);
        root.Children.Add(AiMcpStudioTheme.MakeCard(this, secStack));

        // MCP Snippet Card
        _toolsBytesText = new TextBlock { FontSize = 12, FontFamily = AiMcpStudioTheme.MonospaceFont };
        _mcpSnippetBox = AiMcpStudioTheme.MakeMonospaceEditor("MCP client config...", acceptsReturn: true, isReadOnly: true, minHeight: 120);
        var copySnippetBtn = AiMcpStudioTheme.MakeIconTextButton("\uE8C8", "Copy MCP Config");
        copySnippetBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_mcpSnippetBox.Text);
            _context.Workbench.ShowNotification("Copied", "MCP client config snippet copied.", NotificationLevel.Info);
        };

        var mcpStack = new StackPanel { Spacing = 8 };
        mcpStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Compact MCP Server (Streamable HTTP POST /mcp)", this));
        mcpStack.Children.Add(_toolsBytesText);
        mcpStack.Children.Add(_mcpSnippetBox);
        mcpStack.Children.Add(copySnippetBtn);
        root.Children.Add(AiMcpStudioTheme.MakeCard(this, mcpStack));

        // Audit Log Card
        _auditRowsPanel = new StackPanel { Spacing = 4 };
        var clearAuditBtn = AiMcpStudioTheme.MakeIconTextButton("\uE74D", "Clear Audit Log");
        clearAuditBtn.Click += (_, _) => { _auditLog.Clear(); RefreshAuditLog(); };
        var auditHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        auditHeader.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Live Audit Log", this));
        auditHeader.Children.Add(clearAuditBtn);

        var auditStack = new StackPanel { Spacing = 8 };
        auditStack.Children.Add(auditHeader);
        auditStack.Children.Add(_auditRowsPanel);
        root.Children.Add(AiMcpStudioTheme.MakeCard(this, auditStack));

        scroll.Content = root;
        _serverView.Children.Add(scroll);
    }

    private void RefreshServerView()
    {
        if (_serverToggleBtn is null) return;
        bool running = _server.IsRunning;
        _serverStatusBadgeText.Text = running ? $"ON · {_server.CallCount} calls" : "OFF";
        _serverStatusBadgeText.Foreground = running ? AiMcpStudioTheme.SuccessForeground(this) : AiMcpStudioTheme.SecondaryText(this);
        _serverStatusBadge.Background = running ? AiMcpStudioTheme.SuccessBackground(this) : AiMcpStudioTheme.SubtleSurface(this);

        if (_serverToggleBtn.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock tb)
        {
            tb.Text = running ? "Stop Server" : "Start Server";
        }

        _tokenBox.Text = _server.CurrentToken;
        int bytes = _server.Mcp.MeasureToolsListBytes();
        _toolsBytesText.Text = $"tools/list wire size: {bytes} bytes · 6 grouped tools";
        _mcpSnippetBox.Text = McpServer.BuildClientConfigSnippet(_server.Port, _server.CurrentToken);
    }

    private void RefreshAuditLog()
    {
        if (_auditRowsPanel is null) return;
        _auditRowsPanel.Children.Clear();
        (IReadOnlyList<AuditLogEntry> items, _) = _auditLog.GetPage(1, 30);
        if (items.Count == 0)
        {
            _auditRowsPanel.Children.Add(new TextBlock
            {
                Text = "No invocations recorded yet.",
                FontSize = 12,
                Foreground = AiMcpStudioTheme.SecondaryText(this)
            });
            return;
        }

        foreach (AuditLogEntry e in items)
        {
            var row = new TextBlock
            {
                Text = $"[{e.TimestampUtc:HH:mm:ss}] {e.Caller,-8} | {e.CommandId} | {e.Status} ({e.DurationMs} ms) | arg: {e.ArgPreview}",
                FontFamily = AiMcpStudioTheme.MonospaceFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            _auditRowsPanel.Children.Add(row);
        }
    }

    private async Task RunServerSelfTestAsync()
    {
        if (!_server.IsRunning)
        {
            _selfTestResultText.Text = "Self-test skipped: start the server first.";
            _selfTestResultText.Foreground = AiMcpStudioTheme.WarningForeground(this);
            return;
        }

        var sb = new StringBuilder();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_server.Port}") };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _server.CurrentToken);

            var r1 = await client.GetAsync("/v1/info");
            sb.AppendLine($"GET /v1/info -> {(int)r1.StatusCode} {r1.ReasonPhrase}");

            var r2 = await client.GetAsync("/v1/actions?page=1&size=5");
            sb.AppendLine($"GET /v1/actions -> {(int)r2.StatusCode} {r2.ReasonPhrase}");

            var initReq = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}", Encoding.UTF8, "application/json");
            var r3 = await client.PostAsync("/mcp", initReq);
            sb.AppendLine($"POST /mcp (initialize) -> {(int)r3.StatusCode} {r3.ReasonPhrase}");

            var listReq = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}", Encoding.UTF8, "application/json");
            var r4 = await client.PostAsync("/mcp", listReq);
            string listBody = await r4.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(listBody);
            int toolCount = doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength();
            sb.AppendLine($"POST /mcp (tools/list) -> {(int)r4.StatusCode} ({toolCount} tools)");

            _selfTestResultText.Text = sb.ToString().TrimEnd();
            _selfTestResultText.Foreground = AiMcpStudioTheme.SuccessForeground(this);
        }
        catch (Exception ex)
        {
            _selfTestResultText.Text = $"Self-test failed: {ex.Message}";
            _selfTestResultText.Foreground = AiMcpStudioTheme.ErrorForeground(this);
        }
    }

    // ==================== MODE 3: ACTION CONSOLE ====================
    private void BuildActionConsoleView()
    {
        _consoleView = new Grid { Padding = new Thickness(14), ColumnSpacing = 12 };
        _consoleView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        _consoleView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftGrid = new Grid { RowSpacing = 8 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _actionFilterBox = new TextBox { PlaceholderText = "Filter actions by id, title, or category..." };
        _actionFilterBox.TextChanged += (_, _) => RefreshActionList();
        SetRow(_actionFilterBox, 0);
        leftGrid.Children.Add(_actionFilterBox);

        _actionListView = new ListView();
        _actionListView.SelectionChanged += (_, _) => OnActionSelected();
        var listCard = AiMcpStudioTheme.MakeCard(this, _actionListView, new Thickness(4));
        SetRow(listCard, 1);
        leftGrid.Children.Add(listCard);
        SetColumn(leftGrid, 0);
        _consoleView.Children.Add(leftGrid);

        // Right detail + invoke
        _selectedActionTitle = new TextBlock { Text = "Select an action", FontSize = 15, FontWeight = FontWeights.SemiBold };
        _selectedActionMeta = new TextBlock { FontSize = 12, Foreground = AiMcpStudioTheme.SecondaryText(this), TextWrapping = TextWrapping.Wrap };
        _actionArgBox = AiMcpStudioTheme.MakeMonospaceEditor("Optional JSON argument (e.g. \"explore-convert\" or {\"key\":\"val\"})...", acceptsReturn: true, minHeight: 110);

        var invokeBtn = AiMcpStudioTheme.MakeIconTextButton("\uE768", "Try Invoke (Local)", accent: true);
        invokeBtn.Click += async (_, _) => await TryInvokeSelectedActionAsync();

        _actionResultText = new TextBlock
        {
            FontFamily = AiMcpStudioTheme.MonospaceFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };

        var rightStack = new StackPanel { Spacing = 10 };
        rightStack.Children.Add(_selectedActionTitle);
        rightStack.Children.Add(_selectedActionMeta);
        rightStack.Children.Add(new TextBlock { Text = "Argument (JSON or string)", FontSize = 11.5 });
        rightStack.Children.Add(_actionArgBox);
        rightStack.Children.Add(invokeBtn);
        rightStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Result", this));
        rightStack.Children.Add(_actionResultText);

        var rightCard = AiMcpStudioTheme.MakeCard(this, new ScrollViewer { Content = rightStack });
        SetColumn(rightCard, 1);
        _consoleView.Children.Add(rightCard);
    }

    private void RefreshActionList()
    {
        if (_actionListView is null) return;
        string filter = _actionFilterBox.Text?.Trim() ?? string.Empty;
        IEnumerable<ActionDescriptor> query = _actionHost.ListActions();
        if (!string.IsNullOrEmpty(filter))
        {
            query = query.Where(a =>
                a.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                a.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        _actionListView.Items.Clear();
        foreach (ActionDescriptor a in query)
        {
            bool denied = _policy.IsDenied(a.Id, out _);
            var item = new ListViewItem
            {
                Tag = a,
                Content = new TextBlock
                {
                    Text = denied ? $"[DENIED] {a.Id} — {a.Title}" : $"{a.Id} — {a.Title}",
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            _actionListView.Items.Add(item);
        }
    }

    private void OnActionSelected()
    {
        if (_actionListView.SelectedItem is ListViewItem item && item.Tag is ActionDescriptor a)
        {
            _selectedAction = a;
            _selectedActionTitle.Text = a.Title;
            bool denied = _policy.IsDenied(a.Id, out string? rule);
            _selectedActionMeta.Text = $"ID: {a.Id}  |  Category: {a.Category}  |  Extension: {a.ExtensionId ?? "(host)"}" +
                                       (denied ? $"  |  DENIED by '{rule}'" : string.Empty);
        }
    }

    private async Task TryInvokeSelectedActionAsync()
    {
        if (_selectedAction is null) return;
        string id = _selectedAction.Id;
        string? arg = string.IsNullOrWhiteSpace(_actionArgBox.Text) ? null : _actionArgBox.Text.Trim();

        if (!_policy.CanInvoke(id, isRemoteCaller: false, out string? denyReason, out _))
        {
            _auditLog.Record("Console", id, arg, "Blocked", 0, denyReason);
            _actionResultText.Text = $"Blocked: {denyReason}";
            _actionResultText.Foreground = AiMcpStudioTheme.ErrorForeground(this);
            return;
        }

        _actionResultText.Text = "Running...";
        ActionInvokeResult res = await _actionHost.InvokeAsync(id, arg, CancellationToken.None);
        _auditLog.Record("Console", id, arg, res.Status, res.DurationMs, res.ErrorMessage);
        _actionResultText.Text = res.Succeeded
            ? $"Succeeded ({res.DurationMs} ms)\n{res.ResultJson ?? "(no output)"}"
            : $"Failed ({res.DurationMs} ms): {res.ErrorMessage}";
        _actionResultText.Foreground = res.Succeeded ? AiMcpStudioTheme.SuccessForeground(this) : AiMcpStudioTheme.ErrorForeground(this);
    }

    // ==================== MODE 4: WORKFLOWS ====================
    private void BuildWorkflowsView()
    {
        _workflowsView = new Grid { Padding = new Thickness(14), ColumnSpacing = 12 };
        _workflowsView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        _workflowsView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftGrid = new Grid { RowSpacing = 8 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var wfBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var newBtn = AiMcpStudioTheme.MakeIconTextButton("\uE710", "New");
        newBtn.Click += (_, _) => CreateNewWorkflow();
        var delBtn = AiMcpStudioTheme.MakeIconTextButton("\uE74D", "Delete");
        delBtn.Click += (_, _) =>
        {
            if (_selectedWorkflow is not null)
            {
                _workflows.DeleteProfile(_selectedWorkflow.Id);
                _selectedWorkflow = null;
                RefreshWorkflowList();
            }
        };
        wfBtns.Children.Add(newBtn);
        wfBtns.Children.Add(delBtn);
        SetRow(wfBtns, 0);
        leftGrid.Children.Add(wfBtns);

        _workflowListView = new ListView();
        _workflowListView.SelectionChanged += (_, _) => OnWorkflowSelected();
        var wfListCard = AiMcpStudioTheme.MakeCard(this, _workflowListView, new Thickness(4));
        SetRow(wfListCard, 1);
        leftGrid.Children.Add(wfListCard);
        SetColumn(leftGrid, 0);
        _workflowsView.Children.Add(leftGrid);

        // Right editor & runner
        _wfNameBox = new TextBox { PlaceholderText = "Workflow name" };
        _wfDescBox = new TextBox { PlaceholderText = "Description" };
        _wfStepsBox = AiMcpStudioTheme.MakeMonospaceEditor(
            "Steps JSON array: [{\"CommandId\":\"fileExplorer.openTab\",\"ArgJson\":null,\"StopOnFailure\":true}]",
            acceptsReturn: true,
            minHeight: 150);

        var saveBtn = AiMcpStudioTheme.MakeIconTextButton("\uE74E", "Save");
        saveBtn.Click += (_, _) => SaveCurrentWorkflow();
        var preflightBtn = AiMcpStudioTheme.MakeIconTextButton("\uE9D9", "Preflight");
        preflightBtn.Click += (_, _) => RunPreflightUi();
        var runBtn = AiMcpStudioTheme.MakeIconTextButton("\uE768", "Run", accent: true);
        runBtn.Click += async (_, _) => await RunSelectedWorkflowAsync();
        var stopBtn = AiMcpStudioTheme.MakeIconTextButton("\uE71A", "Stop");
        stopBtn.Click += (_, _) => _wfRunCts?.Cancel();

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionRow.Children.Add(saveBtn);
        actionRow.Children.Add(preflightBtn);
        actionRow.Children.Add(runBtn);
        actionRow.Children.Add(stopBtn);

        _wfPreflightText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _wfRunStepsPanel = new StackPanel { Spacing = 4 };

        var rightStack = new StackPanel { Spacing = 8 };
        rightStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Workflow Profile", this));
        rightStack.Children.Add(_wfNameBox);
        rightStack.Children.Add(_wfDescBox);
        rightStack.Children.Add(new TextBlock { Text = "Steps (JSON array of { CommandId, ArgJson, StopOnFailure })", FontSize = 11.5 });
        rightStack.Children.Add(_wfStepsBox);
        rightStack.Children.Add(actionRow);
        rightStack.Children.Add(_wfPreflightText);
        rightStack.Children.Add(AiMcpStudioTheme.MakeSectionLabel("Execution Status", this));
        rightStack.Children.Add(_wfRunStepsPanel);

        var rightCard = AiMcpStudioTheme.MakeCard(this, new ScrollViewer { Content = rightStack });
        SetColumn(rightCard, 1);
        _workflowsView.Children.Add(rightCard);
    }

    private void RefreshWorkflowList()
    {
        if (_workflowListView is null) return;
        _workflowListView.Items.Clear();
        IReadOnlyList<WorkflowProfile> profiles = _workflows.GetProfiles();
        foreach (WorkflowProfile p in profiles)
        {
            _workflowListView.Items.Add(new ListViewItem
            {
                Tag = p,
                Content = new TextBlock { Text = $"{p.Name} ({p.Steps.Count} steps)", FontSize = 12.5 }
            });
        }

        if (_workflowListView.Items.Count > 0 && _selectedWorkflow is null)
        {
            _workflowListView.SelectedIndex = 0;
        }
    }

    private void OnWorkflowSelected()
    {
        if (_workflowListView.SelectedItem is ListViewItem item && item.Tag is WorkflowProfile p)
        {
            _selectedWorkflow = p;
            _wfNameBox.Text = p.Name;
            _wfDescBox.Text = p.Description;
            _wfStepsBox.Text = JsonSerializer.Serialize(p.Steps, new JsonSerializerOptions { WriteIndented = true });
            _wfPreflightText.Text = string.Empty;
        }
    }

    private void CreateNewWorkflow()
    {
        var wf = new WorkflowProfile
        {
            Id = $"wf-{Guid.NewGuid().ToString("N")[..6]}",
            Name = "New Workflow",
            Description = "Custom action sequence",
            Steps = new List<WorkflowStep>
            {
                new() { CommandId = "fileExplorer.openTab", StopOnFailure = true }
            }
        };
        _workflows.SaveProfile(wf);
        _selectedWorkflow = wf;
        RefreshWorkflowList();
    }

    private WorkflowProfile? ParseWorkflowFromEditor()
    {
        string id = _selectedWorkflow?.Id ?? $"wf-{Guid.NewGuid().ToString("N")[..6]}";
        try
        {
            List<WorkflowStep>? steps = JsonSerializer.Deserialize<List<WorkflowStep>>(_wfStepsBox.Text);
            if (steps is null) return null;
            return new WorkflowProfile
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(_wfNameBox.Text) ? "Untitled Workflow" : _wfNameBox.Text.Trim(),
                Description = _wfDescBox.Text?.Trim() ?? string.Empty,
                Steps = steps
            };
        }
        catch (Exception ex)
        {
            _wfPreflightText.Text = $"Invalid steps JSON: {ex.Message}";
            _wfPreflightText.Foreground = AiMcpStudioTheme.ErrorForeground(this);
            return null;
        }
    }

    private void SaveCurrentWorkflow()
    {
        WorkflowProfile? wf = ParseWorkflowFromEditor();
        if (wf is null) return;
        _workflows.SaveProfile(wf);
        _selectedWorkflow = wf;
        RefreshWorkflowList();
        _wfPreflightText.Text = "Saved.";
        _wfPreflightText.Foreground = AiMcpStudioTheme.SuccessForeground(this);
    }

    private void RunPreflightUi()
    {
        WorkflowProfile? wf = ParseWorkflowFromEditor();
        if (wf is null) return;
        WorkflowPreflightReport report = _workflows.Preflight(wf);
        if (report.CanRun)
        {
            _wfPreflightText.Text = $"Preflight OK: {wf.Steps.Count} steps ready.";
            _wfPreflightText.Foreground = AiMcpStudioTheme.SuccessForeground(this);
        }
        else
        {
            _wfPreflightText.Text = "Preflight failed:\n" + string.Join("\n", report.Issues.Select(i => $"- Step {i.StepIndex + 1} ({i.CommandId}): {i.Reason}"));
            _wfPreflightText.Foreground = AiMcpStudioTheme.ErrorForeground(this);
        }
    }

    private async Task RunSelectedWorkflowAsync()
    {
        WorkflowProfile? wf = ParseWorkflowFromEditor();
        if (wf is null) return;
        await RunWorkflowProfileAsync(wf);
    }

    public async Task RunWorkflowByIdAsync(string workflowId)
    {
        WorkflowProfile? wf = _workflows.GetProfile(workflowId);
        if (wf is null)
        {
            _context.Workbench.ShowNotification("Workflow", $"Workflow '{workflowId}' not found.", NotificationLevel.Warning);
            return;
        }
        SwitchMode(AiStudioMode.Workflows);
        await RunWorkflowProfileAsync(wf);
    }

    private async Task RunWorkflowProfileAsync(WorkflowProfile wf)
    {
        _wfRunCts?.Cancel();
        _wfRunCts = new CancellationTokenSource();
        _wfRunStepsPanel.Children.Clear();

        WorkflowRunResult result = await _workflows.RunAsync(wf, _wfRunCts.Token, step =>
        {
            _context.Workbench.DispatchOnUIThread(() =>
            {
                _wfRunStepsPanel.Children.Add(new TextBlock
                {
                    Text = $"Step {step.StepIndex + 1} · {step.CommandId} · {step.Status} ({step.DurationMs} ms)" +
                           (string.IsNullOrEmpty(step.Message) ? string.Empty : $" — {step.Message}"),
                    FontFamily = AiMcpStudioTheme.MonospaceFont,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                });
            });
        });

        _wfPreflightText.Text = result.Succeeded
            ? "Workflow completed successfully."
            : (result.Cancelled ? "Workflow cancelled." : "Workflow stopped on failure.");
        _wfPreflightText.Foreground = result.Succeeded ? AiMcpStudioTheme.SuccessForeground(this) : AiMcpStudioTheme.WarningForeground(this);
    }
}

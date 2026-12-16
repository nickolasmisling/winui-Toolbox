using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.ApiClient.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.ApiClient.UI;

/// <summary>
/// Pure-C# WinUI 3 main tab workspace for building, executing, and inspecting HTTP requests.
/// Zero compiled XAML/XBF files; dynamically adapts to Dark/Light themes.
/// </summary>
internal sealed class ApiRequestTabView : Grid
{
    private enum RequestEditorTab { Params, Headers, Body, Auth }
    private enum ResponseViewTab { Body, Headers }

    private const string JsonSchemaGenerateFromTextCommand = "jsonSchema.generateFromJsonText";

    private readonly IExtensionContext _context;
    private readonly ApiStateStore _store;
    private readonly ApiRequestExecutor _executor;
    private readonly string? _tabId;
    private readonly Action<ApiResponseModel> _onResponseReceived;
    private readonly Func<FrameworkElement, Task> _onManageEnvironments;

    private HttpRequestDefinition _request;
    private ApiResponseModel? _lastResponse;
    private CancellationTokenSource? _inFlightCts;
    private bool _isSending;
    private bool _suppressUrlSync;
    private bool _suppressUiEvents;
    private bool _showPrettyResponse = true;
    private RequestEditorTab _activeRequestTab = RequestEditorTab.Params;
    private ResponseViewTab _activeResponseTab = ResponseViewTab.Body;

    // Top bar controls
    private readonly Border _topBarBorder;
    private readonly TextBox _requestNameBox;
    private readonly Button _envBadgeBtn;
    private readonly TextBlock _envBadgeText;
    private readonly ComboBox _timeoutCombo;
    private readonly ComboBox _methodCombo;
    private readonly TextBox _urlBox;
    private readonly Button _sendBtn;
    private readonly StackPanel _sendBtnContent;
    private readonly ProgressRing _sendSpinner;
    private readonly FontIcon _sendIcon;
    private readonly TextBlock _sendLabel;
    private readonly Border _unresolvedBanner;
    private readonly TextBlock _unresolvedBannerText;

    // Request editor controls
    private readonly Border _requestPaneBorder;
    private readonly Border _requestTabStripBorder;
    private readonly Button _paramsTabBtn;
    private readonly Button _headersTabBtn;
    private readonly Button _bodyTabBtn;
    private readonly Button _authTabBtn;
    private readonly KeyValueEditorControl _paramsEditor;
    private readonly KeyValueEditorControl _headersEditor;
    private readonly Grid _bodyContainer;
    private readonly ComboBox _bodyModeCombo;
    private readonly ComboBox _rawContentTypeCombo;
    private readonly Button _formatJsonBtn;
    private readonly Button _minifyJsonBtn;
    private readonly TextBlock _jsonStatusText;
    private readonly TextBox _bodyTextBox;
    private readonly KeyValueEditorControl _formFieldsEditor;
    private readonly Border _noBodyHintBorder;
    private readonly ScrollViewer _authContainer;
    private readonly ComboBox _authTypeCombo;
    private readonly StackPanel _bearerAuthPanel;
    private readonly TextBox _bearerTokenBox;
    private readonly StackPanel _basicAuthPanel;
    private readonly TextBox _basicUserBox;
    private readonly TextBox _basicPassBox;
    private readonly StackPanel _apiKeyAuthPanel;
    private readonly TextBox _apiKeyNameBox;
    private readonly TextBox _apiKeyValueBox;
    private readonly ComboBox _apiKeyLocationCombo;

    // Response panel controls
    private readonly Border _responsePaneBorder;
    private readonly Border _responseHeaderBorder;
    private readonly Border _statusPill;
    private readonly TextBlock _statusPillText;
    private readonly Border _elapsedPill;
    private readonly TextBlock _elapsedPillText;
    private readonly Border _sizePill;
    private readonly TextBlock _sizePillText;
    private readonly Button _respBodyTabBtn;
    private readonly Button _respHeadersTabBtn;
    private readonly Button _prettyToggleBtn;
    private readonly Button _generateSchemaBtn;
    private readonly Button _copyRespBtn;
    private readonly Button _saveRespBtn;
    private readonly Grid _respBodyHost;
    private readonly TextBox _respBodyBox;
    private readonly Border _respEmptyStateBorder;
    private readonly TextBlock _respEmptyTitle;
    private readonly TextBlock _respEmptySubtitle;
    private readonly Border _respErrorBorder;
    private readonly TextBlock _respErrorTitle;
    private readonly TextBlock _respErrorDetail;
    private readonly ScrollViewer _respHeadersHost;
    private readonly StackPanel _respHeadersList;

    public ApiRequestTabView(
        IExtensionContext context,
        ApiStateStore store,
        ApiRequestExecutor executor,
        HttpRequestDefinition initialRequest,
        string? tabId,
        Action<ApiResponseModel> onResponseReceived,
        Func<FrameworkElement, Task> onManageEnvironments)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _request = (initialRequest ?? new HttpRequestDefinition()).Clone();
        _tabId = tabId;
        _onResponseReceived = onResponseReceived;
        _onManageEnvironments = onManageEnvironments;

        Padding = new Thickness(12, 10, 12, 12);
        RowSpacing = 10;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top request bar
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.45, GridUnitType.Star), MinHeight = 190 }); // Request editor
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.55, GridUnitType.Star), MinHeight = 200 }); // Response panel

        // ========================
        // ROW 0: TOP REQUEST BAR
        // ========================
        var topStack = new StackPanel { Spacing = 8 };

        // Meta row: Request Name + Environment badge + Timeout + Save + Copy as cURL
        var metaGrid = new Grid { ColumnSpacing = 8 };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _requestNameBox = new TextBox
        {
            PlaceholderText = "Request Name",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 3, 4, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        _requestNameBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.Name = _requestNameBox.Text ?? string.Empty;
            UpdateHostTabTitle();
        };
        SetColumn(_requestNameBox, 0);
        metaGrid.Children.Add(_requestNameBox);

        _envBadgeText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var envBtnPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        envBtnPanel.Children.Add(ApiThemeHelper.MakeIcon("\uE774", 12));
        envBtnPanel.Children.Add(_envBadgeText);
        _envBadgeBtn = new Button
        {
            Content = envBtnPanel,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(_envBadgeBtn, "Active Environment — click to manage variables");
        _envBadgeBtn.Click += async (_, _) => await _onManageEnvironments(this);
        SetColumn(_envBadgeBtn, 1);
        metaGrid.Children.Add(_envBadgeBtn);

        _timeoutCombo = new ComboBox
        {
            Width = 84,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(_timeoutCombo, "Request Timeout");
        foreach (int sec in new[] { 10, 30, 60, 120 })
        {
            _timeoutCombo.Items.Add(new ComboBoxItem { Content = $"{sec}s", Tag = sec });
        }
        _timeoutCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            if (_timeoutCombo.SelectedItem is ComboBoxItem item && item.Tag is int sec)
            {
                _request.TimeoutSeconds = sec;
            }
        };
        SetColumn(_timeoutCombo, 2);
        metaGrid.Children.Add(_timeoutCombo);

        Button saveBtn = ApiThemeHelper.MakeIconTextButton("\uE74E", "Save", accent: false, tooltip: "Save Request to Collection");
        saveBtn.Click += async (_, _) => await HandleSaveToCollectionAsync();
        SetColumn(saveBtn, 3);
        metaGrid.Children.Add(saveBtn);

        Button copyCurlBtn = ApiThemeHelper.MakeIconTextButton("\uE8C8", "Copy cURL", accent: false, tooltip: "Export this request as a cURL command and copy to clipboard");
        copyCurlBtn.Click += (_, _) => HandleCopyAsCurl();
        SetColumn(copyCurlBtn, 4);
        metaGrid.Children.Add(copyCurlBtn);

        topStack.Children.Add(metaGrid);

        // Main URL Bar: Method Combo + URL Box + Send/Cancel Button
        var urlGrid = new Grid { ColumnSpacing = 8 };
        urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _methodCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontWeight = FontWeights.Bold
        };
        foreach (string method in HttpRequestDefinition.SupportedMethods)
        {
            _methodCombo.Items.Add(new ComboBoxItem
            {
                Content = new TextBlock
                {
                    Text = method,
                    FontFamily = ApiThemeHelper.MonospaceFont,
                    FontWeight = FontWeights.Bold,
                    Foreground = ApiThemeHelper.GetMethodBrush(this, method)
                },
                Tag = method
            });
        }
        _methodCombo.SelectionChanged += OnMethodSelectionChanged;
        SetColumn(_methodCombo, 0);
        urlGrid.Children.Add(_methodCombo);

        _urlBox = new TextBox
        {
            PlaceholderText = "https://api.example.com/v1/items?page=1 (supports {{variable}})",
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        _urlBox.TextChanged += OnUrlTextChanged;
        _urlBox.KeyDown += OnUrlBoxKeyDown;
        SetColumn(_urlBox, 1);
        urlGrid.Children.Add(_urlBox);

        _sendSpinner = new ProgressRing
        {
            Width = 14,
            Height = 14,
            IsActive = false,
            Visibility = Visibility.Collapsed
        };
        _sendIcon = ApiThemeHelper.MakeIcon("\uE724", 13);
        _sendLabel = new TextBlock
        {
            Text = "Send",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        _sendBtnContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        _sendBtnContent.Children.Add(_sendSpinner);
        _sendBtnContent.Children.Add(_sendIcon);
        _sendBtnContent.Children.Add(_sendLabel);

        _sendBtn = new Button
        {
            Content = _sendBtnContent,
            MinWidth = 96,
            Padding = new Thickness(14, 6, 14, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (ApiThemeHelper.TryGetStyle("AccentButtonStyle") is { } accentStyle)
        {
            _sendBtn.Style = accentStyle;
        }
        ToolTipService.SetToolTip(_sendBtn, "Send HTTP request (Enter)");
        _sendBtn.Click += async (_, _) => await HandleSendOrCancelAsync();
        SetColumn(_sendBtn, 2);
        urlGrid.Children.Add(_sendBtn);

        topStack.Children.Add(urlGrid);

        // Unresolved variable warning banner (shown only when needed)
        _unresolvedBannerText = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        var unresolvedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        unresolvedRow.Children.Add(ApiThemeHelper.MakeIcon("\uE7BA", 12));
        unresolvedRow.Children.Add(_unresolvedBannerText);
        _unresolvedBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 5, 10, 5),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = unresolvedRow
        };
        topStack.Children.Add(_unresolvedBanner);

        _topBarBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1),
            Child = topStack
        };
        SetRow(_topBarBorder, 0);
        Children.Add(_topBarBorder);

        // ========================
        // ROW 1: REQUEST EDITOR
        // ========================
        var requestPaneGrid = new Grid();
        requestPaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        requestPaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var reqTabsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Padding = new Thickness(8, 6, 8, 6)
        };
        _paramsTabBtn = MakeTabPillButton("Params", () => SwitchRequestTab(RequestEditorTab.Params));
        _headersTabBtn = MakeTabPillButton("Headers", () => SwitchRequestTab(RequestEditorTab.Headers));
        _bodyTabBtn = MakeTabPillButton("Body", () => SwitchRequestTab(RequestEditorTab.Body));
        _authTabBtn = MakeTabPillButton("Auth", () => SwitchRequestTab(RequestEditorTab.Auth));
        reqTabsBar.Children.Add(_paramsTabBtn);
        reqTabsBar.Children.Add(_headersTabBtn);
        reqTabsBar.Children.Add(_bodyTabBtn);
        reqTabsBar.Children.Add(_authTabBtn);

        _requestTabStripBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = reqTabsBar
        };
        SetRow(_requestTabStripBorder, 0);
        requestPaneGrid.Children.Add(_requestTabStripBorder);

        var reqContentHost = new Grid();
        SetRow(reqContentHost, 1);
        requestPaneGrid.Children.Add(reqContentHost);

        // Params editor
        _paramsEditor = new KeyValueEditorControl(
            keyHeader: "QUERY PARAM",
            valueHeader: "VALUE",
            keyPlaceholder: "e.g. page",
            valuePlaceholder: "e.g. 1 or {{page}}",
            emptyHintText: "Query parameters stay bidirectionally synced with the URL bar above.");
        _paramsEditor.EntriesChanged += OnParamsEditorChanged;
        reqContentHost.Children.Add(_paramsEditor);

        // Headers editor
        _headersEditor = new KeyValueEditorControl(
            keyHeader: "HEADER",
            valueHeader: "VALUE",
            keyPlaceholder: "e.g. Accept",
            valuePlaceholder: "e.g. application/json",
            emptyHintText: "Add custom HTTP headers. Auth headers are added automatically from the Auth tab.",
            quickAddChips: new[]
            {
                ("Accept: JSON", "Accept", "application/json"),
                ("Content-Type: JSON", "Content-Type", "application/json"),
                ("No-Cache", "Cache-Control", "no-cache"),
                ("Request-Id", "X-Request-Id", "{{$guid}}")
            });
        _headersEditor.EntriesChanged += OnHeadersEditorChanged;
        reqContentHost.Children.Add(_headersEditor);

        // Body editor
        _bodyContainer = new Grid();
        _bodyContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _bodyContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bodyToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Padding = new Thickness(8, 6, 8, 6)
        };
        bodyToolbar.Children.Add(new TextBlock
        {
            Text = "Mode:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        _bodyModeCombo = new ComboBox { MinWidth = 155 };
        _bodyModeCombo.Items.Add(new ComboBoxItem { Content = "None", Tag = HttpBodyMode.None });
        _bodyModeCombo.Items.Add(new ComboBoxItem { Content = "JSON", Tag = HttpBodyMode.Json });
        _bodyModeCombo.Items.Add(new ComboBoxItem { Content = "Raw Text", Tag = HttpBodyMode.Raw });
        _bodyModeCombo.Items.Add(new ComboBoxItem { Content = "Form URL-Encoded", Tag = HttpBodyMode.FormUrlEncoded });
        _bodyModeCombo.SelectionChanged += OnBodyModeChanged;
        bodyToolbar.Children.Add(_bodyModeCombo);

        _rawContentTypeCombo = new ComboBox { MinWidth = 170, Visibility = Visibility.Collapsed };
        foreach (string ct in new[] { "text/plain", "application/xml", "text/html", "text/csv", "application/graphql" })
        {
            _rawContentTypeCombo.Items.Add(ct);
        }
        _rawContentTypeCombo.SelectedIndex = 0;
        _rawContentTypeCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            if (_rawContentTypeCombo.SelectedItem is string ct)
            {
                _request.RawContentType = ct;
            }
        };
        bodyToolbar.Children.Add(_rawContentTypeCombo);

        _formatJsonBtn = ApiThemeHelper.MakeIconTextButton("\uE943", "Format JSON", accent: false, tooltip: "Pretty-print JSON body");
        _formatJsonBtn.Click += (_, _) => FormatRequestJsonBody(minify: false);
        bodyToolbar.Children.Add(_formatJsonBtn);

        _minifyJsonBtn = ApiThemeHelper.MakeIconTextButton("\uE73F", "Minify", accent: false, tooltip: "Compact JSON body onto one line");
        _minifyJsonBtn.Click += (_, _) => FormatRequestJsonBody(minify: true);
        bodyToolbar.Children.Add(_minifyJsonBtn);

        _jsonStatusText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        };
        bodyToolbar.Children.Add(_jsonStatusText);

        var bodyToolbarScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyToolbar
        };
        SetRow(bodyToolbarScroll, 0);
        _bodyContainer.Children.Add(bodyToolbarScroll);

        var bodyContentHost = new Grid { Padding = new Thickness(8, 0, 8, 8) };
        SetRow(bodyContentHost, 1);
        _bodyContainer.Children.Add(bodyContentHost);

        _bodyTextBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            PlaceholderText = "{\n  \"key\": \"value\"\n}"
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_bodyTextBox, ScrollBarVisibility.Auto);
        _bodyTextBox.TextChanged += OnBodyTextChanged;
        bodyContentHost.Children.Add(_bodyTextBox);

        _formFieldsEditor = new KeyValueEditorControl(
            keyHeader: "FIELD",
            valueHeader: "VALUE",
            keyPlaceholder: "e.g. grant_type",
            valuePlaceholder: "e.g. client_credentials",
            emptyHintText: "Add application/x-www-form-urlencoded key-value fields.");
        _formFieldsEditor.EntriesChanged += () =>
        {
            if (_suppressUiEvents) return;
            _request.FormFields = _formFieldsEditor.GetEntries();
            UpdateVariableHints();
        };
        bodyContentHost.Children.Add(_formFieldsEditor);

        var noBodyPanel = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        noBodyPanel.Children.Add(new TextBlock
        {
            Text = "This request does not have a body.",
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var quickBodyBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Button switchJsonBtn = ApiThemeHelper.MakeIconTextButton("\uE943", "Switch to JSON Body", accent: false);
        switchJsonBtn.Click += (_, _) => SelectBodyMode(HttpBodyMode.Json);
        quickBodyBtns.Children.Add(switchJsonBtn);

        Button switchFormBtn = ApiThemeHelper.MakeIconTextButton("\uE8FD", "Switch to Form Body", accent: false);
        switchFormBtn.Click += (_, _) => SelectBodyMode(HttpBodyMode.FormUrlEncoded);
        quickBodyBtns.Children.Add(switchFormBtn);

        noBodyPanel.Children.Add(quickBodyBtns);
        _noBodyHintBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16),
            Child = noBodyPanel
        };
        bodyContentHost.Children.Add(_noBodyHintBorder);

        reqContentHost.Children.Add(_bodyContainer);

        // Auth editor
        var authStack = new StackPanel
        {
            Padding = new Thickness(12, 10, 12, 12),
            Spacing = 10,
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        _authTypeCombo = new ComboBox
        {
            Header = "Authentication Type",
            MinWidth = 220
        };
        _authTypeCombo.Items.Add(new ComboBoxItem { Content = "No Auth", Tag = ApiAuthType.None });
        _authTypeCombo.Items.Add(new ComboBoxItem { Content = "Bearer Token", Tag = ApiAuthType.Bearer });
        _authTypeCombo.Items.Add(new ComboBoxItem { Content = "Basic Auth", Tag = ApiAuthType.Basic });
        _authTypeCombo.Items.Add(new ComboBoxItem { Content = "API Key", Tag = ApiAuthType.ApiKey });
        _authTypeCombo.SelectionChanged += OnAuthTypeChanged;
        authStack.Children.Add(_authTypeCombo);

        _bearerTokenBox = new TextBox
        {
            Header = "Token",
            PlaceholderText = "Paste token or use {{apiToken}}",
            FontFamily = ApiThemeHelper.MonospaceFont,
            MinWidth = 420
        };
        _bearerTokenBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.AuthConfig.BearerToken = _bearerTokenBox.Text ?? string.Empty;
            UpdateVariableHints();
        };
        _bearerAuthPanel = new StackPanel { Spacing = 6 };
        _bearerAuthPanel.Children.Add(_bearerTokenBox);
        authStack.Children.Add(_bearerAuthPanel);

        _basicUserBox = new TextBox
        {
            Header = "Username",
            PlaceholderText = "Username (supports {{var}})",
            FontFamily = ApiThemeHelper.MonospaceFont,
            MinWidth = 340
        };
        _basicUserBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.AuthConfig.BasicUsername = _basicUserBox.Text ?? string.Empty;
            UpdateVariableHints();
        };
        _basicPassBox = new TextBox
        {
            Header = "Password",
            PlaceholderText = "Password (supports {{var}})",
            FontFamily = ApiThemeHelper.MonospaceFont,
            MinWidth = 340
        };
        _basicPassBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.AuthConfig.BasicPassword = _basicPassBox.Text ?? string.Empty;
            UpdateVariableHints();
        };
        _basicAuthPanel = new StackPanel { Spacing = 8 };
        _basicAuthPanel.Children.Add(_basicUserBox);
        _basicAuthPanel.Children.Add(_basicPassBox);
        authStack.Children.Add(_basicAuthPanel);

        _apiKeyNameBox = new TextBox
        {
            Header = "Key Name",
            PlaceholderText = "X-API-Key",
            FontFamily = ApiThemeHelper.MonospaceFont,
            MinWidth = 340
        };
        _apiKeyNameBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.AuthConfig.ApiKeyName = _apiKeyNameBox.Text ?? string.Empty;
            UpdateVariableHints();
        };
        _apiKeyValueBox = new TextBox
        {
            Header = "Key Value",
            PlaceholderText = "Secret value or {{apiKey}}",
            FontFamily = ApiThemeHelper.MonospaceFont,
            MinWidth = 340
        };
        _apiKeyValueBox.TextChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _request.AuthConfig.ApiKeyValue = _apiKeyValueBox.Text ?? string.Empty;
            UpdateVariableHints();
        };
        _apiKeyLocationCombo = new ComboBox
        {
            Header = "Add To",
            MinWidth = 200
        };
        _apiKeyLocationCombo.Items.Add(new ComboBoxItem { Content = "Request Header", Tag = ApiKeyLocation.Header });
        _apiKeyLocationCombo.Items.Add(new ComboBoxItem { Content = "Query Parameter", Tag = ApiKeyLocation.Query });
        _apiKeyLocationCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            if (_apiKeyLocationCombo.SelectedItem is ComboBoxItem item && item.Tag is ApiKeyLocation loc)
            {
                _request.AuthConfig.ApiKeyLocation = loc;
            }
        };
        _apiKeyAuthPanel = new StackPanel { Spacing = 8 };
        _apiKeyAuthPanel.Children.Add(_apiKeyNameBox);
        _apiKeyAuthPanel.Children.Add(_apiKeyValueBox);
        _apiKeyAuthPanel.Children.Add(_apiKeyLocationCombo);
        authStack.Children.Add(_apiKeyAuthPanel);

        _authContainer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = authStack
        };
        reqContentHost.Children.Add(_authContainer);

        _requestPaneBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = requestPaneGrid
        };
        SetRow(_requestPaneBorder, 1);
        Children.Add(_requestPaneBorder);

        // ========================
        // ROW 2: RESPONSE PANEL
        // ========================
        var responsePaneGrid = new Grid();
        responsePaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        responsePaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Response header bar
        var respHeaderGrid = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 6, 10, 6) };
        respHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        respHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        respHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left: Tabs (Body / Headers)
        var respTabsStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _respBodyTabBtn = MakeTabPillButton("Body", () => SwitchResponseTab(ResponseViewTab.Body));
        _respHeadersTabBtn = MakeTabPillButton("Headers", () => SwitchResponseTab(ResponseViewTab.Headers));
        respTabsStack.Children.Add(_respBodyTabBtn);
        respTabsStack.Children.Add(_respHeadersTabBtn);
        SetColumn(respTabsStack, 0);
        respHeaderGrid.Children.Add(respTabsStack);

        // Center: Status + Latency + Size badges
        var metricsStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0)
        };

        _statusPillText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold };
        _statusPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 2),
            Visibility = Visibility.Collapsed,
            Child = _statusPillText
        };
        metricsStack.Children.Add(_statusPill);

        _elapsedPillText = new TextBlock { FontSize = 11, FontFamily = ApiThemeHelper.MonospaceFont };
        _elapsedPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _elapsedPillText
        };
        metricsStack.Children.Add(_elapsedPill);

        _sizePillText = new TextBlock { FontSize = 11, FontFamily = ApiThemeHelper.MonospaceFont };
        _sizePill = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _sizePillText
        };
        metricsStack.Children.Add(_sizePill);

        SetColumn(metricsStack, 1);
        respHeaderGrid.Children.Add(metricsStack);

        // Right: Pretty/Raw + Generate JSON Schema (cross-extension!) + Copy + Save
        var respActionsStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        _prettyToggleBtn = new Button
        {
            Content = new TextBlock { Text = "Pretty", FontSize = 11.5 },
            Padding = new Thickness(8, 4, 8, 4),
            Visibility = Visibility.Collapsed
        };
        ToolTipService.SetToolTip(_prettyToggleBtn, "Toggle between Pretty JSON and Raw response text");
        _prettyToggleBtn.Click += (_, _) =>
        {
            _showPrettyResponse = !_showPrettyResponse;
            RenderResponseBodyText();
        };
        respActionsStack.Children.Add(_prettyToggleBtn);

        _generateSchemaBtn = ApiThemeHelper.MakeIconTextButton(
            "\uE943",
            "Generate JSON Schema",
            accent: true,
            tooltip: "Send this JSON response straight to JSON Schema Builder");
        _generateSchemaBtn.Visibility = Visibility.Collapsed;
        _generateSchemaBtn.Click += async (_, _) => await HandleGenerateJsonSchemaAsync();
        respActionsStack.Children.Add(_generateSchemaBtn);

        _copyRespBtn = ApiThemeHelper.MakeIconButton("\uE8C8", "Copy Response Body");
        _copyRespBtn.IsEnabled = false;
        _copyRespBtn.Click += (_, _) => HandleCopyResponse();
        respActionsStack.Children.Add(_copyRespBtn);

        _saveRespBtn = ApiThemeHelper.MakeIconButton("\uE74E", "Save Response to File...");
        _saveRespBtn.IsEnabled = false;
        _saveRespBtn.Click += async (_, _) => await HandleSaveResponseToFileAsync();
        respActionsStack.Children.Add(_saveRespBtn);

        SetColumn(respActionsStack, 2);
        respHeaderGrid.Children.Add(respActionsStack);

        _responseHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = respHeaderGrid
        };
        SetRow(_responseHeaderBorder, 0);
        responsePaneGrid.Children.Add(_responseHeaderBorder);

        // Response body / headers content area
        var respContentGrid = new Grid();
        SetRow(respContentGrid, 1);
        responsePaneGrid.Children.Add(respContentGrid);

        _respBodyHost = new Grid { Padding = new Thickness(8) };

        _respBodyBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            Visibility = Visibility.Collapsed
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_respBodyBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_respBodyBox, ScrollBarVisibility.Auto);
        _respBodyHost.Children.Add(_respBodyBox);

        var emptyStack = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        FontIcon emptyGlobe = ApiThemeHelper.MakeIcon("\uE774", 28);
        emptyGlobe.HorizontalAlignment = HorizontalAlignment.Center;
        emptyStack.Children.Add(emptyGlobe);
        _respEmptyTitle = new TextBlock
        {
            Text = "Ready to send request",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptyStack.Children.Add(_respEmptyTitle);
        _respEmptySubtitle = new TextBlock
        {
            Text = "Click Send or press Enter in the URL bar. JSON responses unlock one-click \"Generate JSON Schema\".",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 420
        };
        emptyStack.Children.Add(_respEmptySubtitle);

        _respEmptyStateBorder = new Border
        {
            Padding = new Thickness(20),
            Child = emptyStack
        };
        _respBodyHost.Children.Add(_respEmptyStateBorder);

        var errorStack = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 520
        };
        _respErrorTitle = new TextBlock
        {
            Text = "Request Failed",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        errorStack.Children.Add(_respErrorTitle);
        _respErrorDetail = new TextBlock
        {
            FontSize = 12.5,
            FontFamily = ApiThemeHelper.MonospaceFont,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            IsTextSelectionEnabled = true
        };
        errorStack.Children.Add(_respErrorDetail);

        _respErrorBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = errorStack
        };
        _respBodyHost.Children.Add(_respErrorBorder);

        respContentGrid.Children.Add(_respBodyHost);

        _respHeadersList = new StackPanel
        {
            Padding = new Thickness(10, 8, 10, 10),
            Spacing = 5
        };
        _respHeadersHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
            Content = _respHeadersList
        };
        respContentGrid.Children.Add(_respHeadersHost);

        _responsePaneBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = responsePaneGrid
        };
        SetRow(_responsePaneBorder, 2);
        Children.Add(_responsePaneBorder);

        // Subscribe to store & theme updates
        _store.StateChanged += OnStoreStateChanged;
        Loaded += (_, _) =>
        {
            _store.StateChanged -= OnStoreStateChanged;
            _store.StateChanged += OnStoreStateChanged;
            ApplyThemeColors();
            RefreshEnvironmentBadgeAndTooltips();
        };
        Unloaded += (_, _) => _store.StateChanged -= OnStoreStateChanged;
        ActualThemeChanged += (_, _) => ApplyThemeColors();

        LoadRequestIntoUi(_request);
        SwitchRequestTab(RequestEditorTab.Params);
        SwitchResponseTab(ResponseViewTab.Body);
        ApplyThemeColors();
    }

    public HttpRequestDefinition CurrentRequest => CaptureCurrentRequest();

    public void CancelInFlightRequest()
    {
        try
        {
            _inFlightCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    private void OnStoreStateChanged()
    {
        if (DispatcherQueue is not null && !DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(RefreshEnvironmentBadgeAndTooltips);
            return;
        }

        RefreshEnvironmentBadgeAndTooltips();
    }

    private void LoadRequestIntoUi(HttpRequestDefinition req)
    {
        _suppressUiEvents = true;
        _suppressUrlSync = true;
        try
        {
            _request = req.Clone();

            // Sync query params from URL if QueryParams wasn't explicitly populated
            if (_request.QueryParams.Count == 0 && !string.IsNullOrWhiteSpace(_request.Url))
            {
                _request.QueryParams = QueryStringHelper.ParseQueryParams(_request.Url);
            }

            _requestNameBox.Text = _request.Name;
            _urlBox.Text = _request.Url;
            SelectMethod(_request.Method);
            SelectTimeout(_request.TimeoutSeconds);

            _paramsEditor.SetEntries(_request.QueryParams);
            _headersEditor.SetEntries(_request.Headers);
            _formFieldsEditor.SetEntries(_request.FormFields);
            _bodyTextBox.Text = _request.BodyText;

            SelectBodyMode(_request.BodyMode);
            SelectRawContentType(_request.RawContentType);

            _bearerTokenBox.Text = _request.AuthConfig.BearerToken;
            _basicUserBox.Text = _request.AuthConfig.BasicUsername;
            _basicPassBox.Text = _request.AuthConfig.BasicPassword;
            _apiKeyNameBox.Text = string.IsNullOrWhiteSpace(_request.AuthConfig.ApiKeyName)
                ? "X-API-Key"
                : _request.AuthConfig.ApiKeyName;
            _apiKeyValueBox.Text = _request.AuthConfig.ApiKeyValue;
            SelectAuthType(_request.AuthType);
            SelectApiKeyLocation(_request.AuthConfig.ApiKeyLocation);
        }
        finally
        {
            _suppressUrlSync = false;
            _suppressUiEvents = false;
        }

        UpdateTabBadges();
        UpdateJsonValidationHint();
        RefreshEnvironmentBadgeAndTooltips();
    }

    private HttpRequestDefinition CaptureCurrentRequest()
    {
        _request.Name = _requestNameBox.Text?.Trim() ?? string.Empty;
        _request.Url = _urlBox.Text?.Trim() ?? string.Empty;
        _request.QueryParams = _paramsEditor.GetEntries();
        _request.Headers = _headersEditor.GetEntries();
        _request.BodyText = _bodyTextBox.Text ?? string.Empty;
        _request.FormFields = _formFieldsEditor.GetEntries();
        _request.AuthConfig.BearerToken = _bearerTokenBox.Text ?? string.Empty;
        _request.AuthConfig.BasicUsername = _basicUserBox.Text ?? string.Empty;
        _request.AuthConfig.BasicPassword = _basicPassBox.Text ?? string.Empty;
        _request.AuthConfig.ApiKeyName = _apiKeyNameBox.Text ?? string.Empty;
        _request.AuthConfig.ApiKeyValue = _apiKeyValueBox.Text ?? string.Empty;
        return _request.Clone();
    }

    private void OnMethodSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_methodCombo.SelectedItem is ComboBoxItem item && item.Tag is string method)
        {
            _request.Method = method;
            UpdateHostTabTitle();
        }
    }

    private void OnUrlTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUrlSync || _suppressUiEvents) return;

        _suppressUrlSync = true;
        try
        {
            string url = _urlBox.Text ?? string.Empty;
            _request.Url = url;
            List<KeyValueEntry> synced = QueryStringHelper.SyncUrlToParams(url, _paramsEditor.GetEntries());
            _request.QueryParams = synced;
            _paramsEditor.SetEntries(synced);
        }
        finally
        {
            _suppressUrlSync = false;
        }

        UpdateTabBadges();
        UpdateVariableHints();
    }

    private async void OnUrlBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !_isSending)
        {
            e.Handled = true;
            await HandleSendOrCancelAsync();
        }
    }

    private void OnParamsEditorChanged()
    {
        if (_suppressUrlSync || _suppressUiEvents) return;

        _suppressUrlSync = true;
        try
        {
            List<KeyValueEntry> entries = _paramsEditor.GetEntries();
            _request.QueryParams = entries;
            string rebuilt = QueryStringHelper.SyncParamsToUrl(_urlBox.Text, entries);
            _request.Url = rebuilt;
            _urlBox.Text = rebuilt;
        }
        finally
        {
            _suppressUrlSync = false;
        }

        UpdateTabBadges();
        UpdateVariableHints();
    }

    private void OnHeadersEditorChanged()
    {
        if (_suppressUiEvents) return;
        _request.Headers = _headersEditor.GetEntries();
        UpdateTabBadges();
        UpdateVariableHints();
    }

    private void OnBodyModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_bodyModeCombo.SelectedItem is ComboBoxItem item && item.Tag is HttpBodyMode mode)
        {
            _request.BodyMode = mode;
            UpdateBodyControlsVisibility(mode);
            UpdateTabBadges();
            UpdateJsonValidationHint();
            UpdateVariableHints();
        }
    }

    private void OnBodyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _request.BodyText = _bodyTextBox.Text ?? string.Empty;
        UpdateJsonValidationHint();
        UpdateVariableHints();
    }

    private void OnAuthTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_authTypeCombo.SelectedItem is ComboBoxItem item && item.Tag is ApiAuthType authType)
        {
            _request.AuthType = authType;
            UpdateAuthControlsVisibility(authType);
            UpdateTabBadges();
            UpdateVariableHints();
        }
    }

    private void UpdateBodyControlsVisibility(HttpBodyMode mode)
    {
        _noBodyHintBorder.Visibility = mode == HttpBodyMode.None ? Visibility.Visible : Visibility.Collapsed;
        _bodyTextBox.Visibility = mode is HttpBodyMode.Json or HttpBodyMode.Raw ? Visibility.Visible : Visibility.Collapsed;
        _formFieldsEditor.Visibility = mode == HttpBodyMode.FormUrlEncoded ? Visibility.Visible : Visibility.Collapsed;
        _rawContentTypeCombo.Visibility = mode == HttpBodyMode.Raw ? Visibility.Visible : Visibility.Collapsed;
        _formatJsonBtn.Visibility = mode == HttpBodyMode.Json ? Visibility.Visible : Visibility.Collapsed;
        _minifyJsonBtn.Visibility = mode == HttpBodyMode.Json ? Visibility.Visible : Visibility.Collapsed;
        _jsonStatusText.Visibility = mode == HttpBodyMode.Json ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAuthControlsVisibility(ApiAuthType authType)
    {
        _bearerAuthPanel.Visibility = authType == ApiAuthType.Bearer ? Visibility.Visible : Visibility.Collapsed;
        _basicAuthPanel.Visibility = authType == ApiAuthType.Basic ? Visibility.Visible : Visibility.Collapsed;
        _apiKeyAuthPanel.Visibility = authType == ApiAuthType.ApiKey ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FormatRequestJsonBody(bool minify)
    {
        string raw = _bodyTextBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        try
        {
            using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(raw);
            string formatted = System.Text.Json.JsonSerializer.Serialize(
                doc.RootElement,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = !minify });
            _bodyTextBox.Text = formatted;
            _request.BodyText = formatted;
            UpdateJsonValidationHint();
        }
        catch (System.Text.Json.JsonException ex)
        {
            _context.Workbench.ShowNotification("Invalid JSON", ex.Message, NotificationLevel.Warning);
        }
    }

    private void UpdateJsonValidationHint()
    {
        if (_request.BodyMode != HttpBodyMode.Json)
        {
            _jsonStatusText.Text = string.Empty;
            return;
        }

        string text = _bodyTextBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            _jsonStatusText.Text = "Empty JSON body";
            _jsonStatusText.Foreground = ApiThemeHelper.SecondaryText(this);
            return;
        }

        // Resolve variables before validating JSON syntax so {{num}} or "{{str}}" templates validate cleanly.
        string preview = VariableInterpolator.Resolve(text, _store.ActiveEnvironment);
        if (ApiRequestExecutor.TryFormatJson(preview, out _))
        {
            _jsonStatusText.Text = "✓ Valid JSON";
            _jsonStatusText.Foreground = ApiThemeHelper.SuccessBrush(this);
        }
        else
        {
            _jsonStatusText.Text = "⚠ Check JSON syntax";
            _jsonStatusText.Foreground = ApiThemeHelper.WarningBrush(this);
        }
    }

    private void RefreshEnvironmentBadgeAndTooltips()
    {
        ApiEnvironment env = _store.ActiveEnvironment;
        _envBadgeText.Text = $"Env: {env.Name}";
        UpdateVariableHints();
        UpdateJsonValidationHint();
    }

    private void UpdateVariableHints()
    {
        if (_suppressUiEvents) return;

        ApiEnvironment env = _store.ActiveEnvironment;
        HttpRequestDefinition snapshot = CaptureCurrentRequest();

        string resolvedUrl = VariableInterpolator.Resolve(snapshot.Url, env);
        IReadOnlyList<string> urlVars = VariableInterpolator.FindAllVariables(snapshot.Url);
        IReadOnlyList<string> unresolvedAll = VariableInterpolator.FindUnresolvedVariables(snapshot, env);

        if (urlVars.Count > 0)
        {
            string tooltip = $"Resolved URL ({env.Name}):\n{resolvedUrl}";
            IReadOnlyList<string> unresolvedUrl = VariableInterpolator.FindUnresolvedVariables(snapshot.Url, env);
            if (unresolvedUrl.Count > 0)
            {
                tooltip += $"\n\n⚠ Unresolved: {string.Join(", ", unresolvedUrl.Select(v => $"{{{{{v}}}}}"))}";
            }

            ToolTipService.SetToolTip(_urlBox, tooltip);
        }
        else
        {
            ToolTipService.SetToolTip(_urlBox, "Enter request URL. Use {{variableName}} for environment variables.");
        }

        if (unresolvedAll.Count > 0)
        {
            _unresolvedBannerText.Text =
                $"Unresolved variable(s) in '{env.Name}': {string.Join(", ", unresolvedAll.Select(v => $"{{{{{v}}}}}"))}. Click the Env badge to define them.";
            _unresolvedBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _unresolvedBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTabBadges()
    {
        int paramCount = _paramsEditor.EnabledCount;
        int headerCount = _headersEditor.EnabledCount;

        SetTabPillText(_paramsTabBtn, paramCount > 0 ? $"Params ({paramCount})" : "Params");
        SetTabPillText(_headersTabBtn, headerCount > 0 ? $"Headers ({headerCount})" : "Headers");

        string bodyLabel = _request.BodyMode switch
        {
            HttpBodyMode.Json => "Body • JSON",
            HttpBodyMode.Raw => "Body • Raw",
            HttpBodyMode.FormUrlEncoded => "Body • Form",
            _ => "Body"
        };
        SetTabPillText(_bodyTabBtn, bodyLabel);

        string authLabel = _request.AuthType == ApiAuthType.None
            ? "Auth"
            : $"Auth • {_request.AuthType}";
        SetTabPillText(_authTabBtn, authLabel);
    }

    private void SwitchRequestTab(RequestEditorTab tab)
    {
        _activeRequestTab = tab;
        _paramsEditor.Visibility = tab == RequestEditorTab.Params ? Visibility.Visible : Visibility.Collapsed;
        _headersEditor.Visibility = tab == RequestEditorTab.Headers ? Visibility.Visible : Visibility.Collapsed;
        _bodyContainer.Visibility = tab == RequestEditorTab.Body ? Visibility.Visible : Visibility.Collapsed;
        _authContainer.Visibility = tab == RequestEditorTab.Auth ? Visibility.Visible : Visibility.Collapsed;
        StyleRequestTabButtons();
    }

    private void SwitchResponseTab(ResponseViewTab tab)
    {
        _activeResponseTab = tab;
        _respBodyHost.Visibility = tab == ResponseViewTab.Body ? Visibility.Visible : Visibility.Collapsed;
        _respHeadersHost.Visibility = tab == ResponseViewTab.Headers ? Visibility.Visible : Visibility.Collapsed;
        StyleResponseTabButtons();
    }

    private async Task HandleSendOrCancelAsync()
    {
        if (_isSending)
        {
            CancelInFlightRequest();
            return;
        }

        HttpRequestDefinition snapshot = CaptureCurrentRequest();
        ApiEnvironment activeEnv = _store.ActiveEnvironment.Clone();

        _inFlightCts?.Dispose();
        _inFlightCts = new CancellationTokenSource();
        CancellationToken token = _inFlightCts.Token;

        SetSendingState(true);
        try
        {
            ApiResponseModel response = await _executor.SendAsync(snapshot, activeEnv, token);
            _lastResponse = response;
            RenderResponse(response);
            _store.RecordHistory(snapshot, response);
            _onResponseReceived(response);
            UpdateHostTabTitle();
        }
        finally
        {
            SetSendingState(false);
        }
    }

    private void SetSendingState(bool sending)
    {
        _isSending = sending;
        _sendSpinner.IsActive = sending;
        _sendSpinner.Visibility = sending ? Visibility.Visible : Visibility.Collapsed;
        _sendIcon.Glyph = sending ? "\uE711" : "\uE724";
        _sendIcon.Visibility = sending ? Visibility.Collapsed : Visibility.Visible;
        _sendLabel.Text = sending ? "Cancel" : "Send";
        ToolTipService.SetToolTip(_sendBtn, sending ? "Cancel in-flight request" : "Send HTTP request (Enter)");
    }

    private void RenderResponse(ApiResponseModel response)
    {
        // Status pill
        (Brush fg, Brush bg) = ApiThemeHelper.GetStatusBrushes(this, response.StatusCode, response.HasError, response.IsCancelled);
        _statusPillText.Text = response.StatusDisplay;
        _statusPillText.Foreground = fg;
        _statusPill.Background = bg;
        _statusPill.Visibility = Visibility.Visible;

        // Latency & size pills
        _elapsedPillText.Text = $"{response.ElapsedMs} ms";
        _elapsedPill.Visibility = Visibility.Visible;

        _sizePillText.Text = ApiResponseModel.FormatBytes(response.SizeBytes);
        _sizePill.Visibility = response.HasError ? Visibility.Collapsed : Visibility.Visible;

        // Response headers tab count
        SetTabPillText(_respHeadersTabBtn, response.Headers.Count > 0 ? $"Headers ({response.Headers.Count})" : "Headers");
        RenderResponseHeaders(response.Headers);

        _respEmptyStateBorder.Visibility = Visibility.Collapsed;

        if (response.HasError)
        {
            _respBodyBox.Visibility = Visibility.Collapsed;
            _respErrorTitle.Text = response.IsCancelled ? "Request Cancelled" : "Request Failed";
            _respErrorDetail.Text = string.IsNullOrWhiteSpace(response.ResolvedUrl)
                ? response.ErrorMessage ?? "Unknown error."
                : $"{response.ErrorMessage}\n\nURL: {response.ResolvedUrl}";
            _respErrorBorder.Visibility = Visibility.Visible;

            _prettyToggleBtn.Visibility = Visibility.Collapsed;
            _generateSchemaBtn.Visibility = Visibility.Collapsed;
            _copyRespBtn.IsEnabled = false;
            _saveRespBtn.IsEnabled = false;
            return;
        }

        _respErrorBorder.Visibility = Visibility.Collapsed;
        _respBodyBox.Visibility = Visibility.Visible;
        _showPrettyResponse = response.IsJson;
        RenderResponseBodyText();

        _prettyToggleBtn.Visibility = response.IsJson ? Visibility.Visible : Visibility.Collapsed;
        _generateSchemaBtn.Visibility = response.IsJson ? Visibility.Visible : Visibility.Collapsed;
        _copyRespBtn.IsEnabled = !string.IsNullOrEmpty(response.BodyText);
        _saveRespBtn.IsEnabled = true;
    }

    private void RenderResponseBodyText()
    {
        if (_lastResponse is null)
        {
            return;
        }

        string display = _lastResponse.IsJson && _showPrettyResponse
            ? _lastResponse.FormattedBodyText
            : _lastResponse.BodyText;

        _respBodyBox.Text = string.IsNullOrEmpty(display) ? "(empty response body)" : display;
        if (_prettyToggleBtn.Content is TextBlock tb)
        {
            tb.Text = _showPrettyResponse ? "Pretty" : "Raw";
        }
    }

    private void RenderResponseHeaders(IReadOnlyList<KeyValueEntry> headers)
    {
        _respHeadersList.Children.Clear();

        if (headers.Count == 0)
        {
            _respHeadersList.Children.Add(new TextBlock
            {
                Text = "No response headers returned.",
                FontSize = 12,
                Foreground = ApiThemeHelper.SecondaryText(this)
            });
            return;
        }

        foreach (KeyValueEntry header in headers)
        {
            KeyValueEntry captured = header;
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 5, 8, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.35, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.65, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var keyText = new TextBlock
            {
                Text = captured.Key,
                FontFamily = ApiThemeHelper.MonospaceFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ApiThemeHelper.AccentText(this),
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            SetColumn(keyText, 0);
            row.Children.Add(keyText);

            var valText = new TextBlock
            {
                Text = captured.Value,
                FontFamily = ApiThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = ApiThemeHelper.PrimaryText(this),
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            SetColumn(valText, 1);
            row.Children.Add(valText);

            Button copyBtn = ApiThemeHelper.MakeIconButton("\uE8C8", "Copy header value", fontSize: 11);
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured.Value);
                _context.Workbench.ShowNotification("Copied", $"Header '{captured.Key}' copied to clipboard.", NotificationLevel.Info);
            };
            SetColumn(copyBtn, 2);
            row.Children.Add(copyBtn);

            _respHeadersList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = ApiThemeHelper.SubtleSurface(this),
                BorderBrush = ApiThemeHelper.CardBorder(this),
                BorderThickness = new Thickness(1),
                Child = row
            });
        }
    }

    private async Task HandleGenerateJsonSchemaAsync()
    {
        if (_lastResponse is null || !_lastResponse.IsJson || string.IsNullOrWhiteSpace(_lastResponse.FormattedBodyText))
        {
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaGenerateFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Unavailable",
                "Enable the JSON Schema Builder extension to infer schemas directly from API responses.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            await _context.Commands.ExecuteCommandAsync(
                JsonSchemaGenerateFromTextCommand,
                _lastResponse.FormattedBodyText);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("ApiClient", "Failed to invoke JSON Schema Builder command.", ex);
            _context.Workbench.ShowNotification("Schema Generation Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task HandleSaveToCollectionAsync()
    {
        HttpRequestDefinition snapshot = CaptureCurrentRequest();
        string defaultName = string.IsNullOrWhiteSpace(snapshot.Name) || snapshot.Name == "New Request"
            ? $"{snapshot.Method} {QueryStringHelper.ExtractBaseUrl(snapshot.Url)}"
            : snapshot.Name;

        var choice = await ApiDialogs.ShowSaveToCollectionDialogAsync(this, _store.Collections, defaultName);
        if (choice is null)
        {
            return;
        }

        snapshot.Name = choice.Value.RequestName;
        _request.Name = choice.Value.RequestName;
        _suppressUiEvents = true;
        _requestNameBox.Text = choice.Value.RequestName;
        _suppressUiEvents = false;

        _store.SaveRequestToCollection(choice.Value.CollectionName, snapshot);
        UpdateHostTabTitle();
        _context.Workbench.ShowNotification(
            "Saved to Collection",
            $"Saved '{snapshot.Name}' in '{choice.Value.CollectionName}'.",
            NotificationLevel.Success);
    }

    private void HandleCopyAsCurl()
    {
        HttpRequestDefinition snapshot = CaptureCurrentRequest();
        string curl = CurlConverter.ToCurl(snapshot, _store.ActiveEnvironment.Variables, multiLine: true);
        _context.Workbench.CopyToClipboard(curl);
        _context.Workbench.ShowNotification(
            "Copied as cURL",
            "cURL command copied to clipboard (resolved with active environment).",
            NotificationLevel.Success);
    }

    private void HandleCopyResponse()
    {
        if (_lastResponse is null)
        {
            return;
        }

        string content = _lastResponse.IsJson && _showPrettyResponse
            ? _lastResponse.FormattedBodyText
            : _lastResponse.BodyText;

        _context.Workbench.CopyToClipboard(content);
        _context.Workbench.ShowNotification("Response Copied", "Response body copied to clipboard.", NotificationLevel.Success);
    }

    private async Task HandleSaveResponseToFileAsync()
    {
        if (_lastResponse is null)
        {
            return;
        }

        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = _lastResponse.IsJson ? "response" : "response-body"
            };

            if (_lastResponse.IsJson)
            {
                picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });
                picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
            }
            else
            {
                picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
                picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });
            }

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            string textToWrite = _lastResponse.IsJson && _showPrettyResponse
                ? _lastResponse.FormattedBodyText
                : _lastResponse.BodyText;

            await File.WriteAllTextAsync(file.Path, textToWrite);
            _context.Workbench.ShowNotification("Response Saved", $"Saved response to '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("ApiClient", "Failed to save response body.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void UpdateHostTabTitle()
    {
        if (string.IsNullOrWhiteSpace(_tabId))
        {
            return;
        }

        string method = string.IsNullOrWhiteSpace(_request.Method) ? "GET" : _request.Method.Trim().ToUpperInvariant();
        string label = string.IsNullOrWhiteSpace(_request.Name) ? "Request" : _request.Name.Trim();
        if (label.Length > 26)
        {
            label = label[..26] + "…";
        }

        string title = label.StartsWith(method + " ", StringComparison.OrdinalIgnoreCase)
            ? label
            : $"{method} {label}";

        _context.Workbench.UpdateTabTitle(_tabId, title, $"{method} {_request.Url}");
    }

    private void SelectMethod(string? method)
    {
        string normalized = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        for (int i = 0; i < _methodCombo.Items.Count; i++)
        {
            if (_methodCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _methodCombo.SelectedIndex = i;
                return;
            }
        }

        _methodCombo.SelectedIndex = 0;
    }

    private void SelectTimeout(int seconds)
    {
        for (int i = 0; i < _timeoutCombo.Items.Count; i++)
        {
            if (_timeoutCombo.Items[i] is ComboBoxItem item && item.Tag is int sec && sec == seconds)
            {
                _timeoutCombo.SelectedIndex = i;
                return;
            }
        }

        _timeoutCombo.SelectedIndex = 1; // 30s default
    }

    private void SelectBodyMode(HttpBodyMode mode)
    {
        for (int i = 0; i < _bodyModeCombo.Items.Count; i++)
        {
            if (_bodyModeCombo.Items[i] is ComboBoxItem item && item.Tag is HttpBodyMode m && m == mode)
            {
                _bodyModeCombo.SelectedIndex = i;
                break;
            }
        }

        UpdateBodyControlsVisibility(mode);
    }

    private void SelectRawContentType(string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            for (int i = 0; i < _rawContentTypeCombo.Items.Count; i++)
            {
                if (string.Equals(_rawContentTypeCombo.Items[i] as string, contentType, StringComparison.OrdinalIgnoreCase))
                {
                    _rawContentTypeCombo.SelectedIndex = i;
                    return;
                }
            }
        }

        _rawContentTypeCombo.SelectedIndex = 0;
    }

    private void SelectAuthType(ApiAuthType authType)
    {
        for (int i = 0; i < _authTypeCombo.Items.Count; i++)
        {
            if (_authTypeCombo.Items[i] is ComboBoxItem item && item.Tag is ApiAuthType t && t == authType)
            {
                _authTypeCombo.SelectedIndex = i;
                break;
            }
        }

        UpdateAuthControlsVisibility(authType);
    }

    private void SelectApiKeyLocation(ApiKeyLocation location)
    {
        for (int i = 0; i < _apiKeyLocationCombo.Items.Count; i++)
        {
            if (_apiKeyLocationCombo.Items[i] is ComboBoxItem item && item.Tag is ApiKeyLocation loc && loc == location)
            {
                _apiKeyLocationCombo.SelectedIndex = i;
                return;
            }
        }

        _apiKeyLocationCombo.SelectedIndex = 0;
    }

    private static Button MakeTabPillButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(11, 4, 11, 4),
            CornerRadius = new CornerRadius(5)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void SetTabPillText(Button button, string text)
    {
        if (button.Content is TextBlock tb)
        {
            tb.Text = text;
        }
    }

    private void StyleRequestTabButtons()
    {
        StyleTabButton(_paramsTabBtn, _activeRequestTab == RequestEditorTab.Params);
        StyleTabButton(_headersTabBtn, _activeRequestTab == RequestEditorTab.Headers);
        StyleTabButton(_bodyTabBtn, _activeRequestTab == RequestEditorTab.Body);
        StyleTabButton(_authTabBtn, _activeRequestTab == RequestEditorTab.Auth);
    }

    private void StyleResponseTabButtons()
    {
        StyleTabButton(_respBodyTabBtn, _activeResponseTab == ResponseViewTab.Body);
        StyleTabButton(_respHeadersTabBtn, _activeResponseTab == ResponseViewTab.Headers);
    }

    private void StyleTabButton(Button button, bool isActive)
    {
        button.Background = isActive ? ApiThemeHelper.SubtleSurface(this) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderBrush = isActive ? ApiThemeHelper.AccentBrush(this) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderThickness = new Thickness(isActive ? 1 : 0);

        if (button.Content is TextBlock tb)
        {
            tb.Foreground = isActive ? ApiThemeHelper.AccentText(this) : ApiThemeHelper.SecondaryText(this);
        }
    }

    private void ApplyThemeColors()
    {
        _topBarBorder.Background = ApiThemeHelper.CardBackground(this);
        _topBarBorder.BorderBrush = ApiThemeHelper.CardBorder(this);

        _requestPaneBorder.Background = ApiThemeHelper.CardBackground(this);
        _requestPaneBorder.BorderBrush = ApiThemeHelper.CardBorder(this);
        _requestTabStripBorder.Background = ApiThemeHelper.LayerBackground(this);
        _requestTabStripBorder.BorderBrush = ApiThemeHelper.DividerBrush(this);

        _responsePaneBorder.Background = ApiThemeHelper.CardBackground(this);
        _responsePaneBorder.BorderBrush = ApiThemeHelper.CardBorder(this);
        _responseHeaderBorder.Background = ApiThemeHelper.LayerBackground(this);
        _responseHeaderBorder.BorderBrush = ApiThemeHelper.DividerBrush(this);

        _elapsedPill.Background = ApiThemeHelper.SubtleSurface(this);
        _elapsedPill.BorderBrush = ApiThemeHelper.CardBorder(this);
        _elapsedPillText.Foreground = ApiThemeHelper.SecondaryText(this);

        _sizePill.Background = ApiThemeHelper.SubtleSurface(this);
        _sizePill.BorderBrush = ApiThemeHelper.CardBorder(this);
        _sizePillText.Foreground = ApiThemeHelper.SecondaryText(this);

        _noBodyHintBorder.Background = ApiThemeHelper.SubtleSurface(this);
        _respEmptyTitle.Foreground = ApiThemeHelper.PrimaryText(this);
        _respEmptySubtitle.Foreground = ApiThemeHelper.SecondaryText(this);

        _respErrorBorder.Background = ApiThemeHelper.SubtleSurface(this);
        _respErrorBorder.BorderBrush = ApiThemeHelper.ErrorBrush(this);
        _respErrorTitle.Foreground = ApiThemeHelper.ErrorBrush(this);
        _respErrorDetail.Foreground = ApiThemeHelper.PrimaryText(this);

        _unresolvedBanner.Background = ApiThemeHelper.SubtleSurface(this);
        _unresolvedBanner.BorderBrush = ApiThemeHelper.WarningBrush(this);
        _unresolvedBannerText.Foreground = ApiThemeHelper.WarningBrush(this);

        _envBadgeText.Foreground = ApiThemeHelper.AccentText(this);

        // Refresh colored method labels in dropdown
        foreach (object itemObj in _methodCombo.Items)
        {
            if (itemObj is ComboBoxItem cbi && cbi.Tag is string method && cbi.Content is TextBlock tb)
            {
                tb.Foreground = ApiThemeHelper.GetMethodBrush(this, method);
            }
        }

        StyleRequestTabButtons();
        StyleResponseTabButtons();
        UpdateJsonValidationHint();

        if (_lastResponse is not null)
        {
            (Brush fg, Brush bg) = ApiThemeHelper.GetStatusBrushes(
                this,
                _lastResponse.StatusCode,
                _lastResponse.HasError,
                _lastResponse.IsCancelled);
            _statusPillText.Foreground = fg;
            _statusPill.Background = bg;
            RenderResponseHeaders(_lastResponse.Headers);
        }
    }
}

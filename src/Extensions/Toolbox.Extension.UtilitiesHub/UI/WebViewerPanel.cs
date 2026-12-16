using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Mode 4: Lightweight Safe HTML / Web Reader (No-JS).
/// Features Back/Forward/Reload navigation stack, URL &amp; local .html address bar,
/// API Studio handoff, Reader Mode (title, meta, headings, readable text, clickable resolved Links),
/// and raw HTML Source view toggle.
/// </summary>
internal sealed class WebViewerPanel : UserControl
{
    private const string ApiClientImportCurlCommand = "apiClient.importCurl";

    private readonly IExtensionContext _context;
    private readonly LightweightWebViewerService _webService;
    private readonly WebNavigationHistory _history = new();
    private readonly Action<string>? _onActivity;

    private CancellationTokenSource? _activeLoadCts;
    private bool _showSourceMode;
    private WebDocumentResult? _currentDoc;

    // Navigation bar
    private readonly Button _backButton;
    private readonly Button _forwardButton;
    private readonly Button _reloadButton;
    private readonly TextBox _addressBox;
    private readonly Button _readerToggleButton;
    private readonly Button _sourceToggleButton;
    private readonly Button _apiHandoffButton;

    // Status & warnings
    private readonly StackPanel _metaBadgesPanel;
    private readonly Border _warningBanner;
    private readonly TextBlock _warningText;

    // Reader content
    private readonly Grid _readerPane;
    private readonly TextBlock _docTitleText;
    private readonly TextBlock _docMetaDescText;
    private readonly TextBlock _docBaseUrlText;
    private readonly StackPanel _headingsChipsPanel;
    private readonly TextBox _readableTextBox;
    private readonly TextBlock _linksHeaderLabel;
    private readonly StackPanel _linksListPanel;

    // Source content
    private readonly TextBox _rawSourceBox;

    public WebViewerPanel(
        IExtensionContext context,
        LightweightWebViewerService webService,
        Action<string>? onActivity = null)
    {
        _context = context;
        _webService = webService;
        _onActivity = onActivity;

        var root = new Grid
        {
            Padding = new Thickness(12, 10, 12, 12),
            RowSpacing = 8
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Address toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status & warnings
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Reader / Source

        // ==================== NAVIGATION BAR ====================
        var navGrid = new Grid { ColumnSpacing = 6 };
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Back/Fwd/Reload
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Address box
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Go / Open / Mode / API Studio

        var navButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _backButton = UtilitiesTheme.MakeCompactIconButton("\uE72B", "Back");
        _backButton.Click += (_, _) => NavigateBack();
        navButtons.Children.Add(_backButton);

        _forwardButton = UtilitiesTheme.MakeCompactIconButton("\uE72A", "Forward");
        _forwardButton.Click += (_, _) => NavigateForward();
        navButtons.Children.Add(_forwardButton);

        _reloadButton = UtilitiesTheme.MakeCompactIconButton("\uE72C", "Reload current page");
        _reloadButton.Click += async (_, _) => await ReloadCurrentAsync();
        navButtons.Children.Add(_reloadButton);
        Grid.SetColumn(navButtons, 0);
        navGrid.Children.Add(navButtons);

        _addressBox = new TextBox
        {
            PlaceholderText = "Enter https:// URL or local .html path (No-JS Safe Reader)",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12.5
        };
        _addressBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await NavigateAsync(_addressBox.Text, pushHistory: true);
            }
        };
        Grid.SetColumn(_addressBox, 1);
        navGrid.Children.Add(_addressBox);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        Button goBtn = UtilitiesTheme.MakeIconTextButton("\uE72A", "Go", accent: true, "Fetch and render URL or local file");
        goBtn.Click += async (_, _) => await NavigateAsync(_addressBox.Text, pushHistory: true);
        rightActions.Children.Add(goBtn);

        Button openLocalBtn = UtilitiesTheme.MakeIconTextButton("\uE8E5", "Local HTML", accent: false, "Open a local .html or .htm file");
        openLocalBtn.Click += async (_, _) => await OpenLocalHtmlPickerAsync();
        rightActions.Children.Add(openLocalBtn);

        _readerToggleButton = new Button { Content = "Reader", Padding = new Thickness(10, 4, 10, 4) };
        _readerToggleButton.Click += (_, _) => SetSourceView(showSource: false);
        rightActions.Children.Add(_readerToggleButton);

        _sourceToggleButton = new Button { Content = "HTML Source", Padding = new Thickness(10, 4, 10, 4) };
        _sourceToggleButton.Click += (_, _) => SetSourceView(showSource: true);
        rightActions.Children.Add(_sourceToggleButton);

        _apiHandoffButton = UtilitiesTheme.MakeIconTextButton("\uE774", "Open in API Studio", accent: false, "Inspect this URL as an HTTP request in API Studio");
        _apiHandoffButton.Click += async (_, _) => await OpenInApiStudioAsync();
        rightActions.Children.Add(_apiHandoffButton);

        Grid.SetColumn(rightActions, 2);
        navGrid.Children.Add(rightActions);

        Border navCard = UtilitiesTheme.MakeCard(this, navGrid, new Thickness(8));
        Grid.SetRow(navCard, 0);
        root.Children.Add(navCard);

        // ==================== STATUS & WARNINGS ====================
        var statusStack = new StackPanel { Spacing = 6 };
        _metaBadgesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        statusStack.Children.Add(new ScrollViewer
        {
            Content = _metaBadgesPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        _warningText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _warningBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = _warningText
        };
        statusStack.Children.Add(_warningBanner);

        Grid.SetRow(statusStack, 1);
        root.Children.Add(statusStack);

        // ==================== READER MODE & SOURCE MODE ====================
        _readerPane = new Grid { ColumnSpacing = 12 };
        _readerPane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 340 });
        _readerPane.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 240 });

        // Left: Document Reader
        var articleGrid = new Grid { RowSpacing = 8 };
        articleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title + meta
        articleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Headings strip
        articleGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Readable text

        var docHeaderStack = new StackPanel { Spacing = 3 };
        _docTitleText = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        _docMetaDescText = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        _docBaseUrlText = new TextBlock
        {
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true
        };
        docHeaderStack.Children.Add(_docTitleText);
        docHeaderStack.Children.Add(_docMetaDescText);
        docHeaderStack.Children.Add(_docBaseUrlText);
        Grid.SetRow(docHeaderStack, 0);
        articleGrid.Children.Add(docHeaderStack);

        _headingsChipsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var headingsScroll = new ScrollViewer
        {
            Content = _headingsChipsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(headingsScroll, 1);
        articleGrid.Children.Add(headingsScroll);

        _readableTextBox = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
            MinHeight = 240,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_readableTextBox, ScrollBarVisibility.Auto);
        Grid.SetRow(_readableTextBox, 2);
        articleGrid.Children.Add(_readableTextBox);

        Border articleCard = UtilitiesTheme.MakeCard(this, articleGrid);
        Grid.SetColumn(articleCard, 0);
        _readerPane.Children.Add(articleCard);

        // Right: Resolved Links Panel
        var linksGrid = new Grid { RowSpacing = 8 };
        linksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        linksGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var linksHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        linksHeader.Children.Add(UtilitiesTheme.MakeIcon("\uE71B", 14, UtilitiesTheme.AccentText(this)));
        _linksHeaderLabel = new TextBlock
        {
            Text = "Resolved Links (0)",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        linksHeader.Children.Add(_linksHeaderLabel);
        Grid.SetRow(linksHeader, 0);
        linksGrid.Children.Add(linksHeader);

        _linksListPanel = new StackPanel { Spacing = 5 };
        var linksScroll = new ScrollViewer
        {
            Content = _linksListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(linksScroll, 1);
        linksGrid.Children.Add(linksScroll);

        Border linksCard = UtilitiesTheme.MakeCard(this, linksGrid);
        Grid.SetColumn(linksCard, 1);
        _readerPane.Children.Add(linksCard);

        // Raw HTML Source box
        _rawSourceBox = UtilitiesTheme.MakeMonospaceEditor(
            "Raw HTML source will appear here.",
            acceptsReturn: true,
            isReadOnly: true,
            minHeight: 300);
        _rawSourceBox.Visibility = Visibility.Collapsed;

        var contentHost = new Grid();
        contentHost.Children.Add(_readerPane);
        contentHost.Children.Add(_rawSourceBox);
        Grid.SetRow(contentHost, 2);
        root.Children.Add(contentHost);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        // Load built-in safe welcome page immediately (no network call on startup)
        WebDocumentResult welcome = LightweightWebViewerService.CreateWelcomeDocument();
        _history.Push(welcome);
        DisplayDocument(welcome);
        SetSourceView(showSource: false);
        ApplyTheme();
    }

    public void CancelPendingNavigation()
    {
        try
        {
            _activeLoadCts?.Cancel();
            _activeLoadCts?.Dispose();
        }
        catch
        {
            // Ignore disposal races.
        }
        _activeLoadCts = null;
    }

    public async Task NavigateAsync(string? target, bool pushHistory = true)
    {
        CancelPendingNavigation();
        var cts = new CancellationTokenSource();
        _activeLoadCts = cts;

        _reloadButton.IsEnabled = false;
        try
        {
            WebDocumentResult result = await _webService.LoadAsync(target, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            if (pushHistory)
            {
                _history.Push(result);
            }
            else
            {
                _history.ReplaceCurrent(result);
            }

            DisplayDocument(result);
            _onActivity?.Invoke($"Web: {Truncate(result.Title, 24)}");
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer navigation.
        }
        finally
        {
            if (ReferenceEquals(_activeLoadCts, cts))
            {
                _activeLoadCts = null;
            }
            cts.Dispose();
            _reloadButton.IsEnabled = true;
        }
    }

    private async Task ReloadCurrentAsync()
    {
        string target = _currentDoc?.RequestedTarget ?? _addressBox.Text;
        await NavigateAsync(target, pushHistory: false);
    }

    private void NavigateBack()
    {
        WebDocumentResult? prev = _history.GoBack();
        if (prev is not null)
        {
            DisplayDocument(prev);
        }
    }

    private void NavigateForward()
    {
        WebDocumentResult? next = _history.GoForward();
        if (next is not null)
        {
            DisplayDocument(next);
        }
    }

    private async Task OpenLocalHtmlPickerAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(".html");
        picker.FileTypeFilter.Add(".htm");
        picker.FileTypeFilter.Add(".xhtml");
        picker.FileTypeFilter.Add("*");

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null && !string.IsNullOrWhiteSpace(file.Path))
        {
            await NavigateAsync(file.Path, pushHistory: true);
        }
    }

    private async Task OpenInApiStudioAsync()
    {
        string targetUrl = _currentDoc?.FinalUrl ?? _addressBox.Text ?? string.Empty;
        if (!targetUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !targetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _context.Workbench.ShowNotification(
                "HTTP(S) URL Required",
                "Open an http:// or https:// page first to send it to API Studio.",
                NotificationLevel.Info);
            return;
        }

        if (!_context.Commands.HasCommand(ApiClientImportCurlCommand))
        {
            _context.Workbench.ShowNotification(
                "API Studio Unavailable",
                "API Studio extension is not currently loaded.",
                NotificationLevel.Warning);
            return;
        }

        string safeCurl = $"curl -X GET \"{targetUrl.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
        await _context.Commands.ExecuteCommandAsync(ApiClientImportCurlCommand, safeCurl);
    }

    private void SetSourceView(bool showSource)
    {
        _showSourceMode = showSource;
        _readerPane.Visibility = showSource ? Visibility.Collapsed : Visibility.Visible;
        _rawSourceBox.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;

        Style? accentStyle = UtilitiesTheme.TryGetStyle("AccentButtonStyle");
        _readerToggleButton.Style = !showSource ? accentStyle : null;
        _sourceToggleButton.Style = showSource ? accentStyle : null;
    }

    private void DisplayDocument(WebDocumentResult doc)
    {
        _currentDoc = doc;
        _addressBox.Text = doc.FinalUrl;
        _backButton.IsEnabled = _history.CanGoBack;
        _forwardButton.IsEnabled = _history.CanGoForward;

        bool isHttp = doc.FinalUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                      doc.FinalUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        _apiHandoffButton.IsEnabled = isHttp;

        // Meta badges
        _metaBadgesPanel.Children.Clear();
        _metaBadgesPanel.Children.Add(UtilitiesTheme.MakePillBadge(
            "No-JS Safe Mode",
            this,
            UtilitiesTheme.SuccessForeground(this),
            UtilitiesTheme.SuccessBackground(this)));

        Brush statusFg = doc.Success && (doc.StatusCode is null or < 400)
            ? UtilitiesTheme.InfoForeground(this)
            : UtilitiesTheme.ErrorForeground(this);
        Brush statusBg = doc.Success && (doc.StatusCode is null or < 400)
            ? UtilitiesTheme.InfoBackground(this)
            : UtilitiesTheme.ErrorBackground(this);
        _metaBadgesPanel.Children.Add(UtilitiesTheme.MakePillBadge(doc.StatusText, this, statusFg, statusBg));

        if (!string.IsNullOrWhiteSpace(doc.ContentType))
        {
            _metaBadgesPanel.Children.Add(UtilitiesTheme.MakePillBadge(doc.ContentType, this));
        }

        _metaBadgesPanel.Children.Add(UtilitiesTheme.MakePillBadge(ScratchDiskService.FormatBytes(doc.PayloadBytes), this));
        if (doc.ElapsedMs > 0)
        {
            _metaBadgesPanel.Children.Add(UtilitiesTheme.MakePillBadge($"{doc.ElapsedMs} ms", this));
        }

        // Warnings
        if (doc.Warnings.Count > 0)
        {
            _warningText.Text = string.Join("  ·  ", doc.Warnings);
            _warningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _warningBanner.Visibility = Visibility.Collapsed;
        }

        // Reader content
        _docTitleText.Text = doc.Title;
        _docMetaDescText.Text = string.IsNullOrWhiteSpace(doc.MetaDescription) ? string.Empty : doc.MetaDescription;
        _docMetaDescText.Visibility = string.IsNullOrWhiteSpace(doc.MetaDescription) ? Visibility.Collapsed : Visibility.Visible;
        _docBaseUrlText.Text = $"Base: {doc.EffectiveBaseUrl}";

        _headingsChipsPanel.Children.Clear();
        foreach (WebHeading h in doc.Headings)
        {
            _headingsChipsPanel.Children.Add(UtilitiesTheme.MakePillBadge($"H{h.Level}: {Truncate(h.Text, 36)}", this));
        }

        _readableTextBox.Text = string.IsNullOrWhiteSpace(doc.ReadableText)
            ? "(No readable text paragraphs extracted.)"
            : doc.ReadableText;
        _rawSourceBox.Text = doc.RawHtml;

        // Links panel
        RebuildLinksPanel(doc.Links);
    }

    private void RebuildLinksPanel(IReadOnlyList<WebLinkItem> links)
    {
        _linksListPanel.Children.Clear();
        _linksHeaderLabel.Text = $"Resolved Links ({links.Count})";

        if (links.Count == 0)
        {
            _linksListPanel.Children.Add(new TextBlock
            {
                Text = "No links found in this document.",
                FontSize = 12,
                Foreground = UtilitiesTheme.SecondaryText(this)
            });
            return;
        }

        foreach (WebLinkItem link in links)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = link.Text,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = link.IsNavigable ? UtilitiesTheme.AccentText(this) : UtilitiesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = link.ResolvedUrl,
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 11,
                Foreground = UtilitiesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string targetUrl = link.ResolvedUrl;
            var btn = new Button
            {
                Content = stack,
                IsEnabled = link.IsNavigable,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Background = UtilitiesTheme.SubtleSurface(this),
                BorderBrush = UtilitiesTheme.CardBorder(this),
                BorderThickness = new Thickness(1)
            };
            ToolTipService.SetToolTip(btn, link.IsNavigable ? $"Navigate to {targetUrl}" : $"Non-HTTP link: {targetUrl}");
            btn.Click += async (_, _) => await NavigateAsync(targetUrl, pushHistory: true);

            _linksListPanel.Children.Add(btn);
        }
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

    private void ApplyTheme()
    {
        _docTitleText.Foreground = UtilitiesTheme.PrimaryText(this);
        _docMetaDescText.Foreground = UtilitiesTheme.SecondaryText(this);
        _docBaseUrlText.Foreground = UtilitiesTheme.SecondaryText(this);
        _warningBanner.Background = UtilitiesTheme.WarningBackground(this);
        _warningText.Foreground = UtilitiesTheme.WarningForeground(this);

        Style? accentStyle = UtilitiesTheme.TryGetStyle("AccentButtonStyle");
        _readerToggleButton.Style = !_showSourceMode ? accentStyle : null;
        _sourceToggleButton.Style = _showSourceMode ? accentStyle : null;

        if (_currentDoc is not null)
        {
            DisplayDocument(_currentDoc);
        }
    }
}

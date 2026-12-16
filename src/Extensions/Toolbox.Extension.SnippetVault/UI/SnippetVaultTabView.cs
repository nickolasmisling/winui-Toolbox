using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.SnippetVault.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Toolbox.Extension.SnippetVault.UI;

internal enum SnippetVaultMode
{
    Snippets = 0,
    Clipboard = 1,
    Pipeline = 2
}

/// <summary>
/// Shared live-clipboard controller owned by <see cref="SnippetVaultExtension"/> and consumed by views.
/// </summary>
internal interface ISmartClipboardController
{
    ClipboardContentDetector History { get; }

    bool IsCaptureEnabled { get; }

    event Action? StateChanged;

    void SetCaptureEnabled(bool enabled);

    Task<ClipboardEntry?> CaptureNowAsync(bool showFeedback);

    void LoadDemoEntries();

    void TogglePin(string id);

    void RemoveEntry(string id);

    int ClearUnpinned();
}

/// <summary>
/// Pure-C# WinUI 3 main workspace for Snippets &amp; Pipeline with 3 integrated modes:
/// 1. Snippet Vault (CRUD, JSON export/import, live {{placeholder}} expansion, Run in Terminal &amp; JSON Schema handoff)
/// 2. Smart Clipboard History (live toggleable capture, color-coded semantic badges, Pin/Clear, smart contextual actions)
/// 3. Text Transform Pipeline (CyberChef-lite recipe selector, visual 19-op step builder, per-step stats &amp; peek, chaining)
/// </summary>
internal sealed class SnippetVaultTabView : UserControl
{
    private const string CmdTerminalNewSession = "terminal.newSession";
    private const string CmdJsonSchemaFromText = "jsonSchema.generateFromJsonText";
    private const string CmdDevToolsJwt = "devTools.jwt";
    private const string CmdApiImportCurl = "apiClient.importCurl";
    private const string CmdApiNewRequest = "apiClient.newRequest";

    private static readonly HashSet<string> TerminalLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "PowerShell", "Git", "Docker"
    };

    private readonly IExtensionContext _context;
    private readonly SnippetVaultStore _store;
    private readonly ISmartClipboardController _clipboard;
    private readonly Action? _onStatusRefresh;

    private SnippetVaultMode _activeMode = SnippetVaultMode.Snippets;
    private bool _suppressUpdates;
    private bool _disposed;

    // Top bar & mode tabs
    private readonly Border _topBarBorder;
    private readonly StackPanel _headerBadgeHost;
    private readonly Dictionary<SnippetVaultMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // ==================== MODE 1: SNIPPET VAULT ====================
    private string? _selectedSnippetId;
    private bool _snippetIsNewDraft;
    private bool _snippetIsFavorite;
    private bool _snippetFilterFavOnly;
    private readonly Dictionary<string, string> _placeholderValues = new(StringComparer.OrdinalIgnoreCase);
    private string _placeholderSignature = string.Empty;

    private readonly Border _snippetListPaneBorder;
    private readonly TextBox _snippetSearchBox;
    private readonly ComboBox _snippetLangFilterCombo;
    private readonly Button _snippetFavFilterBtn;
    private readonly StackPanel _snippetListPanel;
    private readonly TextBlock _snippetListCountText;

    private readonly TextBox _snippetTitleBox;
    private readonly ComboBox _snippetLanguageCombo;
    private readonly TextBox _snippetCategoryBox;
    private readonly TextBox _snippetTagsBox;
    private readonly TextBox _snippetDescBox;
    private readonly Button _snippetFavToggleBtn;
    private readonly TextBox _snippetCodeEditor;
    private readonly Border _placeholderCard;
    private readonly StackPanel _placeholderCountBadgeHost;
    private readonly StackPanel _placeholderFieldsPanel;
    private readonly TextBox _snippetExpandedPreview;
    private readonly Button _btnRunInTerminal;
    private readonly Button _btnGenerateJsonSchema;

    // ==================== MODE 2: SMART CLIPBOARD ====================
    private readonly Button _captureToggleBtn;
    private readonly StackPanel _captureStatusBadgeHost;
    private readonly TextBox _clipboardSearchBox;
    private readonly ComboBox _clipboardKindFilterCombo;
    private readonly CheckBox _clipboardPinnedOnlyCheck;
    private readonly StackPanel _clipboardCountBadgeHost;
    private readonly StackPanel _clipboardListPanel;

    // ==================== MODE 3: TEXT PIPELINE ====================
    private readonly List<PipelineStep> _pipelineSteps = new();
    private PipelineRunResult? _lastPipelineResult;
    private int? _peekingStepIndex;
    private string _activeRecipeSampleInput = string.Empty;

    private readonly ComboBox _recipeCombo;
    private readonly StackPanel _pipelineStatusBadgeHost;
    private readonly Border _pipelineErrorBanner;
    private readonly TextBlock _pipelineErrorText;
    private readonly TextBlock _pipelineInputStatsText;
    private readonly TextBox _pipelineInputEditor;
    private readonly ComboBox _addStepKindCombo;
    private readonly Border _stepBuilderCard;
    private readonly StackPanel _stepCardsPanel;
    private readonly TextBlock _pipelineOutputHeaderLabel;
    private readonly Button _btnClearPeek;
    private readonly TextBlock _pipelineOutputStatsText;
    private readonly TextBox _pipelineOutputEditor;

    public SnippetVaultTabView(
        IExtensionContext context,
        SnippetVaultStore store,
        ISmartClipboardController clipboard,
        Action? onStatusRefresh = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _onStatusRefresh = onStatusRefresh;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode tab bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Mode content

        // Build all 3 mode panels
        Grid snippetsPanel = BuildSnippetsModePanel(
            out _snippetListPaneBorder,
            out _snippetSearchBox,
            out _snippetLangFilterCombo,
            out _snippetFavFilterBtn,
            out _snippetListPanel,
            out _snippetListCountText,
            out _snippetTitleBox,
            out _snippetLanguageCombo,
            out _snippetCategoryBox,
            out _snippetTagsBox,
            out _snippetDescBox,
            out _snippetFavToggleBtn,
            out _snippetCodeEditor,
            out _placeholderCard,
            out _placeholderCountBadgeHost,
            out _placeholderFieldsPanel,
            out _snippetExpandedPreview,
            out _btnRunInTerminal,
            out _btnGenerateJsonSchema);

        Grid clipboardPanel = BuildClipboardModePanel(
            out _captureToggleBtn,
            out _captureStatusBadgeHost,
            out _clipboardSearchBox,
            out _clipboardKindFilterCombo,
            out _clipboardPinnedOnlyCheck,
            out _clipboardCountBadgeHost,
            out _clipboardListPanel);

        Grid pipelinePanel = BuildPipelineModePanel(
            out _recipeCombo,
            out _pipelineStatusBadgeHost,
            out _pipelineErrorBanner,
            out _pipelineErrorText,
            out _pipelineInputStatsText,
            out _pipelineInputEditor,
            out _addStepKindCombo,
            out _stepBuilderCard,
            out _stepCardsPanel,
            out _pipelineOutputHeaderLabel,
            out _btnClearPeek,
            out _pipelineOutputStatsText,
            out _pipelineOutputEditor);

        // ==================== TOP MODE BAR ====================
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        RegisterModeTab(tabStrip, SnippetVaultMode.Snippets, "\uE8F1", "Snippet Vault", snippetsPanel);
        RegisterModeTab(tabStrip, SnippetVaultMode.Clipboard, "\uE77F", "Smart Clipboard", clipboardPanel);
        RegisterModeTab(tabStrip, SnippetVaultMode.Pipeline, "\uE8AB", "Text Pipeline", pipelinePanel);

        var tabStripScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(tabStripScroll, 0);
        topBarGrid.Children.Add(tabStripScroll);

        _headerBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_headerBadgeHost, 1);
        topBarGrid.Children.Add(_headerBadgeHost);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        var contentHost = new Grid();
        contentHost.Children.Add(snippetsPanel);
        contentHost.Children.Add(clipboardPanel);
        contentHost.Children.Add(pipelinePanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        _store.StateChanged += HandleStoreChanged;
        _clipboard.StateChanged += HandleClipboardChanged;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshSnippetList();
            RefreshExpandedSnippetPreview();
            RefreshClipboardView();
            ExecutePipeline();
        };

        // Explicit initial hydration (never rely on pre-Loaded TextChanged!)
        PopulateRecipeCombo();
        if (_store.Snippets.Count > 0)
        {
            SelectSnippet(_store.Snippets[0]);
        }
        else
        {
            StartNewSnippetDraft();
        }

        if (_store.Recipes.Count > 0)
        {
            LoadRecipe(_store.Recipes[0], loadSampleInput: true);
        }

        SwitchMode(SnippetVaultMode.Snippets);
        ApplyTheme();
        RefreshClipboardView();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.StateChanged -= HandleStoreChanged;
        _clipboard.StateChanged -= HandleClipboardChanged;
    }

    public void SwitchMode(SnippetVaultMode mode)
    {
        _activeMode = mode;
        foreach (KeyValuePair<SnippetVaultMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == mode;
            entry.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (mode == SnippetVaultMode.Clipboard)
        {
            RefreshClipboardView();
        }
        else if (mode == SnippetVaultMode.Pipeline)
        {
            ExecutePipeline();
        }

        RefreshHeaderBadges();
    }

    public void OpenSnippetById(string snippetId)
    {
        SnippetItem? item = _store.FindSnippetById(snippetId);
        if (item is not null)
        {
            SelectSnippet(item);
        }
        SwitchMode(SnippetVaultMode.Snippets);
    }

    public void StartNewSnippetDraft(string? initialCode = null, string? initialLanguage = null, string? initialTitle = null)
    {
        _snippetIsNewDraft = true;
        _selectedSnippetId = null;
        _snippetIsFavorite = false;
        _placeholderValues.Clear();
        _placeholderSignature = string.Empty;

        _suppressUpdates = true;
        try
        {
            _snippetTitleBox.Text = string.IsNullOrWhiteSpace(initialTitle) ? "New Developer Snippet" : initialTitle;
            SetComboByText(_snippetLanguageCombo, string.IsNullOrWhiteSpace(initialLanguage) ? "C#" : initialLanguage);
            _snippetCategoryBox.Text = "Custom";
            _snippetTagsBox.Text = "custom";
            _snippetDescBox.Text = "Reusable snippet with live {{placeholder:default}} fields.";
            _snippetCodeEditor.Text = initialCode ?? "// Replace placeholders below\nConsole.WriteLine(\"Hello, {{target:WinUI Toolbox}}!\");";
        }
        finally
        {
            _suppressUpdates = false;
        }

        UpdateFavoriteToggleAppearance();
        UpdateSnippetContextualActions();
        RebuildPlaceholderPanel(forceReset: true);
        RefreshExpandedSnippetPreview();
        RefreshSnippetList();
        SwitchMode(SnippetVaultMode.Snippets);
    }

    public void SendTextToPipeline(string text)
    {
        _peekingStepIndex = null;
        _suppressUpdates = true;
        try
        {
            _pipelineInputEditor.Text = text ?? string.Empty;
        }
        finally
        {
            _suppressUpdates = false;
        }

        SwitchMode(SnippetVaultMode.Pipeline);
        ExecutePipeline();
    }

    // ==================== EVENT HANDLERS ====================

    private void HandleStoreChanged()
    {
        if (_disposed) return;
        RunOnUi(() =>
        {
            RefreshSnippetList();
            PopulateRecipeCombo();
            RefreshHeaderBadges();
            _onStatusRefresh?.Invoke();
        });
    }

    private void HandleClipboardChanged()
    {
        if (_disposed) return;
        RunOnUi(() =>
        {
            RefreshClipboardView();
            RefreshHeaderBadges();
            _onStatusRefresh?.Invoke();
        });
    }

    private void RunOnUi(Action action)
    {
        if (_disposed) return;
        if (DispatcherQueue is { } dq && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(() =>
            {
                if (!_disposed) action();
            });
        }
        else
        {
            action();
        }
    }

    private void ApplyTheme()
    {
        Background = SnippetVaultTheme.PageBackground(this);
        _topBarBorder.Background = SnippetVaultTheme.CardBackground(this);
        _topBarBorder.BorderBrush = SnippetVaultTheme.DividerBrush(this);

        foreach (KeyValuePair<SnippetVaultMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            entry.Value.Indicator.Background = SnippetVaultTheme.AccentBrush(this);
        }

        _snippetListPaneBorder.Background = SnippetVaultTheme.CardBackground(this);
        _snippetListPaneBorder.BorderBrush = SnippetVaultTheme.CardBorder(this);
        _snippetListCountText.Foreground = SnippetVaultTheme.SecondaryText(this);

        _placeholderCard.Background = SnippetVaultTheme.CardBackground(this);
        _placeholderCard.BorderBrush = SnippetVaultTheme.CardBorder(this);

        _snippetExpandedPreview.Background = SnippetVaultTheme.CodeSurface(this);
        _pipelineOutputEditor.Background = SnippetVaultTheme.CodeSurface(this);

        // Ensure read-only preview foreground tracks theme cleanly
        _snippetExpandedPreview.Foreground = SnippetVaultTheme.PrimaryText(this);
        _pipelineOutputEditor.Foreground = SnippetVaultTheme.PrimaryText(this);

        _stepBuilderCard.Background = SnippetVaultTheme.CardBackground(this);
        _stepBuilderCard.BorderBrush = SnippetVaultTheme.CardBorder(this);

        _pipelineErrorBanner.Background = SnippetVaultTheme.ErrorBackground(this);
        _pipelineErrorBanner.BorderBrush = SnippetVaultTheme.ErrorForeground(this);
        _pipelineErrorText.Foreground = SnippetVaultTheme.ErrorForeground(this);
        _pipelineInputStatsText.Foreground = SnippetVaultTheme.SecondaryText(this);
        _pipelineOutputStatsText.Foreground = SnippetVaultTheme.SecondaryText(this);

        UpdateFavoriteToggleAppearance();
        UpdateFavoriteFilterButtonAppearance();
        RefreshHeaderBadges();
        RefreshSnippetList();
        RebuildPlaceholderPanel(forceReset: false, forceRebuildVisuals: true);
        RefreshClipboardView();
        RebuildStepCards();
        ExecutePipeline();
    }

    private void RegisterModeTab(
        StackPanel strip,
        SnippetVaultMode mode,
        string glyph,
        string label,
        Grid panel)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(SnippetVaultTheme.MakeIcon(glyph, 13.5));
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 7, 12, 7),
            CornerRadius = new CornerRadius(4, 4, 0, 0)
        };
        btn.Click += (_, _) => SwitchMode(mode);

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };

        var wrapper = new StackPanel { Spacing = 0 };
        wrapper.Children.Add(btn);
        wrapper.Children.Add(indicator);
        strip.Children.Add(wrapper);

        _modeTabs[mode] = (btn, indicator, panel);
    }

    private void RefreshHeaderBadges()
    {
        _headerBadgeHost.Children.Clear();
        _headerBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
            $"{_store.Snippets.Count} Snippets",
            this));

        bool capOn = _clipboard.IsCaptureEnabled;
        _headerBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
            capOn ? $"Clipboard: ON ({_clipboard.History.Count})" : $"Clipboard: Paused ({_clipboard.History.Count})",
            this,
            capOn ? SnippetVaultTheme.SuccessForeground(this) : SnippetVaultTheme.WarningForeground(this),
            capOn ? SnippetVaultTheme.SuccessBackground(this) : SnippetVaultTheme.WarningBackground(this)));
    }

    // ==================== MODE 1: SNIPPET VAULT UI ====================

    private Grid BuildSnippetsModePanel(
        out Border listPaneBorder,
        out TextBox searchBox,
        out ComboBox langFilterCombo,
        out Button favFilterBtn,
        out StackPanel listPanel,
        out TextBlock listCountText,
        out TextBox titleBox,
        out ComboBox languageCombo,
        out TextBox categoryBox,
        out TextBox tagsBox,
        out TextBox descBox,
        out Button favToggleBtn,
        out TextBox codeEditor,
        out Border placeholderCard,
        out StackPanel placeholderCountHost,
        out StackPanel placeholderFieldsPanel,
        out TextBox expandedPreview,
        out Button btnRunTerminal,
        out Button btnGenSchema)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            ColumnSpacing = 12
        };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(285) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // -------- LEFT PANE: Searchable Snippet Library --------
        var leftGrid = new Grid { RowSpacing = 8 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search + Filters
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // List
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

        var leftToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button btnNew = SnippetVaultTheme.MakeSmallActionButton("\uE710", "New", accent: true, "Create a new developer snippet");
        btnNew.Click += (_, _) => StartNewSnippetDraft();
        leftToolbar.Children.Add(btnNew);

        Button btnExport = SnippetVaultTheme.MakeSmallActionButton("\uEDE1", "Export", accent: false, "Export snippets & custom recipes to .json");
        btnExport.Click += async (_, _) => await ExportSnippetsJsonAsync();
        leftToolbar.Children.Add(btnExport);

        Button btnImport = SnippetVaultTheme.MakeSmallActionButton("\uE8B5", "Import", accent: false, "Import snippets from a .json file");
        btnImport.Click += async (_, _) => await ImportSnippetsJsonAsync();
        leftToolbar.Children.Add(btnImport);

        Grid.SetRow(leftToolbar, 0);
        leftGrid.Children.Add(leftToolbar);

        var filterStack = new StackPanel { Spacing = 6 };
        searchBox = new TextBox
        {
            PlaceholderText = "Filter by title, tag, category, code…",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        searchBox.TextChanged += (_, _) => RefreshSnippetList();
        filterStack.Children.Add(searchBox);

        var filterRow = new Grid { ColumnSpacing = 6 };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        langFilterCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12
        };
        langFilterCombo.Items.Add("All Languages");
        foreach (string lang in SnippetItem.SupportedLanguages)
        {
            langFilterCombo.Items.Add(lang);
        }
        langFilterCombo.SelectedIndex = 0;
        langFilterCombo.SelectionChanged += (_, _) => RefreshSnippetList();
        Grid.SetColumn(langFilterCombo, 0);
        filterRow.Children.Add(langFilterCombo);

        favFilterBtn = new Button
        {
            Content = new TextBlock { Text = "★", FontSize = 13 },
            Padding = new Thickness(9, 4, 9, 4),
            MinHeight = 32
        };
        ToolTipService.SetToolTip(favFilterBtn, "Toggle favorites-only filter");
        favFilterBtn.Click += (_, _) =>
        {
            _snippetFilterFavOnly = !_snippetFilterFavOnly;
            UpdateFavoriteFilterButtonAppearance();
            RefreshSnippetList();
        };
        Grid.SetColumn(favFilterBtn, 1);
        filterRow.Children.Add(favFilterBtn);

        filterStack.Children.Add(filterRow);
        Grid.SetRow(filterStack, 1);
        leftGrid.Children.Add(filterStack);

        listPanel = new StackPanel { Spacing = 6 };
        var listScroll = new ScrollViewer
        {
            Content = listPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(listScroll, 2);
        leftGrid.Children.Add(listScroll);

        listCountText = new TextBlock { FontSize = 11 };
        Grid.SetRow(listCountText, 3);
        leftGrid.Children.Add(listCountText);

        listPaneBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = leftGrid
        };
        Grid.SetColumn(listPaneBorder, 0);
        panel.Children.Add(listPaneBorder);

        // -------- RIGHT PANE: Editor + {{Placeholder}} Fill + Live Expanded Preview --------
        var rightStack = new StackPanel { Spacing = 10 };

        // Row 1: Title + Save + Favorite + Delete
        var titleRow = new Grid { ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        titleBox = new TextBox
        {
            PlaceholderText = "Snippet title…",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Grid.SetColumn(titleBox, 0);
        titleRow.Children.Add(titleBox);

        favToggleBtn = new Button
        {
            Content = new TextBlock { Text = "☆ Favorite", FontSize = 12 },
            Padding = new Thickness(10, 5, 10, 5)
        };
        ToolTipService.SetToolTip(favToggleBtn, "Mark or unmark snippet as favorite");
        favToggleBtn.Click += (_, _) => ToggleCurrentSnippetFavorite();
        Grid.SetColumn(favToggleBtn, 1);
        titleRow.Children.Add(favToggleBtn);

        Button btnSaveSnippet = SnippetVaultTheme.MakeIconTextButton("\uE74E", "Save", accent: true, "Save snippet changes to persistent store");
        btnSaveSnippet.Click += (_, _) => SaveCurrentSnippet();
        Grid.SetColumn(btnSaveSnippet, 2);
        titleRow.Children.Add(btnSaveSnippet);

        Button btnDeleteSnippet = SnippetVaultTheme.MakeIconTextButton("\uE74D", "Delete", accent: false, "Delete current snippet");
        btnDeleteSnippet.Click += (_, _) => DeleteCurrentSnippet();
        Grid.SetColumn(btnDeleteSnippet, 3);
        titleRow.Children.Add(btnDeleteSnippet);

        rightStack.Children.Add(titleRow);

        // Row 2: Language + Category + Tags + Description
        var metaGrid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(135) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        languageCombo = new ComboBox
        {
            Header = "Language",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12
        };
        foreach (string lang in SnippetItem.SupportedLanguages)
        {
            languageCombo.Items.Add(lang);
        }
        languageCombo.SelectedIndex = 0;
        languageCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressUpdates)
            {
                UpdateSnippetContextualActions();
            }
        };
        Grid.SetColumn(languageCombo, 0);
        Grid.SetRow(languageCombo, 0);
        metaGrid.Children.Add(languageCombo);

        categoryBox = new TextBox
        {
            Header = "Category",
            PlaceholderText = "e.g. Networking",
            FontSize = 12
        };
        Grid.SetColumn(categoryBox, 1);
        Grid.SetRow(categoryBox, 0);
        metaGrid.Children.Add(categoryBox);

        tagsBox = new TextBox
        {
            Header = "Tags (comma-separated)",
            PlaceholderText = "http, retry, async",
            FontSize = 12
        };
        Grid.SetColumn(tagsBox, 2);
        Grid.SetRow(tagsBox, 0);
        metaGrid.Children.Add(tagsBox);

        descBox = new TextBox
        {
            PlaceholderText = "Short description of what this snippet does…",
            FontSize = 12
        };
        Grid.SetColumn(descBox, 0);
        Grid.SetColumnSpan(descBox, 3);
        Grid.SetRow(descBox, 1);
        metaGrid.Children.Add(descBox);

        rightStack.Children.Add(metaGrid);

        // Row 3: Template Code Editor (AcceptsReturn = true BEFORE any .Text!)
        var templateHeader = new Grid();
        templateHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        templateHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        templateHeader.Children.Add(SnippetVaultTheme.MakeSectionLabel("Template Code (use {{name:default}})", this));

        placeholderCountHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(placeholderCountHost, 1);
        templateHeader.Children.Add(placeholderCountHost);
        rightStack.Children.Add(templateHeader);

        codeEditor = SnippetVaultTheme.MakeMonospaceEditor(
            "Enter snippet code using {{variable}} or {{variable:defaultValue}}…",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 150);
        codeEditor.MaxHeight = 230;
        codeEditor.TextChanged += (_, _) =>
        {
            if (_suppressUpdates) return;
            RebuildPlaceholderPanel(forceReset: false);
            RefreshExpandedSnippetPreview();
        };
        rightStack.Children.Add(codeEditor);

        // Row 4: Live {{Placeholder}} Fill Panel
        var placeholderInner = new StackPanel { Spacing = 8 };
        var phHeader = new Grid();
        phHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        phHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        phHeader.Children.Add(SnippetVaultTheme.MakeSectionLabel("Live {{Placeholder}} Fill", this));

        Button btnResetPh = SnippetVaultTheme.MakeSmallActionButton("\uE777", "Reset Defaults", accent: false, "Reset all placeholder values to their declared defaults");
        btnResetPh.Click += (_, _) =>
        {
            RebuildPlaceholderPanel(forceReset: true);
            RefreshExpandedSnippetPreview();
        };
        Grid.SetColumn(btnResetPh, 1);
        phHeader.Children.Add(btnResetPh);
        placeholderInner.Children.Add(phHeader);

        placeholderFieldsPanel = new StackPanel { Spacing = 6 };
        placeholderInner.Children.Add(placeholderFieldsPanel);

        placeholderCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = placeholderInner
        };
        rightStack.Children.Add(placeholderCard);

        // Row 5: Live Expanded Preview + Contextual Cross-Extension Actions
        var previewHeader = new Grid { ColumnSpacing = 8 };
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock previewLabel = SnippetVaultTheme.MakeSectionLabel("Expanded Preview", this);
        previewLabel.VerticalAlignment = VerticalAlignment.Center;
        previewHeader.Children.Add(previewLabel);

        var previewActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        Button btnCopyExpanded = SnippetVaultTheme.MakeSmallActionButton("\uE8C8", "Copy Expanded", accent: true, "Copy rendered snippet with filled placeholders");
        btnCopyExpanded.Click += (_, _) =>
        {
            string expanded = GetExpandedCurrentSnippet();
            _context.Workbench.CopyToClipboard(expanded);
            _context.Workbench.ShowNotification("Snippet Copied", $"Copied '{_snippetTitleBox.Text}' to clipboard.", NotificationLevel.Success);
        };
        previewActions.Children.Add(btnCopyExpanded);

        Button btnSendPipe = SnippetVaultTheme.MakeSmallActionButton("\uE8AB", "Send to Pipeline", accent: false, "Transform expanded snippet in Text Pipeline");
        btnSendPipe.Click += (_, _) => SendTextToPipeline(GetExpandedCurrentSnippet());
        previewActions.Children.Add(btnSendPipe);

        btnRunTerminal = SnippetVaultTheme.MakeSmallActionButton("\uE756", "Run in Terminal", accent: false, "Copy expanded command and open a Terminal session");
        btnRunTerminal.Click += async (_, _) => await RunSnippetInTerminalAsync();
        previewActions.Children.Add(btnRunTerminal);

        btnGenSchema = SnippetVaultTheme.MakeSmallActionButton("\uE943", "Generate JSON Schema", accent: false, "Infer JSON Schema from this JSON snippet");
        btnGenSchema.Click += async (_, _) => await SendJsonToSchemaBuilderAsync(_snippetTitleBox.Text, GetExpandedCurrentSnippet());
        previewActions.Children.Add(btnGenSchema);

        Grid.SetColumn(previewActions, 1);
        previewHeader.Children.Add(previewActions);
        rightStack.Children.Add(previewHeader);

        expandedPreview = SnippetVaultTheme.MakeMonospaceEditor(
            "Expanded output appears here live…",
            acceptsReturn: true,
            isReadOnly: true,
            minHeight: 145);
        expandedPreview.MaxHeight = 260;
        rightStack.Children.Add(expandedPreview);

        var rightScroll = new ScrollViewer
        {
            Content = rightStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(rightScroll, 1);
        panel.Children.Add(rightScroll);

        return panel;
    }

    private void SelectSnippet(SnippetItem snippet)
    {
        _snippetIsNewDraft = false;
        _selectedSnippetId = snippet.Id;
        _snippetIsFavorite = snippet.IsFavorite;
        _placeholderValues.Clear();
        _placeholderSignature = string.Empty;

        _suppressUpdates = true;
        try
        {
            _snippetTitleBox.Text = snippet.Title;
            SetComboByText(_snippetLanguageCombo, snippet.Language);
            _snippetCategoryBox.Text = snippet.Category;
            _snippetTagsBox.Text = string.Join(", ", snippet.Tags);
            _snippetDescBox.Text = snippet.Description;
            _snippetCodeEditor.Text = snippet.Code;
        }
        finally
        {
            _suppressUpdates = false;
        }

        UpdateFavoriteToggleAppearance();
        UpdateSnippetContextualActions();
        RebuildPlaceholderPanel(forceReset: true);
        RefreshExpandedSnippetPreview();
        RefreshSnippetList();
    }

    private void RefreshSnippetList()
    {
        _snippetListPanel.Children.Clear();

        string? langFilter = _snippetLangFilterCombo.SelectedItem as string;
        if (string.Equals(langFilter, "All Languages", StringComparison.OrdinalIgnoreCase))
        {
            langFilter = null;
        }

        IReadOnlyList<SnippetItem> items = _store.SearchSnippets(_snippetSearchBox.Text, langFilter, _snippetFilterFavOnly);
        _snippetListCountText.Text = $"{items.Count} of {_store.Snippets.Count} snippets";

        if (items.Count == 0)
        {
            _snippetListPanel.Children.Add(new TextBlock
            {
                Text = "No snippets match your search.",
                FontSize = 12,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                Margin = new Thickness(4, 10, 4, 10)
            });
            return;
        }

        foreach (SnippetItem snippet in items)
        {
            bool selected = !_snippetIsNewDraft &&
                            string.Equals(_selectedSnippetId, snippet.Id, StringComparison.OrdinalIgnoreCase);
            (Brush langFg, Brush langBg) = SnippetVaultTheme.LanguageBadgeColors(this, snippet.Language);

            var cardGrid = new Grid { RowSpacing = 3 };
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            topRow.Children.Add(SnippetVaultTheme.MakePillBadge(snippet.Language, this, langFg, langBg, langFg));
            topRow.Children.Add(new TextBlock
            {
                Text = snippet.Category,
                FontSize = 10.5,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (snippet.IsFavorite)
            {
                topRow.Children.Add(new TextBlock
                {
                    Text = "★",
                    FontSize = 11.5,
                    Foreground = SnippetVaultTheme.FavoriteGold(this),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            Grid.SetRow(topRow, 0);
            cardGrid.Children.Add(topRow);

            var titleTb = new TextBlock
            {
                Text = snippet.Title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SnippetVaultTheme.PrimaryText(this),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(titleTb, 1);
            cardGrid.Children.Add(titleTb);

            if (snippet.Tags.Count > 0)
            {
                var tagsTb = new TextBlock
                {
                    Text = string.Join(" · ", snippet.Tags.Take(4).Select(t => "#" + t)),
                    FontSize = 10.5,
                    Foreground = SnippetVaultTheme.SecondaryText(this),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetRow(tagsTb, 2);
                cardGrid.Children.Add(tagsTb);
            }

            var border = new Border
            {
                Background = selected
                    ? SnippetVaultTheme.SelectedRowBackground(this)
                    : SnippetVaultTheme.SubtleSurface(this),
                BorderBrush = selected
                    ? SnippetVaultTheme.AccentBrush(this)
                    : SnippetVaultTheme.CardBorder(this),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 7, 9, 7),
                Child = cardGrid
            };

            SnippetItem captured = snippet;
            border.Tapped += (_, _) => SelectSnippet(captured);
            _snippetListPanel.Children.Add(border);
        }
    }

    private void RebuildPlaceholderPanel(bool forceReset, bool forceRebuildVisuals = false)
    {
        IReadOnlyList<SnippetPlaceholder> placeholders = SnippetPlaceholderEngine.ExtractPlaceholders(_snippetCodeEditor.Text);

        _placeholderCountBadgeHost.Children.Clear();
        _placeholderCountBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
            placeholders.Count == 0
                ? "0 placeholders"
                : placeholders.Count == 1 ? "1 placeholder" : $"{placeholders.Count} placeholders",
            this,
            placeholders.Count > 0 ? SnippetVaultTheme.AccentText(this) : SnippetVaultTheme.SecondaryText(this)));

        string sig = string.Join("|", placeholders.Select(p => $"{p.Name}={p.DefaultValue}:{p.HasDefault}"));
        if (!forceReset && !forceRebuildVisuals && string.Equals(sig, _placeholderSignature, StringComparison.Ordinal) && _placeholderFieldsPanel.Children.Count > 0)
        {
            return;
        }

        _placeholderSignature = sig;
        if (forceReset)
        {
            _placeholderValues.Clear();
            foreach (SnippetPlaceholder ph in placeholders)
            {
                _placeholderValues[ph.Name] = ph.HasDefault ? ph.DefaultValue : string.Empty;
            }
        }
        else
        {
            foreach (SnippetPlaceholder ph in placeholders)
            {
                if (!_placeholderValues.ContainsKey(ph.Name))
                {
                    _placeholderValues[ph.Name] = ph.HasDefault ? ph.DefaultValue : string.Empty;
                }
            }
        }

        _placeholderFieldsPanel.Children.Clear();
        if (placeholders.Count == 0)
        {
            _placeholderFieldsPanel.Children.Add(new TextBlock
            {
                Text = "No {{placeholders}} detected. Add {{name}} or {{name:default}} anywhere in the code template to generate live fill inputs.",
                FontSize = 11.5,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        // Lay out placeholder fill fields in a clean 2-column grid for compact scanning.
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int rowCount = (placeholders.Count + 1) / 2;
        for (int r = 0; r < rowCount; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < placeholders.Count; i++)
        {
            SnippetPlaceholder ph = placeholders[i];
            int row = i / 2;
            int col = i % 2;

            var fieldBox = new StackPanel { Spacing = 3 };

            var labelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            labelRow.Children.Add(new TextBlock
            {
                Text = $"{{{{{ph.Name}}}}}",
                FontFamily = SnippetVaultTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SnippetVaultTheme.AccentText(this)
            });
            if (ph.OccurrenceCount > 1)
            {
                labelRow.Children.Add(new TextBlock
                {
                    Text = $"×{ph.OccurrenceCount}",
                    FontSize = 10.5,
                    Foreground = SnippetVaultTheme.SecondaryText(this),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            fieldBox.Children.Add(labelRow);

            string currentVal = _placeholderValues.TryGetValue(ph.Name, out string? existing)
                ? existing
                : (ph.HasDefault ? ph.DefaultValue : string.Empty);

            var input = new TextBox
            {
                PlaceholderText = ph.HasDefault ? $"default: {ph.DefaultValue}" : $"Enter {ph.Name}…",
                FontFamily = SnippetVaultTheme.MonospaceFont,
                FontSize = 12,
                Text = currentVal
            };

            string capturedName = ph.Name;
            input.TextChanged += (_, _) =>
            {
                _placeholderValues[capturedName] = input.Text;
                RefreshExpandedSnippetPreview();
            };

            fieldBox.Children.Add(input);
            Grid.SetRow(fieldBox, row);
            Grid.SetColumn(fieldBox, col);
            grid.Children.Add(fieldBox);
        }

        _placeholderFieldsPanel.Children.Add(grid);
    }

    private string GetExpandedCurrentSnippet() =>
        SnippetPlaceholderEngine.Expand(_snippetCodeEditor.Text, _placeholderValues, keepUnresolvedTokens: true);

    private void RefreshExpandedSnippetPreview()
    {
        _snippetExpandedPreview.Text = GetExpandedCurrentSnippet();
    }

    private void UpdateSnippetContextualActions()
    {
        string lang = (_snippetLanguageCombo.SelectedItem as string) ?? "C#";
        _btnRunInTerminal.Visibility = TerminalLanguages.Contains(lang) ? Visibility.Visible : Visibility.Collapsed;
        _btnGenerateJsonSchema.Visibility = string.Equals(lang, "JSON", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateFavoriteToggleAppearance()
    {
        _snippetFavToggleBtn.Content = new TextBlock
        {
            Text = _snippetIsFavorite ? "★ Favorited" : "☆ Favorite",
            FontSize = 12,
            Foreground = _snippetIsFavorite
                ? SnippetVaultTheme.FavoriteGold(this)
                : SnippetVaultTheme.PrimaryText(this)
        };
    }

    private void UpdateFavoriteFilterButtonAppearance()
    {
        _snippetFavFilterBtn.Background = _snippetFilterFavOnly
            ? SnippetVaultTheme.SelectedRowBackground(this)
            : SnippetVaultTheme.SubtleSurface(this);
        _snippetFavFilterBtn.BorderBrush = _snippetFilterFavOnly
            ? SnippetVaultTheme.FavoriteGold(this)
            : SnippetVaultTheme.CardBorder(this);
        _snippetFavFilterBtn.Content = new TextBlock
        {
            Text = "★",
            FontSize = 13,
            Foreground = _snippetFilterFavOnly
                ? SnippetVaultTheme.FavoriteGold(this)
                : SnippetVaultTheme.SecondaryText(this)
        };
    }

    private void ToggleCurrentSnippetFavorite()
    {
        _snippetIsFavorite = !_snippetIsFavorite;
        UpdateFavoriteToggleAppearance();

        if (!_snippetIsNewDraft && !string.IsNullOrEmpty(_selectedSnippetId))
        {
            _store.ToggleFavorite(_selectedSnippetId);
        }
    }

    private void SaveCurrentSnippet()
    {
        string title = _snippetTitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            _context.Workbench.ShowNotification("Title Required", "Please enter a title before saving the snippet.", NotificationLevel.Warning);
            return;
        }

        List<string> tags = (_snippetTagsBox.Text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var item = new SnippetItem
        {
            Id = _snippetIsNewDraft || string.IsNullOrEmpty(_selectedSnippetId)
                ? Guid.NewGuid().ToString("N")[..12]
                : _selectedSnippetId,
            Title = title,
            Language = (_snippetLanguageCombo.SelectedItem as string) ?? "C#",
            Category = string.IsNullOrWhiteSpace(_snippetCategoryBox.Text) ? "General" : _snippetCategoryBox.Text.Trim(),
            Tags = tags,
            Description = _snippetDescBox.Text?.Trim() ?? string.Empty,
            Code = _snippetCodeEditor.Text ?? string.Empty,
            IsFavorite = _snippetIsFavorite,
            UpdatedUtc = DateTimeOffset.UtcNow
        };

        SnippetItem saved = _store.AddOrUpdateSnippet(item);
        _selectedSnippetId = saved.Id;
        _snippetIsNewDraft = false;
        RefreshSnippetList();
        _context.Workbench.ShowNotification("Snippet Saved", $"Saved '{saved.Title}'.", NotificationLevel.Success);
    }

    private void DeleteCurrentSnippet()
    {
        if (_snippetIsNewDraft || string.IsNullOrEmpty(_selectedSnippetId))
        {
            if (_store.Snippets.Count > 0)
            {
                SelectSnippet(_store.Snippets[0]);
            }
            return;
        }

        string title = _snippetTitleBox.Text;
        if (_store.DeleteSnippet(_selectedSnippetId))
        {
            _context.Workbench.ShowNotification("Snippet Deleted", $"Removed '{title}'.", NotificationLevel.Info);
            if (_store.Snippets.Count > 0)
            {
                SelectSnippet(_store.Snippets[0]);
            }
            else
            {
                StartNewSnippetDraft();
            }
        }
    }

    private async Task ExportSnippetsJsonAsync()
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "snippet-vault-export"
            };
            picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            string json = _store.ExportToJson();
            await File.WriteAllTextAsync(file.Path, json);
            _context.Workbench.ShowNotification(
                "Vault Exported",
                $"Exported {_store.Snippets.Count} snippets to '{file.Name}'.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SnippetVault", "Failed to export snippets JSON.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task ImportSnippetsJsonAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null) return;

            string json = await File.ReadAllTextAsync(file.Path);
            SnippetImportResult res = _store.ImportFromJson(json, replaceExisting: false);
            if (!res.IsSuccess)
            {
                _context.Workbench.ShowNotification("Import Failed", res.ErrorMessage ?? "Invalid JSON file.", NotificationLevel.Error);
                return;
            }

            _context.Workbench.ShowNotification(
                "Vault Imported",
                $"Imported {res.SnippetsImported} snippet(s) and {res.RecipesImported} custom recipe(s) from '{file.Name}'.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SnippetVault", "Failed to import snippets JSON.", ex);
            _context.Workbench.ShowNotification("Import Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task RunSnippetInTerminalAsync()
    {
        string expanded = GetExpandedCurrentSnippet();
        _context.Workbench.CopyToClipboard(expanded);

        if (_context.Commands.HasCommand(CmdTerminalNewSession))
        {
            await _context.Commands.ExecuteCommandAsync(CmdTerminalNewSession, expanded);
            _context.Workbench.ShowNotification(
                "Terminal Opened",
                $"Opened a new Terminal session and copied '{_snippetTitleBox.Text}' to clipboard — paste to run.",
                NotificationLevel.Success);
        }
        else
        {
            _context.Workbench.ShowNotification(
                "Terminal Extension Unavailable",
                "Expanded command was copied to your clipboard.",
                NotificationLevel.Warning);
        }
    }

    private async Task SendJsonToSchemaBuilderAsync(string title, string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            _context.Workbench.ShowNotification("Empty JSON", "There is no JSON text to generate a schema from.", NotificationLevel.Warning);
            return;
        }

        if (_context.Commands.HasCommand(CmdJsonSchemaFromText))
        {
            var payload = new Dictionary<string, object>
            {
                ["Title"] = string.IsNullOrWhiteSpace(title) ? "Snippet Payload" : title.Trim(),
                ["Json"] = jsonText
            };
            await _context.Commands.ExecuteCommandAsync(CmdJsonSchemaFromText, payload);
        }
        else
        {
            _context.Workbench.CopyToClipboard(jsonText);
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Unavailable",
                "JSON payload was copied to your clipboard.",
                NotificationLevel.Warning);
        }
    }

    // ==================== MODE 2: SMART CLIPBOARD UI ====================

    private Grid BuildClipboardModePanel(
        out Button captureToggleBtn,
        out StackPanel captureStatusHost,
        out TextBox searchBox,
        out ComboBox kindFilterCombo,
        out CheckBox pinnedOnlyCheck,
        out StackPanel countBadgeHost,
        out StackPanel listPanel)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action toolbar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter toolbar
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // History cards

        // Row 0: Capture Controls
        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        captureToggleBtn = new Button
        {
            Padding = new Thickness(10, 5, 10, 5)
        };
        captureToggleBtn.Click += (_, _) =>
        {
            _clipboard.SetCaptureEnabled(!_clipboard.IsCaptureEnabled);
            RefreshClipboardView();
        };
        leftButtons.Children.Add(captureToggleBtn);

        Button btnCaptureNow = SnippetVaultTheme.MakeIconTextButton(
            "\uE77F",
            "Capture Current Clipboard",
            accent: true,
            "Read current Windows clipboard text and classify it immediately");
        btnCaptureNow.Click += async (_, _) =>
        {
            await _clipboard.CaptureNowAsync(showFeedback: true);
            RefreshClipboardView();
        };
        leftButtons.Children.Add(btnCaptureNow);

        Button btnLoadSamples = SnippetVaultTheme.MakeIconTextButton(
            "\uE8B7",
            "Load Samples",
            accent: false,
            "Add realistic JSON, JWT, URL, SQL, UUID, Hex & Base64 demo entries");
        btnLoadSamples.Click += (_, _) =>
        {
            _clipboard.LoadDemoEntries();
            RefreshClipboardView();
        };
        leftButtons.Children.Add(btnLoadSamples);

        Button btnClearUnpinned = SnippetVaultTheme.MakeIconTextButton(
            "\uE74D",
            "Clear Unpinned",
            accent: false,
            "Remove all unpinned entries while keeping pinned entries safe");
        btnClearUnpinned.Click += (_, _) =>
        {
            int removed = _clipboard.ClearUnpinned();
            RefreshClipboardView();
            _context.Workbench.ShowNotification(
                "Clipboard Cleaned",
                removed == 0 ? "No unpinned entries to remove." : $"Cleared {removed} unpinned clipboard entry(ies).",
                NotificationLevel.Info);
        };
        leftButtons.Children.Add(btnClearUnpinned);

        Grid.SetColumn(leftButtons, 0);
        topBar.Children.Add(leftButtons);

        captureStatusHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(captureStatusHost, 1);
        topBar.Children.Add(captureStatusHost);

        Grid.SetRow(topBar, 0);
        panel.Children.Add(topBar);

        // Row 1: Search & Filters
        var filterBar = new Grid { ColumnSpacing = 8 };
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        searchBox = new TextBox
        {
            PlaceholderText = "Search clipboard history by text or content type…",
            FontSize = 12.5
        };
        searchBox.TextChanged += (_, _) => RefreshClipboardView();
        Grid.SetColumn(searchBox, 0);
        filterBar.Children.Add(searchBox);

        kindFilterCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12
        };
        kindFilterCombo.Items.Add("All Types");
        foreach (ClipboardContentKind kind in Enum.GetValues<ClipboardContentKind>())
        {
            kindFilterCombo.Items.Add(ClipboardContentDetector.GetDisplayName(kind));
        }
        kindFilterCombo.SelectedIndex = 0;
        kindFilterCombo.SelectionChanged += (_, _) => RefreshClipboardView();
        Grid.SetColumn(kindFilterCombo, 1);
        filterBar.Children.Add(kindFilterCombo);

        pinnedOnlyCheck = new CheckBox
        {
            Content = "Pinned only",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        pinnedOnlyCheck.Checked += (_, _) => RefreshClipboardView();
        pinnedOnlyCheck.Unchecked += (_, _) => RefreshClipboardView();
        Grid.SetColumn(pinnedOnlyCheck, 2);
        filterBar.Children.Add(pinnedOnlyCheck);

        countBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(countBadgeHost, 3);
        filterBar.Children.Add(countBadgeHost);

        Grid.SetRow(filterBar, 1);
        panel.Children.Add(filterBar);

        // Row 2: Entries List
        listPanel = new StackPanel { Spacing = 8 };
        var scroller = new ScrollViewer
        {
            Content = listPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 2);
        panel.Children.Add(scroller);

        return panel;
    }

    private void RefreshClipboardView()
    {
        bool capOn = _clipboard.IsCaptureEnabled;
        var toggleContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        toggleContent.Children.Add(SnippetVaultTheme.MakeIcon(
            capOn ? "\uE769" : "\uE768",
            12.5,
            capOn ? SnippetVaultTheme.SuccessForeground(this) : SnippetVaultTheme.WarningForeground(this)));
        toggleContent.Children.Add(new TextBlock
        {
            Text = capOn ? "Capture: ON" : "Capture: Paused",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = capOn ? SnippetVaultTheme.SuccessForeground(this) : SnippetVaultTheme.WarningForeground(this)
        });
        _captureToggleBtn.Content = toggleContent;
        _captureToggleBtn.Background = capOn
            ? SnippetVaultTheme.SuccessBackground(this)
            : SnippetVaultTheme.WarningBackground(this);
        _captureToggleBtn.BorderBrush = capOn
            ? SnippetVaultTheme.SuccessForeground(this)
            : SnippetVaultTheme.WarningForeground(this);

        _captureStatusBadgeHost.Children.Clear();
        _captureStatusBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
            $"Ring Buffer: {_clipboard.History.Count}/{_clipboard.History.MaxCapacity}",
            this));

        ClipboardContentKind? kindFilter = null;
        if (_clipboardKindFilterCombo.SelectedIndex > 0)
        {
            ClipboardContentKind[] kinds = Enum.GetValues<ClipboardContentKind>();
            int idx = _clipboardKindFilterCombo.SelectedIndex - 1;
            if (idx >= 0 && idx < kinds.Length)
            {
                kindFilter = kinds[idx];
            }
        }

        IReadOnlyList<ClipboardEntry> entries = _clipboard.History.Query(
            _clipboardSearchBox.Text,
            kindFilter,
            _clipboardPinnedOnlyCheck.IsChecked == true);

        _countBadgeHost_Update(entries.Count, _clipboard.History.Count);

        _clipboardListPanel.Children.Clear();
        if (entries.Count == 0)
        {
            _clipboardListPanel.Children.Add(new Border
            {
                Background = SnippetVaultTheme.CardBackground(this),
                BorderBrush = SnippetVaultTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16),
                Child = new TextBlock
                {
                    Text = "No clipboard entries match the current filter. Click \"Capture Current Clipboard\" or \"Load Samples\" to populate entries.",
                    FontSize = 12.5,
                    Foreground = SnippetVaultTheme.SecondaryText(this),
                    TextWrapping = TextWrapping.Wrap
                }
            });
            return;
        }

        foreach (ClipboardEntry entry in entries)
        {
            _clipboardListPanel.Children.Add(BuildClipboardEntryCard(entry));
        }
    }

    private void _countBadgeHost_Update(int shown, int total)
    {
        _clipboardCountBadgeHost.Children.Clear();
        _clipboardCountBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
            $"{shown} / {total} entries",
            this));
    }

    private Border BuildClipboardEntryCard(ClipboardEntry entry)
    {
        (Brush kindFg, Brush kindBg) = SnippetVaultTheme.ClipboardKindColors(this, entry.DetectedKind);
        string badgeLabel = ClipboardContentDetector.GetBadgeLabel(entry.DetectedKind);

        var cardStack = new StackPanel { Spacing = 7 };

        // Header Row: Badge (+ Hex swatch) + Stats + Pin/Delete
        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var metaStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };
        metaStack.Children.Add(SnippetVaultTheme.MakePillBadge(badgeLabel, this, kindFg, kindBg, kindFg));

        if (entry.DetectedKind == ClipboardContentKind.HexColor &&
            SnippetVaultTheme.TryParseHexColor(entry.Text, out Color swatchColor))
        {
            metaStack.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(swatchColor),
                BorderBrush = SnippetVaultTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        if (entry.IsPinned)
        {
            metaStack.Children.Add(SnippetVaultTheme.MakePillBadge(
                "PINNED",
                this,
                SnippetVaultTheme.FavoriteGold(this),
                SnippetVaultTheme.WarningBackground(this),
                SnippetVaultTheme.FavoriteGold(this)));
        }

        metaStack.Children.Add(new TextBlock
        {
            Text = $"{entry.CharCount:N0} chars · {entry.LineCount} {(entry.LineCount == 1 ? "line" : "lines")} · {entry.CapturedUtc.ToLocalTime():HH:mm:ss}",
            FontSize = 11,
            Foreground = SnippetVaultTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(metaStack, 0);
        headerGrid.Children.Add(metaStack);

        var rightTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button pinBtn = SnippetVaultTheme.MakeCompactIconButton(
            entry.IsPinned ? "\uE77A" : "\uE718",
            entry.IsPinned ? "Unpin entry" : "Pin entry so Clear Unpinned preserves it");
        if (entry.IsPinned)
        {
            pinBtn.BorderBrush = SnippetVaultTheme.FavoriteGold(this);
        }
        ClipboardEntry captured = entry;
        pinBtn.Click += (_, _) =>
        {
            _clipboard.TogglePin(captured.Id);
            RefreshClipboardView();
        };
        rightTools.Children.Add(pinBtn);

        Button delBtn = SnippetVaultTheme.MakeCompactIconButton("\uE711", "Remove entry");
        delBtn.Click += (_, _) =>
        {
            _clipboard.RemoveEntry(captured.Id);
            RefreshClipboardView();
        };
        rightTools.Children.Add(delBtn);

        Grid.SetColumn(rightTools, 1);
        headerGrid.Children.Add(rightTools);
        cardStack.Children.Add(headerGrid);

        // Preview Box
        string previewText = BuildClipPreview(entry.Text);
        var previewBorder = new Border
        {
            Background = SnippetVaultTheme.CodeSurface(this),
            BorderBrush = SnippetVaultTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 6, 9, 6),
            Child = new TextBlock
            {
                Text = previewText,
                FontFamily = SnippetVaultTheme.MonospaceFont,
                FontSize = 12,
                Foreground = SnippetVaultTheme.PrimaryText(this),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextSelectionEnabled = true
            }
        };
        if (entry.Text.Length > 240)
        {
            ToolTipService.SetToolTip(previewBorder, entry.Text.Length > 1500 ? entry.Text[..1500] + "…" : entry.Text);
        }
        cardStack.Children.Add(previewBorder);

        // Contextual Smart Action Buttons Row
        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        Button btnCopy = SnippetVaultTheme.MakeSmallActionButton("\uE8C8", "Copy", accent: true, "Copy this entry to Windows clipboard");
        btnCopy.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(captured.Text);
            _context.Workbench.ShowNotification("Copied", $"Copied {badgeLabel} entry ({captured.CharCount} chars).", NotificationLevel.Success);
        };
        actionsRow.Children.Add(btnCopy);

        Button btnPipe = SnippetVaultTheme.MakeSmallActionButton("\uE8AB", "Send to Pipeline", accent: false, "Load this entry into the Text Transform Pipeline");
        btnPipe.Click += (_, _) => SendTextToPipeline(captured.Text);
        actionsRow.Children.Add(btnPipe);

        Button btnSaveAsSnippet = SnippetVaultTheme.MakeSmallActionButton("\uE74E", "Save as Snippet", accent: false, "Create a reusable snippet from this clipboard entry");
        btnSaveAsSnippet.Click += (_, _) =>
        {
            string suggestedLang = captured.DetectedKind switch
            {
                ClipboardContentKind.Json => "JSON",
                ClipboardContentKind.Sql => "SQL",
                ClipboardContentKind.Url => "HTTP",
                _ => "C#"
            };
            StartNewSnippetDraft(captured.Text, suggestedLang, $"Clipboard {badgeLabel} Snippet");
        };
        actionsRow.Children.Add(btnSaveAsSnippet);

        // Smart content-specific actions!
        if (entry.DetectedKind == ClipboardContentKind.Json)
        {
            Button btnSchema = SnippetVaultTheme.MakeSmallActionButton("\uE943", "Generate Schema", accent: false, "Infer JSON Schema in JSON Schema Builder");
            btnSchema.Click += async (_, _) => await SendJsonToSchemaBuilderAsync("Clipboard JSON", captured.Text);
            actionsRow.Children.Add(btnSchema);
        }
        else if (entry.DetectedKind == ClipboardContentKind.Jwt)
        {
            Button btnJwt = SnippetVaultTheme.MakeSmallActionButton("\uE8D7", "Inspect JWT", accent: false, "Copy JWT and open DevTools JWT Inspector");
            btnJwt.Click += async (_, _) => await OpenJwtInspectorAsync(captured.Text);
            actionsRow.Children.Add(btnJwt);
        }
        else if (entry.DetectedKind == ClipboardContentKind.Url)
        {
            Button btnApi = SnippetVaultTheme.MakeSmallActionButton("\uE774", "Open in API Studio", accent: false, "Open this URL directly in API Studio");
            btnApi.Click += async (_, _) => await OpenUrlInApiStudioAsync(captured.Text.Trim());
            actionsRow.Children.Add(btnApi);
        }

        cardStack.Children.Add(actionsRow);

        return new Border
        {
            Background = SnippetVaultTheme.CardBackground(this),
            BorderBrush = entry.IsPinned ? SnippetVaultTheme.FavoriteGold(this) : SnippetVaultTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 9, 11, 9),
            Child = cardStack
        };
    }

    private async Task OpenJwtInspectorAsync(string jwt)
    {
        _context.Workbench.CopyToClipboard(jwt);
        if (_context.Commands.HasCommand(CmdDevToolsJwt))
        {
            await _context.Commands.ExecuteCommandAsync(CmdDevToolsJwt, jwt);
            _context.Workbench.ShowNotification(
                "JWT Inspector Opened",
                "Opened DevTools JWT Inspector and copied token to clipboard — paste to decode.",
                NotificationLevel.Success);
        }
        else
        {
            _context.Workbench.ShowNotification(
                "DevTools Unavailable",
                "JWT token was copied to clipboard.",
                NotificationLevel.Warning);
        }
    }

    private async Task OpenUrlInApiStudioAsync(string url)
    {
        if (_context.Commands.HasCommand(CmdApiImportCurl))
        {
            string curl = $"curl \"{url.Replace("\"", "\\\"")}\"";
            await _context.Commands.ExecuteCommandAsync(CmdApiImportCurl, curl);
        }
        else if (_context.Commands.HasCommand(CmdApiNewRequest))
        {
            _context.Workbench.CopyToClipboard(url);
            await _context.Commands.ExecuteCommandAsync(CmdApiNewRequest, url);
        }
        else
        {
            _context.Workbench.CopyToClipboard(url);
            _context.Workbench.ShowNotification("API Studio Unavailable", "URL copied to clipboard.", NotificationLevel.Warning);
        }
    }

    private static string BuildClipPreview(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        string joined = lines.Length > 5
            ? string.Join("\n", lines.Take(5)) + $"\n… (+{lines.Length - 5} more lines)"
            : normalized;
        return joined.Length > 420 ? joined[..420] + "…" : joined;
    }

    // ==================== MODE 3: TEXT TRANSFORM PIPELINE (CYBERCHEF-LITE) ====================

    private Grid BuildPipelineModePanel(
        out ComboBox recipeCombo,
        out StackPanel statusBadgeHost,
        out Border errorBanner,
        out TextBlock errorText,
        out TextBlock inputStatsText,
        out TextBox inputEditor,
        out ComboBox addStepKindCombo,
        out Border stepBuilderCard,
        out StackPanel stepCardsPanel,
        out TextBlock outputHeaderLabel,
        out Button btnClearPeek,
        out TextBlock outputStatsText,
        out TextBox outputEditor)
    {
        var panel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8
        };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Recipe bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3-column studio

        // Row 0: Recipe Selector & Controls
        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var recipeControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        recipeControls.Children.Add(new TextBlock
        {
            Text = "Recipe:",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        recipeCombo = new ComboBox
        {
            MinWidth = 240,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        recipeCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressUpdates) return;
            if (_recipeCombo.SelectedIndex >= 0 && _recipeCombo.SelectedIndex < _store.Recipes.Count)
            {
                LoadRecipe(_store.Recipes[_recipeCombo.SelectedIndex], loadSampleInput: true);
            }
        };
        recipeControls.Children.Add(recipeCombo);

        Button btnLoadSample = SnippetVaultTheme.MakeSmallActionButton("\uE8F1", "Load Sample", accent: false, "Load the active recipe's sample input");
        btnLoadSample.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_activeRecipeSampleInput))
            {
                _pipelineInputEditor.Text = _activeRecipeSampleInput;
                ExecutePipeline();
            }
        };
        recipeControls.Children.Add(btnLoadSample);

        Button btnSaveRecipe = SnippetVaultTheme.MakeSmallActionButton("\uE74E", "Save Recipe", accent: false, "Persist current step chain as a reusable recipe");
        btnSaveRecipe.Click += async (_, _) => await SaveCurrentPipelineRecipeAsync();
        recipeControls.Children.Add(btnSaveRecipe);

        Button btnClearSteps = SnippetVaultTheme.MakeSmallActionButton("\uE74D", "Clear Steps", accent: false, "Remove all steps from the current pipeline");
        btnClearSteps.Click += (_, _) =>
        {
            _pipelineSteps.Clear();
            _peekingStepIndex = null;
            ExecutePipeline();
            RebuildStepCards();
        };
        recipeControls.Children.Add(btnClearSteps);

        Grid.SetColumn(recipeControls, 0);
        topBar.Children.Add(recipeControls);

        statusBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(statusBadgeHost, 1);
        topBar.Children.Add(statusBadgeHost);

        Grid.SetRow(topBar, 0);
        panel.Children.Add(topBar);

        // Row 1: Error Banner
        errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = errorText
        };
        Grid.SetRow(errorBanner, 1);
        panel.Children.Add(errorBanner);

        // Row 2: 3-Column CyberChef-lite Workspace
        var columns = new Grid { ColumnSpacing = 10 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // -------- COLUMN 0: INPUT --------
        var inputCol = new Grid { RowSpacing = 6 };
        inputCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inputCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inputCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var inputHdr = new Grid();
        inputHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputHdr.Children.Add(SnippetVaultTheme.MakeSectionLabel("Input", this));

        inputStatsText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(inputStatsText, 1);
        inputHdr.Children.Add(inputStatsText);
        Grid.SetRow(inputHdr, 0);
        inputCol.Children.Add(inputHdr);

        inputEditor = SnippetVaultTheme.MakeMonospaceEditor(
            "Paste or type input text here to transform through the pipeline…",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 200);
        inputEditor.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates)
            {
                ExecutePipeline();
            }
        };
        Grid.SetRow(inputEditor, 1);
        inputCol.Children.Add(inputEditor);

        var inputFooter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button btnPasteInput = SnippetVaultTheme.MakeSmallActionButton("\uE77F", "Paste", accent: false, "Paste current clipboard into Input");
        btnPasteInput.Click += async (_, _) => await PasteClipboardIntoPipelineInputAsync();
        inputFooter.Children.Add(btnPasteInput);

        Button btnClearInput = SnippetVaultTheme.MakeSmallActionButton("\uE711", "Clear", accent: false, "Clear Input text");
        btnClearInput.Click += (_, _) =>
        {
            _pipelineInputEditor.Text = string.Empty;
            ExecutePipeline();
        };
        inputFooter.Children.Add(btnClearInput);

        Grid.SetRow(inputFooter, 2);
        inputCol.Children.Add(inputFooter);
        Grid.SetColumn(inputCol, 0);
        columns.Children.Add(inputCol);

        // -------- COLUMN 1: VISUAL PIPELINE STEP BUILDER --------
        var middleCol = new Grid { RowSpacing = 8 };
        middleCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
        middleCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Add Step dropdown + button
        middleCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Step Cards

        middleCol.Children.Add(SnippetVaultTheme.MakeSectionLabel("Pipeline Step Builder", this));

        var addRow = new Grid { ColumnSpacing = 6 };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        addStepKindCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12
        };
        foreach (PipelineStepMetadata meta in TextPipelineEngine.AllStepMetadata)
        {
            addStepKindCombo.Items.Add(meta.DisplayName);
        }
        addStepKindCombo.SelectedIndex = 0;
        Grid.SetColumn(addStepKindCombo, 0);
        addRow.Children.Add(addStepKindCombo);

        Button btnAddStep = SnippetVaultTheme.MakeSmallActionButton("\uE710", "Add Step", accent: true, "Append selected transformation step to the pipeline");
        btnAddStep.Click += (_, _) =>
        {
            int idx = _addStepKindCombo.SelectedIndex;
            if (idx >= 0 && idx < TextPipelineEngine.AllStepMetadata.Count)
            {
                PipelineStepMetadata meta = TextPipelineEngine.AllStepMetadata[idx];
                _pipelineSteps.Add(TextPipelineEngine.CreateDefaultStep(meta.Kind));
                _peekingStepIndex = null;
                ExecutePipeline();
                RebuildStepCards();
            }
        };
        Grid.SetColumn(btnAddStep, 1);
        addRow.Children.Add(btnAddStep);

        Grid.SetRow(addRow, 1);
        middleCol.Children.Add(addRow);

        stepCardsPanel = new StackPanel { Spacing = 7 };
        var stepsScroll = new ScrollViewer
        {
            Content = stepCardsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(stepsScroll, 2);
        middleCol.Children.Add(stepsScroll);

        stepBuilderCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = middleCol
        };
        Grid.SetColumn(stepBuilderCard, 1);
        columns.Children.Add(stepBuilderCard);

        // -------- COLUMN 2: LIVE OUTPUT --------
        var outputCol = new Grid { RowSpacing = 6 };
        outputCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outputCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        outputCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var outputHdr = new Grid { ColumnSpacing = 6 };
        outputHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outputHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outputHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        outputHeaderLabel = SnippetVaultTheme.MakeSectionLabel("Live Output", this);
        outputHeaderLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(outputHeaderLabel, 0);
        outputHdr.Children.Add(outputHeaderLabel);

        btnClearPeek = SnippetVaultTheme.MakeSmallActionButton("\uE72B", "Final Output", accent: false, "Return from intermediate step peek to final output");
        btnClearPeek.Visibility = Visibility.Collapsed;
        btnClearPeek.Click += (_, _) =>
        {
            _peekingStepIndex = null;
            UpdatePipelineOutputDisplay();
            RebuildStepCards();
        };
        Grid.SetColumn(btnClearPeek, 1);
        outputHdr.Children.Add(btnClearPeek);

        outputStatsText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(outputStatsText, 2);
        outputHdr.Children.Add(outputStatsText);
        Grid.SetRow(outputHdr, 0);
        outputCol.Children.Add(outputHdr);

        outputEditor = SnippetVaultTheme.MakeMonospaceEditor(
            "Transformed output appears live here…",
            acceptsReturn: true,
            isReadOnly: true,
            minHeight: 200);
        Grid.SetRow(outputEditor, 1);
        outputCol.Children.Add(outputEditor);

        var outputFooter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button btnCopyOut = SnippetVaultTheme.MakeSmallActionButton("\uE8C8", "Copy", accent: true, "Copy live output to clipboard");
        btnCopyOut.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_pipelineOutputEditor.Text);
            _context.Workbench.ShowNotification("Output Copied", $"Copied {_pipelineOutputEditor.Text.Length:N0} chars to clipboard.", NotificationLevel.Success);
        };
        outputFooter.Children.Add(btnCopyOut);

        Button btnChain = SnippetVaultTheme.MakeSmallActionButton("\uE8AB", "Use as Input", accent: false, "Feed the output back into Input for chained transformations");
        btnChain.Click += (_, _) =>
        {
            string currentOut = _lastPipelineResult?.FinalOutput ?? _pipelineOutputEditor.Text;
            _peekingStepIndex = null;
            _pipelineInputEditor.Text = currentOut;
            ExecutePipeline();
            _context.Workbench.ShowNotification("Pipeline Chained", "Moved output into Input for further chaining.", NotificationLevel.Info);
        };
        outputFooter.Children.Add(btnChain);

        Button btnSaveOut = SnippetVaultTheme.MakeSmallActionButton("\uE74E", "Save…", accent: false, "Save output to a .txt or .json file");
        btnSaveOut.Click += async (_, _) => await SavePipelineOutputAsync();
        outputFooter.Children.Add(btnSaveOut);

        Grid.SetRow(outputFooter, 2);
        outputCol.Children.Add(outputFooter);
        Grid.SetColumn(outputCol, 2);
        columns.Children.Add(outputCol);

        Grid.SetRow(columns, 2);
        panel.Children.Add(columns);

        return panel;
    }

    private void PopulateRecipeCombo()
    {
        int prevIndex = _recipeCombo.SelectedIndex;
        _suppressUpdates = true;
        try
        {
            _recipeCombo.Items.Clear();
            foreach (PipelineRecipe r in _store.Recipes)
            {
                string label = r.IsBuiltIn ? r.Name : $"★ {r.Name}";
                _recipeCombo.Items.Add(label);
            }

            if (_recipeCombo.Items.Count > 0)
            {
                _recipeCombo.SelectedIndex = prevIndex >= 0 && prevIndex < _recipeCombo.Items.Count ? prevIndex : 0;
            }
        }
        finally
        {
            _suppressUpdates = false;
        }
    }

    private void LoadRecipe(PipelineRecipe recipe, bool loadSampleInput)
    {
        _pipelineSteps.Clear();
        foreach (PipelineStep step in recipe.Steps)
        {
            _pipelineSteps.Add(step.Clone());
        }

        _peekingStepIndex = null;
        _activeRecipeSampleInput = recipe.SampleInput ?? string.Empty;

        if (loadSampleInput && !string.IsNullOrEmpty(recipe.SampleInput))
        {
            _suppressUpdates = true;
            try
            {
                _pipelineInputEditor.Text = recipe.SampleInput;
            }
            finally
            {
                _suppressUpdates = false;
            }
        }

        ExecutePipeline();
        RebuildStepCards();
    }

    private void ExecutePipeline()
    {
        string input = _pipelineInputEditor.Text ?? string.Empty;
        int inLines = ClipboardContentDetector.CountLines(input);
        _pipelineInputStatsText.Text = $"{inLines} {(inLines == 1 ? "line" : "lines")} · {input.Length:N0} chars";

        _lastPipelineResult = TextPipelineEngine.Run(input, _pipelineSteps);

        if (_peekingStepIndex.HasValue && _peekingStepIndex.Value >= _lastPipelineResult.StepOutputs.Count)
        {
            _peekingStepIndex = null;
        }

        if (_lastPipelineResult.IsSuccess)
        {
            _pipelineErrorBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            _pipelineErrorText.Text = _lastPipelineResult.ErrorMessage ?? "Pipeline execution error.";
            _pipelineErrorBanner.Visibility = Visibility.Visible;
        }

        // Update status pill
        int enabledCount = _pipelineSteps.Count(s => s.IsEnabled);
        _pipelineStatusBadgeHost.Children.Clear();
        if (_lastPipelineResult.IsSuccess)
        {
            _pipelineStatusBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
                $"{enabledCount}/{_pipelineSteps.Count} active · {input.Length} → {_lastPipelineResult.FinalOutput.Length} chars · {_lastPipelineResult.TotalElapsedMs:0.##} ms",
                this,
                SnippetVaultTheme.SuccessForeground(this),
                SnippetVaultTheme.SuccessBackground(this),
                SnippetVaultTheme.SuccessForeground(this)));
        }
        else
        {
            _pipelineStatusBadgeHost.Children.Add(SnippetVaultTheme.MakePillBadge(
                "Step Error",
                this,
                SnippetVaultTheme.ErrorForeground(this),
                SnippetVaultTheme.ErrorBackground(this),
                SnippetVaultTheme.ErrorForeground(this)));
        }

        UpdatePipelineOutputDisplay();
        UpdateStepCardsLiveStats();
    }

    private void UpdatePipelineOutputDisplay()
    {
        if (_lastPipelineResult is null)
        {
            _pipelineOutputEditor.Text = string.Empty;
            _pipelineOutputStatsText.Text = "0 lines · 0 chars";
            return;
        }

        string display;
        if (_peekingStepIndex.HasValue &&
            _peekingStepIndex.Value >= 0 &&
            _peekingStepIndex.Value < _lastPipelineResult.StepOutputs.Count)
        {
            PipelineStepOutput peek = _lastPipelineResult.StepOutputs[_peekingStepIndex.Value];
            display = peek.Output;
            _pipelineOutputHeaderLabel.Text = $"PEEK: STEP #{peek.StepIndex + 1} ({peek.DisplayName.ToUpperInvariant()})";
            _btnClearPeek.Visibility = Visibility.Visible;
        }
        else
        {
            display = _lastPipelineResult.FinalOutput;
            _pipelineOutputHeaderLabel.Text = "LIVE OUTPUT";
            _btnClearPeek.Visibility = Visibility.Collapsed;
        }

        _pipelineOutputEditor.Text = display;
        int outLines = ClipboardContentDetector.CountLines(display);
        _pipelineOutputStatsText.Text = $"{outLines} {(outLines == 1 ? "line" : "lines")} · {display.Length:N0} chars";
    }

    private readonly Dictionary<string, TextBlock> _stepStatsLabels = new(StringComparer.OrdinalIgnoreCase);

    private void RebuildStepCards()
    {
        _stepCardsPanel.Children.Clear();
        _stepStatsLabels.Clear();

        if (_pipelineSteps.Count == 0)
        {
            _stepCardsPanel.Children.Add(new TextBlock
            {
                Text = "No steps yet. Choose an operation above and click \"+ Add Step\" or pick a built-in Recipe.",
                FontSize = 12,
                Foreground = SnippetVaultTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 12, 4, 12)
            });
            return;
        }

        for (int i = 0; i < _pipelineSteps.Count; i++)
        {
            _stepCardsPanel.Children.Add(BuildSingleStepCard(_pipelineSteps[i], i));
        }

        UpdateStepCardsLiveStats();
    }

    private Border BuildSingleStepCard(PipelineStep step, int index)
    {
        PipelineStepMetadata meta = TextPipelineEngine.GetMetadata(step.Kind);
        bool isPeeking = _peekingStepIndex == index;

        var cardStack = new StackPanel { Spacing = 6 };

        // Row 0: Enable checkbox + #index + Display Name + Up/Down/Remove
        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var enableCheck = new CheckBox
        {
            IsChecked = step.IsEnabled,
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        enableCheck.Checked += (_, _) =>
        {
            step.IsEnabled = true;
            ExecutePipeline();
        };
        enableCheck.Unchecked += (_, _) =>
        {
            step.IsEnabled = false;
            ExecutePipeline();
        };
        Grid.SetColumn(enableCheck, 0);
        header.Children.Add(enableCheck);

        var nameStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(SnippetVaultTheme.MakePillBadge($"#{index + 1}", this, SnippetVaultTheme.AccentText(this)));
        nameStack.Children.Add(new TextBlock
        {
            Text = meta.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SnippetVaultTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        ToolTipService.SetToolTip(nameStack, meta.Description);
        Grid.SetColumn(nameStack, 1);
        header.Children.Add(nameStack);

        Button btnUp = SnippetVaultTheme.MakeCompactIconButton("\uE70E", "Move step up", 11);
        btnUp.IsEnabled = index > 0;
        btnUp.Click += (_, _) => MoveStep(index, index - 1);
        Grid.SetColumn(btnUp, 2);
        header.Children.Add(btnUp);

        Button btnDown = SnippetVaultTheme.MakeCompactIconButton("\uE70D", "Move step down", 11);
        btnDown.IsEnabled = index < _pipelineSteps.Count - 1;
        btnDown.Click += (_, _) => MoveStep(index, index + 1);
        Grid.SetColumn(btnDown, 3);
        header.Children.Add(btnDown);

        Button btnRemove = SnippetVaultTheme.MakeCompactIconButton("\uE711", "Remove step", 11);
        btnRemove.Click += (_, _) =>
        {
            _pipelineSteps.RemoveAt(index);
            if (_peekingStepIndex == index) _peekingStepIndex = null;
            else if (_peekingStepIndex > index) _peekingStepIndex--;
            ExecutePipeline();
            RebuildStepCards();
        };
        Grid.SetColumn(btnRemove, 4);
        header.Children.Add(btnRemove);

        cardStack.Children.Add(header);

        // Row 1: Dynamic Parameter Controls (if this step takes Param1 or Param2)
        if (!string.IsNullOrEmpty(meta.Param1Label) || !string.IsNullOrEmpty(meta.Param2Label))
        {
            var paramGrid = new Grid { ColumnSpacing = 8 };
            bool hasTwo = !string.IsNullOrEmpty(meta.Param1Label) && !string.IsNullOrEmpty(meta.Param2Label);
            paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (hasTwo)
            {
                paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            if (!string.IsNullOrEmpty(meta.Param1Label))
            {
                FrameworkElement p1Control = BuildParamControl(
                    meta.Param1Label,
                    meta.Param1Choices,
                    step.Param1,
                    val =>
                    {
                        step.Param1 = val;
                        ExecutePipeline();
                    });
                Grid.SetColumn(p1Control, 0);
                paramGrid.Children.Add(p1Control);
            }

            if (!string.IsNullOrEmpty(meta.Param2Label))
            {
                FrameworkElement p2Control = BuildParamControl(
                    meta.Param2Label,
                    meta.Param2Choices,
                    step.Param2,
                    val =>
                    {
                        step.Param2 = val;
                        ExecutePipeline();
                    });
                Grid.SetColumn(p2Control, hasTwo ? 1 : 0);
                paramGrid.Children.Add(p2Control);
            }

            cardStack.Children.Add(paramGrid);
        }

        // Row 2: Live Step Stats & Peek Toggle
        var statsRow = new Grid { ColumnSpacing = 6 };
        statsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statsText = new TextBlock
        {
            FontSize = 11,
            Foreground = SnippetVaultTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _stepStatsLabels[step.Id] = statsText;
        Grid.SetColumn(statsText, 0);
        statsRow.Children.Add(statsText);

        Button btnPeek = SnippetVaultTheme.MakeSmallActionButton(
            "\uE7B3",
            isPeeking ? "Peeking" : "Peek",
            accent: isPeeking,
            tooltip: "Inspect this step's intermediate output in the right pane");
        int capturedIndex = index;
        btnPeek.Click += (_, _) =>
        {
            _peekingStepIndex = _peekingStepIndex == capturedIndex ? null : capturedIndex;
            UpdatePipelineOutputDisplay();
            RebuildStepCards();
        };
        Grid.SetColumn(btnPeek, 1);
        statsRow.Children.Add(btnPeek);

        cardStack.Children.Add(statsRow);

        return new Border
        {
            Background = isPeeking
                ? SnippetVaultTheme.SelectedRowBackground(this)
                : SnippetVaultTheme.SubtleSurface(this),
            BorderBrush = isPeeking
                ? SnippetVaultTheme.AccentBrush(this)
                : SnippetVaultTheme.CardBorder(this),
            BorderThickness = new Thickness(isPeeking ? 1.5 : 1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Child = cardStack
        };
    }

    private FrameworkElement BuildParamControl(
        string label,
        IReadOnlyList<string>? choices,
        string initialValue,
        Action<string> onChanged)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            Foreground = SnippetVaultTheme.SecondaryText(this)
        });

        if (choices is not null && choices.Count > 0)
        {
            var combo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12
            };
            int matchIndex = 0;
            for (int i = 0; i < choices.Count; i++)
            {
                combo.Items.Add(choices[i]);
                if (string.Equals(choices[i], initialValue, StringComparison.OrdinalIgnoreCase))
                {
                    matchIndex = i;
                }
            }
            combo.SelectedIndex = matchIndex;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is string selected)
                {
                    onChanged(selected);
                }
            };
            stack.Children.Add(combo);
        }
        else
        {
            var tb = new TextBox
            {
                Text = initialValue ?? string.Empty,
                FontFamily = SnippetVaultTheme.MonospaceFont,
                FontSize = 12,
                PlaceholderText = label
            };
            tb.TextChanged += (_, _) => onChanged(tb.Text ?? string.Empty);
            stack.Children.Add(tb);
        }

        return stack;
    }

    private void UpdateStepCardsLiveStats()
    {
        if (_lastPipelineResult is null) return;

        foreach (PipelineStepOutput stepOut in _lastPipelineResult.StepOutputs)
        {
            if (!_stepStatsLabels.TryGetValue(stepOut.StepId, out TextBlock? tb))
            {
                continue;
            }

            if (!stepOut.WasEnabled)
            {
                tb.Text = "Disabled (skipped)";
                tb.Foreground = SnippetVaultTheme.SecondaryText(this);
            }
            else if (stepOut.HasError)
            {
                tb.Text = stepOut.ErrorMessage ?? "Error";
                tb.Foreground = SnippetVaultTheme.ErrorForeground(this);
            }
            else
            {
                string lineDelta = stepOut.LineDelta == 0 ? "±0" : (stepOut.LineDelta > 0 ? $"+{stepOut.LineDelta}" : stepOut.LineDelta.ToString());
                string charDelta = stepOut.CharDelta == 0 ? "±0" : (stepOut.CharDelta > 0 ? $"+{stepOut.CharDelta}" : stepOut.CharDelta.ToString());
                tb.Text = $"Lines: {stepOut.InputLineCount}→{stepOut.OutputLineCount} ({lineDelta}) · Chars: {stepOut.InputCharCount}→{stepOut.OutputCharCount} ({charDelta}) · {stepOut.ElapsedMs:0.##} ms";
                tb.Foreground = SnippetVaultTheme.SecondaryText(this);
            }
        }
    }

    private void MoveStep(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _pipelineSteps.Count ||
            toIndex < 0 || toIndex >= _pipelineSteps.Count)
        {
            return;
        }

        PipelineStep item = _pipelineSteps[fromIndex];
        _pipelineSteps.RemoveAt(fromIndex);
        _pipelineSteps.Insert(toIndex, item);

        if (_peekingStepIndex == fromIndex) _peekingStepIndex = toIndex;
        else if (_peekingStepIndex == toIndex) _peekingStepIndex = fromIndex;

        ExecutePipeline();
        RebuildStepCards();
    }

    private async Task SaveCurrentPipelineRecipeAsync()
    {
        if (_pipelineSteps.Count == 0)
        {
            _context.Workbench.ShowNotification("Empty Pipeline", "Add at least one step before saving a recipe.", NotificationLevel.Warning);
            return;
        }

        if (XamlRoot is null)
        {
            return;
        }

        var nameBox = new TextBox
        {
            Header = "Recipe Name",
            PlaceholderText = "e.g. Clean & Hash Emails",
            Text = $"Custom Recipe ({_pipelineSteps.Count} steps)"
        };
        var descBox = new TextBox
        {
            Header = "Description (optional)",
            PlaceholderText = "What does this transformation chain do?"
        };

        var stack = new StackPanel { Spacing = 10, MinWidth = 340 };
        stack.Children.Add(nameBox);
        stack.Children.Add(descBox);

        var dialog = new ContentDialog
        {
            Title = "Save Pipeline Recipe",
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Content = stack,
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var recipe = new PipelineRecipe
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Custom Recipe" : nameBox.Text.Trim(),
            Description = descBox.Text?.Trim() ?? string.Empty,
            SampleInput = _pipelineInputEditor.Text ?? string.Empty,
            IsBuiltIn = false,
            Steps = _pipelineSteps.Select(s => s.Clone()).ToList()
        };

        PipelineRecipe saved = _store.AddOrUpdateRecipe(recipe);
        PopulateRecipeCombo();
        _suppressUpdates = true;
        try
        {
            int idx = _store.Recipes.ToList().FindIndex(r => string.Equals(r.Id, saved.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _recipeCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppressUpdates = false;
        }

        _context.Workbench.ShowNotification("Recipe Saved", $"Saved custom recipe '{saved.Name}'.", NotificationLevel.Success);
    }

    private async Task PasteClipboardIntoPipelineInputAsync()
    {
        try
        {
            DataPackageView content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
            {
                string text = await content.GetTextAsync();
                _pipelineInputEditor.Text = text ?? string.Empty;
                ExecutePipeline();
            }
            else
            {
                _context.Workbench.ShowNotification("Clipboard Empty", "No text found on the Windows clipboard.", NotificationLevel.Info);
            }
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Clipboard Read Error", ex.Message, NotificationLevel.Warning);
        }
    }

    private async Task SavePipelineOutputAsync()
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = "pipeline-output"
            };
            picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
            picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            await File.WriteAllTextAsync(file.Path, _pipelineOutputEditor.Text ?? string.Empty);
            _context.Workbench.ShowNotification("Output Saved", $"Saved pipeline output to '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("SnippetVault", "Failed to save pipeline output.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private static void SetComboByText(ComboBox combo, string text)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is string s && string.Equals(s, text, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }
}

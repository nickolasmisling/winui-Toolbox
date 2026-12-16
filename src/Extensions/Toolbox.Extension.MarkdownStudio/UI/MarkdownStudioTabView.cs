using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.MarkdownStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.MarkdownStudio.UI;

internal enum MarkdownViewMode
{
    Split = 0,
    Editor = 1,
    Preview = 2
}

/// <summary>
/// Pure-C# WinUI 3 Markdown &amp; Scratchpad Studio editor + live native preview workspace.
/// Supports persisted scratchpad notes (with auto-save) and local disk <c>.md</c> files (with dirty badge
/// and <c>Ctrl+S</c>), Split/Editor/Preview modes, formatting toolbar, clickable live task checkboxes,
/// JSON-block-to-Schema Builder handoff, standalone HTML5 export, and bottom live stats bar.
/// </summary>
internal sealed class MarkdownStudioTabView : UserControl
{
    private const string JsonSchemaFromTextCommand = "jsonSchema.generateFromJsonText";

    private readonly IExtensionContext _context;
    private readonly ScratchpadStore _store;
    private readonly string _tabId;
    private readonly Action<MarkdownStudioTabView, MarkdownDocument, MarkdownStats> _onDocumentUpdated;
    private readonly Action<string, string> _onTitleChanged;
    private readonly Action _onNotesStoreChanged;

    // Document identity
    private string? _noteId;
    private string? _diskFilePath;
    private string _documentTitle;
    private List<string> _tags = new();
    private bool _isDirty;
    private bool _suppressTextChanged;
    private bool _suppressTitleChanged;

    // View state & parsed state
    private MarkdownViewMode _viewMode = MarkdownViewMode.Split;
    private MarkdownDocument _currentDocument = new(Array.Empty<MarkdownBlock>(), Array.Empty<MarkdownHeading>());
    private MarkdownStats _currentStats = MarkdownStatsCalculator.Calculate(string.Empty);
    private PreviewRenderResult? _lastRenderResult;

    // Timers for responsive typing & scratchpad auto-save
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _renderDebounceTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoSaveTimer;

    // UI Controls
    private readonly Border _toolbarBorder;
    private readonly Border _modeBorder;
    private readonly TextBox _titleBox;
    private readonly TextBlock _dirtyBadgeText;
    private readonly Button _btnModeSplit;
    private readonly Button _btnModeEditor;
    private readonly Button _btnModePreview;
    private readonly Button _btnSave;

    private readonly Grid _workspaceGrid;
    private readonly ColumnDefinition _editorCol;
    private readonly ColumnDefinition _dividerCol;
    private readonly ColumnDefinition _previewCol;
    private readonly Grid _editorPane;
    private readonly Border _editorHeaderBorder;
    private readonly TextBlock _editorHeaderLabel;
    private readonly TextBlock _saveStateText;
    private readonly TextBox _editorBox;
    private readonly Border _centerDivider;
    private readonly Grid _previewPane;
    private readonly Border _previewHeaderBorder;
    private readonly TextBlock _previewHeaderLabel;
    private readonly TextBlock _previewMetaText;
    private readonly ScrollViewer _previewScrollViewer;
    private readonly Border _previewContentHost;

    private readonly Border _statsBarBorder;
    private readonly TextBlock _statsWordsText;
    private readonly TextBlock _statsLinesText;
    private readonly TextBlock _statsReadingText;
    private readonly Border _statsTasksBadge;
    private readonly TextBlock _statsTasksText;
    private readonly TextBlock _statsExtrasText;

    public MarkdownStudioTabView(
        IExtensionContext context,
        ScratchpadStore store,
        string tabId,
        ScratchpadNoteMetadata? note,
        string? diskFilePath,
        string initialTitle,
        string initialContent,
        Action<MarkdownStudioTabView, MarkdownDocument, MarkdownStats> onDocumentUpdated,
        Action<string, string> onTitleChanged,
        Action onNotesStoreChanged)
    {
        _context = context;
        _store = store;
        _tabId = tabId;
        _noteId = note?.Id;
        _diskFilePath = diskFilePath;
        _documentTitle = string.IsNullOrWhiteSpace(initialTitle) ? "Untitled Note" : initialTitle.Trim();
        _tags = note is not null ? new List<string>(note.Tags) : new List<string>();
        _onDocumentUpdated = onDocumentUpdated;
        _onTitleChanged = onTitleChanged;
        _onNotesStoreChanged = onNotesStoreChanged;

        Microsoft.UI.Dispatching.DispatcherQueue? dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq is not null)
        {
            _renderDebounceTimer = dq.CreateTimer();
            _renderDebounceTimer.Interval = TimeSpan.FromMilliseconds(120);
            _renderDebounceTimer.IsRepeating = false;
            _renderDebounceTimer.Tick += (_, _) => RenderDocumentImmediate();

            _autoSaveTimer = dq.CreateTimer();
            _autoSaveTimer.Interval = TimeSpan.FromMilliseconds(400);
            _autoSaveTimer.IsRepeating = false;
            _autoSaveTimer.Tick += (_, _) => PersistScratchpadSilent();
        }

        // Keyboard shortcuts: Ctrl+S (Save), Ctrl+B (Bold), Ctrl+I (Italic)
        var saveAccel = new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control };
        saveAccel.Invoked += async (_, args) =>
        {
            args.Handled = true;
            await SaveAsync(showNotification: true);
        };
        KeyboardAccelerators.Add(saveAccel);

        var boldAccel = new KeyboardAccelerator { Key = VirtualKey.B, Modifiers = VirtualKeyModifiers.Control };
        boldAccel.Invoked += (_, args) =>
        {
            args.Handled = true;
            WrapSelection("**", "**", "bold text");
        };
        KeyboardAccelerators.Add(boldAccel);

        var italicAccel = new KeyboardAccelerator { Key = VirtualKey.I, Modifiers = VirtualKeyModifiers.Control };
        italicAccel.Invoked += (_, args) =>
        {
            args.Handled = true;
            WrapSelection("*", "*", "italic text");
        };
        KeyboardAccelerators.Add(italicAccel);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split workspace
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mini stats bar

        // ==================== ROW 0: TOP TOOLBAR ====================
        var toolbarRows = new StackPanel { Spacing = 6 };

        // Upper toolbar row: Title + Dirty dot | View Mode segmented pills | Copy HTML / Export .html / Save
        var topRowGrid = new Grid { ColumnSpacing = 10 };
        topRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        _titleBox = new TextBox
        {
            Text = _documentTitle,
            PlaceholderText = "Note title…",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            MinWidth = 170,
            MaxWidth = 320,
            IsReadOnly = IsDiskFile,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (IsDiskFile)
        {
            ToolTipService.SetToolTip(_titleBox, _diskFilePath);
        }
        else
        {
            ToolTipService.SetToolTip(_titleBox, "Edit note title (auto-saved)");
            _titleBox.TextChanged += (_, _) => OnTitleBoxChanged();
        }

        _dirtyBadgeText = new TextBlock
        {
            Text = "•",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        ToolTipService.SetToolTip(_dirtyBadgeText, "Unsaved changes (Ctrl+S to save)");

        titleCluster.Children.Add(_titleBox);
        titleCluster.Children.Add(_dirtyBadgeText);
        Grid.SetColumn(titleCluster, 0);
        topRowGrid.Children.Add(titleCluster);

        // View Mode segmented pills (Split | Editor | Preview)
        var modeStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        _btnModeSplit = MakeModePill("Split", MarkdownViewMode.Split);
        _btnModeEditor = MakeModePill("Editor", MarkdownViewMode.Editor);
        _btnModePreview = MakeModePill("Preview", MarkdownViewMode.Preview);
        modeStrip.Children.Add(_btnModeSplit);
        modeStrip.Children.Add(_btnModeEditor);
        modeStrip.Children.Add(_btnModePreview);

        _modeBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            BorderThickness = new Thickness(1),
            Child = modeStrip
        };
        Grid.SetColumn(_modeBorder, 1);
        topRowGrid.Children.Add(_modeBorder);

        // Export & Save actions
        var actionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var btnCopyHtml = MarkdownTheme.MakeIconTextButton("\uE8C8", "Copy HTML", tooltip: "Copy rendered HTML markup to clipboard");
        btnCopyHtml.Click += (_, _) => CopyHtmlToClipboard();

        var btnExportHtml = MarkdownTheme.MakeIconTextButton("\uEDE1", "Export .html", tooltip: "Export standalone dark/light adaptive HTML5 document (.html)");
        btnExportHtml.Click += async (_, _) => await ExportHtmlAsync();

        _btnSave = MarkdownTheme.MakeIconTextButton("\uE74E", "Save", accent: true, tooltip: "Save note or file (Ctrl+S)");
        _btnSave.Click += async (_, _) => await SaveAsync(showNotification: true);

        actionButtons.Children.Add(btnCopyHtml);
        actionButtons.Children.Add(btnExportHtml);
        actionButtons.Children.Add(_btnSave);
        Grid.SetColumn(actionButtons, 2);
        topRowGrid.Children.Add(actionButtons);

        // Lower toolbar row: Formatting quick buttons
        var formatStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        var btnBold = MarkdownTheme.MakeCompactFormatButton("B", "Bold (Ctrl+B)", bold: true);
        btnBold.Click += (_, _) => WrapSelection("**", "**", "bold text");

        var btnItalic = MarkdownTheme.MakeCompactFormatButton("I", "Italic (Ctrl+I)", italic: true);
        btnItalic.Click += (_, _) => WrapSelection("*", "*", "italic text");

        var btnStrike = MarkdownTheme.MakeCompactFormatButton("S̶", "Strikethrough (~~text~~)");
        btnStrike.Click += (_, _) => WrapSelection("~~", "~~", "strikethrough");

        var btnCode = MarkdownTheme.MakeCompactFormatButton("</>", "Inline code (`code`) or fenced block", monospace: true);
        btnCode.Click += (_, _) => InsertCodeFormatting();

        var btnH2 = MarkdownTheme.MakeCompactFormatButton("H2", "Insert Heading 2 (## )");
        btnH2.Click += (_, _) => PrefixCurrentLine("## ", "Section Heading");

        var btnChecklist = MarkdownTheme.MakeCompactFormatButton("☑ Checklist", "Insert GitHub task list item (- [ ] )");
        btnChecklist.Click += (_, _) => PrefixCurrentLine("- [ ] ", "New task item");

        var btnTable = MarkdownTheme.MakeCompactFormatButton("▦ Table", "Insert Markdown pipe table");
        btnTable.Click += (_, _) => InsertBlockSnippet(
            "| Column 1 | Column 2 | Column 3 |\n" +
            "| :--- | :---: | ---: |\n" +
            "| Value A | Value B | Value C |");

        var btnQuote = MarkdownTheme.MakeCompactFormatButton("❝ Quote", "Insert blockquote (> )");
        btnQuote.Click += (_, _) => PrefixCurrentLine("> ", "Quoted note or callout");

        var btnJsonBlock = MarkdownTheme.MakeCompactFormatButton("{ } JSON", "Insert JSON code block (supports Generate JSON Schema)");
        btnJsonBlock.Click += (_, _) => InsertBlockSnippet(
            "```json\n" +
            "{\n" +
            "  \"id\": \"example-01\",\n" +
            "  \"active\": true\n" +
            "}\n" +
            "```");

        formatStrip.Children.Add(btnBold);
        formatStrip.Children.Add(btnItalic);
        formatStrip.Children.Add(btnStrike);
        formatStrip.Children.Add(btnCode);
        formatStrip.Children.Add(btnH2);
        formatStrip.Children.Add(btnChecklist);
        formatStrip.Children.Add(btnTable);
        formatStrip.Children.Add(btnQuote);
        formatStrip.Children.Add(btnJsonBlock);

        var formatScroll = new ScrollViewer
        {
            Content = formatStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var topRowScroll = new ScrollViewer
        {
            Content = topRowGrid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        toolbarRows.Children.Add(topRowScroll);
        toolbarRows.Children.Add(formatScroll);

        _toolbarBorder = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarRows
        };
        Grid.SetRow(_toolbarBorder, 0);
        root.Children.Add(_toolbarBorder);

        // ==================== ROW 1: SPLIT EDITOR + NATIVE PREVIEW ====================
        _workspaceGrid = new Grid();
        _editorCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        _dividerCol = new ColumnDefinition { Width = GridLength.Auto };
        _previewCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        _workspaceGrid.ColumnDefinitions.Add(_editorCol);
        _workspaceGrid.ColumnDefinitions.Add(_dividerCol);
        _workspaceGrid.ColumnDefinitions.Add(_previewCol);

        // Left Pane: Markdown Editor
        _editorPane = new Grid();
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var editorHeaderGrid = new Grid { ColumnSpacing = 8 };
        editorHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editorHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editorHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _editorHeaderLabel = MarkdownTheme.MakeSectionLabel(IsDiskFile ? "Markdown File" : "Markdown Editor", this);
        Grid.SetColumn(_editorHeaderLabel, 0);
        editorHeaderGrid.Children.Add(_editorHeaderLabel);

        _saveStateText = new TextBlock
        {
            Text = IsDiskFile ? Path.GetFileName(_diskFilePath ?? string.Empty) : "Auto-saved",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_saveStateText, 2);
        editorHeaderGrid.Children.Add(_saveStateText);

        _editorHeaderBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = editorHeaderGrid
        };
        Grid.SetRow(_editorHeaderBorder, 0);
        _editorPane.Children.Add(_editorHeaderBorder);

        // CRITICAL WinUI 3 Rule: Set AcceptsReturn = true BEFORE setting .Text!
        _editorBox = new TextBox
        {
            AcceptsReturn = true,
            FontFamily = MarkdownTheme.MonospaceFont,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Write Markdown here… (# Headings, **bold**, - [ ] tasks, tables, ```json blocks)",
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(14, 12, 14, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_editorBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editorBox, ScrollBarVisibility.Disabled);

        // Populate initial text AFTER AcceptsReturn = true.
        _editorBox.Text = initialContent ?? string.Empty;
        _editorBox.TextChanged += (_, _) => OnEditorTextChanged();

        Grid.SetRow(_editorBox, 1);
        _editorPane.Children.Add(_editorBox);
        Grid.SetColumn(_editorPane, 0);
        _workspaceGrid.Children.Add(_editorPane);

        // Center Divider
        _centerDivider = new Border
        {
            Width = 1,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Grid.SetColumn(_centerDivider, 1);
        _workspaceGrid.Children.Add(_centerDivider);

        // Right Pane: Native WinUI Rich Preview
        _previewPane = new Grid();
        _previewPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _previewPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var previewHeaderGrid = new Grid { ColumnSpacing = 8 };
        previewHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _previewHeaderLabel = MarkdownTheme.MakeSectionLabel("Live Native Preview", this);
        Grid.SetColumn(_previewHeaderLabel, 0);
        previewHeaderGrid.Children.Add(_previewHeaderLabel);

        _previewMetaText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_previewMetaText, 2);
        previewHeaderGrid.Children.Add(_previewMetaText);

        _previewHeaderBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = previewHeaderGrid
        };
        Grid.SetRow(_previewHeaderBorder, 0);
        _previewPane.Children.Add(_previewHeaderBorder);

        _previewContentHost = new Border
        {
            Padding = new Thickness(20, 16, 20, 28),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        _previewScrollViewer = new ScrollViewer
        {
            Content = _previewContentHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(_previewScrollViewer, 1);
        _previewPane.Children.Add(_previewScrollViewer);

        Grid.SetColumn(_previewPane, 2);
        _workspaceGrid.Children.Add(_previewPane);

        Grid.SetRow(_workspaceGrid, 1);
        root.Children.Add(_workspaceGrid);

        // ==================== ROW 2: BOTTOM MINI STATS BAR ====================
        var statsGrid = new Grid { ColumnSpacing = 12 };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftStats = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statsWordsText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _statsLinesText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _statsReadingText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };

        _statsTasksText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _statsTasksBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 1, 8, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _statsTasksText
        };

        leftStats.Children.Add(_statsWordsText);
        leftStats.Children.Add(_statsLinesText);
        leftStats.Children.Add(_statsReadingText);
        leftStats.Children.Add(_statsTasksBadge);

        _statsExtrasText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(leftStats, 0);
        Grid.SetColumn(_statsExtrasText, 1);
        statsGrid.Children.Add(leftStats);
        statsGrid.Children.Add(_statsExtrasText);

        _statsBarBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = statsGrid
        };
        Grid.SetRow(_statsBarBorder, 2);
        root.Children.Add(_statsBarBorder);

        Content = root;

        ApplyTheme();
        ApplyViewMode(_viewMode);

        // CRITICAL WinUI 3 Rule: Explicitly render initial preview/outline/stats in constructor!
        RenderDocumentImmediate();

        Loaded += (_, _) =>
        {
            ApplyTheme();
            RenderDocumentImmediate();
        };

        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RebuildPreviewOnly();
        };

        GotFocus += (_, _) => _onDocumentUpdated(this, _currentDocument, _currentStats);
        PointerPressed += (_, _) => _onDocumentUpdated(this, _currentDocument, _currentStats);
    }

    public string TabId => _tabId;

    public string? NoteId => _noteId;

    public string? DiskFilePath => _diskFilePath;

    public bool IsDiskFile => !string.IsNullOrWhiteSpace(_diskFilePath);

    public string DocumentTitle => _documentTitle;

    public string CurrentMarkdown => _editorBox.Text ?? string.Empty;

    public MarkdownDocument CurrentDocument => _currentDocument;

    public MarkdownStats CurrentStats => _currentStats;

    public void ScrollToHeading(MarkdownHeading heading)
    {
        if (heading is null)
        {
            return;
        }

        // 1. Scroll preview directly to heading element (if visible)
        if (_lastRenderResult is not null &&
            _lastRenderResult.AnchorElements.TryGetValue(heading.AnchorId, out FrameworkElement? target))
        {
            target.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.08
            });
        }

        // 2. Move caret in editor to the start of the heading's source line
        string text = _editorBox.Text ?? string.Empty;
        int charOffset = GetCharOffsetForLine(text, heading.LineIndex);
        if (charOffset >= 0 && charOffset <= text.Length)
        {
            _editorBox.SelectionStart = charOffset;
            _editorBox.SelectionLength = 0;
        }
    }

    public void CopyHtmlToClipboard()
    {
        string html = MarkdownHtmlExporter.ExportBodyHtml(_currentDocument);
        _context.Workbench.CopyToClipboard(html);
        _context.Workbench.ShowNotification(
            "HTML Copied",
            $"Copied rendered HTML for '{_documentTitle}' to clipboard.",
            NotificationLevel.Success);
    }

    public async Task ExportHtmlAsync()
    {
        try
        {
            string html = MarkdownHtmlExporter.ExportDocument(_currentDocument, _documentTitle);
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_documentTitle)
            };
            // Single-dot extensions ONLY for WinUI 3 FileSavePicker!
            picker.FileTypeChoices.Add("HTML5 Document", new List<string> { ".html" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, html, Encoding.UTF8);
            _context.Workbench.ShowNotification(
                "HTML Exported",
                $"Saved standalone HTML5 report to {file.Name}.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("MarkdownStudio", "HTML export failed.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public async Task SaveAsync(bool showNotification)
    {
        string content = _editorBox.Text ?? string.Empty;

        try
        {
            if (IsDiskFile && !string.IsNullOrWhiteSpace(_diskFilePath))
            {
                await File.WriteAllTextAsync(_diskFilePath, content, Encoding.UTF8);
                SetDirty(false);
                _saveStateText.Text = $"Saved {DateTime.Now:HH:mm:ss}";
                if (showNotification)
                {
                    _context.Workbench.ShowNotification(
                        "File Saved",
                        $"Saved {Path.GetFileName(_diskFilePath)}.",
                        NotificationLevel.Success);
                }
                return;
            }

            if (!string.IsNullOrWhiteSpace(_noteId))
            {
                _store.SaveContent(_noteId, content);
                SetDirty(false);
                _saveStateText.Text = $"Saved {DateTime.Now:HH:mm:ss}";
                _onNotesStoreChanged();
                if (showNotification)
                {
                    _context.Workbench.ShowNotification(
                        "Note Saved",
                        $"Saved '{_documentTitle}'.",
                        NotificationLevel.Success);
                }
                return;
            }

            // Fallback: prompt to save as .md file if somehow neither noteId nor diskFilePath is assigned
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_documentTitle)
            };
            picker.FileTypeChoices.Add("Markdown Document", new List<string> { ".md" });
            picker.FileTypeChoices.Add("Plain Text", new List<string> { ".txt" });
            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? picked = await picker.PickSaveFileAsync();
            if (picked is not null)
            {
                await File.WriteAllTextAsync(picked.Path, content, Encoding.UTF8);
                _diskFilePath = picked.Path;
                _documentTitle = Path.GetFileName(picked.Path);
                _suppressTitleChanged = true;
                _titleBox.Text = _documentTitle;
                _titleBox.IsReadOnly = true;
                _suppressTitleChanged = false;
                SetDirty(false);
                _saveStateText.Text = $"Saved {DateTime.Now:HH:mm:ss}";
                _onTitleChanged(_tabId, _documentTitle);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("MarkdownStudio", "Save failed.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public void UpdateExternalTitle(string newTitle)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            return;
        }

        _documentTitle = newTitle.Trim();
        _suppressTitleChanged = true;
        _titleBox.Text = _documentTitle;
        _suppressTitleChanged = false;
    }

    private Button MakeModePill(string label, MarkdownViewMode mode)
    {
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            },
            Padding = new Thickness(10, 3, 10, 3),
            MinHeight = 25,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0)
        };
        btn.Click += (_, _) => ApplyViewMode(mode);
        return btn;
    }

    private void ApplyViewMode(MarkdownViewMode mode)
    {
        _viewMode = mode;

        switch (mode)
        {
            case MarkdownViewMode.Split:
                _editorCol.Width = new GridLength(1, GridUnitType.Star);
                _dividerCol.Width = GridLength.Auto;
                _previewCol.Width = new GridLength(1, GridUnitType.Star);
                _editorPane.Visibility = Visibility.Visible;
                _centerDivider.Visibility = Visibility.Visible;
                _previewPane.Visibility = Visibility.Visible;
                break;

            case MarkdownViewMode.Editor:
                _editorCol.Width = new GridLength(1, GridUnitType.Star);
                _dividerCol.Width = new GridLength(0);
                _previewCol.Width = new GridLength(0);
                _editorPane.Visibility = Visibility.Visible;
                _centerDivider.Visibility = Visibility.Collapsed;
                _previewPane.Visibility = Visibility.Collapsed;
                break;

            case MarkdownViewMode.Preview:
                _editorCol.Width = new GridLength(0);
                _dividerCol.Width = new GridLength(0);
                _previewCol.Width = new GridLength(1, GridUnitType.Star);
                _editorPane.Visibility = Visibility.Collapsed;
                _centerDivider.Visibility = Visibility.Collapsed;
                _previewPane.Visibility = Visibility.Visible;
                break;
        }

        UpdateModePillStyles();
    }

    private void UpdateModePillStyles()
    {
        StyleModePill(_btnModeSplit, _viewMode == MarkdownViewMode.Split);
        StyleModePill(_btnModeEditor, _viewMode == MarkdownViewMode.Editor);
        StyleModePill(_btnModePreview, _viewMode == MarkdownViewMode.Preview);
    }

    private void StyleModePill(Button btn, bool active)
    {
        btn.Background = active
            ? MarkdownTheme.SegmentActiveBackground(this)
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        if (btn.Content is TextBlock tb)
        {
            tb.Foreground = active
                ? MarkdownTheme.SegmentActiveForeground()
                : MarkdownTheme.SecondaryText(this);
        }
    }

    private void OnTitleBoxChanged()
    {
        if (_suppressTitleChanged || IsDiskFile || string.IsNullOrWhiteSpace(_noteId))
        {
            return;
        }

        string trimmed = _titleBox.Text.Trim();
        if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, _documentTitle, StringComparison.Ordinal))
        {
            return;
        }

        _documentTitle = trimmed;
        _store.RenameNote(_noteId, _documentTitle);
        _onTitleChanged(_tabId, _documentTitle);
        _onNotesStoreChanged();
    }

    private void OnEditorTextChanged()
    {
        if (_suppressTextChanged)
        {
            return;
        }

        if (IsDiskFile)
        {
            SetDirty(true);
            _saveStateText.Text = "Unsaved •";
        }
        else if (!string.IsNullOrWhiteSpace(_noteId))
        {
            _saveStateText.Text = "Saving…";
            if (_autoSaveTimer is not null)
            {
                _autoSaveTimer.Stop();
                _autoSaveTimer.Start();
            }
            else
            {
                PersistScratchpadSilent();
            }
        }

        if (_renderDebounceTimer is not null)
        {
            _renderDebounceTimer.Stop();
            _renderDebounceTimer.Start();
        }
        else
        {
            RenderDocumentImmediate();
        }
    }

    private void PersistScratchpadSilent()
    {
        if (IsDiskFile || string.IsNullOrWhiteSpace(_noteId))
        {
            return;
        }

        try
        {
            _store.SaveContent(_noteId, _editorBox.Text ?? string.Empty);
            _saveStateText.Text = $"Auto-saved {DateTime.Now:HH:mm}";
            _onNotesStoreChanged();
        }
        catch (Exception ex)
        {
            _context.Logger.Warning("MarkdownStudio", $"Auto-save warning: {ex.Message}");
        }
    }

    private void SetDirty(bool dirty)
    {
        if (_isDirty == dirty)
        {
            return;
        }

        _isDirty = dirty;
        _dirtyBadgeText.Visibility = (_isDirty && IsDiskFile) ? Visibility.Visible : Visibility.Collapsed;
        string displayTitle = (_isDirty && IsDiskFile) ? $"• {_documentTitle}" : _documentTitle;
        _onTitleChanged(_tabId, displayTitle);
    }

    private void RenderDocumentImmediate()
    {
        string text = _editorBox.Text ?? string.Empty;
        _currentDocument = MarkdownParser.Parse(text);
        _currentStats = MarkdownStatsCalculator.Calculate(text, _currentDocument);

        RebuildPreviewOnly();
        UpdateStatsDisplay();
        _onDocumentUpdated(this, _currentDocument, _currentStats);
    }

    private void RebuildPreviewOnly()
    {
        var renderer = new MarkdownPreviewRenderer(
            themeHost: this,
            onToggleTask: OnTaskToggledFromPreview,
            onCopyCode: OnCopyCodeFromPreview,
            onSendJsonToSchema: (json, label) => _ = SendJsonToSchemaBuilderAsync(json, label),
            onOpenLink: OnOpenLinkFromPreview);

        _lastRenderResult = renderer.Render(_currentDocument);
        _previewContentHost.Child = _lastRenderResult.RootElement;
    }

    private void UpdateStatsDisplay()
    {
        _statsWordsText.Text = $"{_currentStats.WordCount:N0} words";
        _statsLinesText.Text = $"{_currentStats.LineCount:N0} lines";
        _statsReadingText.Text = _currentStats.ReadingTimeDisplay;

        if (_currentStats.TotalTaskCount > 0)
        {
            bool allDone = _currentStats.CompletedTaskCount == _currentStats.TotalTaskCount;
            _statsTasksBadge.Visibility = Visibility.Visible;
            _statsTasksText.Text = $"{_currentStats.CompletedTaskCount}/{_currentStats.TotalTaskCount} tasks";
            _statsTasksBadge.Background = allDone
                ? MarkdownTheme.SuccessBackground(this)
                : MarkdownTheme.TagBackground(this);
            _statsTasksText.Foreground = allDone
                ? MarkdownTheme.SuccessForeground(this)
                : MarkdownTheme.TagForeground(this);
        }
        else
        {
            _statsTasksBadge.Visibility = Visibility.Collapsed;
        }

        _statsExtrasText.Text = $"{_currentStats.CharacterCount:N0} chars · {_currentStats.HeadingCount} headings · {_currentStats.CodeBlockCount} code blocks";
        _previewMetaText.Text = $"{_currentStats.HeadingCount} headings · {_currentStats.CodeBlockCount} code";
    }

    private void OnTaskToggledFromPreview(int lineIndex, bool isChecked)
    {
        string current = _editorBox.Text ?? string.Empty;
        string updated = MarkdownTaskHelper.SetTaskStateAtLine(current, lineIndex, isChecked);
        if (string.Equals(current, updated, StringComparison.Ordinal))
        {
            return;
        }

        int selStart = _editorBox.SelectionStart;
        int selLen = _editorBox.SelectionLength;

        _suppressTextChanged = true;
        _editorBox.Text = updated;
        _editorBox.SelectionStart = Math.Min(selStart, updated.Length);
        _editorBox.SelectionLength = Math.Min(selLen, Math.Max(0, updated.Length - _editorBox.SelectionStart));
        _suppressTextChanged = false;

        if (IsDiskFile)
        {
            SetDirty(true);
            _saveStateText.Text = "Unsaved •";
        }
        else if (!string.IsNullOrWhiteSpace(_noteId))
        {
            PersistScratchpadSilent();
        }

        RenderDocumentImmediate();
    }

    private void OnCopyCodeFromPreview(string code)
    {
        _context.Workbench.CopyToClipboard(code);
        _context.Workbench.ShowNotification("Code Copied", "Copied fenced code block to clipboard.", NotificationLevel.Success);
    }

    private async Task SendJsonToSchemaBuilderAsync(string jsonCode, string fallbackLabel)
    {
        if (string.IsNullOrWhiteSpace(jsonCode))
        {
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Unavailable",
                $"Command '{JsonSchemaFromTextCommand}' is not registered. Enable the JSON Schema Builder extension to infer schemas.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            string title = string.IsNullOrWhiteSpace(_documentTitle) ? fallbackLabel : $"{_documentTitle} JSON";
            var payload = new Dictionary<string, object>
            {
                ["Title"] = title,
                ["Json"] = jsonCode,
                ["OpenInSplit"] = false
            };

            await _context.Commands.ExecuteCommandAsync(JsonSchemaFromTextCommand, payload);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("MarkdownStudio", "Failed to hand off JSON block to JSON Schema Builder.", ex);
            _context.Workbench.ShowNotification("JSON Schema Handoff Error", ex.Message, NotificationLevel.Error);
        }
    }

    private async void OnOpenLinkFromPreview(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        string trimmed = url.Trim();

        // Support in-document heading links (#section-slug)
        if (trimmed.StartsWith('#'))
        {
            string slug = trimmed[1..];
            MarkdownHeading? target = _currentDocument.Headings.FirstOrDefault(
                h => string.Equals(h.AnchorId, slug, StringComparison.OrdinalIgnoreCase));
            if (target is not null)
            {
                ScrollToHeading(target);
            }
            return;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                await Launcher.LaunchUriAsync(uri);
            }
            catch (Exception ex)
            {
                _context.Workbench.ShowNotification("Could Not Open Link", ex.Message, NotificationLevel.Warning);
            }
        }
        else
        {
            _context.Workbench.CopyToClipboard(trimmed);
            _context.Workbench.ShowNotification("Link Copied", $"Copied link target '{trimmed}' to clipboard.", NotificationLevel.Info);
        }
    }

    // ==================== FORMATTING HELPERS ====================

    private void WrapSelection(string prefix, string suffix, string placeholder)
    {
        EnsureEditorVisible();
        string text = _editorBox.Text ?? string.Empty;
        int start = Math.Clamp(_editorBox.SelectionStart, 0, text.Length);
        int length = Math.Clamp(_editorBox.SelectionLength, 0, text.Length - start);

        string selected = length > 0 ? text.Substring(start, length) : placeholder;
        string replacement = prefix + selected + suffix;
        string updated = text[..start] + replacement + text[(start + length)..];

        ApplyEditorMutation(updated, start + prefix.Length, selected.Length);
    }

    private void InsertCodeFormatting()
    {
        EnsureEditorVisible();
        string text = _editorBox.Text ?? string.Empty;
        int start = Math.Clamp(_editorBox.SelectionStart, 0, text.Length);
        int length = Math.Clamp(_editorBox.SelectionLength, 0, text.Length - start);
        string selected = length > 0 ? text.Substring(start, length) : string.Empty;

        if (selected.Contains('\n') || selected.Contains('\r'))
        {
            WrapSelection("```\n", "\n```", "code");
        }
        else
        {
            WrapSelection("`", "`", "code");
        }
    }

    private void PrefixCurrentLine(string prefix, string placeholder)
    {
        EnsureEditorVisible();
        string text = _editorBox.Text ?? string.Empty;
        int caret = Math.Clamp(_editorBox.SelectionStart, 0, text.Length);

        // Find start of current line
        int lineStart = caret;
        while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r')
        {
            lineStart--;
        }

        int lineEnd = caret;
        while (lineEnd < text.Length && text[lineEnd] != '\n' && text[lineEnd] != '\r')
        {
            lineEnd++;
        }

        string currentLine = text.Substring(lineStart, lineEnd - lineStart);
        string insertion = string.IsNullOrWhiteSpace(currentLine)
            ? prefix + placeholder
            : prefix;

        string updated = text[..lineStart] + insertion + text[lineStart..];
        int selStart = lineStart + prefix.Length;
        int selLen = string.IsNullOrWhiteSpace(currentLine) ? placeholder.Length : 0;

        ApplyEditorMutation(updated, selStart, selLen);
    }

    private void InsertBlockSnippet(string snippet)
    {
        EnsureEditorVisible();
        string text = _editorBox.Text ?? string.Empty;
        int start = Math.Clamp(_editorBox.SelectionStart, 0, text.Length);
        int length = Math.Clamp(_editorBox.SelectionLength, 0, text.Length - start);

        string leading = (start > 0 && text[start - 1] != '\n' && text[start - 1] != '\r') ? "\n\n" : (start > 0 ? "\n" : string.Empty);
        string trailing = "\n";
        string block = leading + snippet + trailing;

        string updated = text[..start] + block + text[(start + length)..];
        ApplyEditorMutation(updated, start + leading.Length, snippet.Length);
    }

    private void ApplyEditorMutation(string updatedText, int selectionStart, int selectionLength)
    {
        _suppressTextChanged = true;
        _editorBox.Text = updatedText;
        _editorBox.SelectionStart = Math.Clamp(selectionStart, 0, updatedText.Length);
        _editorBox.SelectionLength = Math.Clamp(selectionLength, 0, Math.Max(0, updatedText.Length - _editorBox.SelectionStart));
        _suppressTextChanged = false;

        _editorBox.Focus(FocusState.Programmatic);

        if (IsDiskFile)
        {
            SetDirty(true);
            _saveStateText.Text = "Unsaved •";
        }
        else if (!string.IsNullOrWhiteSpace(_noteId))
        {
            PersistScratchpadSilent();
        }

        RenderDocumentImmediate();
    }

    private void EnsureEditorVisible()
    {
        if (_viewMode == MarkdownViewMode.Preview)
        {
            ApplyViewMode(MarkdownViewMode.Split);
        }
    }

    private void ApplyTheme()
    {
        _toolbarBorder.Background = MarkdownTheme.ToolbarBackground(this);
        _toolbarBorder.BorderBrush = MarkdownTheme.DividerBrush(this);
        _modeBorder.Background = MarkdownTheme.SubtleSurface(this);
        _modeBorder.BorderBrush = MarkdownTheme.CardBorder(this);
        _dirtyBadgeText.Foreground = MarkdownTheme.WarningForeground(this);

        _editorHeaderBorder.Background = MarkdownTheme.PaneHeaderBackground(this);
        _editorHeaderBorder.BorderBrush = MarkdownTheme.DividerBrush(this);
        _editorHeaderLabel.Foreground = MarkdownTheme.SecondaryText(this);
        _saveStateText.Foreground = MarkdownTheme.MutedText(this);

        _centerDivider.Background = MarkdownTheme.DividerBrush(this);

        _previewHeaderBorder.Background = MarkdownTheme.PaneHeaderBackground(this);
        _previewHeaderBorder.BorderBrush = MarkdownTheme.DividerBrush(this);
        _previewHeaderLabel.Foreground = MarkdownTheme.SecondaryText(this);
        _previewMetaText.Foreground = MarkdownTheme.MutedText(this);
        _previewScrollViewer.Background = MarkdownTheme.PreviewSurface(this);

        _statsBarBorder.Background = MarkdownTheme.ToolbarBackground(this);
        _statsBarBorder.BorderBrush = MarkdownTheme.DividerBrush(this);
        _statsWordsText.Foreground = MarkdownTheme.PrimaryText(this);
        _statsLinesText.Foreground = MarkdownTheme.SecondaryText(this);
        _statsReadingText.Foreground = MarkdownTheme.SecondaryText(this);
        _statsExtrasText.Foreground = MarkdownTheme.MutedText(this);

        UpdateModePillStyles();
        UpdateStatsDisplay();
    }

    private static int GetCharOffsetForLine(string text, int targetLineIndex)
    {
        if (targetLineIndex <= 0 || string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int line = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
                line++;
                if (line == targetLineIndex)
                {
                    return i + 1;
                }
            }
            else if (text[i] == '\n')
            {
                line++;
                if (line == targetLineIndex)
                {
                    return i + 1;
                }
            }
        }

        return text.Length;
    }

    private static string SanitizeFileName(string name)
    {
        string raw = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(name) ? "document" : name.Trim());
        var sb = new StringBuilder(raw.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in raw)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '-' : c);
        }
        string clean = sb.ToString().Trim();
        return string.IsNullOrEmpty(clean) ? "markdown-export" : clean;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DiagramStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.DiagramStudio.UI;

internal enum DiagramViewMode
{
    Split = 0,
    Code = 1,
    Canvas = 2
}

/// <summary>
/// Pure-C# WinUI 3 interactive Mermaid &amp; Architecture Diagram Studio workspace:
/// Editable title bar, Split/Code/Canvas mode pills, Zoom/Fit controls, Copy SVG / Export .svg / Save .mmd,
/// monospace Mermaid DSL editor with live diagnostics, and interactive vector Canvas with click-to-inspect strip.
/// </summary>
internal sealed class DiagramStudioTabView : UserControl
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 2.50;
    private const double ZoomStep = 0.15;

    private readonly IExtensionContext _context;
    private readonly DiagramStore _store;
    private readonly string _tabId;
    private readonly Action<DiagramStudioTabView, DiagramDocument> _onActiveDocumentChanged;
    private readonly Action<string, string> _onTabTitleChanged;

    private string? _savedDiagramId;
    private string? _diskFilePath;
    private string _diagramName;
    private DiagramViewMode _viewMode = DiagramViewMode.Split;
    private double _zoom = 1.0;
    private bool _suppressTitleChanged;
    private bool _suppressEditorChanged;

    private DiagramDocument _lastValidDocument = new();
    private DiagramLayoutResult _lastValidLayout = new();
    private string? _selectedElementId;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer? _debounceTimer;

    // Top bar controls
    private readonly Border _toolbarBorder;
    private readonly TextBox _nameBox;
    private readonly Border _modeBorder;
    private readonly Button _btnModeSplit;
    private readonly Button _btnModeCode;
    private readonly Button _btnModeCanvas;
    private readonly Button _btnZoomReset;
    private readonly TextBlock _zoomLabel;

    // Split workspace controls
    private readonly Grid _workspaceGrid;
    private readonly ColumnDefinition _codeCol;
    private readonly ColumnDefinition _dividerCol;
    private readonly ColumnDefinition _canvasCol;

    private readonly Grid _codePane;
    private readonly Border _codeHeaderBorder;
    private readonly TextBlock _codeHeaderLabel;
    private readonly TextBlock _codeMetaText;
    private readonly TextBox _editorBox;
    private readonly Border _diagnosticsBar;
    private readonly FontIcon _diagIcon;
    private readonly TextBlock _diagText;

    private readonly Border _centerDivider;

    private readonly Grid _canvasPane;
    private readonly Border _canvasHeaderBorder;
    private readonly TextBlock _canvasHeaderLabel;
    private readonly TextBlock _canvasSizeText;
    private readonly ScrollViewer _canvasScrollViewer;
    private readonly Grid _zoomHostGrid;
    private readonly Canvas _diagramCanvas;
    private readonly ScaleTransform _canvasScale;

    // Bottom inspector strip
    private readonly Border _inspectorBorder;
    private readonly TextBlock _inspectorTitle;
    private readonly TextBlock _inspectorDetails;
    private readonly Button _btnClearSelection;

    public DiagramStudioTabView(
        IExtensionContext context,
        DiagramStore store,
        string tabId,
        string initialName,
        string initialCode,
        string? savedDiagramId,
        string? diskFilePath,
        Action<DiagramStudioTabView, DiagramDocument> onActiveDocumentChanged,
        Action<string, string> onTabTitleChanged)
    {
        _context = context;
        _store = store;
        _tabId = tabId;
        _savedDiagramId = savedDiagramId;
        _diskFilePath = diskFilePath;
        _diagramName = string.IsNullOrWhiteSpace(initialName) ? "Untitled Diagram" : initialName.Trim();
        _onActiveDocumentChanged = onActiveDocumentChanged;
        _onTabTitleChanged = onTabTitleChanged;

        Microsoft.UI.Dispatching.DispatcherQueue? dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq is not null)
        {
            _debounceTimer = dq.CreateTimer();
            _debounceTimer.Interval = TimeSpan.FromMilliseconds(140);
            _debounceTimer.IsRepeating = false;
            _debounceTimer.Tick += (_, _) => ParseLayoutAndRenderImmediate();
        }

        // Ctrl+S shortcut
        var saveAccel = new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control };
        saveAccel.Invoked += async (_, args) =>
        {
            args.Handled = true;
            await SaveToLibraryOrDiskAsync();
        };
        KeyboardAccelerators.Add(saveAccel);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split workspace
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Compact bottom inspector strip

        // ==================== ROW 0: TOP TOOLBAR ====================
        var topGrid = new Grid { ColumnSpacing = 10 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left: Editable Diagram Name
        _nameBox = new TextBox
        {
            Text = _diagramName,
            PlaceholderText = "Diagram name…",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            MinWidth = 150,
            MaxWidth = 280,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(_nameBox, string.IsNullOrEmpty(_diskFilePath) ? "Diagram name" : _diskFilePath);
        _nameBox.TextChanged += (_, _) => OnNameChanged();
        Grid.SetColumn(_nameBox, 0);
        topGrid.Children.Add(_nameBox);

        // Middle-Left: Mode pills (Split | Code | Canvas)
        var modeStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        _btnModeSplit = MakeModePill("Split", DiagramViewMode.Split);
        _btnModeCode = MakeModePill("Code", DiagramViewMode.Code);
        _btnModeCanvas = MakeModePill("Canvas", DiagramViewMode.Canvas);
        modeStrip.Children.Add(_btnModeSplit);
        modeStrip.Children.Add(_btnModeCode);
        modeStrip.Children.Add(_btnModeCanvas);

        _modeBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = modeStrip
        };
        Grid.SetColumn(_modeBorder, 1);
        topGrid.Children.Add(_modeBorder);

        // Middle-Right: Zoom controls (- | 100% | + | Fit)
        var zoomStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button btnZoomOut = DiagramTheme.MakeCompactIconButton("\uE738", "Zoom Out");
        btnZoomOut.Click += (_, _) => SetZoom(_zoom - ZoomStep);

        _zoomLabel = new TextBlock
        {
            Text = "100%",
            FontFamily = DiagramTheme.MonospaceFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _btnZoomReset = new Button
        {
            Content = _zoomLabel,
            Padding = new Thickness(8, 4, 8, 4),
            MinWidth = 54,
            MinHeight = 28
        };
        ToolTipService.SetToolTip(_btnZoomReset, "Reset zoom to 100%");
        _btnZoomReset.Click += (_, _) => SetZoom(1.0);

        Button btnZoomIn = DiagramTheme.MakeCompactIconButton("\uE710", "Zoom In");
        btnZoomIn.Click += (_, _) => SetZoom(_zoom + ZoomStep);

        var btnFit = new Button
        {
            Content = new TextBlock { Text = "Fit", FontSize = 11.5, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(9, 4, 9, 4),
            MinHeight = 28
        };
        ToolTipService.SetToolTip(btnFit, "Fit diagram to Canvas viewport");
        btnFit.Click += (_, _) => FitToViewport();

        zoomStrip.Children.Add(btnZoomOut);
        zoomStrip.Children.Add(_btnZoomReset);
        zoomStrip.Children.Add(btnZoomIn);
        zoomStrip.Children.Add(btnFit);
        Grid.SetColumn(zoomStrip, 2);
        topGrid.Children.Add(zoomStrip);

        // Right: Save / Copy SVG / Export .svg / Save .mmd
        var actionStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button btnSaveLib = DiagramTheme.MakeIconTextButton("\uE74E", "Save", tooltip: "Save diagram to Library (Ctrl+S)");
        btnSaveLib.Click += async (_, _) => await SaveToLibraryOrDiskAsync();

        Button btnCopySvg = DiagramTheme.MakeIconTextButton("\uE8C8", "Copy SVG", tooltip: "Copy standalone SVG 1.1 vector markup to clipboard");
        btnCopySvg.Click += (_, _) => CopySvgToClipboard();

        Button btnExportSvg = DiagramTheme.MakeIconTextButton("\uEDE1", "Export .svg", accent: true, tooltip: "Export standalone vector SVG (.svg) file");
        btnExportSvg.Click += async (_, _) => await ExportSvgAsync();

        Button btnSaveMmd = DiagramTheme.MakeIconTextButton("\uE792", "Save .mmd", tooltip: "Save Mermaid source to .mmd or .md file");
        btnSaveMmd.Click += async (_, _) => await SaveMmdAsAsync();

        actionStrip.Children.Add(btnSaveLib);
        actionStrip.Children.Add(btnCopySvg);
        actionStrip.Children.Add(btnExportSvg);
        actionStrip.Children.Add(btnSaveMmd);
        Grid.SetColumn(actionStrip, 3);
        topGrid.Children.Add(actionStrip);

        var topScroll = new ScrollViewer
        {
            Content = topGrid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        _toolbarBorder = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topScroll
        };
        Grid.SetRow(_toolbarBorder, 0);
        root.Children.Add(_toolbarBorder);

        // ==================== ROW 1: SPLIT CODE + VECTOR CANVAS ====================
        _workspaceGrid = new Grid();
        _codeCol = new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) };
        _dividerCol = new ColumnDefinition { Width = GridLength.Auto };
        _canvasCol = new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) };
        _workspaceGrid.ColumnDefinitions.Add(_codeCol);
        _workspaceGrid.ColumnDefinitions.Add(_dividerCol);
        _workspaceGrid.ColumnDefinitions.Add(_canvasCol);

        // Left Pane: Mermaid DSL Editor + Diagnostics Bar
        _codePane = new Grid();
        _codePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _codePane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _codePane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var codeHeaderGrid = new Grid { ColumnSpacing = 8 };
        codeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        codeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        codeHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _codeHeaderLabel = DiagramTheme.MakeSectionLabel("Mermaid DSL Editor", this);
        Grid.SetColumn(_codeHeaderLabel, 0);
        codeHeaderGrid.Children.Add(_codeHeaderLabel);

        _codeMetaText = new TextBlock
        {
            Text = string.IsNullOrEmpty(_diskFilePath) ? "Live auto-layout" : Path.GetFileName(_diskFilePath),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_codeMetaText, 2);
        codeHeaderGrid.Children.Add(_codeMetaText);

        _codeHeaderBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = codeHeaderGrid
        };
        Grid.SetRow(_codeHeaderBorder, 0);
        _codePane.Children.Add(_codeHeaderBorder);

        // CRITICAL WinUI 3 Rule: Set AcceptsReturn = true BEFORE assigning .Text!
        _editorBox = new TextBox
        {
            AcceptsReturn = true,
            FontFamily = DiagramTheme.MonospaceFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap,
            PlaceholderText = "flowchart LR\n    A[Client] --> B[API]\n    B --> C[(Database)]",
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(12, 10, 12, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_editorBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editorBox, ScrollBarVisibility.Auto);

        _editorBox.Text = initialCode ?? string.Empty;
        _editorBox.TextChanged += (_, _) => OnEditorTextChanged();

        Grid.SetRow(_editorBox, 1);
        _codePane.Children.Add(_editorBox);

        // Live parse diagnostics bar at bottom of editor pane
        var diagStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };
        _diagIcon = DiagramTheme.MakeIcon("\uE73E", 12.5);
        _diagText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        diagStack.Children.Add(_diagIcon);
        diagStack.Children.Add(_diagText);

        _diagnosticsBar = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = diagStack
        };
        Grid.SetRow(_diagnosticsBar, 2);
        _codePane.Children.Add(_diagnosticsBar);

        Grid.SetColumn(_codePane, 0);
        _workspaceGrid.Children.Add(_codePane);

        // Center Divider
        _centerDivider = new Border
        {
            Width = 1,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Grid.SetColumn(_centerDivider, 1);
        _workspaceGrid.Children.Add(_centerDivider);

        // Right Pane: Interactive Native Vector Canvas
        _canvasPane = new Grid();
        _canvasPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _canvasPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var canvasHeaderGrid = new Grid { ColumnSpacing = 8 };
        canvasHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        canvasHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        canvasHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _canvasHeaderLabel = DiagramTheme.MakeSectionLabel("Interactive Vector Canvas", this);
        Grid.SetColumn(_canvasHeaderLabel, 0);
        canvasHeaderGrid.Children.Add(_canvasHeaderLabel);

        _canvasSizeText = new TextBlock
        {
            FontFamily = DiagramTheme.MonospaceFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_canvasSizeText, 2);
        canvasHeaderGrid.Children.Add(_canvasSizeText);

        _canvasHeaderBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = canvasHeaderGrid
        };
        Grid.SetRow(_canvasHeaderBorder, 0);
        _canvasPane.Children.Add(_canvasHeaderBorder);

        _canvasScale = new ScaleTransform { ScaleX = 1.0, ScaleY = 1.0 };
        _diagramCanvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _canvasScale
        };
        _diagramCanvas.Tapped += (_, _) => SelectElement(null);

        _zoomHostGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        _zoomHostGrid.Children.Add(_diagramCanvas);

        _canvasScrollViewer = new ScrollViewer
        {
            Content = _zoomHostGrid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(_canvasScrollViewer, 1);
        _canvasPane.Children.Add(_canvasScrollViewer);

        Grid.SetColumn(_canvasPane, 2);
        _workspaceGrid.Children.Add(_canvasPane);

        Grid.SetRow(_workspaceGrid, 1);
        root.Children.Add(_workspaceGrid);

        // ==================== ROW 2: COMPACT BOTTOM INSPECTOR STRIP ====================
        var inspectorGrid = new Grid { ColumnSpacing = 10 };
        inspectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inspectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inspectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _inspectorTitle = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_inspectorTitle, 0);
        inspectorGrid.Children.Add(_inspectorTitle);

        _inspectorDetails = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_inspectorDetails, 1);
        inspectorGrid.Children.Add(_inspectorDetails);

        _btnClearSelection = DiagramTheme.MakeCompactIconButton("\uE711", "Clear selection");
        _btnClearSelection.Visibility = Visibility.Collapsed;
        _btnClearSelection.Click += (_, _) => SelectElement(null);
        Grid.SetColumn(_btnClearSelection, 2);
        inspectorGrid.Children.Add(_btnClearSelection);

        _inspectorBorder = new Border
        {
            Padding = new Thickness(12, 5, 12, 5),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = inspectorGrid
        };
        Grid.SetRow(_inspectorBorder, 2);
        root.Children.Add(_inspectorBorder);

        Content = root;

        ApplyTheme();
        ApplyViewMode(_viewMode);

        // CRITICAL WinUI 3 Rule: Explicitly parse/layout/render in constructor AND Loaded!
        ParseLayoutAndRenderImmediate();

        Loaded += (_, _) =>
        {
            ApplyTheme();
            ParseLayoutAndRenderImmediate();
        };

        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RenderCanvasFromLastValid();
        };

        GotFocus += (_, _) => _onActiveDocumentChanged(this, _lastValidDocument);
        PointerPressed += (_, _) => _onActiveDocumentChanged(this, _lastValidDocument);
    }

    public string TabId => _tabId;

    public string DiagramName => _diagramName;

    public DiagramDocument CurrentDocument => _lastValidDocument;

    public void LoadSource(string name, string code, string? savedDiagramId = null, string? diskFilePath = null)
    {
        _savedDiagramId = savedDiagramId;
        _diskFilePath = diskFilePath;
        _diagramName = string.IsNullOrWhiteSpace(name) ? "Untitled Diagram" : name.Trim();
        _selectedElementId = null;

        _suppressTitleChanged = true;
        _nameBox.Text = _diagramName;
        _suppressTitleChanged = false;

        _suppressEditorChanged = true;
        _editorBox.Text = code ?? string.Empty;
        _suppressEditorChanged = false;

        _codeMetaText.Text = string.IsNullOrEmpty(_diskFilePath) ? "Live auto-layout" : Path.GetFileName(_diskFilePath);
        ParseLayoutAndRenderImmediate();
    }

    public void InsertSnippet(DiagramSnippet snippet)
    {
        if (snippet is null) return;

        string current = _editorBox.Text ?? string.Empty;
        int caret = Math.Clamp(_editorBox.SelectionStart, 0, current.Length);
        string insertion = snippet.Code;

        // Ensure snippet begins on its own line cleanly
        bool needsLeadingNewline = caret > 0 && current[caret - 1] != '\n';
        string toInsert = (needsLeadingNewline ? "\n" : string.Empty) + insertion + "\n";

        string updated = current.Insert(caret, toInsert);
        _suppressEditorChanged = true;
        _editorBox.Text = updated;
        _editorBox.SelectionStart = caret + toInsert.Length;
        _editorBox.SelectionLength = 0;
        _suppressEditorChanged = false;

        ParseLayoutAndRenderImmediate();
    }

    public void CopySvgToClipboard()
    {
        bool isLight = DiagramTheme.IsLight(this);
        string svg = DiagramSvgExporter.ExportSvg(_lastValidLayout, isLight: isLight, showGrid: true);
        _context.Workbench.CopyToClipboard(svg);
        _context.Workbench.ShowNotification(
            "SVG Copied",
            $"Copied standalone SVG for '{_diagramName}' ({_lastValidLayout.Width:0}×{_lastValidLayout.Height:0}) to clipboard.",
            NotificationLevel.Success);
    }

    public async Task ExportSvgAsync()
    {
        try
        {
            bool isLight = DiagramTheme.IsLight(this);
            string svg = DiagramSvgExporter.ExportSvg(_lastValidLayout, isLight: isLight, showGrid: true);

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_diagramName)
            };
            // Single-dot extension ONLY!
            picker.FileTypeChoices.Add("Scalable Vector Graphics", new List<string> { ".svg" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            await File.WriteAllTextAsync(file.Path, svg, Encoding.UTF8);
            _context.Workbench.ShowNotification(
                "SVG Exported",
                $"Exported crisp vector diagram to {file.Name}.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DiagramStudio", "SVG export failed.", ex);
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public async Task SaveMmdAsAsync()
    {
        try
        {
            string code = _editorBox.Text ?? string.Empty;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_diagramName)
            };
            // Single-dot extensions ONLY!
            picker.FileTypeChoices.Add("Mermaid Diagram", new List<string> { ".mmd" });
            picker.FileTypeChoices.Add("Markdown Document", new List<string> { ".md" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            string contentToWrite = file.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                ? $"# {_diagramName}\n\n```mermaid\n{code.Trim()}\n```\n"
                : code;

            await File.WriteAllTextAsync(file.Path, contentToWrite, Encoding.UTF8);
            _diskFilePath = file.Path;
            _codeMetaText.Text = $"Saved {file.Name}";
            _context.Workbench.ShowNotification(
                "Diagram Saved",
                $"Saved Mermaid source to {file.Name}.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DiagramStudio", "Save .mmd failed.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public async Task SaveToLibraryOrDiskAsync()
    {
        string code = _editorBox.Text ?? string.Empty;
        try
        {
            if (!string.IsNullOrWhiteSpace(_diskFilePath))
            {
                await File.WriteAllTextAsync(_diskFilePath, code, Encoding.UTF8);
                _codeMetaText.Text = $"Saved {DateTime.Now:HH:mm:ss}";
                _context.Workbench.ShowNotification(
                    "File Saved",
                    $"Saved {Path.GetFileName(_diskFilePath)}.",
                    NotificationLevel.Success);
                return;
            }

            SavedDiagramItem saved = _store.SaveDiagram(_savedDiagramId, _diagramName, code, _lastValidDocument.Kind);
            _savedDiagramId = saved.Id;
            _codeMetaText.Text = $"Saved {DateTime.Now:HH:mm:ss}";
            _context.Workbench.ShowNotification(
                "Diagram Saved",
                $"Saved '{saved.Name}' to Diagram Studio library.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DiagramStudio", "Failed to save diagram.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void OnNameChanged()
    {
        if (_suppressTitleChanged) return;
        string trimmed = (_nameBox.Text ?? string.Empty).Trim();
        _diagramName = string.IsNullOrEmpty(trimmed) ? "Untitled Diagram" : trimmed;
        _onTabTitleChanged(_tabId, _diagramName);
    }

    private void OnEditorTextChanged()
    {
        if (_suppressEditorChanged) return;

        if (_debounceTimer is not null)
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
        else
        {
            ParseLayoutAndRenderImmediate();
        }
    }

    private void ParseLayoutAndRenderImmediate()
    {
        string source = _editorBox.Text ?? string.Empty;
        DiagramDocument parsed = MermaidParser.Parse(source);

        if (!parsed.HasErrors && parsed.HasContent)
        {
            _lastValidDocument = parsed;
            _lastValidLayout = DiagramLayoutEngine.ComputeLayout(parsed);

            // Clear selection if selected element no longer exists
            if (_selectedElementId is not null && !ElementExistsInLayout(_selectedElementId, _lastValidLayout))
            {
                _selectedElementId = null;
            }

            UpdateDiagnosticsBar(isError: false, parsed.MetricsSummary);
            RenderCanvasFromLastValid();
            _onActiveDocumentChanged(this, _lastValidDocument);
        }
        else
        {
            DiagramDiagnostic? firstErr = parsed.FirstError;
            string msg = firstErr is not null
                ? $"Line {firstErr.LineNumber}: {firstErr.Message}"
                : "Add at least one node, participant, or entity to render.";

            // Keep the last valid layout rendered on Canvas so typing doesn't flash blank!
            if (_lastValidLayout.Width <= 0)
            {
                _lastValidLayout = DiagramLayoutEngine.ComputeLayout(parsed);
                RenderCanvasFromLastValid();
            }

            UpdateDiagnosticsBar(isError: true, $"{msg} (preserving last valid render)");
        }
    }

    private void RenderCanvasFromLastValid()
    {
        DiagramCanvasRenderer.Render(
            _diagramCanvas,
            _lastValidLayout,
            this,
            _selectedElementId,
            SelectElement);

        ApplyZoomDimensions();
        _canvasSizeText.Text = $"{_lastValidLayout.Width:0} × {_lastValidLayout.Height:0} px";
        UpdateInspectorStrip();
    }

    private void SelectElement(string? elementId)
    {
        if (string.Equals(_selectedElementId, elementId, StringComparison.Ordinal))
        {
            _selectedElementId = null;
        }
        else
        {
            _selectedElementId = elementId;
        }

        RenderCanvasFromLastValid();
    }

    private void SetZoom(double newZoom)
    {
        _zoom = Math.Clamp(Math.Round(newZoom, 2), MinZoom, MaxZoom);
        _zoomLabel.Text = $"{Math.Round(_zoom * 100):0}%";
        ApplyZoomDimensions();
    }

    private void FitToViewport()
    {
        double vw = _canvasScrollViewer.ViewportWidth;
        double vh = _canvasScrollViewer.ViewportHeight;
        if (vw < 80 || vh < 80 || _lastValidLayout.Width <= 0 || _lastValidLayout.Height <= 0)
        {
            SetZoom(1.0);
            return;
        }

        double scaleX = (vw - 24.0) / _lastValidLayout.Width;
        double scaleY = (vh - 24.0) / _lastValidLayout.Height;
        double fitZoom = Math.Clamp(Math.Min(scaleX, scaleY), MinZoom, 1.5);
        SetZoom(fitZoom);
    }

    private void ApplyZoomDimensions()
    {
        _canvasScale.ScaleX = _zoom;
        _canvasScale.ScaleY = _zoom;
        _zoomHostGrid.Width = Math.Ceiling(_diagramCanvas.Width * _zoom);
        _zoomHostGrid.Height = Math.Ceiling(_diagramCanvas.Height * _zoom);
    }

    private void UpdateDiagnosticsBar(bool isError, string message)
    {
        _diagText.Text = message;
        if (isError)
        {
            _diagIcon.Glyph = "\uE783";
            _diagIcon.Foreground = DiagramTheme.ErrorForeground(this);
            _diagText.Foreground = DiagramTheme.ErrorForeground(this);
            _diagnosticsBar.Background = DiagramTheme.ErrorBackground(this);
        }
        else
        {
            _diagIcon.Glyph = "\uE73E";
            _diagIcon.Foreground = DiagramTheme.SuccessForeground(this);
            _diagText.Foreground = DiagramTheme.SuccessForeground(this);
            _diagnosticsBar.Background = DiagramTheme.SuccessBackground(this);
        }
    }

    private void UpdateInspectorStrip()
    {
        if (string.IsNullOrEmpty(_selectedElementId))
        {
            _inspectorTitle.Text = _lastValidDocument.KindDisplayName;
            _inspectorDetails.Text = "Click any node, participant, or entity on the canvas to highlight and inspect its connections.";
            _btnClearSelection.Visibility = Visibility.Collapsed;
            return;
        }

        _btnClearSelection.Visibility = Visibility.Visible;

        switch (_lastValidLayout.Kind)
        {
            case DiagramKind.Flowchart:
            {
                LayoutNode? node = _lastValidLayout.Nodes.FirstOrDefault(n =>
                    string.Equals(n.Id, _selectedElementId, StringComparison.Ordinal));
                if (node is null)
                {
                    _selectedElementId = null;
                    UpdateInspectorStrip();
                    return;
                }

                var outgoing = _lastValidLayout.Edges
                    .Where(e => string.Equals(e.FromId, node.Id, StringComparison.Ordinal))
                    .Select(e => string.IsNullOrWhiteSpace(e.Label) ? $"→ {e.ToId}" : $"→[{e.Label}] {e.ToId}")
                    .ToList();
                var incoming = _lastValidLayout.Edges
                    .Where(e => string.Equals(e.ToId, node.Id, StringComparison.Ordinal))
                    .Select(e => string.IsNullOrWhiteSpace(e.Label) ? $"← {e.FromId}" : $"←[{e.Label}] {e.FromId}")
                    .ToList();

                _inspectorTitle.Text = $"Selected: {node.Label.Replace('\n', ' ')} ({node.Id} · {node.Shape})";
                string inText = incoming.Count > 0 ? $"In({incoming.Count}): {string.Join(", ", incoming)}" : "In(0)";
                string outText = outgoing.Count > 0 ? $"Out({outgoing.Count}): {string.Join(", ", outgoing)}" : "Out(0)";
                _inspectorDetails.Text = $"{inText}   |   {outText}";
                break;
            }
            case DiagramKind.Sequence:
            {
                LayoutSequenceLifeline? ll = _lastValidLayout.SequenceLifelines.FirstOrDefault(p =>
                    string.Equals(p.ParticipantId, _selectedElementId, StringComparison.Ordinal));
                if (ll is null)
                {
                    _selectedElementId = null;
                    UpdateInspectorStrip();
                    return;
                }

                int sent = _lastValidLayout.SequenceArrows.Count(a => !a.IsNote && string.Equals(a.FromId, ll.ParticipantId, StringComparison.Ordinal));
                int recv = _lastValidLayout.SequenceArrows.Count(a => !a.IsNote && string.Equals(a.ToId, ll.ParticipantId, StringComparison.Ordinal));
                _inspectorTitle.Text = $"Participant: {ll.Label} ({ll.ParticipantId})";
                _inspectorDetails.Text = $"Sent: {sent} messages   |   Received: {recv} messages";
                break;
            }
            case DiagramKind.EntityRelationship:
            {
                LayoutErBox? box = _lastValidLayout.ErBoxes.FirstOrDefault(b =>
                    string.Equals(b.Name, _selectedElementId, StringComparison.OrdinalIgnoreCase));
                if (box is null)
                {
                    _selectedElementId = null;
                    UpdateInspectorStrip();
                    return;
                }

                var links = _lastValidLayout.ErLinks
                    .Where(l => string.Equals(l.Left, box.Name, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(l.Right, box.Name, StringComparison.OrdinalIgnoreCase))
                    .Select(l => $"{l.Left} {l.Cardinality} {l.Right} ({l.Label})")
                    .ToList();

                int pks = box.Attributes.Count(a => a.IsPrimaryKey);
                int fks = box.Attributes.Count(a => a.IsForeignKey);
                _inspectorTitle.Text = $"Entity: {box.Name} ({box.Attributes.Count} cols · {pks} PK · {fks} FK)";
                _inspectorDetails.Text = links.Count > 0 ? string.Join("   |   ", links) : "No relationships";
                break;
            }
        }
    }

    private static bool ElementExistsInLayout(string id, DiagramLayoutResult layout) => layout.Kind switch
    {
        DiagramKind.Sequence => layout.SequenceLifelines.Any(p => string.Equals(p.ParticipantId, id, StringComparison.Ordinal)),
        DiagramKind.EntityRelationship => layout.ErBoxes.Any(b => string.Equals(b.Name, id, StringComparison.OrdinalIgnoreCase)),
        _ => layout.Nodes.Any(n => string.Equals(n.Id, id, StringComparison.Ordinal))
    };

    private Button MakeModePill(string label, DiagramViewMode mode)
    {
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold
            },
            Padding = new Thickness(9, 3, 9, 3),
            MinHeight = 25,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0)
        };
        btn.Click += (_, _) => ApplyViewMode(mode);
        return btn;
    }

    private void ApplyViewMode(DiagramViewMode mode)
    {
        _viewMode = mode;
        switch (mode)
        {
            case DiagramViewMode.Split:
                _codeCol.Width = new GridLength(0.9, GridUnitType.Star);
                _dividerCol.Width = GridLength.Auto;
                _canvasCol.Width = new GridLength(1.3, GridUnitType.Star);
                _codePane.Visibility = Visibility.Visible;
                _centerDivider.Visibility = Visibility.Visible;
                _canvasPane.Visibility = Visibility.Visible;
                break;
            case DiagramViewMode.Code:
                _codeCol.Width = new GridLength(1, GridUnitType.Star);
                _dividerCol.Width = new GridLength(0);
                _canvasCol.Width = new GridLength(0);
                _codePane.Visibility = Visibility.Visible;
                _centerDivider.Visibility = Visibility.Collapsed;
                _canvasPane.Visibility = Visibility.Collapsed;
                break;
            case DiagramViewMode.Canvas:
                _codeCol.Width = new GridLength(0);
                _dividerCol.Width = new GridLength(0);
                _canvasCol.Width = new GridLength(1, GridUnitType.Star);
                _codePane.Visibility = Visibility.Collapsed;
                _centerDivider.Visibility = Visibility.Collapsed;
                _canvasPane.Visibility = Visibility.Visible;
                break;
        }

        UpdateModePillStyles();
    }

    private void UpdateModePillStyles()
    {
        StyleModePill(_btnModeSplit, _viewMode == DiagramViewMode.Split);
        StyleModePill(_btnModeCode, _viewMode == DiagramViewMode.Code);
        StyleModePill(_btnModeCanvas, _viewMode == DiagramViewMode.Canvas);
    }

    private void StyleModePill(Button btn, bool active)
    {
        btn.Background = active
            ? DiagramTheme.SegmentActiveBackground(this)
            : new SolidColorBrush(Colors.Transparent);

        if (btn.Content is TextBlock tb)
        {
            tb.Foreground = active
                ? DiagramTheme.SegmentActiveForeground(this)
                : DiagramTheme.SecondaryText(this);
        }
    }

    private void ApplyTheme()
    {
        _toolbarBorder.Background = DiagramTheme.PageBackground(this);
        _toolbarBorder.BorderBrush = DiagramTheme.DividerBrush(this);

        _modeBorder.Background = DiagramTheme.SubtleSurface(this);
        _modeBorder.BorderBrush = DiagramTheme.CardBorder(this);
        UpdateModePillStyles();

        _codeHeaderBorder.Background = DiagramTheme.SubtleSurface(this);
        _codeHeaderBorder.BorderBrush = DiagramTheme.DividerBrush(this);
        _codeHeaderLabel.Foreground = DiagramTheme.SecondaryText(this);
        _codeMetaText.Foreground = DiagramTheme.SecondaryText(this);
        _editorBox.Background = DiagramTheme.CodeSurface(this);
        _diagnosticsBar.BorderBrush = DiagramTheme.DividerBrush(this);

        _centerDivider.Background = DiagramTheme.DividerBrush(this);

        _canvasHeaderBorder.Background = DiagramTheme.SubtleSurface(this);
        _canvasHeaderBorder.BorderBrush = DiagramTheme.DividerBrush(this);
        _canvasHeaderLabel.Foreground = DiagramTheme.SecondaryText(this);
        _canvasSizeText.Foreground = DiagramTheme.SecondaryText(this);
        _canvasScrollViewer.Background = DiagramTheme.CanvasBackground(this);

        _inspectorBorder.Background = DiagramTheme.PageBackground(this);
        _inspectorBorder.BorderBrush = DiagramTheme.DividerBrush(this);
        _inspectorTitle.Foreground = DiagramTheme.PrimaryText(this);
        _inspectorDetails.Foreground = DiagramTheme.SecondaryText(this);

        bool hasErr = _diagIcon.Glyph == "\uE783";
        if (!string.IsNullOrEmpty(_diagText.Text))
        {
            UpdateDiagnosticsBar(hasErr, _diagText.Text);
        }
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (char c in (name ?? "diagram").Trim())
        {
            sb.Append(invalid.Contains(c) ? '-' : c);
        }
        string clean = sb.ToString().Trim();
        return string.IsNullOrEmpty(clean) ? "diagram" : clean;
    }
}

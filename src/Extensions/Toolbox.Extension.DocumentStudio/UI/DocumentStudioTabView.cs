using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DocumentStudio.Core;
using Toolbox.Extension.DocumentStudio.Ocr;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DocumentStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 main workspace for Document Studio with 3 modes:
/// Generate (PDF/DOCX/XLSX), Extract &amp; OCR, and Jobs &amp; History.
/// </summary>
internal sealed class DocumentStudioTabView : Grid
{
    private readonly IExtensionContext _context;
    private readonly DocumentJobQueue _jobQueue;
    private readonly Action<string> _onOutputRecorded;
    private readonly Action _onStatusChanged;

    private DocumentStudioMode _currentMode = DocumentStudioMode.Generate;
    private DocumentKind _generateKind = DocumentKind.Pdf;

    // Top mode switcher
    private readonly Button _modeGenerateBtn;
    private readonly Button _modeExtractBtn;
    private readonly Button _modeJobsBtn;
    private readonly Grid _generatePanel;
    private readonly Grid _extractPanel;
    private readonly Grid _jobsPanel;

    // Generate controls
    private readonly Button _fmtPdfBtn;
    private readonly Button _fmtDocxBtn;
    private readonly Button _fmtXlsxBtn;
    private readonly ComboBox _templateCombo;
    private readonly TextBox _docTitleBox;
    private readonly TextBox _markdownEditor;
    private readonly StackPanel _outlinePreviewPanel;
    private readonly Grid _docEditorHost;
    private readonly Grid _xlsxEditorHost;
    private readonly StackPanel _sheetTabsPanel;
    private readonly TextBox _sheetNameBox;
    private readonly TextBox _sheetCsvEditor;
    private readonly StackPanel _sheetPreviewPanel;
    private readonly Border _generatedBanner;
    private readonly TextBlock _generatedPathText;
    private string? _lastGeneratedPath;
    private DocumentKind _lastGeneratedKind;

    private readonly List<(string Name, string Csv)> _sheets = new();
    private int _activeSheetIndex;
    private bool _suppressEditorEvents;

    // Extract controls
    private readonly TextBox _extractPathBox;
    private readonly ComboBox _extractMethodCombo;
    private readonly ComboBox _ocrLangCombo;
    private readonly Button _extractRunBtn;
    private readonly Button _extractCancelBtn;
    private readonly ProgressBar _extractProgress;
    private readonly TextBlock _extractStatusText;
    private readonly Border _extractWarningsBorder;
    private readonly TextBlock _extractWarningsText;
    private readonly TextBlock _extractMetricsText;
    private readonly ComboBox _extractPageCombo;
    private readonly TextBox _extractTextOutput;
    private readonly StackPanel _extractTablesPanel;
    private string? _activeExtractJobId;
    private ExtractionResult? _lastExtraction;

    // Jobs controls
    private readonly StackPanel _jobsListPanel;
    private readonly TextBlock _jobsSummaryText;

    public DocumentStudioTabView(
        IExtensionContext context,
        DocumentJobQueue jobQueue,
        Action<string> onOutputRecorded,
        Action onStatusChanged)
    {
        _context = context;
        _jobQueue = jobQueue;
        _onOutputRecorded = onOutputRecorded;
        _onStatusChanged = onStatusChanged;

        Background = DocumentStudioTheme.PageBackground(this);
        ActualThemeChanged += (_, _) => Background = DocumentStudioTheme.PageBackground(this);

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header bar
        var headerGrid = new Grid
        {
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = DocumentStudioTheme.DividerBrush(this)
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(DocumentStudioTheme.MakeIcon("\uE8A5", 16, DocumentStudioTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Document Studio",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(DocumentStudioTheme.MakePillBadge("PDF · DOCX · XLSX · OCR", this));
        Grid.SetColumn(titleStack, 0);
        headerGrid.Children.Add(titleStack);

        var modeBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _modeGenerateBtn = DocumentStudioTheme.MakeIconTextButton("\uE70F", "Generate");
        _modeExtractBtn = DocumentStudioTheme.MakeIconTextButton("\uE8E5", "Extract & OCR");
        _modeJobsBtn = DocumentStudioTheme.MakeIconTextButton("\uE81C", "Jobs & History");
        _modeGenerateBtn.Click += (_, _) => SwitchMode(DocumentStudioMode.Generate);
        _modeExtractBtn.Click += (_, _) => SwitchMode(DocumentStudioMode.Extract);
        _modeJobsBtn.Click += (_, _) => SwitchMode(DocumentStudioMode.Jobs);
        modeBar.Children.Add(_modeGenerateBtn);
        modeBar.Children.Add(_modeExtractBtn);
        modeBar.Children.Add(_modeJobsBtn);
        Grid.SetColumn(modeBar, 1);
        headerGrid.Children.Add(modeBar);

        Grid.SetRow(headerGrid, 0);
        Children.Add(headerGrid);

        // Initialize mode panels
        _generatePanel = BuildGeneratePanel(
            out _fmtPdfBtn, out _fmtDocxBtn, out _fmtXlsxBtn,
            out _templateCombo, out _docTitleBox,
            out _docEditorHost, out _markdownEditor, out _outlinePreviewPanel,
            out _xlsxEditorHost, out _sheetTabsPanel, out _sheetNameBox, out _sheetCsvEditor, out _sheetPreviewPanel,
            out _generatedBanner, out _generatedPathText);

        _extractPanel = BuildExtractPanel(
            out _extractPathBox, out _extractMethodCombo, out _ocrLangCombo,
            out _extractRunBtn, out _extractCancelBtn, out _extractProgress, out _extractStatusText,
            out _extractWarningsBorder, out _extractWarningsText, out _extractMetricsText,
            out _extractPageCombo, out _extractTextOutput, out _extractTablesPanel);

        _jobsPanel = BuildJobsPanel(out _jobsListPanel, out _jobsSummaryText);

        var bodyHost = new Grid();
        bodyHost.Children.Add(_generatePanel);
        bodyHost.Children.Add(_extractPanel);
        bodyHost.Children.Add(_jobsPanel);
        Grid.SetRow(bodyHost, 1);
        Children.Add(bodyHost);

        _jobQueue.JobUpdated += OnJobUpdated;
        Unloaded += (_, _) => _jobQueue.JobUpdated -= OnJobUpdated;

        // Load default template and perform explicit initial render
        LoadTemplate(DocumentTemplates.All[0]);
        SwitchMode(DocumentStudioMode.Generate);
        RefreshJobsList();

        Loaded += (_, _) =>
        {
            RenderGeneratePreview();
            RefreshJobsList();
        };
    }

    public void SwitchMode(DocumentStudioMode mode)
    {
        _currentMode = mode;
        _generatePanel.Visibility = mode == DocumentStudioMode.Generate ? Visibility.Visible : Visibility.Collapsed;
        _extractPanel.Visibility = mode == DocumentStudioMode.Extract ? Visibility.Visible : Visibility.Collapsed;
        _jobsPanel.Visibility = mode == DocumentStudioMode.Jobs ? Visibility.Visible : Visibility.Collapsed;

        HighlightButton(_modeGenerateBtn, mode == DocumentStudioMode.Generate);
        HighlightButton(_modeExtractBtn, mode == DocumentStudioMode.Extract);
        HighlightButton(_modeJobsBtn, mode == DocumentStudioMode.Jobs);

        if (mode == DocumentStudioMode.Jobs)
        {
            RefreshJobsList();
        }
    }

    public void LoadTemplate(DocumentTemplate template)
    {
        _suppressEditorEvents = true;
        try
        {
            _docTitleBox.Text = template.DocumentTitle;

            for (int i = 0; i < DocumentTemplates.All.Count; i++)
            {
                if (DocumentTemplates.All[i].Id == template.Id)
                {
                    _templateCombo.SelectedIndex = i;
                    break;
                }
            }

            if (template.DefaultKind == DocumentKind.Xlsx)
            {
                _sheets.Clear();
                foreach ((string name, string csv) in template.WorkbookSheets)
                {
                    _sheets.Add((name, csv.TrimEnd()));
                }
                if (_sheets.Count == 0)
                {
                    _sheets.Add(("Sheet1", "ColumnA,ColumnB\nValue1,100"));
                }
                _activeSheetIndex = 0;
                LoadActiveSheetIntoEditors();
                SetGenerateFormat(DocumentKind.Xlsx);
            }
            else
            {
                _markdownEditor.Text = template.MarkdownContent.TrimEnd();
                if (_sheets.Count == 0)
                {
                    _sheets.Add(("Sheet1", "Item,Qty,Price,Active,Date\nWidget,10,24.5,true,2026-11-29"));
                    _activeSheetIndex = 0;
                    LoadActiveSheetIntoEditors();
                }
                SetGenerateFormat(template.DefaultKind);
            }
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        RenderGeneratePreview();
        SwitchMode(DocumentStudioMode.Generate);
    }

    public void StartExtractForFile(string filePath, ExtractionMethod method = ExtractionMethod.Auto)
    {
        _extractPathBox.Text = filePath;
        int idx = method switch
        {
            ExtractionMethod.PdfTextLayer => 1,
            ExtractionMethod.DocxOpenXml or ExtractionMethod.XlsxOpenXml => 2,
            ExtractionMethod.WindowsOcr => 3,
            _ => 0
        };
        _extractMethodCombo.SelectedIndex = idx;
        SwitchMode(DocumentStudioMode.Extract);
        _ = RunExtractionAsync();
    }

    private void SetGenerateFormat(DocumentKind kind)
    {
        _generateKind = kind;
        HighlightButton(_fmtPdfBtn, kind == DocumentKind.Pdf);
        HighlightButton(_fmtDocxBtn, kind == DocumentKind.Docx);
        HighlightButton(_fmtXlsxBtn, kind == DocumentKind.Xlsx);

        bool isXlsx = kind == DocumentKind.Xlsx;
        _docEditorHost.Visibility = isXlsx ? Visibility.Collapsed : Visibility.Visible;
        _xlsxEditorHost.Visibility = isXlsx ? Visibility.Visible : Visibility.Collapsed;

        RenderGeneratePreview();
    }

    private void HighlightButton(Button btn, bool active)
    {
        btn.BorderBrush = active
            ? DocumentStudioTheme.AccentBrush(this)
            : DocumentStudioTheme.CardBorder(this);
        btn.BorderThickness = new Thickness(active ? 2 : 1);
    }

    private Grid BuildGeneratePanel(
        out Button fmtPdfBtn,
        out Button fmtDocxBtn,
        out Button fmtXlsxBtn,
        out ComboBox templateCombo,
        out TextBox docTitleBox,
        out Grid docEditorHost,
        out TextBox markdownEditor,
        out StackPanel outlinePreviewPanel,
        out Grid xlsxEditorHost,
        out StackPanel sheetTabsPanel,
        out TextBox sheetNameBox,
        out TextBox sheetCsvEditor,
        out StackPanel sheetPreviewPanel,
        out Border generatedBanner,
        out TextBlock generatedPathText)
    {
        var grid = new Grid { Padding = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top toolbar
        var toolbar = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };

        var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row1.Children.Add(DocumentStudioTheme.MakeSectionLabel("Format", this));
        fmtPdfBtn = DocumentStudioTheme.MakeChipButton("PDF", "Generate PDF 1.4 (Type1 Helvetica)");
        fmtDocxBtn = DocumentStudioTheme.MakeChipButton("DOCX", "Generate WordprocessingML (.docx)");
        fmtXlsxBtn = DocumentStudioTheme.MakeChipButton("XLSX", "Generate SpreadsheetML (.xlsx)");
        fmtPdfBtn.Click += (_, _) => SetGenerateFormat(DocumentKind.Pdf);
        fmtDocxBtn.Click += (_, _) => SetGenerateFormat(DocumentKind.Docx);
        fmtXlsxBtn.Click += (_, _) => SetGenerateFormat(DocumentKind.Xlsx);
        row1.Children.Add(fmtPdfBtn);
        row1.Children.Add(fmtDocxBtn);
        row1.Children.Add(fmtXlsxBtn);

        row1.Children.Add(new TextBlock { Text = "  Template:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        templateCombo = new ComboBox { MinWidth = 200 };
        foreach (DocumentTemplate t in DocumentTemplates.All)
        {
            templateCombo.Items.Add(t.Name);
        }
        templateCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEditorEvents) return;
            int idx = _templateCombo.SelectedIndex;
            if (idx >= 0 && idx < DocumentTemplates.All.Count)
            {
                LoadTemplate(DocumentTemplates.All[idx]);
            }
        };
        row1.Children.Add(templateCombo);

        var generateBtn = DocumentStudioTheme.MakeIconTextButton("\uE74E", "Generate...", accent: true, tooltip: "Choose output path and generate document");
        generateBtn.Click += (_, _) => _ = GenerateDocumentAsync();
        row1.Children.Add(generateBtn);
        toolbar.Children.Add(row1);

        var row2 = new Grid { ColumnSpacing = 8 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var titleLbl = new TextBlock { Text = "Title:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        Grid.SetColumn(titleLbl, 0);
        row2.Children.Add(titleLbl);

        docTitleBox = new TextBox { PlaceholderText = "Document title..." };
        docTitleBox.TextChanged += (_, _) =>
        {
            if (!_suppressEditorEvents) RenderGeneratePreview();
        };
        Grid.SetColumn(docTitleBox, 1);
        row2.Children.Add(docTitleBox);
        toolbar.Children.Add(row2);

        Grid.SetRow(toolbar, 0);
        grid.Children.Add(toolbar);

        // Editor area (PDF/DOCX split)
        docEditorHost = new Grid { ColumnSpacing = 12 };
        docEditorHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        docEditorHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var leftDoc = new Grid { RowSpacing = 6 };
        leftDoc.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftDoc.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var mdLabel = DocumentStudioTheme.MakeSectionLabel("Blocks (# Heading, - Bullet, | Table |, --- Page Break)", this);
        Grid.SetRow(mdLabel, 0);
        leftDoc.Children.Add(mdLabel);

        markdownEditor = DocumentStudioTheme.MakeMonospaceEditor("Enter # headings, paragraphs, - bullets, or | col1 | col2 | tables...");
        markdownEditor.TextChanged += (_, _) =>
        {
            if (!_suppressEditorEvents) RenderGeneratePreview();
        };
        Grid.SetRow(markdownEditor, 1);
        leftDoc.Children.Add(markdownEditor);
        Grid.SetColumn(leftDoc, 0);
        docEditorHost.Children.Add(leftDoc);

        var rightDoc = new Grid { RowSpacing = 6 };
        rightDoc.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightDoc.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var outlineLbl = DocumentStudioTheme.MakeSectionLabel("Live Outline Preview", this);
        Grid.SetRow(outlineLbl, 0);
        rightDoc.Children.Add(outlineLbl);

        outlinePreviewPanel = new StackPanel { Spacing = 6 };
        var outlineScroll = new ScrollViewer
        {
            Content = outlinePreviewPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var outlineCard = DocumentStudioTheme.MakeCard(this, outlineScroll);
        Grid.SetRow(outlineCard, 1);
        rightDoc.Children.Add(outlineCard);
        Grid.SetColumn(rightDoc, 1);
        docEditorHost.Children.Add(rightDoc);

        // XLSX Editor area
        xlsxEditorHost = new Grid { RowSpacing = 8, Visibility = Visibility.Collapsed };
        xlsxEditorHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        xlsxEditorHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var sheetBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sheetTabsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        sheetBar.Children.Add(sheetTabsPanel);

        var addSheetBtn = DocumentStudioTheme.MakeChipButton("+ Sheet", "Add a new worksheet");
        addSheetBtn.Click += (_, _) => AddNewSheet();
        sheetBar.Children.Add(addSheetBtn);

        sheetNameBox = new TextBox { PlaceholderText = "Sheet name", MinWidth = 140 };
        sheetNameBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _activeSheetIndex < 0 || _activeSheetIndex >= _sheets.Count) return;
            _sheets[_activeSheetIndex] = (_sheetNameBox.Text, _sheets[_activeSheetIndex].Csv);
            RenderSheetTabs();
        };
        sheetBar.Children.Add(sheetNameBox);

        Grid.SetRow(sheetBar, 0);
        xlsxEditorHost.Children.Add(sheetBar);

        var xlsxSplit = new Grid { ColumnSpacing = 12 };
        xlsxSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        xlsxSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var csvBoxContainer = new Grid { RowSpacing = 6 };
        csvBoxContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        csvBoxContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var csvLbl = DocumentStudioTheme.MakeSectionLabel("CSV / TSV Grid Input (first row = frozen bold header)", this);
        Grid.SetRow(csvLbl, 0);
        csvBoxContainer.Children.Add(csvLbl);

        sheetCsvEditor = DocumentStudioTheme.MakeMonospaceEditor("Paste CSV or TSV rows...");
        sheetCsvEditor.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _activeSheetIndex < 0 || _activeSheetIndex >= _sheets.Count) return;
            _sheets[_activeSheetIndex] = (_sheets[_activeSheetIndex].Name, _sheetCsvEditor.Text);
            RenderGeneratePreview();
        };
        Grid.SetRow(sheetCsvEditor, 1);
        csvBoxContainer.Children.Add(sheetCsvEditor);
        Grid.SetColumn(csvBoxContainer, 0);
        xlsxSplit.Children.Add(csvBoxContainer);

        var previewContainer = new Grid { RowSpacing = 6 };
        previewContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var sheetPrevLbl = DocumentStudioTheme.MakeSectionLabel("Typed Cell Preview", this);
        Grid.SetRow(sheetPrevLbl, 0);
        previewContainer.Children.Add(sheetPrevLbl);

        sheetPreviewPanel = new StackPanel { Spacing = 4 };
        var sheetPrevScroll = new ScrollViewer
        {
            Content = sheetPreviewPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var sheetPrevCard = DocumentStudioTheme.MakeCard(this, sheetPrevScroll);
        Grid.SetRow(sheetPrevCard, 1);
        previewContainer.Children.Add(sheetPrevCard);
        Grid.SetColumn(previewContainer, 1);
        xlsxSplit.Children.Add(previewContainer);

        Grid.SetRow(xlsxSplit, 1);
        xlsxEditorHost.Children.Add(xlsxSplit);

        var editorHostWrapper = new Grid();
        editorHostWrapper.Children.Add(docEditorHost);
        editorHostWrapper.Children.Add(xlsxEditorHost);
        Grid.SetRow(editorHostWrapper, 1);
        grid.Children.Add(editorHostWrapper);

        // Generated output banner
        var bannerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        bannerRow.Children.Add(DocumentStudioTheme.MakeIcon("\uE73E", 14, DocumentStudioTheme.SuccessForeground(this)));
        generatedPathText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        bannerRow.Children.Add(generatedPathText);

        var openBtn = DocumentStudioTheme.MakeIconTextButton("\uE8A7", "Open");
        openBtn.Click += (_, _) => OpenGeneratedFile();
        var revealBtn = DocumentStudioTheme.MakeIconTextButton("\uE8B7", "Reveal in File Explorer");
        revealBtn.Click += (_, _) => RevealGeneratedInExplorer();
        var extractBackBtn = DocumentStudioTheme.MakeIconTextButton("\uE8E5", "Extract Back");
        extractBackBtn.Click += (_, _) => ExtractBackGenerated();

        bannerRow.Children.Add(openBtn);
        bannerRow.Children.Add(revealBtn);
        bannerRow.Children.Add(extractBackBtn);

        generatedBanner = new Border
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(6),
            Background = DocumentStudioTheme.SuccessBackground(this),
            BorderBrush = DocumentStudioTheme.SuccessForeground(this),
            BorderThickness = new Thickness(1),
            Child = bannerRow
        };
        Grid.SetRow(generatedBanner, 2);
        grid.Children.Add(generatedBanner);

        return grid;
    }

    private void RenderGeneratePreview()
    {
        if (_generateKind == DocumentKind.Xlsx)
        {
            RenderSheetTabs();
            _sheetPreviewPanel.Children.Clear();
            if (_activeSheetIndex >= 0 && _activeSheetIndex < _sheets.Count)
            {
                SheetSpec sheet = MarkdownBlockParser.ParseDelimitedSheet(
                    _sheets[_activeSheetIndex].Name,
                    _sheets[_activeSheetIndex].Csv);

                _sheetPreviewPanel.Children.Add(new TextBlock
                {
                    Text = $"{sheet.Name} · {sheet.Rows.Count} row(s)",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4)
                });

                int maxRows = Math.Min(sheet.Rows.Count, 30);
                for (int r = 0; r < maxRows; r++)
                {
                    var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    foreach (SheetCell cell in sheet.Rows[r])
                    {
                        string text = string.IsNullOrEmpty(cell.DisplayText) ? "—" : cell.DisplayText;
                        var tb = new TextBlock
                        {
                            Text = text,
                            FontSize = 11.5,
                            FontFamily = DocumentStudioTheme.MonospaceFont,
                            FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                            MinWidth = 85,
                            MaxWidth = 180,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        rowPanel.Children.Add(tb);
                    }
                    _sheetPreviewPanel.Children.Add(rowPanel);
                }
            }
            return;
        }

        _outlinePreviewPanel.Children.Clear();
        DocumentSpec spec = MarkdownBlockParser.ParseDocument(_docTitleBox.Text, "Document Studio", _markdownEditor.Text);
        _outlinePreviewPanel.Children.Add(new TextBlock
        {
            Text = $"{spec.Title} · {spec.Blocks.Count} block(s)",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DocumentStudioTheme.AccentText(this)
        });

        if (_generateKind == DocumentKind.Pdf)
        {
            _outlinePreviewPanel.Children.Add(new TextBlock
            {
                Text = "PDF 1.4 Type1 Helvetica · WinAnsi encoding (non-WinAnsi chars map to '?')",
                FontSize = 11,
                Foreground = DocumentStudioTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
        }

        foreach (DocumentBlock block in spec.Blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                    _outlinePreviewPanel.Children.Add(new TextBlock
                    {
                        Text = $"H{h.Level}: {h.Text}",
                        FontSize = h.Level == 1 ? 13.5 : 12,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap
                    });
                    break;
                case ParagraphBlock p:
                    _outlinePreviewPanel.Children.Add(new TextBlock
                    {
                        Text = p.Text,
                        FontSize = 11.5,
                        Foreground = DocumentStudioTheme.SecondaryText(this),
                        TextWrapping = TextWrapping.Wrap,
                        MaxLines = 2
                    });
                    break;
                case BulletListBlock b:
                    _outlinePreviewPanel.Children.Add(new TextBlock
                    {
                        Text = $"• Bullet list ({b.Items.Count} item(s))",
                        FontSize = 11.5,
                        Foreground = DocumentStudioTheme.InfoForeground(this)
                    });
                    break;
                case TableBlock t:
                    _outlinePreviewPanel.Children.Add(new TextBlock
                    {
                        Text = $"[Table] {t.Headers.Count} col(s) × {t.Rows.Count} row(s)",
                        FontSize = 11.5,
                        Foreground = DocumentStudioTheme.SuccessForeground(this)
                    });
                    break;
                case PageBreakBlock:
                    _outlinePreviewPanel.Children.Add(new TextBlock
                    {
                        Text = "─── Page Break ───",
                        FontSize = 11,
                        Foreground = DocumentStudioTheme.WarningForeground(this)
                    });
                    break;
            }
        }
    }

    private void RenderSheetTabs()
    {
        _sheetTabsPanel.Children.Clear();
        for (int i = 0; i < _sheets.Count; i++)
        {
            int captured = i;
            string name = string.IsNullOrWhiteSpace(_sheets[i].Name) ? $"Sheet{i + 1}" : _sheets[i].Name;
            Button chip = DocumentStudioTheme.MakeChipButton(name);
            HighlightButton(chip, i == _activeSheetIndex);
            chip.Click += (_, _) =>
            {
                _activeSheetIndex = captured;
                LoadActiveSheetIntoEditors();
                RenderGeneratePreview();
            };
            _sheetTabsPanel.Children.Add(chip);
        }
    }

    private void LoadActiveSheetIntoEditors()
    {
        if (_activeSheetIndex < 0 || _activeSheetIndex >= _sheets.Count) return;
        _suppressEditorEvents = true;
        try
        {
            _sheetNameBox.Text = _sheets[_activeSheetIndex].Name;
            _sheetCsvEditor.Text = _sheets[_activeSheetIndex].Csv;
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    private void AddNewSheet()
    {
        _sheets.Add(($"Sheet{_sheets.Count + 1}", "Column1,Column2\nSample,42"));
        _activeSheetIndex = _sheets.Count - 1;
        LoadActiveSheetIntoEditors();
        RenderGeneratePreview();
    }

    private async Task GenerateDocumentAsync()
    {
        string ext = _generateKind switch
        {
            DocumentKind.Pdf => ".pdf",
            DocumentKind.Docx => ".docx",
            DocumentKind.Xlsx => ".xlsx",
            _ => ".pdf"
        };

        string suggestedName = SanitizeFileName(_docTitleBox.Text);
        if (string.IsNullOrWhiteSpace(suggestedName)) suggestedName = "document";

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        picker.FileTypeChoices.Add($"{_generateKind.ToString().ToUpperInvariant()} Document", [ext]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;

        string outputPath = file.Path;
        DocumentKind kind = _generateKind;
        string title = _docTitleBox.Text;
        string md = _markdownEditor.Text;
        var sheetsCopy = _sheets.ToList();

        var job = new DocumentJob
        {
            Kind = DocumentJobKind.Generate,
            Title = $"Generate {Path.GetFileName(outputPath)}",
            TargetKind = kind,
            ResultPath = outputPath
        };

        List<string> warnings = new();

        DocumentJob completed = await _jobQueue.EnqueueAsync(job, (progress, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            progress.Report((25, $"Building {kind.ToString().ToUpperInvariant()}..."));

            switch (kind)
            {
                case DocumentKind.Pdf:
                {
                    DocumentSpec spec = MarkdownBlockParser.ParseDocument(title, "Document Studio", md);
                    PdfWriteResult res = PdfWriter.Write(spec, outputPath);
                    warnings.AddRange(res.Warnings);
                    break;
                }
                case DocumentKind.Docx:
                {
                    DocumentSpec spec = MarkdownBlockParser.ParseDocument(title, "Document Studio", md);
                    DocxWriter.Write(spec, outputPath);
                    break;
                }
                case DocumentKind.Xlsx:
                {
                    var wb = new WorkbookSpec { Title = title, Author = "Document Studio" };
                    foreach ((string sName, string sCsv) in sheetsCopy)
                    {
                        wb.Sheets.Add(MarkdownBlockParser.ParseDelimitedSheet(sName, sCsv));
                    }
                    XlsxWriter.Write(wb, outputPath);
                    break;
                }
            }

            progress.Report((95, "Finalizing file..."));
            return Task.CompletedTask;
        });

        _context.Workbench.DispatchOnUIThread(() =>
        {
            _onStatusChanged();
            if (completed.Status == DocumentJobStatus.Succeeded)
            {
                _lastGeneratedPath = outputPath;
                _lastGeneratedKind = kind;
                _generatedPathText.Text = $"Generated: {outputPath}";
                _generatedBanner.Visibility = Visibility.Visible;
                _onOutputRecorded(outputPath);

                string msg = warnings.Count > 0
                    ? $"Saved '{Path.GetFileName(outputPath)}' ({warnings[0]})"
                    : $"Saved '{Path.GetFileName(outputPath)}'.";
                _context.Workbench.ShowNotification("Document Generated", msg,
                    warnings.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
            }
            else
            {
                _context.Workbench.ShowNotification("Generation Failed", completed.Error ?? "Unknown error", NotificationLevel.Error);
            }
        });
    }

    private void OpenGeneratedFile()
    {
        if (string.IsNullOrWhiteSpace(_lastGeneratedPath) || !File.Exists(_lastGeneratedPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_lastGeneratedPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Open Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void RevealGeneratedInExplorer()
    {
        if (string.IsNullOrWhiteSpace(_lastGeneratedPath)) return;
        string? dir = Path.GetDirectoryName(_lastGeneratedPath);
        if (!string.IsNullOrWhiteSpace(dir) && _context.Commands.HasCommand("fileExplorer.openTab"))
        {
            _ = _context.Commands.ExecuteCommandAsync("fileExplorer.openTab", dir);
        }
        else if (!string.IsNullOrWhiteSpace(_lastGeneratedPath))
        {
            try
            {
                Process.Start("explorer.exe", $"/select,\"{_lastGeneratedPath}\"");
            }
            catch
            {
                // Ignore shell launch error.
            }
        }
    }

    private void ExtractBackGenerated()
    {
        if (string.IsNullOrWhiteSpace(_lastGeneratedPath) || !File.Exists(_lastGeneratedPath)) return;
        ExtractionMethod method = _lastGeneratedKind switch
        {
            DocumentKind.Pdf => ExtractionMethod.PdfTextLayer,
            DocumentKind.Docx => ExtractionMethod.DocxOpenXml,
            DocumentKind.Xlsx => ExtractionMethod.XlsxOpenXml,
            _ => ExtractionMethod.Auto
        };
        StartExtractForFile(_lastGeneratedPath, method);
    }

    private Grid BuildExtractPanel(
        out TextBox extractPathBox,
        out ComboBox extractMethodCombo,
        out ComboBox ocrLangCombo,
        out Button extractRunBtn,
        out Button extractCancelBtn,
        out ProgressBar extractProgress,
        out TextBlock extractStatusText,
        out Border extractWarningsBorder,
        out TextBlock extractWarningsText,
        out TextBlock extractMetricsText,
        out ComboBox extractPageCombo,
        out TextBox extractTextOutput,
        out StackPanel extractTablesPanel)
    {
        var grid = new Grid { Padding = new Thickness(14), RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // File picker + method selector row
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        extractPathBox = new TextBox { PlaceholderText = "Select a PDF, DOCX, XLSX, or image file..." };
        Grid.SetColumn(extractPathBox, 0);
        topRow.Children.Add(extractPathBox);

        var browseBtn = DocumentStudioTheme.MakeIconTextButton("\uE8E5", "Browse...");
        browseBtn.Click += (_, _) => _ = BrowseExtractFileAsync();
        Grid.SetColumn(browseBtn, 1);
        topRow.Children.Add(browseBtn);

        extractMethodCombo = new ComboBox { MinWidth = 150 };
        extractMethodCombo.Items.Add("Auto");
        extractMethodCombo.Items.Add("PDF Text Layer");
        extractMethodCombo.Items.Add("Open XML (DOCX/XLSX)");
        extractMethodCombo.Items.Add("Windows OCR");
        extractMethodCombo.SelectedIndex = 0;
        Grid.SetColumn(extractMethodCombo, 2);
        topRow.Children.Add(extractMethodCombo);

        ocrLangCombo = new ComboBox { MinWidth = 130 };
        ocrLangCombo.Items.Add("User Profile OCR");
        foreach (OcrLanguageInfo lang in WindowsOcrService.GetAvailableLanguages())
        {
            ocrLangCombo.Items.Add(lang.LanguageTag);
        }
        ocrLangCombo.SelectedIndex = 0;
        Grid.SetColumn(ocrLangCombo, 3);
        topRow.Children.Add(ocrLangCombo);

        extractRunBtn = DocumentStudioTheme.MakeIconTextButton("\uE768", "Run", accent: true);
        extractRunBtn.Click += (_, _) => _ = RunExtractionAsync();
        Grid.SetColumn(extractRunBtn, 4);
        topRow.Children.Add(extractRunBtn);

        extractCancelBtn = DocumentStudioTheme.MakeIconTextButton("\uE711", "Cancel");
        extractCancelBtn.IsEnabled = false;
        extractCancelBtn.Click += (_, _) =>
        {
            if (_activeExtractJobId is not null) _jobQueue.Cancel(_activeExtractJobId);
        };
        Grid.SetColumn(extractCancelBtn, 5);
        topRow.Children.Add(extractCancelBtn);

        Grid.SetRow(topRow, 0);
        grid.Children.Add(topRow);

        // Progress + metrics row
        var progRow = new Grid { ColumnSpacing = 12 };
        progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        extractProgress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(extractProgress, 0);
        progRow.Children.Add(extractProgress);

        extractStatusText = new TextBlock
        {
            Text = "Ready to extract.",
            FontSize = 12,
            Foreground = DocumentStudioTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(extractStatusText, 1);
        progRow.Children.Add(extractStatusText);

        extractMetricsText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 12,
            FontFamily = DocumentStudioTheme.MonospaceFont,
            Foreground = DocumentStudioTheme.AccentText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(extractMetricsText, 2);
        progRow.Children.Add(extractMetricsText);

        Grid.SetRow(progRow, 1);
        grid.Children.Add(progRow);

        // Warnings banner
        extractWarningsText = new TextBlock
        {
            FontSize = 12,
            Foreground = DocumentStudioTheme.WarningForeground(this),
            TextWrapping = TextWrapping.Wrap
        };
        extractWarningsBorder = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(6),
            Background = DocumentStudioTheme.WarningBackground(this),
            BorderBrush = DocumentStudioTheme.WarningForeground(this),
            BorderThickness = new Thickness(1),
            Child = extractWarningsText
        };
        Grid.SetRow(extractWarningsBorder, 2);
        grid.Children.Add(extractWarningsBorder);

        // Results split: Per-page text + Detected tables
        var resultsSplit = new Grid { ColumnSpacing = 12 };
        resultsSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        resultsSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var leftRes = new Grid { RowSpacing = 6 };
        leftRes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftRes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var pageHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pageHeader.Children.Add(DocumentStudioTheme.MakeSectionLabel("Extracted Text", this));
        extractPageCombo = new ComboBox { MinWidth = 140 };
        extractPageCombo.SelectionChanged += (_, _) => ShowSelectedExtractedPage();
        pageHeader.Children.Add(extractPageCombo);
        Grid.SetRow(pageHeader, 0);
        leftRes.Children.Add(pageHeader);

        extractTextOutput = DocumentStudioTheme.MakeMonospaceEditor("Extracted text will appear here...", acceptsReturn: true, isReadOnly: true);
        Grid.SetRow(extractTextOutput, 1);
        leftRes.Children.Add(extractTextOutput);
        Grid.SetColumn(leftRes, 0);
        resultsSplit.Children.Add(leftRes);

        var rightRes = new Grid { RowSpacing = 6 };
        rightRes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightRes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var tblLbl = DocumentStudioTheme.MakeSectionLabel("Detected Tables / Sheets", this);
        Grid.SetRow(tblLbl, 0);
        rightRes.Children.Add(tblLbl);

        extractTablesPanel = new StackPanel { Spacing = 8 };
        var tblScroll = new ScrollViewer { Content = extractTablesPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var tblCard = DocumentStudioTheme.MakeCard(this, tblScroll);
        Grid.SetRow(tblCard, 1);
        rightRes.Children.Add(tblCard);
        Grid.SetColumn(rightRes, 1);
        resultsSplit.Children.Add(rightRes);

        Grid.SetRow(resultsSplit, 3);
        grid.Children.Add(resultsSplit);

        // Export & cross-extension handoff bar
        var exportBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        exportBar.Children.Add(DocumentStudioTheme.MakeSectionLabel("Export", this));

        var expTxt = DocumentStudioTheme.MakeChipButton("TXT");
        var expJson = DocumentStudioTheme.MakeChipButton("JSON");
        var expCsv = DocumentStudioTheme.MakeChipButton("CSV");
        var expMd = DocumentStudioTheme.MakeChipButton("Markdown");
        expTxt.Click += (_, _) => _ = ExportExtractionAsync(ExportFormat.Txt);
        expJson.Click += (_, _) => _ = ExportExtractionAsync(ExportFormat.Json);
        expCsv.Click += (_, _) => _ = ExportExtractionAsync(ExportFormat.Csv);
        expMd.Click += (_, _) => _ = ExportExtractionAsync(ExportFormat.Markdown);
        exportBar.Children.Add(expTxt);
        exportBar.Children.Add(expJson);
        exportBar.Children.Add(expCsv);
        exportBar.Children.Add(expMd);

        var sendDataBtn = DocumentStudioTheme.MakeIconTextButton("\uE9D2", "Send to Data Studio");
        sendDataBtn.Click += (_, _) => SendToDataStudio();
        exportBar.Children.Add(sendDataBtn);

        var genSchemaBtn = DocumentStudioTheme.MakeIconTextButton("\uE943", "Generate JSON Schema");
        genSchemaBtn.Click += (_, _) => SendToJsonSchema();
        exportBar.Children.Add(genSchemaBtn);

        Grid.SetRow(exportBar, 4);
        grid.Children.Add(exportBar);

        return grid;
    }

    private async Task BrowseExtractFileAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (string ext in new[] { ".pdf", ".docx", ".xlsx", ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", "*" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            _extractPathBox.Text = file.Path;
        }
    }

    private async Task RunExtractionAsync()
    {
        string path = _extractPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _context.Workbench.ShowNotification("File Not Found", "Please select an existing document or image file.", NotificationLevel.Warning);
            return;
        }

        string ext = Path.GetExtension(path).ToLowerInvariant();
        ExtractionMethod selectedMethod = _extractMethodCombo.SelectedIndex switch
        {
            1 => ExtractionMethod.PdfTextLayer,
            2 => ext == ".xlsx" ? ExtractionMethod.XlsxOpenXml : ExtractionMethod.DocxOpenXml,
            3 => ExtractionMethod.WindowsOcr,
            _ => ExtractionMethod.Auto
        };

        if (selectedMethod == ExtractionMethod.Auto)
        {
            selectedMethod = ext switch
            {
                ".pdf" => ExtractionMethod.PdfTextLayer,
                ".docx" => ExtractionMethod.DocxOpenXml,
                ".xlsx" => ExtractionMethod.XlsxOpenXml,
                ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".gif" => ExtractionMethod.WindowsOcr,
                _ => ExtractionMethod.PdfTextLayer
            };
        }

        string? ocrLang = _ocrLangCombo.SelectedIndex > 0 ? _ocrLangCombo.SelectedItem as string : null;

        var job = new DocumentJob
        {
            Kind = DocumentJobKind.Extract,
            Title = $"Extract {Path.GetFileName(path)}",
            SourcePath = path,
            TargetKind = ext switch
            {
                ".pdf" => DocumentKind.Pdf,
                ".docx" => DocumentKind.Docx,
                ".xlsx" => DocumentKind.Xlsx,
                _ => DocumentKind.Image
            },
            ExtractionMethod = selectedMethod
        };

        _activeExtractJobId = job.Id;
        _extractRunBtn.IsEnabled = false;
        _extractCancelBtn.IsEnabled = true;
        _extractProgress.Value = 10;
        _extractStatusText.Text = $"Running {selectedMethod}...";

        DocumentJob completed = await _jobQueue.EnqueueAsync(job, async (progress, ct) =>
        {
            progress.Report((30, $"Extracting via {selectedMethod}..."));
            ExtractionResult result = selectedMethod switch
            {
                ExtractionMethod.PdfTextLayer => await Task.Run(() => PdfTextExtractor.Extract(path), ct),
                ExtractionMethod.DocxOpenXml => await Task.Run(() => DocxTextExtractor.Extract(path), ct),
                ExtractionMethod.XlsxOpenXml => await Task.Run(() => XlsxDataExtractor.Extract(path), ct),
                ExtractionMethod.WindowsOcr => await WindowsOcrService.RecognizeImageAsync(path, ocrLang, ct),
                _ => throw new NotSupportedException($"Unsupported extraction method: {selectedMethod}")
            };

            job.ExtractionResult = result;
            progress.Report((95, "Rendering extracted output..."));
        });

        _context.Workbench.DispatchOnUIThread(() =>
        {
            _activeExtractJobId = null;
            _extractRunBtn.IsEnabled = true;
            _extractCancelBtn.IsEnabled = false;
            _onStatusChanged();

            if (completed.Status == DocumentJobStatus.Succeeded && completed.ExtractionResult is { } res)
            {
                _extractProgress.Value = 100;
                _extractStatusText.Text = "Extraction complete.";
                DisplayExtractionResult(res);
            }
            else if (completed.Status == DocumentJobStatus.Cancelled)
            {
                _extractProgress.Value = 0;
                _extractStatusText.Text = "Extraction cancelled.";
            }
            else
            {
                _extractProgress.Value = 0;
                _extractStatusText.Text = $"Failed: {completed.Error}";
                _extractWarningsText.Text = completed.Error ?? "Extraction failed.";
                _extractWarningsBorder.Visibility = Visibility.Visible;
            }
        });
    }

    private void DisplayExtractionResult(ExtractionResult res)
    {
        _lastExtraction = res;
        _extractMetricsText.Text = $"{res.Method} · {res.Pages.Count} page(s) · {res.Tables.Count} table(s) · {res.CharCount} chars · {res.ElapsedMs} ms" +
            (string.IsNullOrEmpty(res.DetectedLanguage) ? string.Empty : $" · {res.DetectedLanguage}");

        if (res.Warnings.Count > 0)
        {
            _extractWarningsText.Text = string.Join(Environment.NewLine, res.Warnings);
            _extractWarningsBorder.Visibility = Visibility.Visible;
        }
        else
        {
            _extractWarningsBorder.Visibility = Visibility.Collapsed;
        }

        _extractPageCombo.Items.Clear();
        _extractPageCombo.Items.Add("All Pages");
        foreach (ExtractedPage page in res.Pages)
        {
            _extractPageCombo.Items.Add($"Page {page.PageNumber} ({page.Text.Length} chars)");
        }
        _extractPageCombo.SelectedIndex = 0;
        ShowSelectedExtractedPage();

        _extractTablesPanel.Children.Clear();
        if (res.Tables.Count == 0)
        {
            _extractTablesPanel.Children.Add(new TextBlock
            {
                Text = "No structured tables detected.",
                FontSize = 12,
                Foreground = DocumentStudioTheme.SecondaryText(this)
            });
        }
        else
        {
            foreach (ExtractedTable table in res.Tables)
            {
                _extractTablesPanel.Children.Add(new TextBlock
                {
                    Text = $"{table.Name} ({table.Rows.Count} row(s))",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = DocumentStudioTheme.AccentText(this)
                });

                if (table.Headers.Count > 0)
                {
                    _extractTablesPanel.Children.Add(MakeTableRowView(table.Headers, isHeader: true));
                }

                int maxRows = Math.Min(table.Rows.Count, 50);
                for (int r = 0; r < maxRows; r++)
                {
                    _extractTablesPanel.Children.Add(MakeTableRowView(table.Rows[r], isHeader: false));
                }
            }
        }
    }

    private UIElement MakeTableRowView(IReadOnlyList<string> cells, bool isHeader)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (string cell in cells)
        {
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(cell) ? "—" : cell,
                FontSize = 11.5,
                FontFamily = DocumentStudioTheme.MonospaceFont,
                FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                MinWidth = 85,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        return row;
    }

    private void ShowSelectedExtractedPage()
    {
        if (_lastExtraction is null) return;
        int idx = _extractPageCombo.SelectedIndex;
        if (idx <= 0)
        {
            _extractTextOutput.Text = _lastExtraction.FullText;
        }
        else if (idx - 1 < _lastExtraction.Pages.Count)
        {
            _extractTextOutput.Text = _lastExtraction.Pages[idx - 1].Text;
        }
    }

    private async Task ExportExtractionAsync(ExportFormat format)
    {
        if (_lastExtraction is null)
        {
            _context.Workbench.ShowNotification("Nothing to Export", "Run an extraction first.", NotificationLevel.Warning);
            return;
        }

        string ext = format switch
        {
            ExportFormat.Txt => ".txt",
            ExportFormat.Json => ".json",
            ExportFormat.Csv => ".csv",
            ExportFormat.Markdown => ".md",
            _ => ".txt"
        };

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(_lastExtraction.SourcePath) + "_extracted"
        };
        picker.FileTypeChoices.Add($"{format} File", [ext]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;

        string content = ExtractionExporter.Export(_lastExtraction, format);
        await File.WriteAllTextAsync(file.Path, content);
        _context.Workbench.ShowNotification("Exported", $"Saved extraction to '{file.Name}'.", NotificationLevel.Success);
    }

    private void SendToDataStudio()
    {
        if (_lastExtraction is null)
        {
            _context.Workbench.ShowNotification("No Extraction Data", "Extract a document first.", NotificationLevel.Warning);
            return;
        }

        if (!_context.Commands.HasCommand("dataStudio.openFile"))
        {
            _context.Workbench.ShowNotification("Data Studio Unavailable", "Data Studio extension is not loaded.", NotificationLevel.Warning);
            return;
        }

        bool hasTables = _lastExtraction.Tables.Count > 0;
        string ext = hasTables ? ".csv" : ".json";
        string tempPath = Path.Combine(Path.GetTempPath(), $"docstudio_export_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
        string content = ExtractionExporter.Export(_lastExtraction, hasTables ? ExportFormat.Csv : ExportFormat.Json);
        File.WriteAllText(tempPath, content);
        _ = _context.Commands.ExecuteCommandAsync("dataStudio.openFile", tempPath);
    }

    private void SendToJsonSchema()
    {
        if (_lastExtraction is null)
        {
            _context.Workbench.ShowNotification("No Extraction Data", "Extract a document first.", NotificationLevel.Warning);
            return;
        }

        if (!_context.Commands.HasCommand("jsonSchema.generateFromJsonText"))
        {
            _context.Workbench.ShowNotification("JSON Schema Builder Unavailable", "JSON Schema Builder extension is not loaded.", NotificationLevel.Warning);
            return;
        }

        string json = ExtractionExporter.Export(_lastExtraction, ExportFormat.Json);
        _ = _context.Commands.ExecuteCommandAsync("jsonSchema.generateFromJsonText", json);
    }

    private Grid BuildJobsPanel(out StackPanel jobsListPanel, out TextBlock jobsSummaryText)
    {
        var grid = new Grid { Padding = new Thickness(14), RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        jobsSummaryText = new TextBlock
        {
            Text = "0 job(s)",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(jobsSummaryText, 0);
        header.Children.Add(jobsSummaryText);

        var refreshBtn = DocumentStudioTheme.MakeIconTextButton("\uE72C", "Refresh");
        refreshBtn.Click += (_, _) => RefreshJobsList();
        Grid.SetColumn(refreshBtn, 1);
        header.Children.Add(refreshBtn);

        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        jobsListPanel = new StackPanel { Spacing = 8 };
        var scroll = new ScrollViewer { Content = jobsListPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        return grid;
    }

    private void OnJobUpdated(DocumentJob _)
    {
        _context.Workbench.DispatchOnUIThread(() =>
        {
            if (_currentMode == DocumentStudioMode.Jobs)
            {
                RefreshJobsList();
            }
            _onStatusChanged();
        });
    }

    public void RefreshJobsList()
    {
        IReadOnlyList<DocumentJob> jobs = _jobQueue.GetJobsSnapshot();
        _jobsSummaryText.Text = $"{jobs.Count} job(s) in history (max {DocumentJobQueue.MaxHistory})";
        _jobsListPanel.Children.Clear();

        if (jobs.Count == 0)
        {
            _jobsListPanel.Children.Add(new TextBlock
            {
                Text = "No jobs have run yet. Generate or extract a document to see job history.",
                FontSize = 12,
                Foreground = DocumentStudioTheme.SecondaryText(this)
            });
            return;
        }

        foreach (DocumentJob job in jobs)
        {
            DocumentJob captured = job;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = $"{captured.Kind}: {captured.Title}",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            });

            string meta = $"{captured.TargetKind} · {captured.Progress}% · {captured.DurationMs:F0} ms · {captured.CreatedUtc.ToLocalTime():HH:mm:ss}";
            if (!string.IsNullOrWhiteSpace(captured.Error))
            {
                meta += $" · Error: {captured.Error}";
            }
            info.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11.5,
                Foreground = string.IsNullOrWhiteSpace(captured.Error)
                    ? DocumentStudioTheme.SecondaryText(this)
                    : DocumentStudioTheme.ErrorForeground(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(info, 0);
            row.Children.Add(info);

            (Brush fg, Brush bg) = captured.Status switch
            {
                DocumentJobStatus.Succeeded => (DocumentStudioTheme.SuccessForeground(this), DocumentStudioTheme.SuccessBackground(this)),
                DocumentJobStatus.Failed => (DocumentStudioTheme.ErrorForeground(this), DocumentStudioTheme.ErrorBackground(this)),
                DocumentJobStatus.Cancelled => (DocumentStudioTheme.WarningForeground(this), DocumentStudioTheme.WarningBackground(this)),
                _ => (DocumentStudioTheme.InfoForeground(this), DocumentStudioTheme.InfoBackground(this))
            };
            var pill = DocumentStudioTheme.MakePillBadge(captured.Status.ToString(), this, fg, bg);
            Grid.SetColumn(pill, 1);
            row.Children.Add(pill);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (captured.Status is DocumentJobStatus.Queued or DocumentJobStatus.Running)
            {
                var cancelBtn = DocumentStudioTheme.MakeChipButton("Cancel");
                cancelBtn.Click += (_, _) => _jobQueue.Cancel(captured.Id);
                actions.Children.Add(cancelBtn);
            }
            if (!string.IsNullOrWhiteSpace(captured.ResultPath) && File.Exists(captured.ResultPath))
            {
                var openBtn = DocumentStudioTheme.MakeChipButton("Open");
                openBtn.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(captured.ResultPath) { UseShellExecute = true }); }
                    catch { /* ignore */ }
                };
                actions.Children.Add(openBtn);
            }
            if (captured.Kind == DocumentJobKind.Extract && !string.IsNullOrWhiteSpace(captured.SourcePath) && File.Exists(captured.SourcePath))
            {
                var rerunBtn = DocumentStudioTheme.MakeChipButton("Re-run");
                rerunBtn.Click += (_, _) => StartExtractForFile(captured.SourcePath, captured.ExtractionMethod);
                actions.Children.Add(rerunBtn);
            }

            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);

            _jobsListPanel.Children.Add(DocumentStudioTheme.MakeCard(this, row));
        }
    }

    private static string SanitizeFileName(string name)
    {
        string cleaned = string.IsNullOrWhiteSpace(name) ? "document" : name.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(bad, '_');
        }
        return cleaned;
    }
}

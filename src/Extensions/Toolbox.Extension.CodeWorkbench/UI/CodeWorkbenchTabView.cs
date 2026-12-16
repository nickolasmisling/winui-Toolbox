using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.CodeWorkbench.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.CodeWorkbench.UI;

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Code Workbench with 5 integrated modes:
/// 1. Code Editor &amp; Runner (with live Autocomplete strip, line numbers, Ctrl+S save, draft recovery)
/// 2. Static Diagnostics (clickable findings that jump to line in Editor)
/// 3. Guarded Patch Review &amp; Undo (conflict detection, color-coded diff preview, explicit Confirm Apply)
/// 4. Test Explorer (.NET xUnit/NUnit/MSTest &amp; Python unittest static discovery + targeted runner)
/// 5. Multi-Runtime Library Explorer (.NET NuGet, Python site-packages, Node.js node_modules)
/// </summary>
internal sealed class CodeWorkbenchTabView : UserControl, IDisposable
{
    private readonly IExtensionContext _context;
    private readonly CodeDraftStore _draftStore;
    private readonly CompletionEngine _completionEngine = new();
    private readonly CodeDiagnosticsService _diagnosticsService = new();
    private readonly CodeRunnerService _runnerService = new();
    private readonly PatchReviewService _patchService = new();
    private readonly TestDiscoveryService _testService = new();
    private readonly LibraryExplorerService _libraryService = new();

    private readonly Action<string>? _onStatusChanged;
    private readonly Action? _onDraftsChanged;

    private CodeWorkbenchMode _activeMode = CodeWorkbenchMode.Editor;
    private CodeDraft _activeDraft;
    private DiagnosticsReport? _latestDiagnostics;
    private IReadOnlyList<CompletionItem> _currentCompletions = Array.Empty<CompletionItem>();
    private bool _suppressEditorEvents;
    private bool _disposed;

    private CancellationTokenSource? _diagnosticsCts;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _testRunCts;
    private CancellationTokenSource? _libraryScanCts;

    // Header & mode tabs
    private readonly Border _topBarBorder;
    private readonly TextBlock _titleText;
    private readonly StackPanel _headerBadgeHost;
    private readonly Dictionary<CodeWorkbenchMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // Mode 1: Editor & Runner
    private readonly ComboBox _languageCombo;
    private readonly Button _runButton;
    private readonly Button _stopButton;
    private readonly Button _revertButton;
    private readonly CheckBox _pythonCompileCheck;
    private readonly TextBlock _lineNumbersText;
    private readonly TextBox _codeEditor;
    private readonly StackPanel _completionStrip;
    private readonly TextBlock _completionHintText;
    private readonly Border _completionBarBorder;
    private readonly TextBox _outputBox;
    private readonly TextBlock _runStatusText;
    private readonly StackPanel _editorDiagSummaryHost;

    // Mode 2: Diagnostics
    private readonly StackPanel _diagSummaryPills;
    private readonly StackPanel _diagListPanel;

    // Mode 3: Patch Review
    private readonly TextBox _patchRootBox;
    private readonly TextBox _patchInputBox;
    private readonly StackPanel _patchFilesPanel;
    private readonly StackPanel _diffPreviewPanel;
    private readonly CheckBox _confirmApplyCheck;
    private readonly Button _applyPatchButton;
    private readonly Button _undoPatchButton;
    private readonly TextBlock _patchStatusText;
    private List<PatchEntry> _patchEntries = new();
    private PatchEntry? _selectedPatchEntry;

    // Mode 4: Test Explorer
    private readonly TextBox _testRootBox;
    private readonly TextBox _testSearchBox;
    private readonly ComboBox _testRunnerFilterCombo;
    private readonly ComboBox _testStatusFilterCombo;
    private readonly Button _runAllTestsButton;
    private readonly Button _runSelectedTestsButton;
    private readonly Button _cancelTestsButton;
    private readonly StackPanel _testSummaryPills;
    private readonly StackPanel _testListPanel;
    private readonly TextBox _testOutputBox;
    private List<DiscoveredTestItem> _discoveredTests = new();
    private readonly HashSet<string> _selectedTestIds = new(StringComparer.Ordinal);
    private DiscoveredTestItem? _focusedTest;

    // Mode 5: Library Explorer
    private readonly TextBox _libWorkspaceBox;
    private readonly TextBox _libSearchBox;
    private readonly Dictionary<LibraryRuntime, Button> _libFilterButtons = new();
    private LibraryRuntime? _selectedRuntimeFilter;
    private readonly StackPanel _libStatsHost;
    private readonly StackPanel _libListPanel;
    private IReadOnlyList<LibraryPackageItem> _allPackages = Array.Empty<LibraryPackageItem>();

    public CodeWorkbenchTabView(
        IExtensionContext context,
        CodeDraftStore draftStore,
        CodeDraft initialDraft,
        Action<string>? onStatusChanged = null,
        Action? onDraftsChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _draftStore = draftStore ?? throw new ArgumentNullException(nameof(draftStore));
        _activeDraft = initialDraft ?? throw new ArgumentNullException(nameof(initialDraft));
        _onStatusChanged = onStatusChanged;
        _onDraftsChanged = onDraftsChanged;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ==================== TOP MODE BAR ====================
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };

        Grid editorPanel = BuildEditorModePanel(
            out _languageCombo,
            out _runButton,
            out _stopButton,
            out _revertButton,
            out _pythonCompileCheck,
            out _lineNumbersText,
            out _codeEditor,
            out _completionStrip,
            out _completionHintText,
            out _completionBarBorder,
            out _outputBox,
            out _runStatusText,
            out _editorDiagSummaryHost);

        Grid diagnosticsPanel = BuildDiagnosticsModePanel(
            out _diagSummaryPills,
            out _diagListPanel);

        Grid patchPanel = BuildPatchReviewModePanel(
            out _patchRootBox,
            out _patchInputBox,
            out _patchFilesPanel,
            out _diffPreviewPanel,
            out _confirmApplyCheck,
            out _applyPatchButton,
            out _undoPatchButton,
            out _patchStatusText);

        Grid testsPanel = BuildTestExplorerModePanel(
            out _testRootBox,
            out _testSearchBox,
            out _testRunnerFilterCombo,
            out _testStatusFilterCombo,
            out _runAllTestsButton,
            out _runSelectedTestsButton,
            out _cancelTestsButton,
            out _testSummaryPills,
            out _testListPanel,
            out _testOutputBox);

        Grid librariesPanel = BuildLibraryExplorerModePanel(
            out _libWorkspaceBox,
            out _libSearchBox,
            out _libStatsHost,
            out _libListPanel);

        RegisterModeTab(tabStrip, CodeWorkbenchMode.Editor, "\uE945", "Code Editor & Runner", editorPanel);
        RegisterModeTab(tabStrip, CodeWorkbenchMode.Diagnostics, "\uE7BA", "Diagnostics", diagnosticsPanel);
        RegisterModeTab(tabStrip, CodeWorkbenchMode.PatchReview, "\uE8B8", "Patch Review", patchPanel);
        RegisterModeTab(tabStrip, CodeWorkbenchMode.TestExplorer, "\uE9D5", "Test Explorer", testsPanel);
        RegisterModeTab(tabStrip, CodeWorkbenchMode.LibraryExplorer, "\uE8F1", "Library Explorer", librariesPanel);

        var tabStripScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(tabStripScroll, 0);
        topBarGrid.Children.Add(tabStripScroll);

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _titleText = new TextBlock
        {
            Text = _activeDraft.Title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 240
        };
        _headerBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightHeader.Children.Add(_titleText);
        rightHeader.Children.Add(_headerBadgeHost);
        Grid.SetColumn(rightHeader, 1);
        topBarGrid.Children.Add(rightHeader);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        var contentHost = new Grid();
        contentHost.Children.Add(editorPanel);
        contentHost.Children.Add(diagnosticsPanel);
        contentHost.Children.Add(patchPanel);
        contentHost.Children.Add(testsPanel);
        contentHost.Children.Add(librariesPanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshHeaderBadges();
            NotifyStatusBar();
        };

        // Explicit initial hydration
        SwitchMode(CodeWorkbenchMode.Editor);
        LoadDraft(_activeDraft);
        DiscoverTestsInFolder();
    }

    public string ActiveDraftId => _activeDraft.Id;

    public void SwitchMode(CodeWorkbenchMode mode)
    {
        _activeMode = mode;
        foreach (KeyValuePair<CodeWorkbenchMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == mode;
            entry.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        ApplyTheme();
    }

    public void LoadDraft(CodeDraft draft)
    {
        _activeDraft = draft ?? throw new ArgumentNullException(nameof(draft));
        _suppressEditorEvents = true;
        try
        {
            _codeEditor.Text = draft.CurrentContent ?? string.Empty;
            _languageCombo.SelectedItem = draft.Language;
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        UpdateLineNumbers();
        UpdateRunButtonState();
        UpdateRevertButtonState();
        RefreshCompletions();
        RefreshHeaderBadges();
        _ = RunDiagnosticsAsync();
    }

    public void LoadPatchText(string patchText, string? rootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            _patchRootBox.Text = rootDirectory;
        }
        _patchInputBox.Text = patchText ?? string.Empty;
        ParseCurrentPatch();
        SwitchMode(CodeWorkbenchMode.PatchReview);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _diagnosticsCts?.Cancel();
        _diagnosticsCts?.Dispose();
        _runCts?.Cancel();
        _runCts?.Dispose();
        _testRunCts?.Cancel();
        _testRunCts?.Dispose();
        _libraryScanCts?.Cancel();
        _libraryScanCts?.Dispose();

        _runnerService.Dispose();
        _testService.Dispose();
    }

    // ==================== MODE 1: CODE EDITOR & RUNNER ====================

    private Grid BuildEditorModePanel(
        out ComboBox languageCombo,
        out Button runButton,
        out Button stopButton,
        out Button revertButton,
        out CheckBox pythonCompileCheck,
        out TextBlock lineNumbersText,
        out TextBox codeEditor,
        out StackPanel completionStrip,
        out TextBlock completionHintText,
        out Border completionBarBorder,
        out TextBox outputBox,
        out TextBlock runStatusText,
        out StackPanel editorDiagSummaryHost)
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Autocomplete bar
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) }); // Editor
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Output

        // Toolbar
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        languageCombo = new ComboBox { MinWidth = 130, VerticalAlignment = VerticalAlignment.Center };
        foreach (CodeLanguage lang in Enum.GetValues<CodeLanguage>())
        {
            languageCombo.Items.Add(lang);
        }
        languageCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEditorEvents) return;
            if (_languageCombo.SelectedItem is CodeLanguage selected)
            {
                _activeDraft.Language = selected;
                _draftStore.Save(_activeDraft);
                UpdateRunButtonState();
                RefreshCompletions();
                RefreshHeaderBadges();
                _onDraftsChanged?.Invoke();
                _ = RunDiagnosticsAsync();
            }
        };
        toolbar.Children.Add(languageCombo);

        Button openBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE8E5", "Open", tooltip: "Open a source file into Code Workbench");
        openBtn.Click += async (_, _) => await OpenFileViaPickerAsync();
        toolbar.Children.Add(openBtn);

        Button saveBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE74E", "Save", tooltip: "Save to disk or pick file path (Ctrl+S)");
        saveBtn.Click += async (_, _) => await SaveCurrentDraftAsync();
        toolbar.Children.Add(saveBtn);

        revertButton = CodeWorkbenchTheme.MakeIconTextButton("\uE7A7", "Revert", tooltip: "Revert editor contents to saved baseline");
        revertButton.Click += (_, _) => RevertCurrentDraft();
        toolbar.Children.Add(revertButton);

        runButton = CodeWorkbenchTheme.MakeIconTextButton("\uE768", "Run", accent: true, tooltip: "Run script (PowerShell, Python, or Node.js)");
        runButton.Click += async (_, _) => await RunCurrentScriptAsync();
        toolbar.Children.Add(runButton);

        stopButton = CodeWorkbenchTheme.MakeIconTextButton("\uE71A", "Stop", tooltip: "Terminate running script");
        stopButton.IsEnabled = false;
        stopButton.Click += (_, _) =>
        {
            _runCts?.Cancel();
            _runnerService.CancelActiveRun();
        };
        toolbar.Children.Add(stopButton);

        pythonCompileCheck = new CheckBox
        {
            Content = "py_compile",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12
        };
        ToolTipService.SetToolTip(pythonCompileCheck, "Run python -m py_compile syntax verification for Python files");
        pythonCompileCheck.Checked += (_, _) => _ = RunDiagnosticsAsync();
        pythonCompileCheck.Unchecked += (_, _) => _ = RunDiagnosticsAsync();
        toolbar.Children.Add(pythonCompileCheck);

        editorDiagSummaryHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        toolbar.Children.Add(editorDiagSummaryHost);

        Grid.SetRow(toolbar, 0);
        panel.Children.Add(toolbar);

        // Autocomplete Strip
        var acRow = new Grid { ColumnSpacing = 8 };
        acRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        acRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        completionHintText = new TextBlock
        {
            Text = "Tab / Click:",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(completionHintText, 0);
        acRow.Children.Add(completionHintText);

        completionStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var acScroll = new ScrollViewer
        {
            Content = completionStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(acScroll, 1);
        acRow.Children.Add(acScroll);

        completionBarBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 4),
            Child = acRow
        };
        Grid.SetRow(completionBarBorder, 1);
        panel.Children.Add(completionBarBorder);

        // Monospace Editor with Line Numbers Gutter
        var editorGrid = new Grid { ColumnSpacing = 0 };
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        lineNumbersText = new TextBlock
        {
            Text = "1",
            FontFamily = CodeWorkbenchTheme.MonospaceFont,
            FontSize = 12.5,
            TextAlignment = TextAlignment.Right,
            Padding = new Thickness(6, 7, 8, 7)
        };
        var gutterScroll = new ScrollViewer
        {
            Content = lineNumbersText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var gutterBorder = new Border
        {
            BorderThickness = new Thickness(1, 1, 0, 1),
            CornerRadius = new CornerRadius(6, 0, 0, 6),
            Child = gutterScroll
        };
        gutterBorder.ActualThemeChanged += (_, _) =>
        {
            gutterBorder.Background = CodeWorkbenchTheme.GutterSurface(gutterBorder);
            gutterBorder.BorderBrush = CodeWorkbenchTheme.CardBorder(gutterBorder);
            _lineNumbersText.Foreground = CodeWorkbenchTheme.SecondaryText(_lineNumbersText);
        };
        gutterBorder.Background = CodeWorkbenchTheme.GutterSurface(this);
        gutterBorder.BorderBrush = CodeWorkbenchTheme.CardBorder(this);
        Grid.SetColumn(gutterBorder, 0);
        editorGrid.Children.Add(gutterBorder);

        codeEditor = CodeWorkbenchTheme.MakeMonospaceEditor("// Start typing code or choose a starter script...", acceptsReturn: true, isReadOnly: false, minHeight: 200);
        codeEditor.CornerRadius = new CornerRadius(0, 6, 6, 0);
        codeEditor.TextChanged += (_, _) => OnEditorTextChanged();
        codeEditor.SelectionChanged += (_, _) => RefreshCompletions();
        codeEditor.KeyDown += OnEditorKeyDown;
        Grid.SetColumn(codeEditor, 1);
        editorGrid.Children.Add(codeEditor);

        Grid.SetRow(editorGrid, 2);
        panel.Children.Add(editorGrid);

        // Bottom Execution Output & Diagnostics summary
        var outGrid = new Grid { RowSpacing = 6 };
        outGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var outHeader = new Grid { ColumnSpacing = 8 };
        outHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock outTitle = CodeWorkbenchTheme.MakeSectionLabel("Execution Output", this);
        outTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(outTitle, 0);
        outHeader.Children.Add(outTitle);

        runStatusText = new TextBlock
        {
            Text = "Ready",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(runStatusText, 1);
        outHeader.Children.Add(runStatusText);

        Button clearOutBtn = CodeWorkbenchTheme.MakeCompactIconButton("\uE74D", "Clear Output");
        clearOutBtn.Click += (_, _) => _outputBox.Text = string.Empty;
        Grid.SetColumn(clearOutBtn, 2);
        outHeader.Children.Add(clearOutBtn);

        Grid.SetRow(outHeader, 0);
        outGrid.Children.Add(outHeader);

        outputBox = CodeWorkbenchTheme.MakeMonospaceEditor("Script output (stdout / stderr) will appear here...", acceptsReturn: true, isReadOnly: true, minHeight: 90);
        Grid.SetRow(outputBox, 1);
        outGrid.Children.Add(outputBox);

        Grid.SetRow(outGrid, 3);
        panel.Children.Add(outGrid);

        return panel;
    }

    private void OnEditorTextChanged()
    {
        if (_suppressEditorEvents) return;

        _activeDraft.CurrentContent = _codeEditor.Text;
        _draftStore.Save(_activeDraft);

        UpdateLineNumbers();
        UpdateRevertButtonState();
        RefreshCompletions();
        RefreshHeaderBadges();
        _onDraftsChanged?.Invoke();
        _ = RunDiagnosticsAsync();
    }

    private void OnEditorKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Tab inserts top autocomplete suggestion when a prefix is active
        if (e.Key == VirtualKey.Tab && _currentCompletions.Count > 0)
        {
            CompletionContext ctx = _completionEngine.ExtractContext(_codeEditor.Text, _codeEditor.SelectionStart, _activeDraft.Language);
            if (!string.IsNullOrEmpty(ctx.Prefix))
            {
                InsertCompletion(_currentCompletions[0]);
                e.Handled = true;
                return;
            }
        }

        // Ctrl+S saves current draft
        if (e.Key == VirtualKey.S)
        {
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            if (ctrlState.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                e.Handled = true;
                _ = SaveCurrentDraftAsync();
            }
        }
    }

    private void UpdateLineNumbers()
    {
        string text = _codeEditor.Text ?? string.Empty;
        int lines = 1;
        foreach (char c in text)
        {
            if (c == '\n') lines++;
        }

        int capped = Math.Min(lines, 5000);
        var sb = new StringBuilder(capped * 4);
        for (int i = 1; i <= capped; i++)
        {
            if (i > 1) sb.Append('\n');
            sb.Append(i);
        }
        if (lines > capped)
        {
            sb.Append("\n...");
        }
        _lineNumbersText.Text = sb.ToString();
    }

    private void RefreshCompletions()
    {
        string text = _codeEditor.Text ?? string.Empty;
        int caret = _codeEditor.SelectionStart;
        CompletionContext ctx = _completionEngine.ExtractContext(text, caret, _activeDraft.Language);
        _currentCompletions = _completionEngine.GetCompletions(text, caret, _activeDraft.Language, maxResults: 14);

        _completionHintText.Text = string.IsNullOrEmpty(ctx.Prefix)
            ? "Suggestions:"
            : $"Complete '{ctx.Prefix}':";

        _completionStrip.Children.Clear();
        foreach (CompletionItem item in _currentCompletions)
        {
            string kindTag = item.Kind switch
            {
                CompletionKind.Keyword => "kw",
                CompletionKind.BuiltIn => "fn",
                _ => "id"
            };
            Button chip = CodeWorkbenchTheme.MakeChipButton($"{item.Text} ({kindTag})", $"{item.Detail} — click or press Tab to insert");
            CompletionItem captured = item;
            chip.Click += (_, _) => InsertCompletion(captured);
            _completionStrip.Children.Add(chip);
        }
    }

    private void InsertCompletion(CompletionItem item)
    {
        int caret = _codeEditor.SelectionStart;
        (string updated, int newCaret) = _completionEngine.ApplyCompletion(_codeEditor.Text, caret, _activeDraft.Language, item.Text);

        _suppressEditorEvents = true;
        try
        {
            _codeEditor.Text = updated;
            _codeEditor.SelectionStart = Math.Clamp(newCaret, 0, updated.Length);
            _codeEditor.SelectionLength = 0;
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        OnEditorTextChanged();
        _codeEditor.Focus(FocusState.Programmatic);
    }

    private void UpdateRunButtonState()
    {
        bool runnable = _activeDraft.Language.IsRunnable();
        _runButton.IsEnabled = runnable && !_runnerService.IsRunning;
        _pythonCompileCheck.Visibility = _activeDraft.Language == CodeLanguage.Python ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRevertButtonState()
    {
        _revertButton.IsEnabled = _activeDraft.IsDirty;
    }

    private void RevertCurrentDraft()
    {
        _draftStore.RevertToBaseline(_activeDraft);
        LoadDraft(_activeDraft);
        _onDraftsChanged?.Invoke();
        _context.Workbench.ShowNotification("Reverted", $"Restored '{_activeDraft.Title}' to saved baseline.", NotificationLevel.Info);
    }

    private async Task OpenFileViaPickerAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path) || !File.Exists(file.Path))
        {
            return;
        }

        string content = await File.ReadAllTextAsync(file.Path, Encoding.UTF8);
        CodeLanguage lang = CodeLanguageExtensions.FromFilePath(file.Path);
        CodeDraft draft = _draftStore.CreateNew(Path.GetFileName(file.Path), lang, content, file.Path, content);
        LoadDraft(draft);
        _onDraftsChanged?.Invoke();
    }

    private async Task SaveCurrentDraftAsync()
    {
        string? targetPath = _activeDraft.FilePath;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(_activeDraft.Title)
            };
            // Single-dot extensions ONLY
            picker.FileTypeChoices.Add("C# Source", new[] { ".cs" });
            picker.FileTypeChoices.Add("Python Script", new[] { ".py" });
            picker.FileTypeChoices.Add("JavaScript", new[] { ".js" });
            picker.FileTypeChoices.Add("PowerShell Script", new[] { ".ps1" });
            picker.FileTypeChoices.Add("Patch / Diff", new[] { ".patch" });
            picker.FileTypeChoices.Add("Text File", new[] { ".txt" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? saved = await picker.PickSaveFileAsync();
            if (saved is null || string.IsNullOrWhiteSpace(saved.Path))
            {
                return;
            }
            targetPath = saved.Path;
        }

        await File.WriteAllTextAsync(targetPath, _activeDraft.CurrentContent, new UTF8Encoding(false));
        _activeDraft.MarkSaved(targetPath);
        _activeDraft.Language = CodeLanguageExtensions.FromFilePath(targetPath);
        _draftStore.Save(_activeDraft);

        _suppressEditorEvents = true;
        try
        {
            _languageCombo.SelectedItem = _activeDraft.Language;
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        UpdateRevertButtonState();
        RefreshHeaderBadges();
        _onDraftsChanged?.Invoke();
        _context.Workbench.ShowNotification("Saved", $"Saved '{_activeDraft.Title}'.", NotificationLevel.Success);
    }

    private async Task RunCurrentScriptAsync()
    {
        if (!_activeDraft.Language.IsRunnable())
        {
            _context.Workbench.ShowNotification("Not Runnable", "Select PowerShell, Python, or JavaScript to run scripts.", NotificationLevel.Warning);
            return;
        }

        _runCts?.Cancel();
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();

        _runButton.IsEnabled = false;
        _stopButton.IsEnabled = true;
        _outputBox.Text = string.Empty;
        _runStatusText.Text = $"Running {_activeDraft.Language.GetDisplayName()}...";

        string? workDir = !string.IsNullOrWhiteSpace(_activeDraft.FilePath)
            ? Path.GetDirectoryName(_activeDraft.FilePath)
            : null;

        long activeGen = _runnerService.CurrentGeneration + 1;
        var liveBuffer = new StringBuilder();

        void AppendLineOnUi(long gen, string prefix, string line)
        {
            if (!_runnerService.IsCurrentGeneration(gen) || _disposed) return;
            _context.Workbench.DispatchOnUIThread(() =>
            {
                if (_disposed || !_runnerService.IsCurrentGeneration(gen)) return;
                liveBuffer.Append(prefix).AppendLine(line);
                _outputBox.Text = liveBuffer.ToString();
            });
        }

        CodeRunResult result = await _runnerService.RunAsync(
            _activeDraft.CurrentContent,
            _activeDraft.Language,
            workDir,
            TimeSpan.FromSeconds(30),
            onStdOutLine: (gen, line) => AppendLineOnUi(gen, string.Empty, line),
            onStdErrLine: (gen, line) => AppendLineOnUi(gen, "[stderr] ", line),
            cancellationToken: _runCts.Token);

        if (_disposed || !_runnerService.IsCurrentGeneration(result.Generation))
        {
            return;
        }

        _runButton.IsEnabled = _activeDraft.Language.IsRunnable();
        _stopButton.IsEnabled = false;

        var finalOut = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(result.StdOut))
        {
            finalOut.AppendLine(result.StdOut.TrimEnd());
        }
        if (!string.IsNullOrWhiteSpace(result.StdErr))
        {
            if (finalOut.Length > 0) finalOut.AppendLine();
            finalOut.AppendLine("--- STDERR ---");
            finalOut.AppendLine(result.StdErr.TrimEnd());
        }

        _outputBox.Text = finalOut.ToString();
        _runStatusText.Text = result.Cancelled
            ? $"Cancelled after {result.ElapsedMs:0} ms"
            : result.TimedOut
                ? $"Timed out ({result.ElapsedMs:0} ms)"
                : $"Exit {result.ExitCode} · {result.ElapsedMs:0} ms ({Path.GetFileName(result.Executable)})";
        _ = activeGen;
    }

    // ==================== MODE 2: STATIC DIAGNOSTICS ====================

    private Grid BuildDiagnosticsModePanel(out StackPanel summaryPills, out StackPanel listPanel)
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 10 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        summaryPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(summaryPills, 0);
        top.Children.Add(summaryPills);

        Button recheckBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE72C", "Re-Analyze", accent: true, tooltip: "Re-run static diagnostics on current editor text");
        recheckBtn.Click += async (_, _) => await RunDiagnosticsAsync();
        Grid.SetColumn(recheckBtn, 1);
        top.Children.Add(recheckBtn);

        Grid.SetRow(top, 0);
        panel.Children.Add(top);

        listPanel = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer
        {
            Content = listPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroller, 1);
        panel.Children.Add(scroller);

        return panel;
    }

    private async Task RunDiagnosticsAsync()
    {
        _diagnosticsCts?.Cancel();
        _diagnosticsCts?.Dispose();
        _diagnosticsCts = new CancellationTokenSource();
        CancellationToken ct = _diagnosticsCts.Token;

        string content = _activeDraft.CurrentContent ?? string.Empty;
        CodeLanguage lang = _activeDraft.Language;
        bool external = lang == CodeLanguage.Python && (_pythonCompileCheck.IsChecked ?? false);

        DiagnosticsReport report = await _diagnosticsService.AnalyzeAsync(content, lang, external, ct);
        if (_disposed || ct.IsCancellationRequested || !CodeDiagnosticsService.IsReportCurrent(report, _activeDraft.CurrentContent ?? string.Empty))
        {
            return;
        }

        _latestDiagnostics = report;
        RenderDiagnostics();
        NotifyStatusBar();
    }

    private void RenderDiagnostics()
    {
        _diagSummaryPills.Children.Clear();
        _diagListPanel.Children.Clear();
        _editorDiagSummaryHost.Children.Clear();

        if (_latestDiagnostics is null)
        {
            return;
        }

        DiagnosticsReport r = _latestDiagnostics;

        _editorDiagSummaryHost.Children.Add(CodeWorkbenchTheme.MakePillBadge(
            $"{r.ErrorCount} err · {r.WarningCount} warn · {r.InfoCount} info",
            this,
            r.ErrorCount > 0 ? CodeWorkbenchTheme.ErrorForeground(this) : CodeWorkbenchTheme.SecondaryText(this),
            r.ErrorCount > 0 ? CodeWorkbenchTheme.ErrorBackground(this) : CodeWorkbenchTheme.SubtleSurface(this)));

        _diagSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{r.ErrorCount} Errors", this, CodeWorkbenchTheme.ErrorForeground(this), CodeWorkbenchTheme.ErrorBackground(this)));
        _diagSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{r.WarningCount} Warnings", this, CodeWorkbenchTheme.WarningForeground(this), CodeWorkbenchTheme.WarningBackground(this)));
        _diagSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{r.InfoCount} Info", this, CodeWorkbenchTheme.InfoForeground(this), CodeWorkbenchTheme.InfoBackground(this)));
        _diagSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge(r.Language.GetDisplayName(), this, CodeWorkbenchTheme.LanguageAccent(this, r.Language)));

        if (r.Items.Count == 0)
        {
            _diagListPanel.Children.Add(CodeWorkbenchTheme.MakeCard(this, new TextBlock
            {
                Text = "No structural, syntax, or formatting issues detected in the current document.",
                FontSize = 12.5,
                Foreground = CodeWorkbenchTheme.SuccessForeground(this)
            }));
            return;
        }

        foreach (DiagnosticItem item in r.Items)
        {
            (Brush fg, Brush bg, string label) = item.Severity switch
            {
                DiagnosticSeverity.Error => (CodeWorkbenchTheme.ErrorForeground(this), CodeWorkbenchTheme.ErrorBackground(this), "ERROR"),
                DiagnosticSeverity.Warning => (CodeWorkbenchTheme.WarningForeground(this), CodeWorkbenchTheme.WarningBackground(this), "WARN"),
                _ => (CodeWorkbenchTheme.InfoForeground(this), CodeWorkbenchTheme.InfoBackground(this), "INFO")
            };

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border sevPill = CodeWorkbenchTheme.MakePillBadge(label, this, fg, bg);
            Grid.SetColumn(sevPill, 0);
            row.Children.Add(sevPill);

            var locTb = new TextBlock
            {
                Text = $"Ln {item.Line}, Col {item.Column}",
                FontFamily = CodeWorkbenchTheme.MonospaceFont,
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(locTb, 1);
            row.Children.Add(locTb);

            var msgTb = new TextBlock
            {
                Text = item.Message,
                FontSize = 12.5,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(msgTb, 2);
            row.Children.Add(msgTb);

            Border codePill = CodeWorkbenchTheme.MakePillBadge($"{item.Code} · {item.Source}", this);
            Grid.SetColumn(codePill, 3);
            row.Children.Add(codePill);

            Border card = CodeWorkbenchTheme.MakeCard(this, row, new Thickness(10, 7, 10, 7));
            int targetLine = item.Line;
            card.Tapped += (_, _) => JumpToEditorLine(targetLine);
            ToolTipService.SetToolTip(card, $"Click to jump to line {item.Line} in Editor");
            _diagListPanel.Children.Add(card);
        }
    }

    private void JumpToEditorLine(int lineNumber)
    {
        SwitchMode(CodeWorkbenchMode.Editor);
        string text = _codeEditor.Text ?? string.Empty;
        int currentLine = 1;
        int index = 0;

        while (index < text.Length && currentLine < lineNumber)
        {
            if (text[index] == '\n') currentLine++;
            index++;
        }

        int lineEnd = text.IndexOfAny(new[] { '\r', '\n' }, index);
        if (lineEnd < 0) lineEnd = text.Length;

        _codeEditor.Focus(FocusState.Programmatic);
        _codeEditor.SelectionStart = index;
        _codeEditor.SelectionLength = Math.Max(0, lineEnd - index);
    }

    // ==================== MODE 3: GUARDED PATCH REVIEW & UNDO ====================

    private Grid BuildPatchReviewModePanel(
        out TextBox patchRootBox,
        out TextBox patchInputBox,
        out StackPanel patchFilesPanel,
        out StackPanel diffPreviewPanel,
        out CheckBox confirmApplyCheck,
        out Button applyPatchButton,
        out Button undoPatchButton,
        out TextBlock patchStatusText)
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top controls
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Main split
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Guarded apply bar

        // Top controls
        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rootLbl = new TextBlock { Text = "Target Root:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        Grid.SetColumn(rootLbl, 0);
        topBar.Children.Add(rootLbl);

        patchRootBox = new TextBox
        {
            Text = @"C:\projects\WinUIToolbox",
            PlaceholderText = "Base directory for relative patch paths...",
            FontFamily = CodeWorkbenchTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(patchRootBox, 1);
        topBar.Children.Add(patchRootBox);

        Button loadPatchFileBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE8E5", "Load .patch", tooltip: "Open a .patch or .diff file");
        loadPatchFileBtn.Click += async (_, _) => await LoadPatchFileViaPickerAsync();
        Grid.SetColumn(loadPatchFileBtn, 2);
        topBar.Children.Add(loadPatchFileBtn);

        Button demoPatchBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE8F4", "Create Demo Patch", tooltip: "Create a safe temp sandbox file and sample diff");
        demoPatchBtn.Click += (_, _) => LoadSafeDemoPatch();
        Grid.SetColumn(demoPatchBtn, 3);
        topBar.Children.Add(demoPatchBtn);

        Button parseBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE721", "Parse & Verify", accent: true, tooltip: "Parse diff and check baseline hashes on disk");
        parseBtn.Click += (_, _) => ParseCurrentPatch();
        Grid.SetColumn(parseBtn, 4);
        topBar.Children.Add(parseBtn);

        Grid.SetRow(topBar, 0);
        panel.Children.Add(topBar);

        // Main Split: Left (Patch input + file checklist) | Right (Color-coded diff preview)
        var split = new Grid { ColumnSpacing = 10 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var leftCol = new Grid { RowSpacing = 8 };
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        patchInputBox = CodeWorkbenchTheme.MakeMonospaceEditor("Paste unified diff (--- a/... +++ b/... @@ ... @@) or === FILE: path === spec...", acceptsReturn: true, isReadOnly: false, minHeight: 120);
        Grid.SetRow(patchInputBox, 0);
        leftCol.Children.Add(patchInputBox);

        patchFilesPanel = new StackPanel { Spacing = 5 };
        var filesScroll = new ScrollViewer { Content = patchFilesPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Border filesCard = CodeWorkbenchTheme.MakeCard(this, filesScroll, new Thickness(8));
        Grid.SetRow(filesCard, 1);
        leftCol.Children.Add(filesCard);

        Grid.SetColumn(leftCol, 0);
        split.Children.Add(leftCol);

        diffPreviewPanel = new StackPanel { Spacing = 1 };
        var diffScroll = new ScrollViewer
        {
            Content = diffPreviewPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Border diffCard = CodeWorkbenchTheme.MakeCard(this, diffScroll, new Thickness(8));
        Grid.SetColumn(diffCard, 1);
        split.Children.Add(diffCard);

        Grid.SetRow(split, 1);
        panel.Children.Add(split);

        // Guarded Apply Bar
        var applyBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };

        confirmApplyCheck = new CheckBox
        {
            Content = "Confirm Apply to Disk",
            IsChecked = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        confirmApplyCheck.Checked += (_, _) => UpdatePatchButtonsState();
        confirmApplyCheck.Unchecked += (_, _) => UpdatePatchButtonsState();
        applyBar.Children.Add(confirmApplyCheck);

        applyPatchButton = CodeWorkbenchTheme.MakeIconTextButton("\uE73E", "Apply Selected", accent: true, tooltip: "Atomically apply selected patch files (checks baseline SHA-256 first)");
        applyPatchButton.IsEnabled = false;
        applyPatchButton.Click += (_, _) => ApplySelectedPatches();
        applyBar.Children.Add(applyPatchButton);

        undoPatchButton = CodeWorkbenchTheme.MakeIconTextButton("\uE7A7", "Undo Last Apply", tooltip: "Restore exact original files from the last applied batch");
        undoPatchButton.IsEnabled = false;
        undoPatchButton.Click += (_, _) => UndoLastPatchBatch();
        applyBar.Children.Add(undoPatchButton);

        patchStatusText = new TextBlock
        {
            Text = "Load or paste a patch, then click Parse & Verify.",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        applyBar.Children.Add(patchStatusText);

        Grid.SetRow(applyBar, 2);
        panel.Children.Add(applyBar);

        return panel;
    }

    private async Task LoadPatchFileViaPickerAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".patch");
        picker.FileTypeFilter.Add(".diff");
        picker.FileTypeFilter.Add("*");
        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path) || !File.Exists(file.Path))
        {
            return;
        }

        string text = await File.ReadAllTextAsync(file.Path, Encoding.UTF8);
        LoadPatchText(text, Path.GetDirectoryName(file.Path));
    }

    private void LoadSafeDemoPatch()
    {
        (string sandboxDir, string patchText) = _patchService.CreateSafeDemoPatch();
        _patchRootBox.Text = sandboxDir;
        _patchInputBox.Text = patchText;
        ParseCurrentPatch();
    }

    private void ParseCurrentPatch()
    {
        PatchParseResult result = _patchService.ParsePatch(_patchInputBox.Text, _patchRootBox.Text);
        _patchEntries = result.Entries.ToList();
        _selectedPatchEntry = _patchEntries.FirstOrDefault();
        _confirmApplyCheck.IsChecked = false;

        if (!result.Success)
        {
            _patchStatusText.Text = result.ErrorMessage ?? "Patch parse failed.";
        }
        else
        {
            int conflicts = _patchEntries.Count(e => e.HasConflict);
            _patchStatusText.Text = $"Parsed {_patchEntries.Count} file(s) · {conflicts} conflict(s).";
        }

        RenderPatchFiles();
        RenderDiffPreview(_selectedPatchEntry);
        UpdatePatchButtonsState();
    }

    private void RenderPatchFiles()
    {
        _patchFilesPanel.Children.Clear();
        if (_patchEntries.Count == 0)
        {
            _patchFilesPanel.Children.Add(new TextBlock
            {
                Text = "No parsed patch entries.",
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.SecondaryText(this)
            });
            return;
        }

        foreach (PatchEntry entry in _patchEntries)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                IsChecked = entry.IsSelected,
                IsEnabled = !entry.HasConflict,
                MinWidth = 24,
                VerticalAlignment = VerticalAlignment.Center
            };
            PatchEntry captured = entry;
            cb.Checked += (_, _) => { captured.IsSelected = true; UpdatePatchButtonsState(); };
            cb.Unchecked += (_, _) => { captured.IsSelected = false; UpdatePatchButtonsState(); };
            Grid.SetColumn(cb, 0);
            row.Children.Add(cb);

            var pathTb = new TextBlock
            {
                Text = Path.GetFileName(entry.TargetPath),
                FontSize = 12.5,
                FontWeight = ReferenceEquals(entry, _selectedPatchEntry) ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTipService.SetToolTip(pathTb, entry.TargetPath);
            Grid.SetColumn(pathTb, 1);
            row.Children.Add(pathTb);

            Border deltaPill = CodeWorkbenchTheme.MakePillBadge(
                $"+{entry.AddedLines} / -{entry.RemovedLines}",
                this,
                CodeWorkbenchTheme.InfoForeground(this),
                CodeWorkbenchTheme.InfoBackground(this));
            Grid.SetColumn(deltaPill, 2);
            row.Children.Add(deltaPill);

            if (entry.HasConflict)
            {
                Border conflictPill = CodeWorkbenchTheme.MakePillBadge(
                    "CONFLICT",
                    this,
                    CodeWorkbenchTheme.ErrorForeground(this),
                    CodeWorkbenchTheme.ErrorBackground(this));
                ToolTipService.SetToolTip(conflictPill, entry.ConflictReason ?? "Conflict");
                Grid.SetColumn(conflictPill, 3);
                row.Children.Add(conflictPill);
            }
            else
            {
                Border eolPill = CodeWorkbenchTheme.MakePillBadge(entry.UsesCrLf ? "CRLF" : "LF", this);
                Grid.SetColumn(eolPill, 3);
                row.Children.Add(eolPill);
            }

            Border card = CodeWorkbenchTheme.MakeCard(this, row, new Thickness(8, 5, 8, 5));
            if (ReferenceEquals(entry, _selectedPatchEntry))
            {
                card.BorderBrush = CodeWorkbenchTheme.AccentBrush(this);
            }
            card.Tapped += (_, _) =>
            {
                _selectedPatchEntry = captured;
                RenderPatchFiles();
                RenderDiffPreview(captured);
            };
            _patchFilesPanel.Children.Add(card);
        }
    }

    private void RenderDiffPreview(PatchEntry? entry)
    {
        _diffPreviewPanel.Children.Clear();
        if (entry is null)
        {
            _diffPreviewPanel.Children.Add(new TextBlock
            {
                Text = "Select a file on the left to inspect its diff preview.",
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.SecondaryText(this)
            });
            return;
        }

        if (entry.HasConflict)
        {
            _diffPreviewPanel.Children.Add(new Border
            {
                Background = CodeWorkbenchTheme.ErrorBackground(this),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 6),
                Child = new TextBlock
                {
                    Text = $"Conflict: {entry.ConflictReason}",
                    Foreground = CodeWorkbenchTheme.ErrorForeground(this),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        string[] lines = (entry.DiffPreview ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string line in lines)
        {
            Brush fg = CodeWorkbenchTheme.PrimaryText(this);
            Brush? bg = null;

            if (line.StartsWith("+++") || line.StartsWith("---"))
            {
                fg = CodeWorkbenchTheme.SecondaryText(this);
            }
            else if (line.StartsWith("@@"))
            {
                fg = CodeWorkbenchTheme.InfoForeground(this);
                bg = CodeWorkbenchTheme.InfoBackground(this);
            }
            else if (line.StartsWith('+'))
            {
                fg = CodeWorkbenchTheme.SuccessForeground(this);
                bg = CodeWorkbenchTheme.SuccessBackground(this);
            }
            else if (line.StartsWith('-'))
            {
                fg = CodeWorkbenchTheme.ErrorForeground(this);
                bg = CodeWorkbenchTheme.ErrorBackground(this);
            }

            var tb = new TextBlock
            {
                Text = line.Length == 0 ? " " : line,
                FontFamily = CodeWorkbenchTheme.MonospaceFont,
                FontSize = 12,
                Foreground = fg
            };

            if (bg is not null)
            {
                _diffPreviewPanel.Children.Add(new Border
                {
                    Background = bg,
                    Padding = new Thickness(4, 1, 4, 1),
                    Child = tb
                });
            }
            else
            {
                _diffPreviewPanel.Children.Add(tb);
            }
        }
    }

    private void UpdatePatchButtonsState()
    {
        bool confirmed = _confirmApplyCheck.IsChecked ?? false;
        bool hasSelected = _patchEntries.Any(e => e.IsSelected && !e.HasConflict);
        _applyPatchButton.IsEnabled = confirmed && hasSelected;
        _undoPatchButton.IsEnabled = _patchService.CanUndo;
    }

    private void ApplySelectedPatches()
    {
        bool confirmed = _confirmApplyCheck.IsChecked ?? false;
        PatchApplyResult res = _patchService.ApplySelected(_patchEntries, confirmed);
        _confirmApplyCheck.IsChecked = false;

        if (res.Success)
        {
            _patchStatusText.Text = $"Applied {res.AppliedCount} file(s) · Undo stack depth: {_patchService.UndoDepth}.";
            _context.Workbench.ShowNotification("Patch Applied", $"Successfully updated {res.AppliedCount} file(s).", NotificationLevel.Success);
        }
        else
        {
            _patchStatusText.Text = string.Join(" | ", res.Errors);
            _context.Workbench.ShowNotification("Patch Guard Blocked Apply", res.Errors.FirstOrDefault() ?? "Conflict detected.", NotificationLevel.Error);
        }

        RenderPatchFiles();
        RenderDiffPreview(_selectedPatchEntry);
        UpdatePatchButtonsState();
    }

    private void UndoLastPatchBatch()
    {
        PatchUndoResult undo = _patchService.UndoLastApply();
        if (undo.Success)
        {
            _patchService.RefreshConflicts(_patchEntries);
            _patchStatusText.Text = $"Restored {undo.RestoredCount} file(s) · Undo stack depth: {_patchService.UndoDepth}.";
            _context.Workbench.ShowNotification("Patch Undone", $"Restored {undo.RestoredCount} file(s) to previous state.", NotificationLevel.Info);
        }
        else
        {
            _patchStatusText.Text = string.Join(" | ", undo.Errors);
        }

        RenderPatchFiles();
        UpdatePatchButtonsState();
    }

    // ==================== MODE 4: TEST EXPLORER ====================

    private Grid BuildTestExplorerModePanel(
        out TextBox testRootBox,
        out TextBox testSearchBox,
        out ComboBox testRunnerFilterCombo,
        out ComboBox testStatusFilterCombo,
        out Button runAllTestsButton,
        out Button runSelectedTestsButton,
        out Button cancelTestsButton,
        out StackPanel testSummaryPills,
        out StackPanel testListPanel,
        out TextBox testOutputBox)
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Folder & Run bar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter & Summary bar
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.6, GridUnitType.Star) }); // Test list
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Failure/Raw output

        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        testRootBox = new TextBox
        {
            Text = Directory.Exists(@"C:\projects\WinUIToolbox") ? @"C:\projects\WinUIToolbox" : Environment.CurrentDirectory,
            PlaceholderText = "Project folder for .NET xUnit & Python unittest discovery...",
            FontFamily = CodeWorkbenchTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(testRootBox, 0);
        topBar.Children.Add(testRootBox);

        Button browseBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE8B7", "Browse");
        browseBtn.Click += async (_, _) => await BrowseFolderIntoAsync(_testRootBox, DiscoverTestsInFolder);
        Grid.SetColumn(browseBtn, 1);
        topBar.Children.Add(browseBtn);

        Button discoverBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE721", "Discover Tests", accent: true, tooltip: "Instant static AST/regex scan (no code execution)");
        discoverBtn.Click += (_, _) => DiscoverTestsInFolder();
        Grid.SetColumn(discoverBtn, 2);
        topBar.Children.Add(discoverBtn);

        runSelectedTestsButton = CodeWorkbenchTheme.MakeIconTextButton("\uE768", "Run Selected");
        runSelectedTestsButton.Click += async (_, _) => await RunTestsAsync(runAll: false);
        Grid.SetColumn(runSelectedTestsButton, 3);
        topBar.Children.Add(runSelectedTestsButton);

        runAllTestsButton = CodeWorkbenchTheme.MakeIconTextButton("\uE895", "Run All");
        runAllTestsButton.Click += async (_, _) => await RunTestsAsync(runAll: true);
        Grid.SetColumn(runAllTestsButton, 4);
        topBar.Children.Add(runAllTestsButton);

        cancelTestsButton = CodeWorkbenchTheme.MakeIconTextButton("\uE71A", "Cancel");
        cancelTestsButton.IsEnabled = false;
        cancelTestsButton.Click += (_, _) =>
        {
            _testRunCts?.Cancel();
            _testService.CancelActiveRun();
        };
        Grid.SetColumn(cancelTestsButton, 5);
        topBar.Children.Add(cancelTestsButton);

        Grid.SetRow(topBar, 0);
        panel.Children.Add(topBar);

        // Filter & Summary bar
        var filterBar = new Grid { ColumnSpacing = 8 };
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        testSearchBox = new TextBox { PlaceholderText = "Filter tests by name or suite..." };
        testSearchBox.TextChanged += (_, _) => RenderTestList();
        Grid.SetColumn(testSearchBox, 0);
        filterBar.Children.Add(testSearchBox);

        testRunnerFilterCombo = new ComboBox { MinWidth = 115 };
        testRunnerFilterCombo.Items.Add("All Runners");
        testRunnerFilterCombo.Items.Add(".NET");
        testRunnerFilterCombo.Items.Add("Python");
        testRunnerFilterCombo.SelectedIndex = 0;
        testRunnerFilterCombo.SelectionChanged += (_, _) => RenderTestList();
        Grid.SetColumn(testRunnerFilterCombo, 1);
        filterBar.Children.Add(testRunnerFilterCombo);

        testStatusFilterCombo = new ComboBox { MinWidth = 115 };
        testStatusFilterCombo.Items.Add("All Status");
        testStatusFilterCombo.Items.Add("Passed");
        testStatusFilterCombo.Items.Add("Failed");
        testStatusFilterCombo.Items.Add("Not Run");
        testStatusFilterCombo.SelectedIndex = 0;
        testStatusFilterCombo.SelectionChanged += (_, _) => RenderTestList();
        Grid.SetColumn(testStatusFilterCombo, 2);
        filterBar.Children.Add(testStatusFilterCombo);

        testSummaryPills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(testSummaryPills, 3);
        filterBar.Children.Add(testSummaryPills);

        Grid.SetRow(filterBar, 1);
        panel.Children.Add(filterBar);

        testListPanel = new StackPanel { Spacing = 4 };
        var listScroll = new ScrollViewer { Content = testListPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Border listCard = CodeWorkbenchTheme.MakeCard(this, listScroll, new Thickness(8));
        Grid.SetRow(listCard, 2);
        panel.Children.Add(listCard);

        testOutputBox = CodeWorkbenchTheme.MakeMonospaceEditor("Select a test or run tests to view output and failure tracebacks...", acceptsReturn: true, isReadOnly: true, minHeight: 90);
        Grid.SetRow(testOutputBox, 3);
        panel.Children.Add(testOutputBox);

        return panel;
    }

    private void DiscoverTestsInFolder()
    {
        string folder = _testRootBox.Text.Trim();
        _discoveredTests = _testService.DiscoverTests(folder).ToList();
        _selectedTestIds.Clear();
        RenderTestList();
    }

    private void RenderTestList(TestRunDelta? lastDelta = null)
    {
        _testSummaryPills.Children.Clear();
        _testListPanel.Children.Clear();

        int dotNetCount = _discoveredTests.Count(t => t.Runner == TestRunnerKind.DotNet);
        int pyCount = _discoveredTests.Count(t => t.Runner == TestRunnerKind.PythonUnittest);
        int passed = _discoveredTests.Count(t => t.LastStatus == TestRunStatus.Passed);
        int failed = _discoveredTests.Count(t => t.LastStatus == TestRunStatus.Failed);

        _testSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{_discoveredTests.Count} total", this));
        _testSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($".NET {dotNetCount} · Py {pyCount}", this));
        if (passed > 0) _testSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{passed} Passed", this, CodeWorkbenchTheme.SuccessForeground(this), CodeWorkbenchTheme.SuccessBackground(this)));
        if (failed > 0) _testSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"{failed} Failed", this, CodeWorkbenchTheme.ErrorForeground(this), CodeWorkbenchTheme.ErrorBackground(this)));
        if (lastDelta is not null && (lastDelta.Fixes > 0 || lastDelta.Regressions > 0))
        {
            _testSummaryPills.Children.Add(CodeWorkbenchTheme.MakePillBadge($"Δ +{lastDelta.Fixes} fix / -{lastDelta.Regressions} reg", this, CodeWorkbenchTheme.InfoForeground(this), CodeWorkbenchTheme.InfoBackground(this)));
        }

        string query = _testSearchBox.Text.Trim();
        int runnerIdx = _testRunnerFilterCombo.SelectedIndex;
        int statusIdx = _testStatusFilterCombo.SelectedIndex;

        IEnumerable<DiscoveredTestItem> filtered = _discoveredTests;
        if (runnerIdx == 1) filtered = filtered.Where(t => t.Runner == TestRunnerKind.DotNet);
        else if (runnerIdx == 2) filtered = filtered.Where(t => t.Runner == TestRunnerKind.PythonUnittest);

        if (statusIdx == 1) filtered = filtered.Where(t => t.LastStatus == TestRunStatus.Passed);
        else if (statusIdx == 2) filtered = filtered.Where(t => t.LastStatus == TestRunStatus.Failed);
        else if (statusIdx == 3) filtered = filtered.Where(t => t.LastStatus == TestRunStatus.NotRun);

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(t =>
                t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Suite.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        List<DiscoveredTestItem> visible = filtered.ToList();
        if (visible.Count == 0)
        {
            _testListPanel.Children.Add(new TextBlock
            {
                Text = "No matching tests found. Pick a project folder and click Discover Tests.",
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.SecondaryText(this)
            });
            return;
        }

        foreach (DiscoveredTestItem test in visible)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                IsChecked = _selectedTestIds.Contains(test.Id),
                MinWidth = 24,
                VerticalAlignment = VerticalAlignment.Center
            };
            DiscoveredTestItem captured = test;
            cb.Checked += (_, _) => _selectedTestIds.Add(captured.Id);
            cb.Unchecked += (_, _) => _selectedTestIds.Remove(captured.Id);
            Grid.SetColumn(cb, 0);
            row.Children.Add(cb);

            (Brush stFg, Brush stBg, string stText) = test.LastStatus switch
            {
                TestRunStatus.Passed => (CodeWorkbenchTheme.SuccessForeground(this), CodeWorkbenchTheme.SuccessBackground(this), "PASS"),
                TestRunStatus.Failed => (CodeWorkbenchTheme.ErrorForeground(this), CodeWorkbenchTheme.ErrorBackground(this), "FAIL"),
                TestRunStatus.Skipped => (CodeWorkbenchTheme.WarningForeground(this), CodeWorkbenchTheme.WarningBackground(this), "SKIP"),
                _ => (CodeWorkbenchTheme.SecondaryText(this), CodeWorkbenchTheme.SubtleSurface(this), "IDLE")
            };
            Border stPill = CodeWorkbenchTheme.MakePillBadge(stText, this, stFg, stBg);
            Grid.SetColumn(stPill, 1);
            row.Children.Add(stPill);

            Border fwPill = CodeWorkbenchTheme.MakePillBadge(test.FrameworkTag, this);
            Grid.SetColumn(fwPill, 2);
            row.Children.Add(fwPill);

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            nameStack.Children.Add(new TextBlock
            {
                Text = test.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $"{test.Suite} · Ln {test.LineNumber}",
                FontSize = 11,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(nameStack, 3);
            row.Children.Add(nameStack);

            if (test.DurationMs > 0)
            {
                var durTb = new TextBlock
                {
                    Text = $"{test.DurationMs:0} ms",
                    FontFamily = CodeWorkbenchTheme.MonospaceFont,
                    FontSize = 11.5,
                    Foreground = CodeWorkbenchTheme.SecondaryText(this),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(durTb, 4);
                row.Children.Add(durTb);
            }

            Border card = CodeWorkbenchTheme.MakeCard(this, row, new Thickness(8, 5, 8, 5));
            if (ReferenceEquals(_focusedTest, test))
            {
                card.BorderBrush = CodeWorkbenchTheme.AccentBrush(this);
            }
            card.Tapped += (_, _) =>
            {
                _focusedTest = captured;
                _testOutputBox.Text = string.IsNullOrWhiteSpace(captured.ErrorOutput)
                    ? $"{captured.Id} ({captured.FilePath}:{captured.LineNumber}) — Status: {captured.LastStatus}"
                    : captured.ErrorOutput;
                RenderTestList();
            };
            _testListPanel.Children.Add(card);
        }
    }

    private async Task RunTestsAsync(bool runAll)
    {
        List<DiscoveredTestItem> targets = runAll
            ? _discoveredTests
            : _discoveredTests.Where(t => _selectedTestIds.Contains(t.Id)).ToList();

        if (targets.Count == 0)
        {
            _context.Workbench.ShowNotification("No Tests Selected", "Check one or more tests or click Run All.", NotificationLevel.Info);
            return;
        }

        _testRunCts?.Cancel();
        _testRunCts?.Dispose();
        _testRunCts = new CancellationTokenSource();

        _runAllTestsButton.IsEnabled = false;
        _runSelectedTestsButton.IsEnabled = false;
        _cancelTestsButton.IsEnabled = true;
        _testOutputBox.Text = $"Running {targets.Count} test(s)...";

        TestRunSummary summary = await _testService.RunTestsAsync(
            targets,
            _testRootBox.Text.Trim(),
            TimeSpan.FromSeconds(120),
            _testRunCts.Token);

        if (_disposed) return;

        _runAllTestsButton.IsEnabled = true;
        _runSelectedTestsButton.IsEnabled = true;
        _cancelTestsButton.IsEnabled = false;

        _testOutputBox.Text = summary.RawOutput;
        RenderTestList(summary.Delta);

        _context.Workbench.ShowNotification(
            summary.Cancelled ? "Test Run Cancelled" : (summary.Failed == 0 ? "Tests Passed" : "Test Failures"),
            $"{summary.Passed} passed, {summary.Failed} failed, {summary.Skipped} skipped ({summary.TotalDurationMs:0} ms).",
            summary.Failed > 0 ? NotificationLevel.Warning : NotificationLevel.Success);
    }

    // ==================== MODE 5: LIBRARY EXPLORER ====================

    private Grid BuildLibraryExplorerModePanel(
        out TextBox libWorkspaceBox,
        out TextBox libSearchBox,
        out StackPanel libStatsHost,
        out StackPanel libListPanel)
    {
        var panel = new Grid { Padding = new Thickness(12), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Workspace + Scan
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Runtime filter pills + search
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Package list

        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        libWorkspaceBox = new TextBox
        {
            Text = Directory.Exists(@"C:\projects\WinUIToolbox") ? @"C:\projects\WinUIToolbox" : Environment.CurrentDirectory,
            PlaceholderText = "Workspace folder for .csproj, .venv, and node_modules scanning...",
            FontFamily = CodeWorkbenchTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(libWorkspaceBox, 0);
        topBar.Children.Add(libWorkspaceBox);

        Button browseBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE8B7", "Browse");
        browseBtn.Click += async (_, _) => await BrowseFolderIntoAsync(_libWorkspaceBox, () => _ = ScanLibrariesAsync());
        Grid.SetColumn(browseBtn, 1);
        topBar.Children.Add(browseBtn);

        Button scanBtn = CodeWorkbenchTheme.MakeIconTextButton("\uE72C", "Scan Libraries", accent: true, tooltip: "Scan .NET NuGet, Python site-packages, and Node.js packages");
        scanBtn.Click += async (_, _) => await ScanLibrariesAsync();
        Grid.SetColumn(scanBtn, 2);
        topBar.Children.Add(scanBtn);

        Grid.SetRow(topBar, 0);
        panel.Children.Add(topBar);

        // Runtime filter pills + Search
        var filterRow = new Grid { ColumnSpacing = 8 };
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        AddRuntimeFilterPill(pills, null, "All");
        AddRuntimeFilterPill(pills, LibraryRuntime.DotNet, ".NET NuGet");
        AddRuntimeFilterPill(pills, LibraryRuntime.Python, "Python");
        AddRuntimeFilterPill(pills, LibraryRuntime.Node, "Node.js");
        Grid.SetColumn(pills, 0);
        filterRow.Children.Add(pills);

        libSearchBox = new TextBox { PlaceholderText = "Search package name, version, or summary..." };
        libSearchBox.TextChanged += (_, _) => RenderLibraryList();
        Grid.SetColumn(libSearchBox, 1);
        filterRow.Children.Add(libSearchBox);

        libStatsHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(libStatsHost, 2);
        filterRow.Children.Add(libStatsHost);

        Grid.SetRow(filterRow, 1);
        panel.Children.Add(filterRow);

        libListPanel = new StackPanel { Spacing = 5 };
        var scroller = new ScrollViewer { Content = libListPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Border card = CodeWorkbenchTheme.MakeCard(this, scroller, new Thickness(8));
        Grid.SetRow(card, 2);
        panel.Children.Add(card);

        return panel;
    }

    private void AddRuntimeFilterPill(StackPanel host, LibraryRuntime? runtime, string label)
    {
        Button btn = CodeWorkbenchTheme.MakeChipButton(label);
        btn.Click += (_, _) =>
        {
            _selectedRuntimeFilter = runtime;
            RenderLibraryList();
        };
        if (runtime is not null)
        {
            _libFilterButtons[runtime.Value] = btn;
        }
        host.Children.Add(btn);
    }

    private async Task ScanLibrariesAsync()
    {
        _libraryScanCts?.Cancel();
        _libraryScanCts?.Dispose();
        _libraryScanCts = new CancellationTokenSource();
        CancellationToken ct = _libraryScanCts.Token;

        _libStatsHost.Children.Clear();
        _libStatsHost.Children.Add(CodeWorkbenchTheme.MakePillBadge("Scanning...", this));

        IReadOnlyList<LibraryPackageItem> items = await _libraryService.ScanAllAsync(_libWorkspaceBox.Text.Trim(), null, ct);
        if (_disposed || ct.IsCancellationRequested) return;

        _allPackages = items;
        RenderLibraryList();
    }

    private void RenderLibraryList()
    {
        _libStatsHost.Children.Clear();
        _libListPanel.Children.Clear();

        int dotNet = _allPackages.Count(p => p.Runtime == LibraryRuntime.DotNet);
        int python = _allPackages.Count(p => p.Runtime == LibraryRuntime.Python);
        int node = _allPackages.Count(p => p.Runtime == LibraryRuntime.Node);

        _libStatsHost.Children.Add(CodeWorkbenchTheme.MakePillBadge($".NET {dotNet}", this, CodeWorkbenchTheme.RuntimeAccent(this, LibraryRuntime.DotNet)));
        _libStatsHost.Children.Add(CodeWorkbenchTheme.MakePillBadge($"Python {python}", this, CodeWorkbenchTheme.RuntimeAccent(this, LibraryRuntime.Python)));
        _libStatsHost.Children.Add(CodeWorkbenchTheme.MakePillBadge($"Node {node}", this, CodeWorkbenchTheme.RuntimeAccent(this, LibraryRuntime.Node)));

        string query = _libSearchBox.Text.Trim();
        IEnumerable<LibraryPackageItem> filtered = _allPackages;
        if (_selectedRuntimeFilter is not null)
        {
            filtered = filtered.Where(p => p.Runtime == _selectedRuntimeFilter.Value);
        }
        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Version.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Source.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        List<LibraryPackageItem> visible = filtered.Take(350).ToList();
        if (visible.Count == 0)
        {
            _libListPanel.Children.Add(new TextBlock
            {
                Text = _allPackages.Count == 0
                    ? "Click 'Scan Libraries' to discover installed .NET NuGet, Python, and Node.js packages."
                    : "No packages match the current filter.",
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.SecondaryText(this)
            });
            return;
        }

        foreach (LibraryPackageItem pkg in visible)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string rtLabel = pkg.Runtime switch
            {
                LibraryRuntime.DotNet => ".NET",
                LibraryRuntime.Python => "Python",
                LibraryRuntime.Node => "Node.js",
                _ => pkg.Runtime.ToString()
            };
            Border rtPill = CodeWorkbenchTheme.MakePillBadge(rtLabel, this, CodeWorkbenchTheme.RuntimeAccent(this, pkg.Runtime));
            Grid.SetColumn(rtPill, 0);
            row.Children.Add(rtPill);

            var nameTb = new TextBlock
            {
                Text = pkg.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameTb, 1);
            row.Children.Add(nameTb);

            var verTb = new TextBlock
            {
                Text = pkg.Version,
                FontFamily = CodeWorkbenchTheme.MonospaceFont,
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.AccentText(this),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(verTb, 2);
            row.Children.Add(verTb);

            var detailStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            detailStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(pkg.Summary) ? pkg.Source : pkg.Summary,
                FontSize = 12,
                Foreground = CodeWorkbenchTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            detailStack.Children.Add(new TextBlock
            {
                Text = $"{pkg.Source} · {pkg.Location}",
                FontSize = 11,
                Foreground = CodeWorkbenchTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(detailStack, 3);
            row.Children.Add(detailStack);

            _libListPanel.Children.Add(CodeWorkbenchTheme.MakeCard(this, row, new Thickness(8, 5, 8, 5)));
        }
    }

    // ==================== HELPERS & THEME ====================

    private void RegisterModeTab(
        StackPanel strip,
        CodeWorkbenchMode mode,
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
        content.Children.Add(CodeWorkbenchTheme.MakeIcon(glyph, 13));
        content.Children.Add(new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6)
        };
        var indicator = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var wrapper = new StackPanel { Spacing = 0 };
        wrapper.Children.Add(btn);
        wrapper.Children.Add(indicator);

        btn.Click += (_, _) =>
        {
            SwitchMode(mode);
            if (mode == CodeWorkbenchMode.LibraryExplorer && _allPackages.Count == 0)
            {
                _ = ScanLibrariesAsync();
            }
        };

        strip.Children.Add(wrapper);
        _modeTabs[mode] = (btn, indicator, panel);
    }

    private void RefreshHeaderBadges()
    {
        _titleText.Text = _activeDraft.Title + (_activeDraft.IsDirty ? " *" : string.Empty);
        _headerBadgeHost.Children.Clear();
        _headerBadgeHost.Children.Add(CodeWorkbenchTheme.MakePillBadge(
            _activeDraft.Language.GetDisplayName(),
            this,
            CodeWorkbenchTheme.LanguageAccent(this, _activeDraft.Language)));

        if (_activeDraft.IsDirty)
        {
            _headerBadgeHost.Children.Add(CodeWorkbenchTheme.MakePillBadge(
                "Unsaved",
                this,
                CodeWorkbenchTheme.WarningForeground(this),
                CodeWorkbenchTheme.WarningBackground(this)));
        }
    }

    private void NotifyStatusBar()
    {
        int issues = _latestDiagnostics is null ? 0 : (_latestDiagnostics.ErrorCount + _latestDiagnostics.WarningCount);
        _onStatusChanged?.Invoke($"Code: {_activeDraft.Language.GetDisplayName()} · {issues} {(issues == 1 ? "issue" : "issues")}");
    }

    private void ApplyTheme()
    {
        Background = CodeWorkbenchTheme.PageBackground(this);
        _topBarBorder.Background = CodeWorkbenchTheme.CardBackground(this);
        _topBarBorder.BorderBrush = CodeWorkbenchTheme.DividerBrush(this);
        _titleText.Foreground = CodeWorkbenchTheme.PrimaryText(this);
        _completionBarBorder.Background = CodeWorkbenchTheme.SubtleSurface(this);
        _completionBarBorder.BorderBrush = CodeWorkbenchTheme.CardBorder(this);
        _completionHintText.Foreground = CodeWorkbenchTheme.SecondaryText(this);
        _lineNumbersText.Foreground = CodeWorkbenchTheme.SecondaryText(this);
        _runStatusText.Foreground = CodeWorkbenchTheme.SecondaryText(this);
        _patchStatusText.Foreground = CodeWorkbenchTheme.SecondaryText(this);

        foreach (KeyValuePair<CodeWorkbenchMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            entry.Value.Indicator.Background = CodeWorkbenchTheme.AccentBrush(this);
        }

        RenderDiagnostics();
    }

    private async Task BrowseFolderIntoAsync(TextBox targetBox, Action onPicked)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is not null && !string.IsNullOrWhiteSpace(folder.Path))
        {
            targetBox.Text = folder.Path;
            onPicked();
        }
    }
}

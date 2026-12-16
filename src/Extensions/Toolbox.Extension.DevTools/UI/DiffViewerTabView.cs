using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Pure-C# WinUI 3 Side-by-Side Text &amp; Canonical JSON Diff Viewer.
/// </summary>
internal sealed class DiffViewerTabView : UserControl
{
    private const int DefaultRenderRowCap = 600;

    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivated;

    private readonly TextBox _leftEditor;
    private readonly TextBox _rightEditor;
    private readonly TextBlock _leftHeaderLabel;
    private readonly TextBlock _rightHeaderLabel;
    private readonly Grid _inputPaneGrid;
    private readonly CheckBox _ignoreWhitespaceCheck;
    private readonly CheckBox _ignoreCaseCheck;
    private readonly CheckBox _canonicalJsonCheck;
    private readonly CheckBox _onlyChangesCheck;
    private readonly Button _toggleInputsButton;

    private readonly StackPanel _statsBar;
    private readonly Border _warningBanner;
    private readonly TextBlock _warningText;
    private readonly Border _diffOutputCard;
    private readonly Grid _diffHeaderBar;
    private readonly StackPanel _diffRowsPanel;

    private DiffResult? _lastResult;
    private bool _suppressUpdates;
    private bool _showAllRows;
    private bool _inputsVisible = true;

    public DiffViewerTabView(IExtensionContext context, Action<string>? onActivated = null)
    {
        _context = context;
        _onActivated = onActivated;

        var root = new Grid
        {
            Padding = new Thickness(14),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Options & stats
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Warning banner
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.95, GridUnitType.Star) }); // Input editors
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.45, GridUnitType.Star) }); // Diff viewer

        // Row 0: Toolbar
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        var btnLoadLeft = DevToolsTheme.MakeIconTextButton("\uE8E5", "Load Left File", tooltip: "Pick a file for the Left (Original) pane");
        btnLoadLeft.Click += async (_, _) => await PickAndLoadFileAsync(isLeft: true);

        var btnLoadRight = DevToolsTheme.MakeIconTextButton("\uE8E5", "Load Right File", tooltip: "Pick a file for the Right (Modified) pane");
        btnLoadRight.Click += async (_, _) => await PickAndLoadFileAsync(isLeft: false);

        var btnSwap = DevToolsTheme.MakeIconTextButton("\uE8AB", "Swap", tooltip: "Swap Left and Right inputs");
        btnSwap.Click += (_, _) => SwapSides();

        var btnSampleJson = DevToolsTheme.MakeIconTextButton("\uE943", "Sample JSON", tooltip: "Load sample JSON payloads with reordered keys & edits");
        btnSampleJson.Click += (_, _) => LoadSampleJsonPair();

        _toggleInputsButton = DevToolsTheme.MakeIconTextButton("\uE70D", "Hide Inputs", tooltip: "Toggle input editor panes to maximize diff output");
        _toggleInputsButton.Click += (_, _) => ToggleInputPanes();

        var btnCopySummary = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Diff", tooltip: "Copy unified diff text to clipboard");
        btnCopySummary.Click += (_, _) => CopyDiffToClipboard();

        var btnClear = DevToolsTheme.MakeIconTextButton("\uE74D", "Clear");
        btnClear.Click += (_, _) => ClearAll();

        toolbar.Children.Add(btnLoadLeft);
        toolbar.Children.Add(btnLoadRight);
        toolbar.Children.Add(btnSwap);
        toolbar.Children.Add(btnSampleJson);
        toolbar.Children.Add(_toggleInputsButton);
        toolbar.Children.Add(btnCopySummary);
        toolbar.Children.Add(btnClear);

        var toolbarScroll = new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(toolbarScroll, 0);
        root.Children.Add(toolbarScroll);

        // Row 1: Options + Stats stacked into 2 compact horizontally-scrollable rows so neither clips in narrow/split panes
        var optionsAndStatsStack = new StackPanel { Spacing = 6 };

        var checksPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        _ignoreWhitespaceCheck = new CheckBox { Content = "Ignore Whitespace", MinWidth = 0 };
        _ignoreCaseCheck = new CheckBox { Content = "Ignore Case", MinWidth = 0 };
        _canonicalJsonCheck = new CheckBox { Content = "Canonical JSON", MinWidth = 0 };
        ToolTipService.SetToolTip(_canonicalJsonCheck, "Pretty-print and sort JSON object keys alphabetically before diffing");
        _onlyChangesCheck = new CheckBox { Content = "Only Changes", MinWidth = 0 };

        _ignoreWhitespaceCheck.Checked += OnDiffOptionChanged;
        _ignoreWhitespaceCheck.Unchecked += OnDiffOptionChanged;
        _ignoreCaseCheck.Checked += OnDiffOptionChanged;
        _ignoreCaseCheck.Unchecked += OnDiffOptionChanged;
        _canonicalJsonCheck.Checked += OnDiffOptionChanged;
        _canonicalJsonCheck.Unchecked += OnDiffOptionChanged;
        _onlyChangesCheck.Checked += OnDiffOptionChanged;
        _onlyChangesCheck.Unchecked += OnDiffOptionChanged;

        checksPanel.Children.Add(_ignoreWhitespaceCheck);
        checksPanel.Children.Add(_ignoreCaseCheck);
        checksPanel.Children.Add(_canonicalJsonCheck);
        checksPanel.Children.Add(_onlyChangesCheck);

        var checksScroll = new ScrollViewer
        {
            Content = checksPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        _statsBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        var statsScroll = new ScrollViewer
        {
            Content = _statsBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        optionsAndStatsStack.Children.Add(checksScroll);
        optionsAndStatsStack.Children.Add(statsScroll);

        Grid.SetRow(optionsAndStatsStack, 1);
        root.Children.Add(optionsAndStatsStack);

        // Row 2: Warning Banner (for invalid Canonical JSON etc.)
        _warningText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        _warningBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _warningText
        };
        Grid.SetRow(_warningBanner, 2);
        root.Children.Add(_warningBanner);

        // Row 3: Side-by-Side Input Panes
        _inputPaneGrid = new Grid { ColumnSpacing = 10 };
        _inputPaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _inputPaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _leftHeaderLabel = DevToolsTheme.MakeSectionLabel("Original (Left)", this);
        _leftEditor = DevToolsTheme.MakeMonospaceEditor("Paste original text or JSON here…", minHeight: 110);
        _leftEditor.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates)
            {
                _showAllRows = false;
                RecomputeAndRender();
            }
        };

        var leftCol = new Grid { RowSpacing = 4 };
        leftCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_leftHeaderLabel, 0);
        Grid.SetRow(_leftEditor, 1);
        leftCol.Children.Add(_leftHeaderLabel);
        leftCol.Children.Add(_leftEditor);
        Grid.SetColumn(leftCol, 0);
        _inputPaneGrid.Children.Add(leftCol);

        _rightHeaderLabel = DevToolsTheme.MakeSectionLabel("Modified (Right)", this);
        _rightEditor = DevToolsTheme.MakeMonospaceEditor("Paste modified text or JSON here…", minHeight: 110);
        _rightEditor.TextChanged += (_, _) =>
        {
            if (!_suppressUpdates)
            {
                _showAllRows = false;
                RecomputeAndRender();
            }
        };

        var rightCol = new Grid { RowSpacing = 4 };
        rightCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_rightHeaderLabel, 0);
        Grid.SetRow(_rightEditor, 1);
        rightCol.Children.Add(_rightHeaderLabel);
        rightCol.Children.Add(_rightEditor);
        Grid.SetColumn(rightCol, 1);
        _inputPaneGrid.Children.Add(rightCol);

        Grid.SetRow(_inputPaneGrid, 3);
        root.Children.Add(_inputPaneGrid);

        // Row 4: Side-by-Side Diff Output Table
        var diffContainer = new Grid();
        diffContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diffContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _diffHeaderBar = BuildDiffHeaderRow();
        Grid.SetRow(_diffHeaderBar, 0);
        diffContainer.Children.Add(_diffHeaderBar);

        _diffRowsPanel = new StackPanel { Spacing = 0 };
        var diffScroll = new ScrollViewer
        {
            Content = _diffRowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(diffScroll, 1);
        diffContainer.Children.Add(diffScroll);

        _diffOutputCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = diffContainer
        };
        Grid.SetRow(_diffOutputCard, 4);
        root.Children.Add(_diffOutputCard);

        Content = root;
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RenderDiffRows();
        };
        Loaded += (_, _) =>
        {
            _onActivated?.Invoke("Diff Viewer");
            ApplyTheme();
            RenderDiffRows();
        };

        LoadSampleJsonPair();
        ApplyTheme();
    }

    public void LoadTexts(
        string leftText,
        string rightText,
        string? leftLabel = null,
        string? rightLabel = null,
        bool enableCanonicalJson = false)
    {
        _suppressUpdates = true;
        try
        {
            _leftEditor.Text = leftText ?? string.Empty;
            _rightEditor.Text = rightText ?? string.Empty;
            _leftHeaderLabel.Text = (leftLabel ?? "Original (Left)").ToUpperInvariant();
            _rightHeaderLabel.Text = (rightLabel ?? "Modified (Right)").ToUpperInvariant();
            _canonicalJsonCheck.IsChecked = enableCanonicalJson;
            _showAllRows = false;
        }
        finally
        {
            _suppressUpdates = false;
        }

        RecomputeAndRender();
    }

    public async Task LoadFilesAsync(string leftPath, string rightPath)
    {
        try
        {
            string leftContent = await File.ReadAllTextAsync(leftPath);
            string rightContent = await File.ReadAllTextAsync(rightPath);
            bool bothJson = leftPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                            rightPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

            _context.Workbench.DispatchOnUIThread(() =>
            {
                LoadTexts(
                    leftContent,
                    rightContent,
                    leftLabel: $"Left: {Path.GetFileName(leftPath)}",
                    rightLabel: $"Right: {Path.GetFileName(rightPath)}",
                    enableCanonicalJson: bothJson);
            });
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DevTools.Diff", "Failed to load files for comparison.", ex);
            _context.Workbench.ShowNotification("Diff Load Error", ex.Message, NotificationLevel.Error);
        }
    }

    private void OnDiffOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressUpdates)
        {
            RecomputeAndRender();
        }
    }

    private void ToggleInputPanes()
    {
        _inputsVisible = !_inputsVisible;
        _inputPaneGrid.Visibility = _inputsVisible ? Visibility.Visible : Visibility.Collapsed;

        if (Content is Grid root && root.RowDefinitions.Count >= 5)
        {
            root.RowDefinitions[3].Height = _inputsVisible
                ? new GridLength(0.95, GridUnitType.Star)
                : new GridLength(0, GridUnitType.Pixel);
        }

        if (_toggleInputsButton.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock tb)
        {
            tb.Text = _inputsVisible ? "Hide Inputs" : "Show Inputs";
        }
    }

    private void SwapSides()
    {
        _suppressUpdates = true;
        try
        {
            (_leftEditor.Text, _rightEditor.Text) = (_rightEditor.Text, _leftEditor.Text);
            (_leftHeaderLabel.Text, _rightHeaderLabel.Text) = (_rightHeaderLabel.Text, _leftHeaderLabel.Text);
        }
        finally
        {
            _suppressUpdates = false;
        }

        RecomputeAndRender();
    }

    private void ClearAll()
    {
        LoadTexts(string.Empty, string.Empty, "Original (Left)", "Modified (Right)", enableCanonicalJson: false);
    }

    private void LoadSampleJsonPair()
    {
        const string sampleLeft =
            """
            {
              "service": "winui-toolbox",
              "version": "1.0.0",
              "features": {
                "hotReload": false,
                "splitView": false,
                "themes": ["Dark", "Light"]
              },
              "timeoutSeconds": 30,
              "deprecatedFlag": true
            }
            """;

        const string sampleRight =
            """
            {
              "version": "2.0.0",
              "service": "winui-toolbox",
              "timeoutSeconds": 30,
              "features": {
                "themes": ["Dark", "Light", "Midnight Slate"],
                "splitView": true,
                "hotReload": true
              },
              "extensionsCount": 5
            }
            """;

        LoadTexts(sampleLeft, sampleRight, "Original (v1.json)", "Modified (v2.json)", enableCanonicalJson: true);
    }

    private async Task PickAndLoadFileAsync(bool isLeft)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string text = await File.ReadAllTextAsync(file.Path);
            _suppressUpdates = true;
            try
            {
                if (isLeft)
                {
                    _leftEditor.Text = text;
                    _leftHeaderLabel.Text = $"LEFT: {file.Name}".ToUpperInvariant();
                }
                else
                {
                    _rightEditor.Text = text;
                    _rightHeaderLabel.Text = $"RIGHT: {file.Name}".ToUpperInvariant();
                }
            }
            finally
            {
                _suppressUpdates = false;
            }

            RecomputeAndRender();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DevTools.Diff", "Failed to pick file.", ex);
            _context.Workbench.ShowNotification("File Load Error", ex.Message, NotificationLevel.Error);
        }
    }

    private void CopyDiffToClipboard()
    {
        if (_lastResult is null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# Diff Summary: +{_lastResult.AddedCount} added, -{_lastResult.RemovedCount} removed, ~{_lastResult.ModifiedCount} modified, ={_lastResult.UnchangedCount} unchanged");
        foreach (DiffRow row in _lastResult.Rows)
        {
            switch (row.Kind)
            {
                case DiffLineKind.Unchanged:
                    sb.AppendLine($"  {row.LeftText}");
                    break;
                case DiffLineKind.Removed:
                    sb.AppendLine($"- {row.LeftText}");
                    break;
                case DiffLineKind.Added:
                    sb.AppendLine($"+ {row.RightText}");
                    break;
                case DiffLineKind.Modified:
                    sb.AppendLine($"- {row.LeftText}");
                    sb.AppendLine($"+ {row.RightText}");
                    break;
            }
        }

        _context.Workbench.CopyToClipboard(sb.ToString());
        _context.Workbench.ShowNotification("Diff Copied", $"Copied {_lastResult.TotalRows} diff rows to clipboard.", NotificationLevel.Success);
    }

    private void RecomputeAndRender()
    {
        var options = new DiffOptions
        {
            IgnoreWhitespace = _ignoreWhitespaceCheck.IsChecked == true,
            IgnoreCase = _ignoreCaseCheck.IsChecked == true,
            CanonicalJson = _canonicalJsonCheck.IsChecked == true
        };

        _lastResult = TextDiffEngine.ComputeDiff(_leftEditor.Text, _rightEditor.Text, options);
        RenderStatsAndWarning();
        RenderDiffRows();
    }

    private void ApplyTheme()
    {
        _leftHeaderLabel.Foreground = DevToolsTheme.SecondaryText(this);
        _rightHeaderLabel.Foreground = DevToolsTheme.SecondaryText(this);
        _diffOutputCard.Background = DevToolsTheme.CodeSurface(this);
        _diffOutputCard.BorderBrush = DevToolsTheme.CardBorder(this);
        _diffHeaderBar.Background = DevToolsTheme.SubtleSurface(this);
        _warningBanner.Background = DevToolsTheme.WarningBackground(this);
        _warningBanner.BorderBrush = DevToolsTheme.WarningForeground(this);
        _warningText.Foreground = DevToolsTheme.WarningForeground(this);
        RenderStatsAndWarning();
    }

    private void RenderStatsAndWarning()
    {
        _statsBar.Children.Clear();
        if (_lastResult is null)
        {
            return;
        }

        _statsBar.Children.Add(DevToolsTheme.MakePillBadge(
            $"+{_lastResult.AddedCount} added",
            this,
            DevToolsTheme.SuccessForeground(this),
            DevToolsTheme.SuccessBackground(this)));

        _statsBar.Children.Add(DevToolsTheme.MakePillBadge(
            $"-{_lastResult.RemovedCount} removed",
            this,
            DevToolsTheme.ErrorForeground(this),
            DevToolsTheme.ErrorBackground(this)));

        _statsBar.Children.Add(DevToolsTheme.MakePillBadge(
            $"~{_lastResult.ModifiedCount} modified",
            this,
            DevToolsTheme.WarningForeground(this),
            DevToolsTheme.WarningBackground(this)));

        _statsBar.Children.Add(DevToolsTheme.MakePillBadge(
            $"={_lastResult.UnchangedCount} same",
            this));

        if (_lastResult.UsedCanonicalJson)
        {
            _statsBar.Children.Add(DevToolsTheme.MakePillBadge(
                "Canonical JSON",
                this,
                DevToolsTheme.InfoForeground(this),
                DevToolsTheme.InfoBackground(this)));
        }

        if (!string.IsNullOrEmpty(_lastResult.Warning))
        {
            _warningText.Text = $"Canonical JSON fallback: {_lastResult.Warning}";
            _warningBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _warningBanner.Visibility = Visibility.Collapsed;
        }
    }

    private Grid BuildDiffHeaderRow()
    {
        var grid = new Grid
        {
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddHeaderCell(grid, 0, "L#", HorizontalAlignment.Right);
        AddHeaderCell(grid, 1, "ORIGINAL (LEFT)", HorizontalAlignment.Left);
        AddHeaderCell(grid, 2, "Δ", HorizontalAlignment.Center);
        AddHeaderCell(grid, 3, "R#", HorizontalAlignment.Right);
        AddHeaderCell(grid, 4, "MODIFIED (RIGHT)", HorizontalAlignment.Left);
        return grid;
    }

    private void AddHeaderCell(Grid grid, int col, string text, HorizontalAlignment align)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = align,
            Margin = new Thickness(4, 0, 4, 0),
            Foreground = DevToolsTheme.SecondaryText(this)
        };
        tb.ActualThemeChanged += (_, _) => tb.Foreground = DevToolsTheme.SecondaryText(tb);
        Grid.SetColumn(tb, col);
        grid.Children.Add(tb);
    }

    private void RenderDiffRows()
    {
        _diffRowsPanel.Children.Clear();
        if (_lastResult is null)
        {
            return;
        }

        bool onlyChanges = _onlyChangesCheck.IsChecked == true;
        bool isLight = DevToolsTheme.IsLight(this);

        Brush addedBg = new SolidColorBrush(isLight ? Color.FromArgb(46, 35, 165, 89) : Color.FromArgb(52, 46, 160, 67));
        Brush removedBg = new SolidColorBrush(isLight ? Color.FromArgb(46, 218, 55, 60) : Color.FromArgb(52, 248, 81, 73));
        Brush modifiedLeftBg = new SolidColorBrush(isLight ? Color.FromArgb(42, 230, 140, 20) : Color.FromArgb(48, 210, 153, 34));
        Brush modifiedRightBg = new SolidColorBrush(isLight ? Color.FromArgb(42, 30, 136, 229) : Color.FromArgb(48, 56, 139, 253));
        Brush emptyCellBg = new SolidColorBrush(isLight ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255));
        Brush transparent = new SolidColorBrush(Colors.Transparent);

        Brush primaryFg = DevToolsTheme.PrimaryText(this);
        Brush gutterFg = DevToolsTheme.SecondaryText(this);
        Brush divider = DevToolsTheme.DividerBrush(this);

        int rendered = 0;
        int totalMatching = 0;

        foreach (DiffRow row in _lastResult.Rows)
        {
            if (onlyChanges && row.Kind == DiffLineKind.Unchanged)
            {
                continue;
            }

            totalMatching++;
            if (!_showAllRows && rendered >= DefaultRenderRowCap)
            {
                continue;
            }

            rendered++;

            (Brush leftBg, Brush rightBg, string marker, Brush markerFg) = row.Kind switch
            {
                DiffLineKind.Added => (emptyCellBg, addedBg, "+", DevToolsTheme.SuccessForeground(this)),
                DiffLineKind.Removed => (removedBg, emptyCellBg, "-", DevToolsTheme.ErrorForeground(this)),
                DiffLineKind.Modified => (modifiedLeftBg, modifiedRightBg, "~", DevToolsTheme.WarningForeground(this)),
                _ => (transparent, transparent, " ", gutterFg)
            };

            var rowGrid = new Grid
            {
                BorderBrush = divider,
                BorderThickness = new Thickness(0, 0, 0, 0.5)
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left line number
            var leftNum = new Border
            {
                Background = leftBg,
                Padding = new Thickness(4, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = row.LeftLineNumber?.ToString() ?? string.Empty,
                    FontFamily = DevToolsTheme.MonospaceFont,
                    FontSize = 11.5,
                    Foreground = gutterFg,
                    HorizontalAlignment = HorizontalAlignment.Right
                }
            };
            Grid.SetColumn(leftNum, 0);

            // Left line text
            var leftText = new Border
            {
                Background = leftBg,
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = row.LeftText,
                    FontFamily = DevToolsTheme.MonospaceFont,
                    FontSize = 12,
                    Foreground = primaryFg,
                    IsTextSelectionEnabled = true
                }
            };
            Grid.SetColumn(leftText, 1);

            // Change marker
            var markerCell = new Border
            {
                Background = transparent,
                BorderBrush = divider,
                BorderThickness = new Thickness(1, 0, 1, 0),
                Padding = new Thickness(2, 2, 2, 2),
                Child = new TextBlock
                {
                    Text = marker,
                    FontFamily = DevToolsTheme.MonospaceFont,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = markerFg,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            Grid.SetColumn(markerCell, 2);

            // Right line number
            var rightNum = new Border
            {
                Background = rightBg,
                Padding = new Thickness(4, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = row.RightLineNumber?.ToString() ?? string.Empty,
                    FontFamily = DevToolsTheme.MonospaceFont,
                    FontSize = 11.5,
                    Foreground = gutterFg,
                    HorizontalAlignment = HorizontalAlignment.Right
                }
            };
            Grid.SetColumn(rightNum, 3);

            // Right line text
            var rightText = new Border
            {
                Background = rightBg,
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = row.RightText,
                    FontFamily = DevToolsTheme.MonospaceFont,
                    FontSize = 12,
                    Foreground = primaryFg,
                    IsTextSelectionEnabled = true
                }
            };
            Grid.SetColumn(rightText, 4);

            rowGrid.Children.Add(leftNum);
            rowGrid.Children.Add(leftText);
            rowGrid.Children.Add(markerCell);
            rowGrid.Children.Add(rightNum);
            rowGrid.Children.Add(rightText);

            _diffRowsPanel.Children.Add(rowGrid);
        }

        if (totalMatching == 0)
        {
            _diffRowsPanel.Children.Add(new TextBlock
            {
                Text = _lastResult.HasDifferences
                    ? "No rows match current filter."
                    : "Inputs are identical (0 differences).",
                FontSize = 12.5,
                Foreground = DevToolsTheme.SecondaryText(this),
                Margin = new Thickness(14, 18, 14, 18)
            });
        }
        else if (!_showAllRows && totalMatching > DefaultRenderRowCap)
        {
            var showAllBtn = DevToolsTheme.MakeIconTextButton(
                "\uE70D",
                $"Showing first {DefaultRenderRowCap} of {totalMatching} rows — Show All");
            showAllBtn.Margin = new Thickness(10);
            showAllBtn.Click += (_, _) =>
            {
                _showAllRows = true;
                RenderDiffRows();
            };
            _diffRowsPanel.Children.Add(showAllBtn);
        }
    }
}

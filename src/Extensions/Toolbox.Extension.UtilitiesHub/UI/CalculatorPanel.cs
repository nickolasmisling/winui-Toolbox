using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;
using Windows.System;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Mode 1: Exact-Decimal Scientific Calculator (keypad + tape history),
/// 64-bit Programmer Base Converter (DEC/HEX/BIN/OCT) &amp; Bitwise Bar,
/// and exact-decimal Storage/Temperature/Time Unit Converter.
/// </summary>
internal sealed class CalculatorPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly DecimalCalculatorService _calcService;
    private readonly Action<string>? _onActivity;

    private AngleUnit _angleUnit = AngleUnit.Radians;
    private bool _progUnsigned;
    private ProgrammerBase _progBase = ProgrammerBase.Dec;
    private ProgrammerNumberResult _lastProgResult;
    private UnitCategory _unitCategory = UnitCategory.Storage;
    private bool _suppressProgUpdates;
    private bool _suppressUnitUpdates;

    // Scientific Calculator controls
    private readonly TextBox _expressionBox;
    private readonly Button _angleToggleButton;
    private readonly Border _resultSurface;
    private readonly TextBlock _resultValueText;
    private readonly TextBlock _resultMetaText;
    private readonly Border _calcErrorBanner;
    private readonly TextBlock _calcErrorText;
    private readonly StackPanel _tapeListPanel;
    private readonly TextBlock _tapeCountLabel;

    // Programmer controls
    private readonly Button _signedModeButton;
    private readonly ComboBox _progBaseCombo;
    private readonly TextBox _progInputBox;
    private readonly TextBox _progOperandBBox;
    private readonly Border _progErrorBanner;
    private readonly TextBlock _progErrorText;
    private readonly TextBlock _decValueText;
    private readonly TextBlock _hexValueText;
    private readonly TextBlock _binValueText;
    private readonly TextBlock _octValueText;
    private readonly TextBlock _progMetaText;

    // Unit Converter controls
    private readonly Dictionary<UnitCategory, Button> _unitCatButtons = new();
    private readonly TextBox _unitValueBox;
    private readonly ComboBox _unitFromCombo;
    private readonly StackPanel _unitResultsPanel;
    private readonly TextBlock _unitErrorText;

    public CalculatorPanel(
        IExtensionContext context,
        DecimalCalculatorService calcService,
        Action<string>? onActivity = null)
    {
        _context = context;
        _calcService = calcService;
        _onActivity = onActivity;
        _lastProgResult = DecimalCalculatorService.FormatProgrammerNumber(255L, 255UL, isUnsigned: false);

        var outerStack = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(12, 10, 12, 16)
        };

        // ==================== ROW 1: SCIENTIFIC CALCULATOR + TAPE HISTORY ====================
        var topGrid = new Grid { ColumnSpacing = 12 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 340 });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 240 });

        Border calcCard = BuildScientificCard(
            out _expressionBox,
            out _angleToggleButton,
            out _resultSurface,
            out _resultValueText,
            out _resultMetaText,
            out _calcErrorBanner,
            out _calcErrorText);
        Grid.SetColumn(calcCard, 0);
        topGrid.Children.Add(calcCard);

        Border tapeCard = BuildTapeCard(out _tapeListPanel, out _tapeCountLabel);
        Grid.SetColumn(tapeCard, 1);
        topGrid.Children.Add(tapeCard);

        outerStack.Children.Add(topGrid);

        // ==================== ROW 2: PROGRAMMER CONVERTER + UNIT CONVERTER ====================
        var bottomGrid = new Grid { ColumnSpacing = 12 };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });

        Border progCard = BuildProgrammerCard(
            out _signedModeButton,
            out _progBaseCombo,
            out _progInputBox,
            out _progOperandBBox,
            out _progErrorBanner,
            out _progErrorText,
            out _decValueText,
            out _hexValueText,
            out _binValueText,
            out _octValueText,
            out _progMetaText);
        Grid.SetColumn(progCard, 0);
        bottomGrid.Children.Add(progCard);

        Border unitCard = BuildUnitConverterCard(
            out _unitValueBox,
            out _unitFromCombo,
            out _unitResultsPanel,
            out _unitErrorText);
        Grid.SetColumn(unitCard, 1);
        bottomGrid.Children.Add(unitCard);

        outerStack.Children.Add(bottomGrid);

        Content = new ScrollViewer
        {
            Content = outerStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            EvaluateLivePreview();
            RefreshProgrammerView();
            RefreshUnitConversions();
        };

        // Explicit initial calculations in constructor (never rely on pre-Loaded TextChanged)
        _expressionBox.Text = "0.1 + 0.2";
        EvaluateExpression(recordToTape: true);
        _progInputBox.Text = "255";
        RefreshProgrammerView();
        PopulateUnitCombo(UnitCategory.Storage, defaultUnitCode: "GiB");
        _unitValueBox.Text = "1";
        RefreshUnitConversions();
        ApplyTheme();
    }

    private Border BuildScientificCard(
        out TextBox expressionBox,
        out Button angleToggleButton,
        out Border resultSurface,
        out TextBlock resultValueText,
        out TextBlock resultMetaText,
        out Border errorBanner,
        out TextBlock errorText)
    {
        var panel = new StackPanel { Spacing = 8 };

        // Header
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uE8EF", 15, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Exact Decimal Scientific Calculator",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(UtilitiesTheme.MakePillBadge("28-digit Decimal", this, UtilitiesTheme.InfoForeground(this), UtilitiesTheme.InfoBackground(this)));
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        angleToggleButton = new Button
        {
            Content = "RAD",
            Padding = new Thickness(10, 3, 10, 3),
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 11.5,
            MinHeight = 26
        };
        ToolTipService.SetToolTip(angleToggleButton, "Toggle trigonometry angle unit (Radians / Degrees)");
        angleToggleButton.Click += (_, _) =>
        {
            _angleUnit = _angleUnit == AngleUnit.Radians ? AngleUnit.Degrees : AngleUnit.Radians;
            _angleToggleButton.Content = _angleUnit == AngleUnit.Radians ? "RAD" : "DEG";
            EvaluateLivePreview();
        };
        Grid.SetColumn(angleToggleButton, 1);
        header.Children.Add(angleToggleButton);

        Button copyResBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Copy", accent: false, "Copy evaluated result");
        copyResBtn.Click += (_, _) =>
        {
            string val = _resultValueText.Text;
            if (!string.IsNullOrWhiteSpace(val))
            {
                _context.Workbench.CopyToClipboard(val);
                _context.Workbench.ShowNotification("Copied Result", val, NotificationLevel.Success);
            }
        };
        Grid.SetColumn(copyResBtn, 2);
        header.Children.Add(copyResBtn);
        panel.Children.Add(header);

        // Expression input row
        var exprRow = new Grid { ColumnSpacing = 6 };
        exprRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        exprRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        exprRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        expressionBox = new TextBox
        {
            PlaceholderText = "e.g. 0.1 + 0.2, sqrt(2), round(pi * 12.5^2, 4), max(10, 25)",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        expressionBox.TextChanged += (_, _) => EvaluateLivePreview();
        expressionBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                EvaluateExpression(recordToTape: true);
                e.Handled = true;
            }
        };
        Grid.SetColumn(expressionBox, 0);
        exprRow.Children.Add(expressionBox);

        Button evalBtn = UtilitiesTheme.MakeIconTextButton("\uE94E", "=", accent: true, "Evaluate & add to Tape (Enter)");
        evalBtn.Click += (_, _) => EvaluateExpression(recordToTape: true);
        Grid.SetColumn(evalBtn, 1);
        exprRow.Children.Add(evalBtn);

        Button clearBtn = UtilitiesTheme.MakeCompactIconButton("\uE711", "Clear expression");
        clearBtn.Click += (_, _) =>
        {
            _expressionBox.Text = string.Empty;
            _expressionBox.Focus(FocusState.Programmatic);
        };
        Grid.SetColumn(clearBtn, 2);
        exprRow.Children.Add(clearBtn);
        panel.Children.Add(exprRow);

        // Result surface
        resultValueText = new TextBlock
        {
            Text = "0",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap
        };
        resultMetaText = new TextBlock
        {
            Text = "Exact decimal evaluation",
            FontSize = 11.5
        };

        var resultStack = new StackPanel { Spacing = 2 };
        resultStack.Children.Add(resultValueText);
        resultStack.Children.Add(resultMetaText);

        resultSurface = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Child = resultStack
        };
        panel.Children.Add(resultSurface);

        // Error banner
        errorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = errorText
        };
        panel.Children.Add(errorBanner);

        // Quick Example Expression Chips
        var chipsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        string[] sampleExpressions =
        [
            "0.1 + 0.2",
            "sqrt(2)",
            "round(pi * 12.5^2, 4)",
            "2^64 - 1",
            "sin(pi / 6)",
            "log(1000) + ln(e^2)"
        ];
        foreach (string expr in sampleExpressions)
        {
            string captured = expr;
            Button chip = UtilitiesTheme.MakeChipButton(captured, "Click to evaluate sample expression");
            chip.Click += (_, _) =>
            {
                _expressionBox.Text = captured;
                EvaluateExpression(recordToTape: true);
            };
            chipsPanel.Children.Add(chip);
        }

        panel.Children.Add(new ScrollViewer
        {
            Content = chipsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        // Interactive Keypad Grid (5 rows x 6 cols)
        panel.Children.Add(BuildKeypadGrid());

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private Grid BuildKeypadGrid()
    {
        var grid = new Grid { ColumnSpacing = 5, RowSpacing = 5 };
        for (int c = 0; c < 6; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        (string Label, string Insert, bool IsAccent, bool IsAction)[,] keys =
        {
            { ("C", "CLEAR", false, true), ("⌫", "BACK", false, true), ("(", "(", false, false), (")", ")", false, false), ("%", " % ", false, false), ("÷", " / ", false, false) },
            { ("sqrt", "sqrt(", false, false), ("7", "7", false, false), ("8", "8", false, false), ("9", "9", false, false), ("×", " * ", false, false), ("^", "^", false, false) },
            { ("pi", "pi", false, false), ("4", "4", false, false), ("5", "5", false, false), ("6", "6", false, false), ("−", " - ", false, false), ("abs", "abs(", false, false) },
            { ("e", "e", false, false), ("1", "1", false, false), ("2", "2", false, false), ("3", "3", false, false), ("+", " + ", false, false), ("round", "round(", false, false) },
            { ("sin", "sin(", false, false), ("0", "0", false, false), (".", ".", false, false), ("ans", "ans", false, false), ("ln", "ln(", false, false), ("=", "EVAL", true, true) }
        };

        for (int r = 0; r < keys.GetLength(0); r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < keys.GetLength(1); c++)
            {
                var (label, insert, isAccent, isAction) = keys[r, c];
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = label,
                        FontFamily = UtilitiesTheme.MonospaceFont,
                        FontSize = 12.5,
                        FontWeight = isAccent ? FontWeights.Bold : FontWeights.SemiBold
                    },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 32,
                    Padding = new Thickness(4, 4, 4, 4)
                };

                if (isAccent && UtilitiesTheme.TryGetStyle("AccentButtonStyle") is { } accentStyle)
                {
                    btn.Style = accentStyle;
                }

                string actionToken = insert;
                bool actionFlag = isAction;
                btn.Click += (_, _) => HandleKeypadClick(actionToken, actionFlag);

                Grid.SetRow(btn, r);
                Grid.SetColumn(btn, c);
                grid.Children.Add(btn);
            }
        }

        return grid;
    }

    private void HandleKeypadClick(string token, bool isAction)
    {
        if (isAction)
        {
            switch (token)
            {
                case "CLEAR":
                    _expressionBox.Text = string.Empty;
                    return;
                case "BACK":
                    if (_expressionBox.Text.Length > 0)
                    {
                        _expressionBox.Text = _expressionBox.Text[..^1];
                    }
                    return;
                case "EVAL":
                    EvaluateExpression(recordToTape: true);
                    return;
            }
        }

        int caret = _expressionBox.SelectionStart;
        string current = _expressionBox.Text ?? string.Empty;
        if (caret < 0 || caret > current.Length)
        {
            caret = current.Length;
        }

        _expressionBox.Text = current.Insert(caret, token);
        _expressionBox.SelectionStart = caret + token.Length;
        _expressionBox.Focus(FocusState.Programmatic);
    }

    private Border BuildTapeCard(out StackPanel tapeListPanel, out TextBlock tapeCountLabel)
    {
        var grid = new Grid { RowSpacing = 8 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uE81C", 14, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Tape History",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        tapeCountLabel = new TextBlock
        {
            Text = "(0)",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleStack.Children.Add(tapeCountLabel);
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        Button clearTapeBtn = UtilitiesTheme.MakeIconTextButton("\uE74D", "Clear", accent: false, "Clear tape history");
        clearTapeBtn.Click += (_, _) =>
        {
            _calcService.ClearTape();
            RebuildTapeList();
        };
        Grid.SetColumn(clearTapeBtn, 1);
        header.Children.Add(clearTapeBtn);

        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        tapeListPanel = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer
        {
            Content = tapeListPanel,
            MaxHeight = 310,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        grid.Children.Add(scroller);

        return UtilitiesTheme.MakeCard(this, grid);
    }

    private Border BuildProgrammerCard(
        out Button signedModeButton,
        out ComboBox progBaseCombo,
        out TextBox progInputBox,
        out TextBox progOperandBBox,
        out Border progErrorBanner,
        out TextBlock progErrorText,
        out TextBlock decValueText,
        out TextBlock hexValueText,
        out TextBlock binValueText,
        out TextBlock octValueText,
        out TextBlock progMetaText)
    {
        var panel = new StackPanel { Spacing = 8 };

        // Header
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uE943", 15, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Programmer Converter (64-bit)",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        signedModeButton = new Button
        {
            Content = "Signed (Int64)",
            FontSize = 11.5,
            Padding = new Thickness(9, 3, 9, 3),
            MinHeight = 26
        };
        signedModeButton.Click += (_, _) =>
        {
            _progUnsigned = !_progUnsigned;
            _signedModeButton.Content = _progUnsigned ? "Unsigned (UInt64)" : "Signed (Int64)";
            RefreshProgrammerView();
        };
        Grid.SetColumn(signedModeButton, 1);
        header.Children.Add(signedModeButton);
        panel.Children.Add(header);

        // Input row
        var inputRow = new Grid { ColumnSpacing = 6 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        progBaseCombo = new ComboBox { MinWidth = 86 };
        progBaseCombo.Items.Add("DEC");
        progBaseCombo.Items.Add("HEX");
        progBaseCombo.Items.Add("BIN");
        progBaseCombo.Items.Add("OCT");
        progBaseCombo.SelectedIndex = 0;
        progBaseCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressProgUpdates) return;
            _progBase = (ProgrammerBase)Math.Clamp(_progBaseCombo.SelectedIndex, 0, 3);
            _suppressProgUpdates = true;
            _progInputBox.Text = _progBase switch
            {
                ProgrammerBase.Hex => _lastProgResult.Hex,
                ProgrammerBase.Bin => _lastProgResult.BinaryGrouped,
                ProgrammerBase.Oct => _lastProgResult.Octal,
                _ => _lastProgResult.Decimal
            };
            _suppressProgUpdates = false;
            RefreshProgrammerView();
        };
        Grid.SetColumn(progBaseCombo, 0);
        inputRow.Children.Add(progBaseCombo);

        progInputBox = new TextBox
        {
            PlaceholderText = "Enter integer in selected base (spaces / 0x / 0b allowed)",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 13
        };
        progInputBox.TextChanged += (_, _) =>
        {
            if (!_suppressProgUpdates)
            {
                RefreshProgrammerView();
            }
        };
        Grid.SetColumn(progInputBox, 1);
        inputRow.Children.Add(progInputBox);
        panel.Children.Add(inputRow);

        progErrorText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        progErrorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Visibility = Visibility.Collapsed,
            Child = progErrorText
        };
        panel.Children.Add(progErrorBanner);

        // 4 live base readout rows
        panel.Children.Add(BuildBaseReadoutRow("DEC", ProgrammerBase.Dec, out decValueText));
        panel.Children.Add(BuildBaseReadoutRow("HEX", ProgrammerBase.Hex, out hexValueText));
        panel.Children.Add(BuildBaseReadoutRow("BIN", ProgrammerBase.Bin, out binValueText));
        panel.Children.Add(BuildBaseReadoutRow("OCT", ProgrammerBase.Oct, out octValueText));

        progMetaText = new TextBlock
        {
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(progMetaText);

        // Bitwise Operations Bar
        panel.Children.Add(UtilitiesTheme.MakeSectionLabel("Bitwise Operations", this));
        var bitRow = new Grid { ColumnSpacing = 6 };
        bitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        progOperandBBox = new TextBox
        {
            PlaceholderText = "Operand B (e.g. 0x0F, 0b1010, or 4)",
            Text = "0x0F",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(progOperandBBox, 0);
        bitRow.Children.Add(progOperandBBox);

        var opButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        (string Label, ProgrammerBitwiseOp Op, string Tip)[] bitOps =
        [
            ("AND", ProgrammerBitwiseOp.And, "Bitwise A AND B"),
            ("OR", ProgrammerBitwiseOp.Or, "Bitwise A OR B"),
            ("XOR", ProgrammerBitwiseOp.Xor, "Bitwise A XOR B"),
            ("NOT", ProgrammerBitwiseOp.Not, "Bitwise ~A (64-bit complement)"),
            ("<<", ProgrammerBitwiseOp.ShiftLeft, "Left shift A << B"),
            (">>", ProgrammerBitwiseOp.ShiftRight, "Right shift A >> B")
        ];
        foreach (var (label, op, tip) in bitOps)
        {
            ProgrammerBitwiseOp capturedOp = op;
            Button opBtn = UtilitiesTheme.MakeChipButton(label, tip);
            opBtn.Click += (_, _) => ApplyBitwiseOperation(capturedOp);
            opButtons.Children.Add(opBtn);
        }
        Grid.SetColumn(opButtons, 1);
        bitRow.Children.Add(opButtons);
        panel.Children.Add(bitRow);

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private Border BuildBaseReadoutRow(string label, ProgrammerBase targetBase, out TextBlock valueText)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var baseBtn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold
            },
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 44,
            MinHeight = 24
        };
        ToolTipService.SetToolTip(baseBtn, $"Switch input base to {label}");
        baseBtn.Click += (_, _) => _progBaseCombo.SelectedIndex = (int)targetBase;
        Grid.SetColumn(baseBtn, 0);
        grid.Children.Add(baseBtn);

        valueText = new TextBlock
        {
            Text = "0",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12.5,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueText, 1);
        grid.Children.Add(valueText);

        TextBlock capturedText = valueText;
        Button copyBtn = UtilitiesTheme.MakeCompactIconButton("\uE8C8", $"Copy {label} value");
        copyBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(capturedText.Text);
            _context.Workbench.ShowNotification($"Copied {label}", capturedText.Text, NotificationLevel.Success);
        };
        Grid.SetColumn(copyBtn, 2);
        grid.Children.Add(copyBtn);

        var rowBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 4, 6, 4),
            Background = UtilitiesTheme.SubtleSurface(this),
            Child = grid
        };
        rowBorder.ActualThemeChanged += (_, _) => rowBorder.Background = UtilitiesTheme.SubtleSurface(rowBorder);
        return rowBorder;
    }

    private Border BuildUnitConverterCard(
        out TextBox unitValueBox,
        out ComboBox unitFromCombo,
        out StackPanel unitResultsPanel,
        out TextBlock unitErrorText)
    {
        var panel = new StackPanel { Spacing = 8 };

        // Header + Category buttons
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uE8AB", 15, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Storage & Unit Converter",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        var catStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        (UnitCategory Cat, string Label)[] categories =
        [
            (UnitCategory.Storage, "Storage"),
            (UnitCategory.Temperature, "Temp"),
            (UnitCategory.Time, "Time")
        ];
        foreach (var (cat, label) in categories)
        {
            UnitCategory capturedCat = cat;
            var btn = new Button
            {
                Content = label,
                FontSize = 11.5,
                Padding = new Thickness(9, 3, 9, 3),
                MinHeight = 26
            };
            btn.Click += (_, _) => SwitchUnitCategory(capturedCat);
            _unitCatButtons[capturedCat] = btn;
            catStrip.Children.Add(btn);
        }
        Grid.SetColumn(catStrip, 1);
        header.Children.Add(catStrip);
        panel.Children.Add(header);

        // Input row
        var inputRow = new Grid { ColumnSpacing = 6 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        unitValueBox = new TextBox
        {
            PlaceholderText = "Enter value (e.g. 1, 512, 37.5)",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 13
        };
        unitValueBox.TextChanged += (_, _) =>
        {
            if (!_suppressUnitUpdates) RefreshUnitConversions();
        };
        Grid.SetColumn(unitValueBox, 0);
        inputRow.Children.Add(unitValueBox);

        unitFromCombo = new ComboBox { MinWidth = 150 };
        unitFromCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressUnitUpdates) RefreshUnitConversions();
        };
        Grid.SetColumn(unitFromCombo, 1);
        inputRow.Children.Add(unitFromCombo);
        panel.Children.Add(inputRow);

        unitErrorText = new TextBlock
        {
            FontSize = 11.5,
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(unitErrorText);

        unitResultsPanel = new StackPanel { Spacing = 4 };
        panel.Children.Add(unitResultsPanel);

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private void EvaluateLivePreview()
    {
        EvaluateExpression(recordToTape: false);
    }

    private void EvaluateExpression(bool recordToTape)
    {
        string expr = _expressionBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(expr))
        {
            _resultValueText.Text = "0";
            _resultMetaText.Text = "Type an expression or click the keypad";
            _calcErrorBanner.Visibility = Visibility.Collapsed;
            return;
        }

        CalcEvalResult result = recordToTape
            ? _calcService.EvaluateAndRecord(expr, _angleUnit)
            : DecimalCalculatorService.Evaluate(expr, _angleUnit, _calcService.LastAnswer);

        if (result.Success)
        {
            _resultValueText.Text = result.FormattedValue;
            _resultMetaText.Text = $"{result.Expression}  =  {result.FormattedValue}  ({_angleUnit})";
            _calcErrorBanner.Visibility = Visibility.Collapsed;

            if (recordToTape)
            {
                RebuildTapeList();
                _onActivity?.Invoke($"Calc = {result.FormattedValue}");
            }
        }
        else
        {
            _calcErrorText.Text = result.ErrorMessage ?? "Invalid expression.";
            _calcErrorBanner.Visibility = Visibility.Visible;
        }
    }

    private void RebuildTapeList()
    {
        _tapeListPanel.Children.Clear();
        _tapeCountLabel.Text = $"({_calcService.Tape.Count})";

        if (_calcService.Tape.Count == 0)
        {
            _tapeListPanel.Children.Add(new TextBlock
            {
                Text = "Evaluated expressions appear here. Click any row to reuse it.",
                FontSize = 12,
                Foreground = UtilitiesTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (CalcTapeEntry entry in _calcService.Tape)
        {
            CalcTapeEntry captured = entry;
            var rowGrid = new Grid { ColumnSpacing = 6 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 1 };
            textStack.Children.Add(new TextBlock
            {
                Text = captured.Expression,
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = UtilitiesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(new TextBlock
            {
                Text = $"= {captured.FormattedResult}",
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = UtilitiesTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var reuseBtn = new Button
            {
                Content = textStack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Background = UtilitiesTheme.SubtleSurface(this),
                BorderBrush = UtilitiesTheme.CardBorder(this),
                BorderThickness = new Thickness(1)
            };
            ToolTipService.SetToolTip(reuseBtn, "Click to load expression into calculator");
            reuseBtn.Click += (_, _) =>
            {
                _expressionBox.Text = captured.Expression;
                EvaluateLivePreview();
            };
            Grid.SetColumn(reuseBtn, 0);
            rowGrid.Children.Add(reuseBtn);

            Button copyBtn = UtilitiesTheme.MakeCompactIconButton("\uE8C8", "Copy result");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured.FormattedResult);
                _context.Workbench.ShowNotification("Copied Result", captured.FormattedResult, NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 1);
            rowGrid.Children.Add(copyBtn);

            _tapeListPanel.Children.Add(rowGrid);
        }
    }

    private void RefreshProgrammerView()
    {
        ProgrammerNumberResult res = DecimalCalculatorService.ParseProgrammerNumber(_progInputBox.Text, _progBase, _progUnsigned);
        if (!res.Success)
        {
            _progErrorText.Text = res.ErrorMessage ?? "Invalid integer.";
            _progErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        _progErrorBanner.Visibility = Visibility.Collapsed;
        _lastProgResult = res;

        _decValueText.Text = _progUnsigned
            ? res.DecimalUnsigned
            : (res.SignedValue < 0 ? $"{res.DecimalSigned}  (u64: {res.DecimalUnsigned})" : res.DecimalSigned);
        _hexValueText.Text = $"0x{res.HexGrouped}";
        _binValueText.Text = res.BinaryGrouped;
        _octValueText.Text = $"0o{res.Octal}";
        _progMetaText.Text = $"Bits set: {res.PopCount}  ·  Min width: {res.ActiveBitWidth}-bit  ·  BE bytes: {res.HexBytesBigEndian}";
    }

    private void ApplyBitwiseOperation(ProgrammerBitwiseOp op)
    {
        ulong operandB = 0UL;
        if (op != ProgrammerBitwiseOp.Not)
        {
            string rawB = (_progOperandBBox.Text ?? string.Empty).Trim();
            ProgrammerBase bBase = rawB.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ProgrammerBase.Hex
                : rawB.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? ProgrammerBase.Bin
                : rawB.StartsWith("0o", StringComparison.OrdinalIgnoreCase) ? ProgrammerBase.Oct
                : ProgrammerBase.Dec;

            ProgrammerNumberResult parsedB = DecimalCalculatorService.ParseProgrammerNumber(rawB, bBase, isUnsigned: true);
            if (!parsedB.Success)
            {
                _progErrorText.Text = $"Operand B error: {parsedB.ErrorMessage}";
                _progErrorBanner.Visibility = Visibility.Visible;
                return;
            }

            operandB = parsedB.UnsignedValue;
        }

        ProgrammerNumberResult updated = DecimalCalculatorService.ApplyBitwise(
            _lastProgResult.SignedValue,
            _lastProgResult.UnsignedValue,
            op,
            operandB,
            _progUnsigned);

        if (!updated.Success)
        {
            _progErrorText.Text = updated.ErrorMessage ?? "Bitwise operation failed.";
            _progErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        _lastProgResult = updated;
        _suppressProgUpdates = true;
        _progInputBox.Text = _progBase switch
        {
            ProgrammerBase.Hex => updated.Hex,
            ProgrammerBase.Bin => updated.BinaryGrouped,
            ProgrammerBase.Oct => updated.Octal,
            _ => updated.Decimal
        };
        _suppressProgUpdates = false;
        RefreshProgrammerView();
    }

    private void SwitchUnitCategory(UnitCategory category)
    {
        _unitCategory = category;
        string defaultUnit = category switch
        {
            UnitCategory.Storage => "GiB",
            UnitCategory.Temperature => "C",
            UnitCategory.Time => "hr",
            _ => "B"
        };
        PopulateUnitCombo(category, defaultUnit);
        UpdateUnitCategoryButtons();
        RefreshUnitConversions();
    }

    private void PopulateUnitCombo(UnitCategory category, string defaultUnitCode)
    {
        _suppressUnitUpdates = true;
        _unitFromCombo.Items.Clear();
        IReadOnlyList<UnitDefinition> units = DecimalCalculatorService.GetUnits(category);
        int selected = 0;
        for (int i = 0; i < units.Count; i++)
        {
            _unitFromCombo.Items.Add(units[i].Label);
            if (string.Equals(units[i].Code, defaultUnitCode, StringComparison.OrdinalIgnoreCase))
            {
                selected = i;
            }
        }
        if (units.Count > 0)
        {
            _unitFromCombo.SelectedIndex = selected;
        }
        _suppressUnitUpdates = false;
    }

    private void RefreshUnitConversions()
    {
        _unitResultsPanel.Children.Clear();
        string raw = (_unitValueBox.Text ?? string.Empty).Trim();
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
        {
            _unitErrorText.Text = string.IsNullOrEmpty(raw) ? "Enter a numeric value." : $"'{raw}' is not a valid decimal number.";
            _unitErrorText.Visibility = Visibility.Visible;
            return;
        }

        IReadOnlyList<UnitDefinition> units = DecimalCalculatorService.GetUnits(_unitCategory);
        int idx = Math.Clamp(_unitFromCombo.SelectedIndex, 0, Math.Max(0, units.Count - 1));
        if (units.Count == 0) return;

        UnitConversionResult res = DecimalCalculatorService.ConvertAllUnits(_unitCategory, value, units[idx].Code);
        if (!res.Success)
        {
            _unitErrorText.Text = res.ErrorMessage ?? "Conversion failed.";
            _unitErrorText.Visibility = Visibility.Visible;
            return;
        }

        _unitErrorText.Visibility = Visibility.Collapsed;
        foreach (UnitConversionEntry entry in res.Conversions)
        {
            bool isSource = string.Equals(entry.Unit.Code, res.FromUnitCode, StringComparison.OrdinalIgnoreCase);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = entry.Unit.Label,
                FontSize = 12,
                FontWeight = isSource ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isSource ? UtilitiesTheme.AccentText(this) : UtilitiesTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });

            var valBlock = new TextBlock
            {
                Text = $"{entry.FormattedValue} {entry.Unit.Code}",
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 12.5,
                FontWeight = isSource ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = UtilitiesTheme.PrimaryText(this),
                IsTextSelectionEnabled = true,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valBlock, 1);
            row.Children.Add(valBlock);

            string copyVal = entry.FormattedValue;
            string unitCode = entry.Unit.Code;
            Button copyBtn = UtilitiesTheme.MakeCompactIconButton("\uE8C8", $"Copy {unitCode} value");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(copyVal);
                _context.Workbench.ShowNotification("Copied Unit", $"{copyVal} {unitCode}", NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 2);
            row.Children.Add(copyBtn);

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 6, 3),
                Background = isSource ? UtilitiesTheme.SelectedSurface(this) : UtilitiesTheme.SubtleSurface(this),
                Child = row
            };
            _unitResultsPanel.Children.Add(rowBorder);
        }
    }

    private void UpdateUnitCategoryButtons()
    {
        Style? accentStyle = UtilitiesTheme.TryGetStyle("AccentButtonStyle");
        foreach (var (cat, btn) in _unitCatButtons)
        {
            btn.Style = cat == _unitCategory ? accentStyle : null;
        }
    }

    private void ApplyTheme()
    {
        _resultSurface.Background = UtilitiesTheme.CodeSurface(this);
        _resultSurface.BorderBrush = UtilitiesTheme.CardBorder(this);
        _resultValueText.Foreground = UtilitiesTheme.PrimaryText(this);
        _resultMetaText.Foreground = UtilitiesTheme.SecondaryText(this);

        _calcErrorBanner.Background = UtilitiesTheme.ErrorBackground(this);
        _calcErrorText.Foreground = UtilitiesTheme.ErrorForeground(this);

        _progErrorBanner.Background = UtilitiesTheme.ErrorBackground(this);
        _progErrorText.Foreground = UtilitiesTheme.ErrorForeground(this);
        _progMetaText.Foreground = UtilitiesTheme.SecondaryText(this);
        _tapeCountLabel.Foreground = UtilitiesTheme.SecondaryText(this);
        _unitErrorText.Foreground = UtilitiesTheme.ErrorForeground(this);

        UpdateUnitCategoryButtons();
        RebuildTapeList();
        RefreshUnitConversions();
    }
}

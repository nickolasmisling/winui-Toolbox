using System;
using System.Globalization;
using System.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.Core;
using Windows.UI;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Pure-C# WinUI 3 Color WCAG 2.1 Contrast Checker + Cron Expression Inspector Lab.
/// </summary>
internal sealed class ColorCronLabTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivated;

    // Color WCAG controls
    private readonly TextBox _fgInputBox;
    private readonly TextBox _bgInputBox;
    private readonly Border _fgSwatch;
    private readonly Border _bgSwatch;
    private readonly Slider _fgRSlider;
    private readonly Slider _fgGSlider;
    private readonly Slider _fgBSlider;
    private readonly Slider _bgRSlider;
    private readonly Slider _bgGSlider;
    private readonly Slider _bgBSlider;
    private readonly Border _colorErrorBanner;
    private readonly TextBlock _colorErrorText;
    private readonly Border _previewBox;
    private readonly TextBlock _previewHeading;
    private readonly TextBlock _previewBody;
    private readonly Border _previewButtonSample;
    private readonly TextBlock _previewButtonText;
    private readonly TextBlock _ratioValueText;
    private readonly TextBlock _luminanceText;
    private readonly Grid _wcagBadgesGrid;
    private readonly StackPanel _colorFormatsPanel;

    private RgbaColor _fgColor = RgbaColor.FromRgb(76, 194, 255);
    private RgbaColor _bgColor = RgbaColor.FromRgb(30, 30, 34);
    private bool _suppressColorSync;

    // Cron controls
    private readonly TextBox _cronInputBox;
    private readonly Border _cronHeroCard;
    private readonly TextBlock _cronHumanText;
    private readonly TextBlock _cronNormalizedText;
    private readonly StackPanel _cronFieldsPanel;
    private readonly StackPanel _cronRunsPanel;

    public ColorCronLabTabView(IExtensionContext context, Action<string>? onActivated = null)
    {
        _context = context;
        _onActivated = onActivated;

        var root = new Grid
        {
            Padding = new Thickness(14),
            ColumnSpacing = 14
        };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left Column: Color & WCAG 2.1 Contrast Lab
        (UIElement colorCol,
            _fgInputBox, _bgInputBox, _fgSwatch, _bgSwatch,
            _fgRSlider, _fgGSlider, _fgBSlider,
            _bgRSlider, _bgGSlider, _bgBSlider,
            _colorErrorBanner, _colorErrorText,
            _previewBox, _previewHeading, _previewBody, _previewButtonSample, _previewButtonText,
            _ratioValueText, _luminanceText, _wcagBadgesGrid, _colorFormatsPanel) = BuildColorColumn();

        Grid.SetColumn((FrameworkElement)colorCol, 0);
        root.Children.Add(colorCol);

        // Right Column: Cron Expression Inspector
        (UIElement cronCol, _cronInputBox, _cronHeroCard, _cronHumanText, _cronNormalizedText, _cronFieldsPanel, _cronRunsPanel) = BuildCronColumn();
        Grid.SetColumn((FrameworkElement)cronCol, 1);
        root.Children.Add(cronCol);

        Content = root;

        ActualThemeChanged += (_, _) =>
        {
            RenderColorEvaluation();
            EvaluateCron();
        };
        Loaded += (_, _) =>
        {
            _onActivated?.Invoke("Color & Cron Lab");
            RenderColorEvaluation();
            EvaluateCron();
        };

        // Initial defaults
        SetColors(_fgColor, _bgColor);
        _cronInputBox.Text = "0 9 * * 1-5";
        EvaluateCron();
    }

    // -------------------------------------------------------------------------
    // Color & WCAG 2.1 Contrast Column
    // -------------------------------------------------------------------------

    private (
        UIElement,
        TextBox, TextBox, Border, Border,
        Slider, Slider, Slider,
        Slider, Slider, Slider,
        Border, TextBlock,
        Border, TextBlock, TextBlock, Border, TextBlock,
        TextBlock, TextBlock, Grid, StackPanel) BuildColorColumn()
    {
        var stack = new StackPanel { Spacing = 10 };

        // Header + Swap
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(DevToolsTheme.MakeIcon("\uE790", 15));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Color & WCAG 2.1 Contrast Lab",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(titleStack);

        var swapBtn = DevToolsTheme.MakeIconTextButton("\uE8AB", "Swap FG / BG");
        swapBtn.Click += (_, _) => SetColors(_bgColor, _fgColor);
        Grid.SetColumn(swapBtn, 1);
        header.Children.Add(swapBtn);
        stack.Children.Add(header);

        // Presets strip
        var presetBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (ColorPresetPair preset in ColorContrastService.PresetPairs)
        {
            var chip = DevToolsTheme.MakeChipButton(preset.Name, $"{preset.ForegroundHex} on {preset.BackgroundHex}");
            chip.Click += (_, _) =>
            {
                if (ColorContrastService.TryParseColor(preset.ForegroundHex, out RgbaColor fg, out _) &&
                    ColorContrastService.TryParseColor(preset.BackgroundHex, out RgbaColor bg, out _))
                {
                    SetColors(fg, bg);
                }
            };
            presetBar.Children.Add(chip);
        }
        stack.Children.Add(new ScrollViewer
        {
            Content = presetBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        // Foreground & Background input cards side-by-side
        var pickersGrid = new Grid { ColumnSpacing = 10 };
        pickersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pickersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (UIElement fgCard, TextBox fgBox, Border fgSwatch, Slider fgR, Slider fgG, Slider fgB) =
            BuildColorInputCard("Foreground (Text)", isForeground: true);
        (UIElement bgCard, TextBox bgBox, Border bgSwatch, Slider bgR, Slider bgG, Slider bgB) =
            BuildColorInputCard("Background (Surface)", isForeground: false);

        Grid.SetColumn((FrameworkElement)fgCard, 0);
        Grid.SetColumn((FrameworkElement)bgCard, 1);
        pickersGrid.Children.Add(fgCard);
        pickersGrid.Children.Add(bgCard);
        stack.Children.Add(pickersGrid);

        // Error banner
        var errText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        var errBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = errText
        };
        stack.Children.Add(errBanner);

        // Live Preview Swatch
        var previewStack = new StackPanel { Spacing = 6 };
        var previewHeading = new TextBlock
        {
            Text = "Large Heading Sample — Aa Bb Cc 123",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        };
        var previewBody = new TextBlock
        {
            Text = "Normal body text (14px): The quick brown fox jumps over the lazy dog. WCAG 2.1 AA requires ≥ 4.5:1 for normal text and ≥ 3.0:1 for large text.",
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap
        };
        var previewBtnText = new TextBlock
        {
            Text = "Sample Outlined Badge",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        var previewBtnSample = new Border
        {
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0),
            Child = previewBtnText
        };
        previewStack.Children.Add(previewHeading);
        previewStack.Children.Add(previewBody);
        previewStack.Children.Add(previewBtnSample);

        var previewBox = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = previewStack
        };
        stack.Children.Add(previewBox);

        // Contrast Ratio + 4 WCAG Badges
        var ratioCardStack = new StackPanel { Spacing = 8 };
        var ratioTop = new Grid();
        ratioTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ratioTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var ratioValue = new TextBlock
        {
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            FontFamily = DevToolsTheme.MonospaceFont,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(ratioValue, 0);

        var lumText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(lumText, 1);

        ratioTop.Children.Add(ratioValue);
        ratioTop.Children.Add(lumText);
        ratioCardStack.Children.Add(ratioTop);

        var badgesGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        badgesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        badgesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        badgesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        badgesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ratioCardStack.Children.Add(badgesGrid);

        stack.Children.Add(DevToolsTheme.MakeCard(this, ratioCardStack, new Thickness(12)));

        // Converted Formats (HEX / RGB / HSL)
        var formatsPanel = new StackPanel { Spacing = 6 };
        stack.Children.Add(formatsPanel);

        var scroll = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        return (
            scroll,
            fgBox, bgBox, fgSwatch, bgSwatch,
            fgR, fgG, fgB,
            bgR, bgG, bgB,
            errBanner, errText,
            previewBox, previewHeading, previewBody, previewBtnSample, previewBtnText,
            ratioValue, lumText, badgesGrid, formatsPanel);
    }

    private (UIElement, TextBox, Border, Slider, Slider, Slider) BuildColorInputCard(string title, bool isForeground)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(DevToolsTheme.MakeSectionLabel(title, this));

        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var swatch = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1)
        };
        Grid.SetColumn(swatch, 0);

        var box = new TextBox
        {
            PlaceholderText = "#RRGGBB / rgb() / hsl()",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12.5
        };
        box.TextChanged += (_, _) => OnColorTextChanged(isForeground);
        Grid.SetColumn(box, 1);

        inputRow.Children.Add(swatch);
        inputRow.Children.Add(box);
        stack.Children.Add(inputRow);

        Slider rSlider = MakeChannelSlider("R", stack, () => OnSlidersChanged(isForeground));
        Slider gSlider = MakeChannelSlider("G", stack, () => OnSlidersChanged(isForeground));
        Slider bSlider = MakeChannelSlider("B", stack, () => OnSlidersChanged(isForeground));

        return (DevToolsTheme.MakeCard(this, stack, new Thickness(10)), box, swatch, rSlider, gSlider, bSlider);
    }

    private Slider MakeChannelSlider(string label, StackPanel parent, Action onChanged)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lbl, 0);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 255,
            StepFrequency = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.ValueChanged += (_, _) =>
        {
            if (!_suppressColorSync)
            {
                onChanged();
            }
        };
        Grid.SetColumn(slider, 1);

        row.Children.Add(lbl);
        row.Children.Add(slider);
        parent.Children.Add(row);
        return slider;
    }

    private void SetColors(RgbaColor fg, RgbaColor bg)
    {
        _fgColor = fg;
        _bgColor = bg;

        _suppressColorSync = true;
        try
        {
            _fgInputBox.Text = fg.A == 255 ? fg.ToHexRgb() : fg.ToHexArgb();
            _bgInputBox.Text = bg.A == 255 ? bg.ToHexRgb() : bg.ToHexArgb();
            _fgRSlider.Value = fg.R;
            _fgGSlider.Value = fg.G;
            _fgBSlider.Value = fg.B;
            _bgRSlider.Value = bg.R;
            _bgGSlider.Value = bg.G;
            _bgBSlider.Value = bg.B;
            _colorErrorBanner.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressColorSync = false;
        }

        RenderColorEvaluation();
    }

    private void OnColorTextChanged(bool isForeground)
    {
        if (_suppressColorSync)
        {
            return;
        }

        string text = isForeground ? _fgInputBox.Text : _bgInputBox.Text;
        if (!ColorContrastService.TryParseColor(text, out RgbaColor parsed, out string? error))
        {
            _colorErrorBanner.Background = DevToolsTheme.ErrorBackground(this);
            _colorErrorBanner.BorderBrush = DevToolsTheme.ErrorForeground(this);
            _colorErrorText.Foreground = DevToolsTheme.ErrorForeground(this);
            _colorErrorText.Text = $"{(isForeground ? "Foreground" : "Background")}: {error}";
            _colorErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        _colorErrorBanner.Visibility = Visibility.Collapsed;
        _suppressColorSync = true;
        try
        {
            if (isForeground)
            {
                _fgColor = parsed;
                _fgRSlider.Value = parsed.R;
                _fgGSlider.Value = parsed.G;
                _fgBSlider.Value = parsed.B;
            }
            else
            {
                _bgColor = parsed;
                _bgRSlider.Value = parsed.R;
                _bgGSlider.Value = parsed.G;
                _bgBSlider.Value = parsed.B;
            }
        }
        finally
        {
            _suppressColorSync = false;
        }

        RenderColorEvaluation();
    }

    private void OnSlidersChanged(bool isForeground)
    {
        _suppressColorSync = true;
        try
        {
            if (isForeground)
            {
                _fgColor = new RgbaColor(_fgColor.A, (byte)_fgRSlider.Value, (byte)_fgGSlider.Value, (byte)_fgBSlider.Value);
                _fgInputBox.Text = _fgColor.A == 255 ? _fgColor.ToHexRgb() : _fgColor.ToHexArgb();
            }
            else
            {
                _bgColor = new RgbaColor(_bgColor.A, (byte)_bgRSlider.Value, (byte)_bgGSlider.Value, (byte)_bgBSlider.Value);
                _bgInputBox.Text = _bgColor.A == 255 ? _bgColor.ToHexRgb() : _bgColor.ToHexArgb();
            }
            _colorErrorBanner.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressColorSync = false;
        }

        RenderColorEvaluation();
    }

    private void RenderColorEvaluation()
    {
        Color winFg = Color.FromArgb(_fgColor.A, _fgColor.R, _fgColor.G, _fgColor.B);
        Color winBg = Color.FromArgb(_bgColor.A, _bgColor.R, _bgColor.G, _bgColor.B);
        var fgBrush = new SolidColorBrush(winFg);
        var bgBrush = new SolidColorBrush(winBg);

        _fgSwatch.Background = fgBrush;
        _fgSwatch.BorderBrush = DevToolsTheme.CardBorder(this);
        _bgSwatch.Background = bgBrush;
        _bgSwatch.BorderBrush = DevToolsTheme.CardBorder(this);

        _previewBox.Background = bgBrush;
        _previewBox.BorderBrush = DevToolsTheme.CardBorder(this);
        _previewHeading.Foreground = fgBrush;
        _previewBody.Foreground = fgBrush;
        _previewButtonSample.BorderBrush = fgBrush;
        _previewButtonText.Foreground = fgBrush;

        WcagContrastResult wcag = ColorContrastService.EvaluateContrast(_fgColor, _bgColor);

        _ratioValueText.Text = wcag.RatioFormatted;
        _ratioValueText.Foreground = wcag.PassAaNormal
            ? DevToolsTheme.SuccessForeground(this)
            : wcag.PassAaLarge
                ? DevToolsTheme.WarningForeground(this)
                : DevToolsTheme.ErrorForeground(this);

        _luminanceText.Foreground = DevToolsTheme.SecondaryText(this);
        _luminanceText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"Rating: {wcag.RatingLabel}\nL(FG) {wcag.ForegroundLuminance:0.000} · L(BG) {wcag.BackgroundLuminance:0.000}");

        _wcagBadgesGrid.Children.Clear();
        AddWcagBadge("AA Normal (≥ 4.5:1)", wcag.PassAaNormal, row: 0, col: 0);
        AddWcagBadge("AA Large (≥ 3.0:1)", wcag.PassAaLarge, row: 0, col: 1);
        AddWcagBadge("AAA Normal (≥ 7.0:1)", wcag.PassAaaNormal, row: 1, col: 0);
        AddWcagBadge("AAA Large (≥ 4.5:1)", wcag.PassAaaLarge, row: 1, col: 1);

        _colorFormatsPanel.Children.Clear();
        _colorFormatsPanel.Children.Add(BuildColorFormatCard("Foreground Formats", _fgColor));
        _colorFormatsPanel.Children.Add(BuildColorFormatCard("Background Formats", _bgColor));
    }

    private void AddWcagBadge(string title, bool pass, int row, int col)
    {
        Brush fg = pass ? DevToolsTheme.SuccessForeground(this) : DevToolsTheme.ErrorForeground(this);
        Brush bg = pass ? DevToolsTheme.SuccessBackground(this) : DevToolsTheme.ErrorBackground(this);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            Foreground = DevToolsTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });

        var status = new TextBlock
        {
            Text = pass ? "PASS" : "FAIL",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(status, 1);
        grid.Children.Add(status);

        var badge = new Border
        {
            Background = bg,
            BorderBrush = fg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Child = grid
        };
        Grid.SetRow(badge, row);
        Grid.SetColumn(badge, col);
        _wcagBadgesGrid.Children.Add(badge);
    }

    private Border BuildColorFormatCard(string title, RgbaColor color)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(DevToolsTheme.MakeSectionLabel(title, this));

        void AddLine(string label, string value)
        {
            var r = new Grid { ColumnSpacing = 6 };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            r.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = DevToolsTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });

            var val = new TextBlock
            {
                Text = value,
                FontFamily = DevToolsTheme.MonospaceFont,
                FontSize = 12,
                Foreground = DevToolsTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true
            };
            Grid.SetColumn(val, 1);
            r.Children.Add(val);

            var copy = DevToolsTheme.MakeCompactIconButton("\uE8C8", $"Copy {value}");
            copy.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(value);
                _context.Workbench.ShowNotification("Color Copied", value, NotificationLevel.Success);
            };
            Grid.SetColumn(copy, 2);
            r.Children.Add(copy);
            stack.Children.Add(r);
        }

        AddLine("HEX", color.ToHexRgb());
        AddLine("RGB", color.ToRgbString());
        AddLine("HSL", color.ToHslString());

        return DevToolsTheme.MakeCard(this, stack, new Thickness(10));
    }

    // -------------------------------------------------------------------------
    // Cron Expression Inspector Column
    // -------------------------------------------------------------------------

    private (UIElement, TextBox, Border, TextBlock, TextBlock, StackPanel, StackPanel) BuildCronColumn()
    {
        var stack = new StackPanel { Spacing = 10 };

        // Header + Refresh
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(DevToolsTheme.MakeIcon("\uE823", 15));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Cron Expression Inspector",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(titleStack);

        var refreshBtn = DevToolsTheme.MakeIconTextButton("\uE72C", "Refresh Now");
        refreshBtn.Click += (_, _) => EvaluateCron();
        Grid.SetColumn(refreshBtn, 1);
        header.Children.Add(refreshBtn);
        stack.Children.Add(header);

        // Cron Presets
        var presetBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (CronPreset preset in CronInspectorService.Presets)
        {
            var chip = DevToolsTheme.MakeChipButton(preset.Name, $"{preset.Expression} — {preset.Summary}");
            chip.Click += (_, _) =>
            {
                _cronInputBox.Text = preset.Expression;
                EvaluateCron();
            };
            presetBar.Children.Add(chip);
        }
        stack.Children.Add(new ScrollViewer
        {
            Content = presetBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        // Expression input box + field position legend
        var inputCardStack = new StackPanel { Spacing = 6 };
        inputCardStack.Children.Add(DevToolsTheme.MakeSectionLabel("5-Field Cron Expression (min  hour  dom  month  dow  or @daily/@hourly)", this));

        var cronBox = new TextBox
        {
            PlaceholderText = "*/15 * * * *",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold
        };
        cronBox.TextChanged += (_, _) => EvaluateCron();
        inputCardStack.Children.Add(cronBox);

        inputCardStack.Children.Add(new TextBlock
        {
            Text = "Syntax: * (any)  •  */n (step)  •  a-b (range)  •  a,b (list)  •  JAN-DEC  •  SUN-SAT",
            FontSize = 11,
            Foreground = DevToolsTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(DevToolsTheme.MakeCard(this, inputCardStack, new Thickness(10)));

        // Human Description Hero Card
        var heroStack = new StackPanel { Spacing = 4 };
        var humanText = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        var normalizedText = new TextBlock
        {
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 11.5
        };
        heroStack.Children.Add(humanText);
        heroStack.Children.Add(normalizedText);

        var heroCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = heroStack
        };
        stack.Children.Add(heroCard);

        // Next 5 Scheduled Runs
        var runsHeader = new Grid();
        runsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        runsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        runsHeader.Children.Add(DevToolsTheme.MakeSectionLabel("Next 5 Scheduled Runs", this));

        var copyRunsBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Runs");
        copyRunsBtn.Click += (_, _) => CopyNextRuns();
        Grid.SetColumn(copyRunsBtn, 1);
        runsHeader.Children.Add(copyRunsBtn);
        stack.Children.Add(runsHeader);

        var runsPanel = new StackPanel { Spacing = 4 };
        stack.Children.Add(DevToolsTheme.MakeCard(this, runsPanel, new Thickness(10)));

        // Field Breakdown Table
        stack.Children.Add(DevToolsTheme.MakeSectionLabel("Field Breakdown", this));
        var fieldsPanel = new StackPanel { Spacing = 4 };
        stack.Children.Add(DevToolsTheme.MakeCard(this, fieldsPanel, new Thickness(10)));

        var scroll = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        return (scroll, cronBox, heroCard, humanText, normalizedText, fieldsPanel, runsPanel);
    }

    private void EvaluateCron()
    {
        _cronFieldsPanel.Children.Clear();
        _cronRunsPanel.Children.Clear();

        DateTimeOffset now = DateTimeOffset.Now;
        CronInspectionResult result = CronInspectorService.Inspect(_cronInputBox.Text, now, nextRunCount: 5);

        if (!result.IsValid)
        {
            _cronHeroCard.Background = DevToolsTheme.ErrorBackground(this);
            _cronHeroCard.BorderBrush = DevToolsTheme.ErrorForeground(this);
            _cronHumanText.Foreground = DevToolsTheme.ErrorForeground(this);
            _cronHumanText.Text = result.ErrorMessage ?? "Invalid cron expression.";
            _cronNormalizedText.Text = string.Empty;

            _cronRunsPanel.Children.Add(new TextBlock
            {
                Text = "Enter a valid 5-field cron expression to preview upcoming run timestamps.",
                FontSize = 12,
                Foreground = DevToolsTheme.SecondaryText(this)
            });
            return;
        }

        _cronHeroCard.Background = DevToolsTheme.InfoBackground(this);
        _cronHeroCard.BorderBrush = DevToolsTheme.InfoForeground(this);
        _cronHumanText.Foreground = DevToolsTheme.PrimaryText(this);
        _cronHumanText.Text = result.HumanDescription;
        _cronNormalizedText.Foreground = DevToolsTheme.SecondaryText(this);
        _cronNormalizedText.Text = $"Normalized: {result.NormalizedExpression}";

        // Render next 5 runs
        for (int i = 0; i < result.NextRuns.Count; i++)
        {
            DateTimeOffset run = result.NextRuns[i];
            TimeSpan delta = run - now;

            var r = new Grid
            {
                Padding = new Thickness(4, 5, 4, 5),
                BorderBrush = DevToolsTheme.DividerBrush(this),
                BorderThickness = new Thickness(0, 0, 0, i < result.NextRuns.Count - 1 ? 1 : 0)
            };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var idxBadge = DevToolsTheme.MakePillBadge($"#{i + 1}", this, DevToolsTheme.InfoForeground(this), DevToolsTheme.InfoBackground(this));
            Grid.SetColumn(idxBadge, 0);

            var timeText = new TextBlock
            {
                Text = run.ToString("ddd, yyyy-MM-dd HH:mm (zzz)", CultureInfo.InvariantCulture),
                FontFamily = DevToolsTheme.MonospaceFont,
                FontSize = 12.5,
                Foreground = DevToolsTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                IsTextSelectionEnabled = true
            };
            Grid.SetColumn(timeText, 1);

            var deltaText = new TextBlock
            {
                Text = $"in {JwtInspectorService.FormatDuration(delta)}",
                FontSize = 11.5,
                Foreground = DevToolsTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(deltaText, 2);

            r.Children.Add(idxBadge);
            r.Children.Add(timeText);
            r.Children.Add(deltaText);
            _cronRunsPanel.Children.Add(r);
        }

        // Render field breakdown
        for (int i = 0; i < result.Fields.Count; i++)
        {
            CronFieldBreakdown f = result.Fields[i];
            var r = new Grid
            {
                Padding = new Thickness(4, 4, 4, 4),
                BorderBrush = DevToolsTheme.DividerBrush(this),
                BorderThickness = new Thickness(0, 0, 0, i < result.Fields.Count - 1 ? 1 : 0)
            };
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var nameCell = new TextBlock
            {
                Text = f.FieldName,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = DevToolsTheme.SecondaryText(this)
            };
            var rawCell = new TextBlock
            {
                Text = f.RawExpression,
                FontFamily = DevToolsTheme.MonospaceFont,
                FontSize = 12,
                Foreground = DevToolsTheme.AccentText(this)
            };
            var descCell = new TextBlock
            {
                Text = f.Description,
                FontSize = 12,
                Foreground = DevToolsTheme.PrimaryText(this),
                TextWrapping = TextWrapping.Wrap
            };

            Grid.SetColumn(nameCell, 0);
            Grid.SetColumn(rawCell, 1);
            Grid.SetColumn(descCell, 2);
            r.Children.Add(nameCell);
            r.Children.Add(rawCell);
            r.Children.Add(descCell);
            _cronFieldsPanel.Children.Add(r);
        }
    }

    private void CopyNextRuns()
    {
        CronInspectionResult result = CronInspectorService.Inspect(_cronInputBox.Text, DateTimeOffset.Now, 5);
        if (!result.IsValid || result.NextRuns.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Cron: {result.NormalizedExpression} ({result.HumanDescription})");
        foreach (DateTimeOffset run in result.NextRuns)
        {
            sb.AppendLine(run.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        }

        _context.Workbench.CopyToClipboard(sb.ToString());
        _context.Workbench.ShowNotification("Schedule Copied", "Copied cron description & next 5 runs to clipboard.", NotificationLevel.Success);
    }
}

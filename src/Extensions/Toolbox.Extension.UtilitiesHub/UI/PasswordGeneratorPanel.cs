using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Mode 2: Cryptographic Password &amp; Diceware Passphrase Generator with live
/// color-coded Entropy &amp; Strength Meter, crack-time estimate, and bulk generation.
/// </summary>
internal sealed class PasswordGeneratorPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivity;

    private bool _isPassphraseMode;
    private PasswordGenerationBatch? _lastBatch;

    // Mode toggle
    private readonly Button _randomModeBtn;
    private readonly Button _passphraseModeBtn;

    // Primary output & strength meter
    private readonly Border _primarySurface;
    private readonly TextBox _primarySecretBox;
    private readonly Border _strengthBadge;
    private readonly TextBlock _strengthBadgeText;
    private readonly ProgressBar _entropyBar;
    private readonly TextBlock _entropyMetaText;
    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;

    // Random Password options
    private readonly Border _randomOptionsCard;
    private readonly Slider _lengthSlider;
    private readonly TextBlock _lengthLabel;
    private readonly CheckBox _upperCheck;
    private readonly CheckBox _lowerCheck;
    private readonly CheckBox _digitsCheck;
    private readonly CheckBox _symbolsCheck;
    private readonly CheckBox _excludeAmbiguousCheck;

    // Passphrase options
    private readonly Border _passphraseOptionsCard;
    private readonly Slider _wordsSlider;
    private readonly TextBlock _wordsLabel;
    private readonly ComboBox _separatorCombo;
    private readonly CheckBox _capitalizeCheck;
    private readonly CheckBox _appendNumberCheck;

    // Shared bulk options + list
    private readonly Slider _bulkCountSlider;
    private readonly TextBlock _bulkCountLabel;
    private readonly StackPanel _bulkListPanel;

    public PasswordGeneratorPanel(IExtensionContext context, Action<string>? onActivity = null)
    {
        _context = context;
        _onActivity = onActivity;

        var outer = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(12, 10, 12, 16)
        };

        // ==================== HEADER & MODE TOGGLE ====================
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uE72E", 16, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Cryptographic Password & Passphrase Generator",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(UtilitiesTheme.MakePillBadge("CSPRNG · RandomNumberGenerator", this, UtilitiesTheme.SuccessForeground(this), UtilitiesTheme.SuccessBackground(this)));
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        var modeStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _randomModeBtn = new Button { Content = "Random Password", Padding = new Thickness(12, 5, 12, 5) };
        _passphraseModeBtn = new Button { Content = "Diceware Passphrase", Padding = new Thickness(12, 5, 12, 5) };
        _randomModeBtn.Click += (_, _) => SetMode(isPassphrase: false);
        _passphraseModeBtn.Click += (_, _) => SetMode(isPassphrase: true);
        modeStrip.Children.Add(_randomModeBtn);
        modeStrip.Children.Add(_passphraseModeBtn);
        Grid.SetColumn(modeStrip, 1);
        header.Children.Add(modeStrip);
        outer.Children.Add(header);

        // ==================== PRIMARY SECRET + STRENGTH METER ====================
        var primaryStack = new StackPanel { Spacing = 8 };
        var secretRow = new Grid { ColumnSpacing = 8 };
        secretRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secretRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        secretRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _primarySecretBox = new TextBox
        {
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            IsReadOnly = true,
            PlaceholderText = "Generated secret"
        };
        Grid.SetColumn(_primarySecretBox, 0);
        secretRow.Children.Add(_primarySecretBox);

        Button regenBtn = UtilitiesTheme.MakeIconTextButton("\uE72C", "Regenerate", accent: true, "Generate a fresh cryptographic secret");
        regenBtn.Click += (_, _) => Regenerate();
        Grid.SetColumn(regenBtn, 1);
        secretRow.Children.Add(regenBtn);

        Button copyPrimaryBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Copy Primary", accent: false, "Copy primary secret to clipboard");
        copyPrimaryBtn.Click += (_, _) =>
        {
            string val = _primarySecretBox.Text;
            if (!string.IsNullOrEmpty(val))
            {
                _context.Workbench.CopyToClipboard(val);
                _context.Workbench.ShowNotification("Copied Secret", "Primary password copied to clipboard.", NotificationLevel.Success);
            }
        };
        Grid.SetColumn(copyPrimaryBtn, 2);
        secretRow.Children.Add(copyPrimaryBtn);
        primaryStack.Children.Add(secretRow);

        // Strength & Entropy Meter
        var meterHeader = new Grid { ColumnSpacing = 8 };
        meterHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meterHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _strengthBadgeText = new TextBlock
        {
            Text = "0 bits · Weak",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        _strengthBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 3, 9, 3),
            BorderThickness = new Thickness(1),
            Child = _strengthBadgeText
        };
        Grid.SetColumn(_strengthBadge, 0);
        meterHeader.Children.Add(_strengthBadge);

        _entropyMetaText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(_entropyMetaText, 1);
        meterHeader.Children.Add(_entropyMetaText);
        primaryStack.Children.Add(meterHeader);

        _entropyBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 140,
            Value = 0,
            Height = 8
        };
        primaryStack.Children.Add(_entropyBar);

        _errorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = _errorText
        };
        primaryStack.Children.Add(_errorBanner);

        _primarySurface = UtilitiesTheme.MakeCard(this, primaryStack);
        outer.Children.Add(_primarySurface);

        // ==================== OPTIONS + BULK LIST ====================
        var bodyGrid = new Grid { ColumnSpacing = 12 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });

        var leftOptionsStack = new StackPanel { Spacing = 10 };

        // Random options card
        _randomOptionsCard = BuildRandomOptionsCard(
            out _lengthSlider,
            out _lengthLabel,
            out _upperCheck,
            out _lowerCheck,
            out _digitsCheck,
            out _symbolsCheck,
            out _excludeAmbiguousCheck);
        leftOptionsStack.Children.Add(_randomOptionsCard);

        // Passphrase options card
        _passphraseOptionsCard = BuildPassphraseOptionsCard(
            out _wordsSlider,
            out _wordsLabel,
            out _separatorCombo,
            out _capitalizeCheck,
            out _appendNumberCheck);
        _passphraseOptionsCard.Visibility = Visibility.Collapsed;
        leftOptionsStack.Children.Add(_passphraseOptionsCard);

        // Bulk count card
        leftOptionsStack.Children.Add(BuildBulkControlCard(out _bulkCountSlider, out _bulkCountLabel));

        Grid.SetColumn(leftOptionsStack, 0);
        bodyGrid.Children.Add(leftOptionsStack);

        // Right: Bulk Generated List
        var bulkPanelStack = new StackPanel { Spacing = 8 };
        var bulkHeader = new Grid { ColumnSpacing = 8 };
        bulkHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bulkHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bulkTitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bulkTitle.Children.Add(UtilitiesTheme.MakeIcon("\uE8FD", 14, UtilitiesTheme.AccentText(this)));
        bulkTitle.Children.Add(new TextBlock
        {
            Text = "Generated Batch",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(bulkTitle, 0);
        bulkHeader.Children.Add(bulkTitle);

        Button copyAllBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Copy All", accent: false, "Copy all generated secrets (one per line)");
        copyAllBtn.Click += (_, _) =>
        {
            if (_lastBatch is { Success: true, Items.Count: > 0 })
            {
                var lines = new List<string>(_lastBatch.Items.Count);
                foreach (GeneratedSecret item in _lastBatch.Items)
                {
                    lines.Add(item.Value);
                }
                _context.Workbench.CopyToClipboard(string.Join(Environment.NewLine, lines));
                _context.Workbench.ShowNotification("Copied Batch", $"Copied {lines.Count} generated secrets.", NotificationLevel.Success);
            }
        };
        Grid.SetColumn(copyAllBtn, 1);
        bulkHeader.Children.Add(copyAllBtn);
        bulkPanelStack.Children.Add(bulkHeader);

        _bulkListPanel = new StackPanel { Spacing = 5 };
        bulkPanelStack.Children.Add(new ScrollViewer
        {
            Content = _bulkListPanel,
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Border bulkCard = UtilitiesTheme.MakeCard(this, bulkPanelStack);
        Grid.SetColumn(bulkCard, 1);
        bodyGrid.Children.Add(bulkCard);

        outer.Children.Add(bodyGrid);

        Content = new ScrollViewer
        {
            Content = outer,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            if (_lastBatch is null)
            {
                Regenerate();
            }
        };

        // Explicit initial generation in constructor
        SetMode(isPassphrase: false);
        ApplyTheme();
    }

    private Border BuildRandomOptionsCard(
        out Slider lengthSlider,
        out TextBlock lengthLabel,
        out CheckBox upperCheck,
        out CheckBox lowerCheck,
        out CheckBox digitsCheck,
        out CheckBox symbolsCheck,
        out CheckBox excludeAmbiguousCheck)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(UtilitiesTheme.MakeSectionLabel("Random Password Options", this));

        var lenHeader = new Grid();
        lenHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lenHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lenHeader.Children.Add(new TextBlock { Text = "Password Length", FontSize = 13 });
        lengthLabel = new TextBlock
        {
            Text = "20 chars",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(lengthLabel, 1);
        lenHeader.Children.Add(lengthLabel);
        panel.Children.Add(lenHeader);

        lengthSlider = new Slider
        {
            Minimum = PasswordGeneratorService.MinPasswordLength,
            Maximum = PasswordGeneratorService.MaxPasswordLength,
            Value = 20,
            StepFrequency = 1
        };
        lengthSlider.ValueChanged += (_, _) =>
        {
            _lengthLabel.Text = $"{(int)_lengthSlider.Value} chars";
            Regenerate();
        };
        panel.Children.Add(lengthSlider);

        upperCheck = new CheckBox { Content = "Uppercase (A-Z)", IsChecked = true };
        lowerCheck = new CheckBox { Content = "Lowercase (a-z)", IsChecked = true };
        digitsCheck = new CheckBox { Content = "Digits (0-9)", IsChecked = true };
        symbolsCheck = new CheckBox { Content = "Symbols (!@#$%^&*...)", IsChecked = true };
        excludeAmbiguousCheck = new CheckBox { Content = "Exclude Ambiguous (0, O, 1, l, I, |)", IsChecked = false };

        foreach (CheckBox cb in new[] { upperCheck, lowerCheck, digitsCheck, symbolsCheck, excludeAmbiguousCheck })
        {
            cb.Checked += (_, _) => Regenerate();
            cb.Unchecked += (_, _) => Regenerate();
            panel.Children.Add(cb);
        }

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private Border BuildPassphraseOptionsCard(
        out Slider wordsSlider,
        out TextBlock wordsLabel,
        out ComboBox separatorCombo,
        out CheckBox capitalizeCheck,
        out CheckBox appendNumberCheck)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(UtilitiesTheme.MakeSectionLabel("Diceware Passphrase Options (512-word list)", this));

        var wordHeader = new Grid();
        wordHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wordHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wordHeader.Children.Add(new TextBlock { Text = "Word Count", FontSize = 13 });
        wordsLabel = new TextBlock
        {
            Text = "5 words",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(wordsLabel, 1);
        wordHeader.Children.Add(wordsLabel);
        panel.Children.Add(wordHeader);

        wordsSlider = new Slider
        {
            Minimum = PasswordGeneratorService.MinWordCount,
            Maximum = PasswordGeneratorService.MaxWordCount,
            Value = 5,
            StepFrequency = 1
        };
        wordsSlider.ValueChanged += (_, _) =>
        {
            _wordsLabel.Text = $"{(int)_wordsSlider.Value} words";
            Regenerate();
        };
        panel.Children.Add(wordsSlider);

        var sepRow = new Grid { ColumnSpacing = 8 };
        sepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sepRow.Children.Add(new TextBlock { Text = "Word Separator", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });

        separatorCombo = new ComboBox { MinWidth = 140 };
        separatorCombo.Items.Add("Hyphen (-)");
        separatorCombo.Items.Add("Underscore (_)");
        separatorCombo.Items.Add("Period (.)");
        separatorCombo.Items.Add("Space ( )");
        separatorCombo.SelectedIndex = 0;
        separatorCombo.SelectionChanged += (_, _) => Regenerate();
        Grid.SetColumn(separatorCombo, 1);
        sepRow.Children.Add(separatorCombo);
        panel.Children.Add(sepRow);

        capitalizeCheck = new CheckBox { Content = "Capitalize each word", IsChecked = true };
        appendNumberCheck = new CheckBox { Content = "Append 2-digit number", IsChecked = true };
        capitalizeCheck.Checked += (_, _) => Regenerate();
        capitalizeCheck.Unchecked += (_, _) => Regenerate();
        appendNumberCheck.Checked += (_, _) => Regenerate();
        appendNumberCheck.Unchecked += (_, _) => Regenerate();

        panel.Children.Add(capitalizeCheck);
        panel.Children.Add(appendNumberCheck);

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private Border BuildBulkControlCard(out Slider bulkCountSlider, out TextBlock bulkCountLabel)
    {
        var panel = new StackPanel { Spacing = 6 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Bulk Generation Count", FontSize = 13 });

        bulkCountLabel = new TextBlock
        {
            Text = "5 items",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(bulkCountLabel, 1);
        header.Children.Add(bulkCountLabel);
        panel.Children.Add(header);

        bulkCountSlider = new Slider
        {
            Minimum = PasswordGeneratorService.MinBulkCount,
            Maximum = PasswordGeneratorService.MaxBulkCount,
            Value = 5,
            StepFrequency = 1
        };
        bulkCountSlider.ValueChanged += (_, _) =>
        {
            int c = (int)_bulkCountSlider.Value;
            _bulkCountLabel.Text = c == 1 ? "1 item" : $"{c} items";
            Regenerate();
        };
        panel.Children.Add(bulkCountSlider);

        return UtilitiesTheme.MakeCard(this, panel);
    }

    private void SetMode(bool isPassphrase)
    {
        _isPassphraseMode = isPassphrase;
        _randomOptionsCard.Visibility = isPassphrase ? Visibility.Collapsed : Visibility.Visible;
        _passphraseOptionsCard.Visibility = isPassphrase ? Visibility.Visible : Visibility.Collapsed;

        Style? accentStyle = UtilitiesTheme.TryGetStyle("AccentButtonStyle");
        _randomModeBtn.Style = !isPassphrase ? accentStyle : null;
        _passphraseModeBtn.Style = isPassphrase ? accentStyle : null;

        Regenerate();
    }

    public void Regenerate()
    {
        int count = Math.Clamp((int)_bulkCountSlider.Value, PasswordGeneratorService.MinBulkCount, PasswordGeneratorService.MaxBulkCount);

        PasswordGenerationBatch batch;
        if (_isPassphraseMode)
        {
            string sep = _separatorCombo.SelectedIndex switch
            {
                1 => "_",
                2 => ".",
                3 => " ",
                _ => "-"
            };

            batch = PasswordGeneratorService.GeneratePassphrases(new PassphraseOptions(
                WordCount: (int)_wordsSlider.Value,
                Separator: sep,
                CapitalizeWords: _capitalizeCheck.IsChecked == true,
                AppendNumber: _appendNumberCheck.IsChecked == true,
                Count: count));
        }
        else
        {
            batch = PasswordGeneratorService.GeneratePasswords(new PasswordOptions(
                Length: (int)_lengthSlider.Value,
                IncludeUppercase: _upperCheck.IsChecked == true,
                IncludeLowercase: _lowerCheck.IsChecked == true,
                IncludeDigits: _digitsCheck.IsChecked == true,
                IncludeSymbols: _symbolsCheck.IsChecked == true,
                ExcludeAmbiguous: _excludeAmbiguousCheck.IsChecked == true,
                Count: count));
        }

        _lastBatch = batch;
        if (!batch.Success || batch.Items.Count == 0)
        {
            _primarySecretBox.Text = string.Empty;
            _errorText.Text = batch.ErrorMessage ?? "Enable at least one character class.";
            _errorBanner.Visibility = Visibility.Visible;
            _entropyBar.Value = 0;
            _strengthBadgeText.Text = "0 bits · Invalid";
            _entropyMetaText.Text = "Select at least one character set.";
            _bulkListPanel.Children.Clear();
            return;
        }

        _errorBanner.Visibility = Visibility.Collapsed;
        GeneratedSecret primary = batch.Items[0];
        _primarySecretBox.Text = primary.Value;
        UpdateStrengthMeter(primary.Strength);
        RebuildBulkList(batch.Items);
        _onActivity?.Invoke($"Pass: {primary.Strength.EntropyBits.ToString("0.#", CultureInfo.InvariantCulture)}b {primary.Strength.TierLabel}");
    }

    private void UpdateStrengthMeter(PasswordStrengthInfo strength)
    {
        string bitsText = strength.EntropyBits.ToString("0.#", CultureInfo.InvariantCulture);
        _strengthBadgeText.Text = $"{bitsText} bits · {strength.TierLabel}";
        Brush fg = UtilitiesTheme.StrengthForeground(this, strength.Tier);
        Brush bg = UtilitiesTheme.StrengthBackground(this, strength.Tier);
        _strengthBadgeText.Foreground = fg;
        _strengthBadge.Background = bg;
        _strengthBadge.BorderBrush = fg;

        _entropyBar.Foreground = fg;
        _entropyBar.Value = Math.Clamp(strength.EntropyBits, 0.0, _entropyBar.Maximum);
        _entropyMetaText.Text =
            $"Est. offline crack time (10¹⁰/s): {strength.EstimatedCrackTime}  ·  Shannon: {strength.ShannonEntropyBits.ToString("0.#", CultureInfo.InvariantCulture)} bits";
    }

    private void RebuildBulkList(IReadOnlyList<GeneratedSecret> items)
    {
        _bulkListPanel.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            GeneratedSecret item = items[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = $"{i + 1}.",
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = UtilitiesTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });

            var secretText = new TextBlock
            {
                Text = item.Value,
                FontFamily = UtilitiesTheme.MonospaceFont,
                FontSize = 12.5,
                IsTextSelectionEnabled = true,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(secretText, 1);
            row.Children.Add(secretText);

            Border badge = UtilitiesTheme.MakePillBadge(
                $"{item.Strength.EntropyBits.ToString("0", CultureInfo.InvariantCulture)}b",
                this,
                UtilitiesTheme.StrengthForeground(this, item.Strength.Tier),
                UtilitiesTheme.StrengthBackground(this, item.Strength.Tier));
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);

            string captured = item.Value;
            Button copyBtn = UtilitiesTheme.MakeCompactIconButton("\uE8C8", "Copy this secret");
            copyBtn.Click += (_, _) =>
            {
                _context.Workbench.CopyToClipboard(captured);
                _context.Workbench.ShowNotification("Copied Secret", "Secret copied to clipboard.", NotificationLevel.Success);
            };
            Grid.SetColumn(copyBtn, 3);
            row.Children.Add(copyBtn);

            var border = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 4, 6, 4),
                Background = i == 0 ? UtilitiesTheme.SelectedSurface(this) : UtilitiesTheme.SubtleSurface(this),
                Child = row
            };
            _bulkListPanel.Children.Add(border);
        }
    }

    private void ApplyTheme()
    {
        _errorBanner.Background = UtilitiesTheme.ErrorBackground(this);
        _errorText.Foreground = UtilitiesTheme.ErrorForeground(this);
        _entropyMetaText.Foreground = UtilitiesTheme.SecondaryText(this);

        Style? accentStyle = UtilitiesTheme.TryGetStyle("AccentButtonStyle");
        _randomModeBtn.Style = !_isPassphraseMode ? accentStyle : null;
        _passphraseModeBtn.Style = _isPassphraseMode ? accentStyle : null;

        if (_lastBatch is { Success: true, Items.Count: > 0 })
        {
            UpdateStrengthMeter(_lastBatch.Items[0].Strength);
            RebuildBulkList(_lastBatch.Items);
        }
    }
}

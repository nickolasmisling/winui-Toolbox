using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Utilities Hub:
/// Mode launchers (Calculator &amp; Units, Password Generator, Scratch Disk, Lightweight Web Viewer),
/// quick Scratch Disk storage gauge bar, and 1-click Strong Password quick-copy generator.
/// </summary>
internal sealed class UtilitiesSidebarView : UserControl
{
    private readonly IWorkbenchService _workbench;
    private readonly ScratchDiskService _scratchDisk;
    private readonly Action<UtilitiesMode> _onOpenMode;
    private readonly Action? _onActivity;

    private readonly TextBlock _subtitleText;
    private readonly List<TextBlock> _sectionHeaders = new();

    // Scratch Disk quick gauge
    private readonly TextBlock _scratchGaugeLabel;
    private readonly ProgressBar _scratchGaugeBar;
    private readonly TextBlock _scratchSlotsMetaText;

    // Quick Password widget
    private readonly TextBlock _quickPassPreviewText;
    private readonly TextBlock _quickPassStrengthText;
    private string _latestQuickPassword = string.Empty;

    public UtilitiesSidebarView(
        IWorkbenchService workbench,
        ScratchDiskService scratchDisk,
        Action<UtilitiesMode> onOpenMode,
        Action? onActivity = null)
    {
        _workbench = workbench;
        _scratchDisk = scratchDisk;
        _onOpenMode = onOpenMode;
        _onActivity = onActivity;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Calculator · Passwords · Scratch Disk · Safe Web Reader",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Mode Launchers
        var modesSection = new StackPanel { Spacing = 6 };
        TextBlock modesLabel = UtilitiesTheme.MakeSectionLabel("Tools", this);
        _sectionHeaders.Add(modesLabel);
        modesSection.Children.Add(modesLabel);

        modesSection.Children.Add(MakeLauncherButton(
            "\uE8EF", "Calculator & Units", accent: true,
            "Exact decimal scientific calculator, 64-bit programmer converter, and unit converter",
            () => _onOpenMode(UtilitiesMode.Calculator)));

        modesSection.Children.Add(MakeLauncherButton(
            "\uE72E", "Password Generator", accent: false,
            "Cryptographic random passwords & Diceware passphrases with entropy meter",
            () => _onOpenMode(UtilitiesMode.PasswordGenerator)));

        modesSection.Children.Add(MakeLauncherButton(
            "\uEDA2", "Scratch Disk", accent: false,
            "Dedicated persisted multi-slot scratchpad with baseline tracking",
            () => _onOpenMode(UtilitiesMode.ScratchDisk)));

        modesSection.Children.Add(MakeLauncherButton(
            "\uE774", "Lightweight Web Viewer", accent: false,
            "Safe no-JavaScript HTML / web page reader and link inspector",
            () => _onOpenMode(UtilitiesMode.WebViewer)));

        body.Children.Add(modesSection);

        // 2. Quick Scratch Disk Storage Gauge
        var gaugeSection = new StackPanel { Spacing = 6 };
        TextBlock gaugeHeader = UtilitiesTheme.MakeSectionLabel("Scratch Disk Storage", this);
        _sectionHeaders.Add(gaugeHeader);
        gaugeSection.Children.Add(gaugeHeader);

        var gaugeStack = new StackPanel { Spacing = 5 };
        _scratchGaugeLabel = new TextBlock
        {
            Text = "0 B / 10 MB",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        _scratchGaugeBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Height = 6
        };
        _scratchSlotsMetaText = new TextBlock
        {
            Text = "1 slot · 0 unsaved",
            FontSize = 11.5
        };

        Button openScratchBtn = UtilitiesTheme.MakeIconTextButton("\uEDA2", "Open Scratch Disk", accent: false, "Manage scratch slots");
        openScratchBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        openScratchBtn.Click += (_, _) => _onOpenMode(UtilitiesMode.ScratchDisk);

        gaugeStack.Children.Add(_scratchGaugeLabel);
        gaugeStack.Children.Add(_scratchGaugeBar);
        gaugeStack.Children.Add(_scratchSlotsMetaText);
        gaugeStack.Children.Add(openScratchBtn);
        gaugeSection.Children.Add(UtilitiesTheme.MakeCard(this, gaugeStack, new Thickness(10)));
        body.Children.Add(gaugeSection);

        // 3. Quick Strong Password Copy
        var passSection = new StackPanel { Spacing = 6 };
        TextBlock passHeader = UtilitiesTheme.MakeSectionLabel("Quick Password", this);
        _sectionHeaders.Add(passHeader);
        passSection.Children.Add(passHeader);

        var passStack = new StackPanel { Spacing = 6 };
        _quickPassPreviewText = new TextBlock
        {
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true
        };
        _quickPassStrengthText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };

        var passButtons = new Grid { ColumnSpacing = 6 };
        passButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        passButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button quickCopyBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Copy New Strong", accent: true, "Generate and copy a fresh 20-char Fortress password");
        quickCopyBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        quickCopyBtn.Click += (_, _) => GenerateAndCopyQuickPassword();
        Grid.SetColumn(quickCopyBtn, 0);
        passButtons.Children.Add(quickCopyBtn);

        Button refreshQuickBtn = UtilitiesTheme.MakeCompactIconButton("\uE72C", "Roll another quick password");
        refreshQuickBtn.Click += (_, _) => RollQuickPassword();
        Grid.SetColumn(refreshQuickBtn, 1);
        passButtons.Children.Add(refreshQuickBtn);

        passStack.Children.Add(_quickPassPreviewText);
        passStack.Children.Add(_quickPassStrengthText);
        passStack.Children.Add(passButtons);
        passSection.Children.Add(UtilitiesTheme.MakeCard(this, passStack, new Thickness(10)));
        body.Children.Add(passSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        Content = root;
        _scratchDisk.DiskChanged += HandleDiskChanged;
        Unloaded += (_, _) => _scratchDisk.DiskChanged -= HandleDiskChanged;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshScratchGauge();
        };

        RollQuickPassword();
        RefreshScratchGauge();
        ApplyTheme();
    }

    private Button MakeLauncherButton(string glyph, string title, bool accent, string tooltip, Action onClick)
    {
        Button btn = UtilitiesTheme.MakeIconTextButton(glyph, title, accent, tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void HandleDiskChanged()
    {
        _workbench.DispatchOnUIThread(RefreshScratchGauge);
    }

    private void RefreshScratchGauge()
    {
        ScratchQuotaStatus quota = _scratchDisk.GetQuotaStatus();
        _scratchGaugeLabel.Text = quota.UsageSummary;
        _scratchGaugeBar.Value = quota.UsageRatio * 100.0;
        _scratchGaugeBar.Foreground = UtilitiesTheme.GaugeFillBrush(this, quota.UsageRatio);
        _scratchSlotsMetaText.Text =
            $"{quota.SlotCount} slot{(quota.SlotCount == 1 ? string.Empty : "s")} · {quota.PinnedCount} pinned · {quota.UnsavedCount} unsaved";
        _onActivity?.Invoke();
    }

    private void RollQuickPassword()
    {
        PasswordGenerationBatch batch = PasswordGeneratorService.GeneratePasswords(new PasswordOptions(
            Length: 20,
            IncludeUppercase: true,
            IncludeLowercase: true,
            IncludeDigits: true,
            IncludeSymbols: true,
            ExcludeAmbiguous: true,
            Count: 1));

        if (batch.Success && batch.Items.Count > 0)
        {
            GeneratedSecret item = batch.Items[0];
            _latestQuickPassword = item.Value;
            _quickPassPreviewText.Text = item.Value;
            _quickPassStrengthText.Text = $"{item.Strength.EntropyBits:0.#} bits · {item.Strength.TierLabel}";
            _quickPassStrengthText.Foreground = UtilitiesTheme.StrengthForeground(this, item.Strength.Tier);
        }
    }

    private void GenerateAndCopyQuickPassword()
    {
        RollQuickPassword();
        if (!string.IsNullOrEmpty(_latestQuickPassword))
        {
            _workbench.CopyToClipboard(_latestQuickPassword);
            _workbench.ShowNotification("Strong Password Copied", "Fresh 20-character cryptographic password copied.", NotificationLevel.Success);
        }
    }

    private void ApplyTheme()
    {
        _subtitleText.Foreground = UtilitiesTheme.SecondaryText(this);
        _scratchGaugeLabel.Foreground = UtilitiesTheme.PrimaryText(this);
        _scratchSlotsMetaText.Foreground = UtilitiesTheme.SecondaryText(this);
        _quickPassPreviewText.Foreground = UtilitiesTheme.PrimaryText(this);

        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = UtilitiesTheme.SecondaryText(this);
        }

        RefreshScratchGauge();
    }
}

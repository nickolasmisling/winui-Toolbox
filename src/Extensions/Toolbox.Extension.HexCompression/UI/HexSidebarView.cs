using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.HexCompression.Core;

namespace Toolbox.Extension.HexCompression.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Hex Inspector &amp; Compression Lab:
/// Mode launchers, Open Binary File, Recent Files (ISettingsStore),
/// Sample Binary Payloads, and Magic Signature Quick Reference.
/// </summary>
internal sealed class HexSidebarView : UserControl
{
    private readonly Action _onOpenHex;
    private readonly Action _onOpenCompression;
    private readonly Action _onOpenFilePicker;
    private readonly Action<string> _onOpenRecentFile;
    private readonly Action<BinarySamplePreset> _onOpenSample;
    private readonly Func<IReadOnlyList<string>> _getRecentFiles;

    private readonly TextBlock _subtitleText;
    private readonly StackPanel _recentPanel;
    private readonly StackPanel _samplesPanel;
    private readonly StackPanel _signaturesPanel;

    public HexSidebarView(
        Action onOpenHex,
        Action onOpenCompression,
        Action onOpenFilePicker,
        Action<string> onOpenRecentFile,
        Action<BinarySamplePreset> onOpenSample,
        Func<IReadOnlyList<string>> getRecentFiles)
    {
        _onOpenHex = onOpenHex;
        _onOpenCompression = onOpenCompression;
        _onOpenFilePicker = onOpenFilePicker;
        _onOpenRecentFile = onOpenRecentFile;
        _onOpenSample = onOpenSample;
        _getRecentFiles = getRecentFiles;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "Paged Hex Viewer · 30+ Magic Signatures · GZip/Brotli/Deflate/ZLib Lab",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        // 1. Mode Launchers
        var actionsSection = new StackPanel { Spacing = 6 };
        actionsSection.Children.Add(HexCompressionTheme.MakeSectionLabel("Launchers", this));

        Button btnHex = MakeFullWidthAction("\uE946", "Hex Inspector", accent: true, "Open paged Hex & Data Inspector");
        btnHex.Click += (_, _) => _onOpenHex();
        actionsSection.Children.Add(btnHex);

        Button btnComp = MakeFullWidthAction("\uE7B8", "Compression Lab", accent: false, "Open GZip, Deflate, ZLib & Brotli benchmark lab");
        btnComp.Click += (_, _) => _onOpenCompression();
        actionsSection.Children.Add(btnComp);

        Button btnOpen = MakeFullWidthAction("\uE8E5", "Open Binary File…", accent: false, "Pick any binary or text file to inspect");
        btnOpen.Click += (_, _) => _onOpenFilePicker();
        actionsSection.Children.Add(btnOpen);

        body.Children.Add(actionsSection);

        // 2. Recent Files
        var recentSection = new StackPanel { Spacing = 6 };
        recentSection.Children.Add(HexCompressionTheme.MakeSectionLabel("Recent Files", this));
        _recentPanel = new StackPanel { Spacing = 4 };
        recentSection.Children.Add(_recentPanel);
        body.Children.Add(recentSection);

        // 3. Sample Binary Payloads
        var samplesSection = new StackPanel { Spacing = 6 };
        samplesSection.Children.Add(HexCompressionTheme.MakeSectionLabel("Sample Payloads", this));
        _samplesPanel = new StackPanel { Spacing = 5 };
        samplesSection.Children.Add(_samplesPanel);
        body.Children.Add(samplesSection);

        // 4. Magic Signature Quick Reference
        var sigSection = new StackPanel { Spacing = 6 };
        sigSection.Children.Add(HexCompressionTheme.MakeSectionLabel("Magic Reference", this));
        _signaturesPanel = new StackPanel { Spacing = 4 };
        sigSection.Children.Add(_signaturesPanel);
        body.Children.Add(sigSection);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        ApplyTheme();
    }

    public void RefreshRecentFiles() => RebuildRecentFiles();

    private void ApplyTheme()
    {
        _subtitleText.Foreground = HexCompressionTheme.SecondaryText(this);
        RebuildRecentFiles();
        RebuildSamples();
        RebuildMagicReference();
    }

    private void RebuildRecentFiles()
    {
        _recentPanel.Children.Clear();
        IReadOnlyList<string> recents = _getRecentFiles();

        if (recents.Count == 0)
        {
            _recentPanel.Children.Add(new TextBlock
            {
                Text = "No recent files yet.",
                FontSize = 11.5,
                Foreground = HexCompressionTheme.SecondaryText(this)
            });
            return;
        }

        foreach (string path in recents)
        {
            string name = Path.GetFileName(path);
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Content = new TextBlock
                {
                    Text = name,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            ToolTipService.SetToolTip(btn, path);
            string captured = path;
            btn.Click += (_, _) => _onOpenRecentFile(captured);
            _recentPanel.Children.Add(btn);
        }
    }

    private void RebuildSamples()
    {
        _samplesPanel.Children.Clear();
        foreach (BinarySamplePreset sample in HexCompressionPresets.BinarySamples)
        {
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = sample.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = HexCompressionTheme.PrimaryText(this)
            });
            stack.Children.Add(new TextBlock
            {
                Text = sample.Description,
                FontSize = 11,
                Foreground = HexCompressionTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });

            var card = new Border
            {
                Background = HexCompressionTheme.CardBackground(this),
                BorderBrush = HexCompressionTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Child = stack
            };
            card.PointerEntered += (_, _) =>
            {
                card.Background = HexCompressionTheme.SubtleSurface(this);
                card.BorderBrush = HexCompressionTheme.InfoForeground(this);
            };
            card.PointerExited += (_, _) =>
            {
                card.Background = HexCompressionTheme.CardBackground(this);
                card.BorderBrush = HexCompressionTheme.CardBorder(this);
            };
            BinarySamplePreset captured = sample;
            card.Tapped += (_, _) => _onOpenSample(captured);
            _samplesPanel.Children.Add(card);
        }
    }

    private void RebuildMagicReference()
    {
        _signaturesPanel.Children.Clear();
        (string Format, string Hex)[] quickRefs =
        [
            ("PE / MZ", "4D 5A"),
            ("ELF", "7F 45 4C 46"),
            ("PNG", "89 50 4E 47 0D 0A 1A 0A"),
            ("JPEG", "FF D8 FF"),
            ("PDF", "25 50 44 46 2D"),
            ("ZIP / Office", "50 4B 03 04"),
            ("SQLite 3", "53 51 4C 69 74 65 20 66"),
            ("GZIP", "1F 8B 08"),
            ("7z", "37 7A BC AF 27 1C"),
            ("WASM", "00 61 73 6D")
        ];

        foreach ((string format, string hex) in quickRefs)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var fmtTb = new TextBlock
            {
                Text = format,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = HexCompressionTheme.PrimaryText(this)
            };
            var hexTb = new TextBlock
            {
                Text = hex,
                FontFamily = HexCompressionTheme.MonospaceFont,
                FontSize = 11,
                Foreground = HexCompressionTheme.AccentText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(fmtTb, 0);
            Grid.SetColumn(hexTb, 1);
            row.Children.Add(fmtTb);
            row.Children.Add(hexTb);
            _signaturesPanel.Children.Add(row);
        }
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = HexCompressionTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }
}

using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Toolbox.Extension.CryptoQrStudio.UI;

internal enum CryptoQrMode
{
    QrStudio,
    KeysAndCerts,
    AesAndHmac
}

internal enum QrPresetKind
{
    UrlLocalhost,
    WifiGuest,
    VCardDev
}

/// <summary>
/// Pure-C# WinUI 3 Sidebar for Crypto, Keys &amp; QR Studio.
/// </summary>
internal sealed class CryptoQrSidebarView : UserControl
{
    private readonly Action<CryptoQrMode> _onOpenMode;
    private readonly Action<QrPresetKind> _onQrPreset;
    private readonly TextBlock _subtitleText;
    private readonly StackPanel _presetsPanel;
    private readonly List<TextBlock> _sectionHeaders = new();

    public CryptoQrSidebarView(
        Action<CryptoQrMode> onOpenMode,
        Action<QrPresetKind> onQrPreset)
    {
        _onOpenMode = onOpenMode;
        _onQrPreset = onQrPreset;

        var root = new Grid
        {
            Padding = new Thickness(10, 8, 10, 10),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _subtitleText = new TextBlock
        {
            Text = "ISO/IEC 18004 QR Codes · RSA/ECDSA PEM & X.509 · AES-256-GCM & HMAC",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(_subtitleText, 0);
        root.Children.Add(_subtitleText);

        var body = new StackPanel { Spacing = 14 };

        var modesSection = new StackPanel { Spacing = 6 };
        TextBlock modesLabel = CryptoQrTheme.MakeSectionLabel("Studios", this);
        _sectionHeaders.Add(modesLabel);
        modesSection.Children.Add(modesLabel);

        Button btnQr = MakeFullWidthAction("\uED14", "QR Code Studio", accent: true, "Generate QR codes (Text/URL, Wi-Fi, vCard) and export SVG/PNG");
        btnQr.Click += (_, _) => _onOpenMode(CryptoQrMode.QrStudio);
        modesSection.Children.Add(btnQr);

        Button btnKeys = MakeFullWidthAction("\uE8D7", "RSA / ECDSA Keys & CSR", accent: false, "Generate PKCS#8 PEM keys, PKCS#10 CSR, and self-signed X.509 dev certs");
        btnKeys.Click += (_, _) => _onOpenMode(CryptoQrMode.KeysAndCerts);
        modesSection.Children.Add(btnKeys);

        Button btnAes = MakeFullWidthAction("\uE72E", "AES-GCM & HMAC", accent: false, "Encrypt/decrypt with AES-256-GCM, sign/verify HMAC, hash PBKDF2");
        btnAes.Click += (_, _) => _onOpenMode(CryptoQrMode.AesAndHmac);
        modesSection.Children.Add(btnAes);

        body.Children.Add(modesSection);

        var presetsSection = new StackPanel { Spacing = 6 };
        TextBlock presetsLabel = CryptoQrTheme.MakeSectionLabel("Quick QR Presets", this);
        _sectionHeaders.Add(presetsLabel);
        presetsSection.Children.Add(presetsLabel);

        _presetsPanel = new StackPanel { Spacing = 6 };
        presetsSection.Children.Add(_presetsPanel);
        body.Children.Add(presetsSection);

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

    private void ApplyTheme()
    {
        _subtitleText.Foreground = CryptoQrTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = CryptoQrTheme.SecondaryText(this);
        }
        RebuildPresets();
    }

    private void RebuildPresets()
    {
        _presetsPanel.Children.Clear();
        AddPresetCard("URL: Dev Server", "https://localhost:5001", "URL", QrPresetKind.UrlLocalhost);
        AddPresetCard("Wi-Fi: Studio Guest", "WPA2 · StudioGuest · QR auto-join", "WI-FI", QrPresetKind.WifiGuest);
        AddPresetCard("vCard: Contact Card", "BEGIN:VCARD 3.0 · Dev Contact", "VCARD", QrPresetKind.VCardDev);
    }

    private void AddPresetCard(string title, string subtitle, string badge, QrPresetKind kind)
    {
        var stack = new StackPanel { Spacing = 3 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        header.Children.Add(CryptoQrTheme.MakePillBadge(badge, this, CryptoQrTheme.AccentText(this)));
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = CryptoQrTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(header);
        stack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            Foreground = CryptoQrTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap
        });

        Border card = CryptoQrTheme.MakeCard(this, stack, new Thickness(9, 7, 9, 7));
        card.Tapped += (_, _) => _onQrPreset(kind);
        card.PointerEntered += (_, _) =>
        {
            card.Background = CryptoQrTheme.SubtleSurface(this);
            card.BorderBrush = CryptoQrTheme.AccentBrush(this);
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = CryptoQrTheme.CardBackground(this);
            card.BorderBrush = CryptoQrTheme.CardBorder(this);
        };
        _presetsPanel.Children.Add(card);
    }

    private static Button MakeFullWidthAction(string glyph, string text, bool accent, string tooltip)
    {
        Button btn = CryptoQrTheme.MakeIconTextButton(glyph, text, accent: accent, tooltip: tooltip);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }
}

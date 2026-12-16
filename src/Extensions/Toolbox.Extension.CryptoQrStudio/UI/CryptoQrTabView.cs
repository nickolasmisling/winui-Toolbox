using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Toolbox.Contracts;
using Toolbox.Extension.CryptoQrStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Toolbox.Extension.CryptoQrStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 main tab view for Crypto, Keys &amp; QR Studio:
/// 1. QR Code Studio (Text/URL, Wi-Fi, vCard + ECC L/M/Q/H + Color Presets + live Canvas + SVG/PNG export)
/// 2. Keys, CSR &amp; Self-Signed Cert (RSA 2048/3072/4096, ECDSA P-256/P-384/P-521 + PEM &amp; Save .pem)
/// 3. AES-256-GCM, HMAC &amp; PBKDF2
/// </summary>
internal sealed class CryptoQrTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string> _updateStatusBar;

    private CryptoQrMode _mode = CryptoQrMode.QrStudio;
    private readonly List<TextBlock> _sectionLabels = [];

    // Top bar
    private readonly Border _topBarBorder;
    private readonly Button _btnModeQr;
    private readonly Button _btnModeKeys;
    private readonly Button _btnModeAes;
    private readonly TextBlock _modeSummaryText;

    // Mode containers
    private readonly Grid _qrPanel;
    private readonly Grid _keysPanel;
    private readonly Grid _aesPanel;

    // --- QR Studio controls ---
    private readonly ComboBox _qrTypeCombo;
    private readonly ComboBox _qrEccCombo;
    private readonly ComboBox _qrColorCombo;
    private readonly StackPanel _qrUrlPanel;
    private readonly TextBox _qrUrlBox;
    private readonly StackPanel _qrWifiPanel;
    private readonly TextBox _qrWifiSsidBox;
    private readonly TextBox _qrWifiPassBox;
    private readonly ComboBox _qrWifiEncCombo;
    private readonly CheckBox _qrWifiHiddenCheck;
    private readonly StackPanel _qrVCardPanel;
    private readonly TextBox _qrVCardNameBox;
    private readonly TextBox _qrVCardOrgBox;
    private readonly TextBox _qrVCardPhoneBox;
    private readonly TextBox _qrVCardEmailBox;
    private readonly TextBox _qrVCardUrlBox;
    private readonly TextBox _qrPayloadPreviewBox;
    private readonly Border _qrCanvasHost;
    private readonly Canvas _qrCanvas;
    private readonly TextBlock _qrInfoText;
    private QrMatrix? _currentMatrix;

    // --- Keys & Certs controls ---
    private readonly ComboBox _keyAlgCombo;
    private readonly TextBox _keyCnBox;
    private readonly TextBox _keyDaysBox;
    private readonly TextBox _keyPublicPemBox;
    private readonly TextBox _keyPrivatePemBox;
    private readonly CheckBox _keyMaskPrivateCheck;
    private readonly ComboBox _keyCertModeCombo;
    private readonly TextBox _keyCertOrCsrBox;
    private readonly TextBlock _keyFingerprintText;
    private GeneratedKeyBundle? _currentKeyBundle;

    // --- AES-GCM & HMAC controls ---
    private readonly TextBox _aesPassphraseBox;
    private readonly TextBox _aesPlainBox;
    private readonly TextBox _aesCipherBox;
    private readonly TextBlock _aesStatusText;
    private readonly ComboBox _hmacAlgCombo;
    private readonly TextBox _hmacKeyBox;
    private readonly TextBox _hmacMsgBox;
    private readonly TextBox _hmacDigestBox;
    private readonly TextBox _hmacVerifyBox;
    private readonly Border _hmacVerifyBadge;
    private readonly TextBlock _hmacVerifyLabel;
    private readonly TextBox _pbkdfPassBox;
    private readonly TextBox _pbkdfHashBox;
    private readonly TextBlock _pbkdfVerifyText;

    public CryptoQrTabView(IExtensionContext context, Action<string> updateStatusBar)
    {
        _context = context;
        _updateStatusBar = updateStatusBar;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top mode bar
        _btnModeQr = CryptoQrTheme.MakeIconTextButton("\uED14", "QR Code Studio", accent: true);
        _btnModeKeys = CryptoQrTheme.MakeIconTextButton("\uE8D7", "Keys, CSR & Cert", accent: false);
        _btnModeAes = CryptoQrTheme.MakeIconTextButton("\uE72E", "AES-256-GCM & HMAC", accent: false);

        _btnModeQr.Click += (_, _) => SwitchMode(CryptoQrMode.QrStudio);
        _btnModeKeys.Click += (_, _) => SwitchMode(CryptoQrMode.KeysAndCerts);
        _btnModeAes.Click += (_, _) => SwitchMode(CryptoQrMode.AesAndHmac);

        _modeSummaryText = new TextBlock
        {
            Text = "ISO/IEC 18004 · Pure-C# BCL",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var topBarGrid = new Grid { ColumnSpacing = 8 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var modeButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        modeButtons.Children.Add(_btnModeQr);
        modeButtons.Children.Add(_btnModeKeys);
        modeButtons.Children.Add(_btnModeAes);
        Grid.SetColumn(modeButtons, 0);
        topBarGrid.Children.Add(modeButtons);

        Grid.SetColumn(_modeSummaryText, 1);
        _modeSummaryText.HorizontalAlignment = HorizontalAlignment.Right;
        topBarGrid.Children.Add(_modeSummaryText);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        // Content host
        var contentHost = new Grid { Padding = new Thickness(12) };
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        // ==================== 1. QR CODE STUDIO ====================
        _qrPanel = new Grid { ColumnSpacing = 14 };
        _qrPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        _qrPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _qrTypeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _qrTypeCombo.Items.Add("Text / URL");
        _qrTypeCombo.Items.Add("Wi-Fi Network");
        _qrTypeCombo.Items.Add("vCard Contact");
        _qrTypeCombo.SelectedIndex = 0;

        _qrEccCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _qrEccCombo.Items.Add("L (7%)");
        _qrEccCombo.Items.Add("M (15%)");
        _qrEccCombo.Items.Add("Q (25%)");
        _qrEccCombo.Items.Add("H (30%)");
        _qrEccCombo.SelectedIndex = 1;

        _qrColorCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _qrColorCombo.Items.Add("Classic Black / White");
        _qrColorCombo.Items.Add("Midnight Slate");
        _qrColorCombo.Items.Add("Ocean Blue");
        _qrColorCombo.Items.Add("Emerald Green");
        _qrColorCombo.Items.Add("Inverted Dark");
        _qrColorCombo.SelectedIndex = 0;

        _qrUrlBox = CryptoQrTheme.MakeMonospaceEditor("Enter URL or text to encode...", acceptsReturn: true, minHeight: 90);
        _qrUrlBox.Text = "https://github.com/CorentinTh/it-tools";

        _qrUrlPanel = new StackPanel { Spacing = 6 };
        _qrUrlPanel.Children.Add(MakeSectionLabel("URL or Plain Text"));
        _qrUrlPanel.Children.Add(_qrUrlBox);

        _qrWifiSsidBox = new TextBox { PlaceholderText = "Network SSID", Text = "StudioGuest" };
        _qrWifiPassBox = new TextBox { PlaceholderText = "Wi-Fi Password", Text = "WinUIToolbox2026" };
        _qrWifiEncCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _qrWifiEncCombo.Items.Add("WPA");
        _qrWifiEncCombo.Items.Add("WEP");
        _qrWifiEncCombo.Items.Add("NOPASS");
        _qrWifiEncCombo.SelectedIndex = 0;
        _qrWifiHiddenCheck = new CheckBox { Content = "Hidden SSID" };

        _qrWifiPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        _qrWifiPanel.Children.Add(MakeSectionLabel("Wi-Fi Network"));
        _qrWifiPanel.Children.Add(_qrWifiSsidBox);
        _qrWifiPanel.Children.Add(_qrWifiPassBox);
        _qrWifiPanel.Children.Add(_qrWifiEncCombo);
        _qrWifiPanel.Children.Add(_qrWifiHiddenCheck);

        _qrVCardNameBox = new TextBox { PlaceholderText = "Full Name", Text = "Ada Lovelace" };
        _qrVCardOrgBox = new TextBox { PlaceholderText = "Organization", Text = "WinUI Toolbox" };
        _qrVCardPhoneBox = new TextBox { PlaceholderText = "Phone", Text = "+1-555-0199" };
        _qrVCardEmailBox = new TextBox { PlaceholderText = "Email", Text = "ada@example.dev" };
        _qrVCardUrlBox = new TextBox { PlaceholderText = "Website", Text = "https://localhost:5001" };

        _qrVCardPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        _qrVCardPanel.Children.Add(MakeSectionLabel("vCard 3.0 Contact"));
        _qrVCardPanel.Children.Add(_qrVCardNameBox);
        _qrVCardPanel.Children.Add(_qrVCardOrgBox);
        _qrVCardPanel.Children.Add(_qrVCardPhoneBox);
        _qrVCardPanel.Children.Add(_qrVCardEmailBox);
        _qrVCardPanel.Children.Add(_qrVCardUrlBox);

        _qrPayloadPreviewBox = CryptoQrTheme.MakeMonospaceEditor("Encoded QR payload...", acceptsReturn: true, isReadOnly: true, minHeight: 75);

        var qrOptionsRow = new Grid { ColumnSpacing = 8 };
        qrOptionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qrOptionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qrOptionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_qrTypeCombo, 0);
        Grid.SetColumn(_qrEccCombo, 1);
        Grid.SetColumn(_qrColorCombo, 2);
        qrOptionsRow.Children.Add(_qrTypeCombo);
        qrOptionsRow.Children.Add(_qrEccCombo);
        qrOptionsRow.Children.Add(_qrColorCombo);

        var qrLeftStack = new StackPanel { Spacing = 10 };
        qrLeftStack.Children.Add(MakeSectionLabel("Payload Type · ECC · Color Preset"));
        qrLeftStack.Children.Add(qrOptionsRow);
        qrLeftStack.Children.Add(_qrUrlPanel);
        qrLeftStack.Children.Add(_qrWifiPanel);
        qrLeftStack.Children.Add(_qrVCardPanel);
        qrLeftStack.Children.Add(MakeSectionLabel("Encoded Payload Preview"));
        qrLeftStack.Children.Add(_qrPayloadPreviewBox);

        var qrLeftScroll = new ScrollViewer { Content = qrLeftStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(qrLeftScroll, 0);
        _qrPanel.Children.Add(qrLeftScroll);

        // QR Right: Live Canvas + Export buttons
        _qrCanvas = new Canvas
        {
            Width = 280,
            Height = 280,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _qrCanvasHost = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Child = _qrCanvas
        };

        _qrInfoText = new TextBlock
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };

        Button btnCopySvg = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy SVG", tooltip: "Copy SVG 1.1 markup to clipboard");
        Button btnSaveSvg = CryptoQrTheme.MakeIconTextButton("\uE74E", "Export .svg", accent: true, tooltip: "Save QR Code as SVG 1.1");
        Button btnSavePng = CryptoQrTheme.MakeIconTextButton("\uEB9F", "Export .png", tooltip: "Save QR Code as PNG image");

        btnCopySvg.Click += (_, _) => CopyQrSvg();
        btnSaveSvg.Click += async (_, _) => await SaveQrSvgAsync();
        btnSavePng.Click += async (_, _) => await SaveQrPngAsync();

        var qrActionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        qrActionRow.Children.Add(btnCopySvg);
        qrActionRow.Children.Add(btnSaveSvg);
        qrActionRow.Children.Add(btnSavePng);

        var qrRightStack = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        qrRightStack.Children.Add(_qrCanvasHost);
        qrRightStack.Children.Add(_qrInfoText);
        qrRightStack.Children.Add(qrActionRow);

        Border qrRightCard = CryptoQrTheme.MakeCard(this, qrRightStack, new Thickness(16));
        Grid.SetColumn(qrRightCard, 1);
        _qrPanel.Children.Add(qrRightCard);

        // Wire QR live events
        _qrTypeCombo.SelectionChanged += (_, _) => { UpdateQrInputVisibility(); RenderQr(); };
        _qrEccCombo.SelectionChanged += (_, _) => RenderQr();
        _qrColorCombo.SelectionChanged += (_, _) => RenderQr();
        _qrUrlBox.TextChanged += (_, _) => RenderQr();
        _qrWifiSsidBox.TextChanged += (_, _) => RenderQr();
        _qrWifiPassBox.TextChanged += (_, _) => RenderQr();
        _qrWifiEncCombo.SelectionChanged += (_, _) => RenderQr();
        _qrWifiHiddenCheck.Checked += (_, _) => RenderQr();
        _qrWifiHiddenCheck.Unchecked += (_, _) => RenderQr();
        _qrVCardNameBox.TextChanged += (_, _) => RenderQr();
        _qrVCardOrgBox.TextChanged += (_, _) => RenderQr();
        _qrVCardPhoneBox.TextChanged += (_, _) => RenderQr();
        _qrVCardEmailBox.TextChanged += (_, _) => RenderQr();
        _qrVCardUrlBox.TextChanged += (_, _) => RenderQr();

        // ==================== 2. KEYS, CSR & SELF-SIGNED CERT ====================
        _keysPanel = new Grid { RowSpacing = 10, Visibility = Visibility.Collapsed };
        _keysPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _keysPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _keyAlgCombo = new ComboBox { MinWidth = 170 };
        _keyAlgCombo.Items.Add("RSA-2048");
        _keyAlgCombo.Items.Add("RSA-3072");
        _keyAlgCombo.Items.Add("RSA-4096");
        _keyAlgCombo.Items.Add("ECDSA P-256");
        _keyAlgCombo.Items.Add("ECDSA P-384");
        _keyAlgCombo.Items.Add("ECDSA P-521");
        _keyAlgCombo.SelectedIndex = 3; // ECDSA P-256 default (instant)

        _keyCnBox = new TextBox { PlaceholderText = "Common Name (CN)", Text = "localhost", MinWidth = 180 };
        _keyDaysBox = new TextBox { PlaceholderText = "Days", Text = "365", Width = 75 };
        Button btnGenerateKeys = CryptoQrTheme.MakeIconTextButton("\uE8D7", "Generate Keypair & Cert", accent: true);
        btnGenerateKeys.Click += (_, _) => GenerateKeysAndCert();

        _keyFingerprintText = new TextBlock
        {
            FontFamily = CryptoQrTheme.MonospaceFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var keyControlsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keyControlsRow.Children.Add(_keyAlgCombo);
        keyControlsRow.Children.Add(_keyCnBox);
        keyControlsRow.Children.Add(_keyDaysBox);
        keyControlsRow.Children.Add(btnGenerateKeys);
        keyControlsRow.Children.Add(_keyFingerprintText);
        Grid.SetRow(keyControlsRow, 0);
        _keysPanel.Children.Add(keyControlsRow);

        var keyOutputsGrid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        keyOutputsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyOutputsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyOutputsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        keyOutputsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _keyPublicPemBox = CryptoQrTheme.MakeMonospaceEditor("BEGIN PUBLIC KEY...", acceptsReturn: true, isReadOnly: true);
        _keyPrivatePemBox = CryptoQrTheme.MakeMonospaceEditor("BEGIN PRIVATE KEY...", acceptsReturn: true, isReadOnly: true);
        _keyCertOrCsrBox = CryptoQrTheme.MakeMonospaceEditor("BEGIN CERTIFICATE / CERTIFICATE REQUEST...", acceptsReturn: true, isReadOnly: true);

        _keyMaskPrivateCheck = new CheckBox { Content = "Mask Private Key", IsChecked = false };
        _keyMaskPrivateCheck.Checked += (_, _) => RefreshPrivateKeyDisplay();
        _keyMaskPrivateCheck.Unchecked += (_, _) => RefreshPrivateKeyDisplay();

        _keyCertModeCombo = new ComboBox { MinWidth = 190 };
        _keyCertModeCombo.Items.Add("Self-Signed X.509 Cert");
        _keyCertModeCombo.Items.Add("PKCS#10 CSR");
        _keyCertModeCombo.SelectedIndex = 0;
        _keyCertModeCombo.SelectionChanged += (_, _) => RefreshCertOrCsrDisplay();

        // Public PEM card
        Button btnCopyPub = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy");
        Button btnSavePub = CryptoQrTheme.MakeIconTextButton("\uE74E", "Save .pem");
        btnCopyPub.Click += (_, _) => CopyText(_keyPublicPemBox.Text, "Public Key PEM");
        btnSavePub.Click += async (_, _) => await SaveTextAsync(_keyPublicPemBox.Text, "public-key", "PEM File", ".pem");

        var pubCard = BuildPemCard("Public Key (SPKI PEM)", _keyPublicPemBox, btnCopyPub, btnSavePub);
        Grid.SetColumn(pubCard, 0);
        Grid.SetRow(pubCard, 0);
        keyOutputsGrid.Children.Add(pubCard);

        // Private PEM card
        Button btnCopyPriv = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy");
        Button btnSavePriv = CryptoQrTheme.MakeIconTextButton("\uE74E", "Save .pem");
        btnCopyPriv.Click += (_, _) => CopyText(_currentKeyBundle?.PrivateKeyPem ?? string.Empty, "Private Key PEM");
        btnSavePriv.Click += async (_, _) => await SaveTextAsync(_currentKeyBundle?.PrivateKeyPem ?? string.Empty, "private-key", "PEM File", ".pem");

        var privCard = BuildPemCard("Private Key (PKCS#8 PEM)", _keyPrivatePemBox, btnCopyPriv, btnSavePriv, _keyMaskPrivateCheck);
        Grid.SetColumn(privCard, 0);
        Grid.SetRow(privCard, 1);
        keyOutputsGrid.Children.Add(privCard);

        // CSR / Cert card (spans 2 rows on right)
        Button btnCopyCert = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy");
        Button btnSaveCert = CryptoQrTheme.MakeIconTextButton("\uE74E", "Save .pem");
        btnCopyCert.Click += (_, _) => CopyText(_keyCertOrCsrBox.Text, _keyCertModeCombo.SelectedIndex == 0 ? "Certificate PEM" : "CSR PEM");
        btnSaveCert.Click += async (_, _) => await SaveTextAsync(_keyCertOrCsrBox.Text, _keyCertModeCombo.SelectedIndex == 0 ? "dev-cert" : "request-csr", "PEM File", ".pem");

        var certCard = BuildPemCard("Certificate / CSR", _keyCertOrCsrBox, btnCopyCert, btnSaveCert, _keyCertModeCombo);
        Grid.SetColumn(certCard, 1);
        Grid.SetRow(certCard, 0);
        Grid.SetRowSpan(certCard, 2);
        keyOutputsGrid.Children.Add(certCard);

        Grid.SetRow(keyOutputsGrid, 1);
        _keysPanel.Children.Add(keyOutputsGrid);

        // ==================== 3. AES-256-GCM, HMAC & PBKDF2 ====================
        _aesPanel = new Grid { ColumnSpacing = 12, Visibility = Visibility.Collapsed };
        _aesPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _aesPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: AES-256-GCM
        _aesPassphraseBox = new TextBox { PlaceholderText = "Encryption passphrase", Text = "correct-horse-battery-staple" };
        _aesPlainBox = CryptoQrTheme.MakeMonospaceEditor("Plaintext UTF-8...", acceptsReturn: true, minHeight: 110);
        _aesPlainBox.Text = "{\"service\":\"winui-toolbox\",\"secret\":\"aes-256-gcm-authenticated\"}";
        _aesCipherBox = CryptoQrTheme.MakeMonospaceEditor("Base64 AES-256-GCM envelope...", acceptsReturn: true, minHeight: 110);
        _aesStatusText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };

        Button btnEncrypt = CryptoQrTheme.MakeIconTextButton("\uE72E", "Encrypt", accent: true);
        Button btnDecrypt = CryptoQrTheme.MakeIconTextButton("\uE785", "Decrypt");
        Button btnCopyCipher = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy");
        Button btnSaveCipher = CryptoQrTheme.MakeIconTextButton("\uE74E", "Save .txt");

        btnEncrypt.Click += (_, _) => RunAesEncrypt();
        btnDecrypt.Click += (_, _) => RunAesDecrypt();
        btnCopyCipher.Click += (_, _) => CopyText(_aesCipherBox.Text, "AES-GCM Envelope");
        btnSaveCipher.Click += async (_, _) => await SaveTextAsync(_aesCipherBox.Text, "encrypted-aes-gcm", "Text File", ".txt");

        var aesBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        aesBtnRow.Children.Add(btnEncrypt);
        aesBtnRow.Children.Add(btnDecrypt);
        aesBtnRow.Children.Add(btnCopyCipher);
        aesBtnRow.Children.Add(btnSaveCipher);

        var aesStack = new StackPanel { Spacing = 8 };
        aesStack.Children.Add(CryptoQrTheme.MakeSectionLabel("AES-256-GCM (PBKDF2-SHA256 + 16B Salt + 12B Nonce + 16B Tag)", this));
        aesStack.Children.Add(_aesPassphraseBox);
        aesStack.Children.Add(_aesPlainBox);
        aesStack.Children.Add(aesBtnRow);
        aesStack.Children.Add(_aesCipherBox);
        aesStack.Children.Add(_aesStatusText);

        Border aesCard = CryptoQrTheme.MakeCard(this, new ScrollViewer { Content = aesStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, new Thickness(12));
        Grid.SetColumn(aesCard, 0);
        _aesPanel.Children.Add(aesCard);

        // Right: HMAC + PBKDF2
        _hmacAlgCombo = new ComboBox { MinWidth = 130 };
        _hmacAlgCombo.Items.Add("HMAC-SHA256");
        _hmacAlgCombo.Items.Add("HMAC-SHA384");
        _hmacAlgCombo.Items.Add("HMAC-SHA512");
        _hmacAlgCombo.SelectedIndex = 0;

        _hmacKeyBox = new TextBox { PlaceholderText = "Secret key", Text = "my-webhook-secret" };
        _hmacMsgBox = CryptoQrTheme.MakeMonospaceEditor("Message to sign...", acceptsReturn: true, minHeight: 80);
        _hmacMsgBox.Text = "timestamp=1735689600&event=release.published";
        _hmacDigestBox = CryptoQrTheme.MakeMonospaceEditor("Hex HMAC digest...", acceptsReturn: true, isReadOnly: true, minHeight: 58);
        _hmacVerifyBox = new TextBox { PlaceholderText = "Paste expected hex HMAC to constant-time verify...", FontFamily = CryptoQrTheme.MonospaceFont, FontSize = 12 };

        _hmacVerifyLabel = new TextBlock { Text = "IDLE", FontSize = 11, FontWeight = FontWeights.SemiBold };
        _hmacVerifyBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _hmacVerifyLabel
        };

        Button btnCopyHmac = CryptoQrTheme.MakeIconTextButton("\uE8C8", "Copy HMAC");
        btnCopyHmac.Click += (_, _) => CopyText(_hmacDigestBox.Text, "HMAC Digest");

        var hmacTopRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        hmacTopRow.Children.Add(_hmacAlgCombo);
        hmacTopRow.Children.Add(btnCopyHmac);
        hmacTopRow.Children.Add(_hmacVerifyBadge);

        _pbkdfPassBox = new TextBox { PlaceholderText = "Password to hash / verify", Text = "Tr0ub4dor&3" };
        _pbkdfHashBox = CryptoQrTheme.MakeMonospaceEditor("$pbkdf2-sha256$...", acceptsReturn: true, isReadOnly: false, minHeight: 56);
        _pbkdfVerifyText = new TextBlock { FontSize = 12 };

        Button btnHashPwd = CryptoQrTheme.MakeIconTextButton("\uE8D7", "Hash PBKDF2", accent: true);
        Button btnVerifyPwd = CryptoQrTheme.MakeIconTextButton("\uE73E", "Verify");
        btnHashPwd.Click += (_, _) => RunPbkdfHash();
        btnVerifyPwd.Click += (_, _) => RunPbkdfVerify();

        var pbkdfRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pbkdfRow.Children.Add(btnHashPwd);
        pbkdfRow.Children.Add(btnVerifyPwd);
        pbkdfRow.Children.Add(_pbkdfVerifyText);

        var rightCryptoStack = new StackPanel { Spacing = 8 };
        rightCryptoStack.Children.Add(CryptoQrTheme.MakeSectionLabel("HMAC Signer & Constant-Time Verifier", this));
        rightCryptoStack.Children.Add(hmacTopRow);
        rightCryptoStack.Children.Add(_hmacKeyBox);
        rightCryptoStack.Children.Add(_hmacMsgBox);
        rightCryptoStack.Children.Add(_hmacDigestBox);
        rightCryptoStack.Children.Add(_hmacVerifyBox);
        rightCryptoStack.Children.Add(CryptoQrTheme.MakeSectionLabel("PBKDF2-SHA256 Password Hash", this));
        rightCryptoStack.Children.Add(_pbkdfPassBox);
        rightCryptoStack.Children.Add(pbkdfRow);
        rightCryptoStack.Children.Add(_pbkdfHashBox);

        Border hmacCard = CryptoQrTheme.MakeCard(this, new ScrollViewer { Content = rightCryptoStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, new Thickness(12));
        Grid.SetColumn(hmacCard, 1);
        _aesPanel.Children.Add(hmacCard);

        _hmacAlgCombo.SelectionChanged += (_, _) => UpdateHmac();
        _hmacKeyBox.TextChanged += (_, _) => UpdateHmac();
        _hmacMsgBox.TextChanged += (_, _) => UpdateHmac();
        _hmacVerifyBox.TextChanged += (_, _) => UpdateHmacVerify();

        contentHost.Children.Add(_qrPanel);
        contentHost.Children.Add(_keysPanel);
        contentHost.Children.Add(_aesPanel);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RenderQr();
            UpdateHmac();
        };

        ApplyTheme();
        RenderQr();
        GenerateKeysAndCert();
        RunAesEncrypt();
        UpdateHmac();
        RunPbkdfHash();
    }

    public void SwitchMode(CryptoQrMode mode)
    {
        _mode = mode;
        _qrPanel.Visibility = mode == CryptoQrMode.QrStudio ? Visibility.Visible : Visibility.Collapsed;
        _keysPanel.Visibility = mode == CryptoQrMode.KeysAndCerts ? Visibility.Visible : Visibility.Collapsed;
        _aesPanel.Visibility = mode == CryptoQrMode.AesAndHmac ? Visibility.Visible : Visibility.Collapsed;

        Style? accentStyle = CryptoQrTheme.TryGetStyle("AccentButtonStyle");
        _btnModeQr.Style = mode == CryptoQrMode.QrStudio ? accentStyle : null;
        _btnModeKeys.Style = mode == CryptoQrMode.KeysAndCerts ? accentStyle : null;
        _btnModeAes.Style = mode == CryptoQrMode.AesAndHmac ? accentStyle : null;

        _updateStatusBar(mode switch
        {
            CryptoQrMode.QrStudio => "Crypto & QR: QR Studio",
            CryptoQrMode.KeysAndCerts => "Crypto & QR: Keys & X.509",
            CryptoQrMode.AesAndHmac => "Crypto & QR: AES-GCM & HMAC",
            _ => "Crypto & QR: Ready"
        });
    }

    public void ApplyQrPreset(QrPresetKind kind)
    {
        SwitchMode(CryptoQrMode.QrStudio);
        switch (kind)
        {
            case QrPresetKind.UrlLocalhost:
                _qrTypeCombo.SelectedIndex = 0;
                _qrUrlBox.Text = "https://localhost:5001";
                break;
            case QrPresetKind.WifiGuest:
                _qrTypeCombo.SelectedIndex = 1;
                _qrWifiSsidBox.Text = "StudioGuest";
                _qrWifiPassBox.Text = "WinUIToolbox2026";
                _qrWifiEncCombo.SelectedIndex = 0;
                _qrWifiHiddenCheck.IsChecked = false;
                break;
            case QrPresetKind.VCardDev:
                _qrTypeCombo.SelectedIndex = 2;
                _qrVCardNameBox.Text = "Ada Lovelace";
                _qrVCardOrgBox.Text = "WinUI Toolbox";
                _qrVCardPhoneBox.Text = "+1-555-0199";
                _qrVCardEmailBox.Text = "ada@example.dev";
                _qrVCardUrlBox.Text = "https://localhost:5001";
                break;
        }
        RenderQr();
    }

    private void UpdateQrInputVisibility()
    {
        int idx = _qrTypeCombo.SelectedIndex;
        _qrUrlPanel.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        _qrWifiPanel.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        _qrVCardPanel.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private (string fgHex, string bgHex, Color fgColor, Color bgColor) GetQrColors()
    {
        return _qrColorCombo.SelectedIndex switch
        {
            1 => ("#1E293B", "#F8FAFC", Color.FromArgb(255, 30, 41, 59), Color.FromArgb(255, 248, 250, 252)),
            2 => ("#0369A1", "#F0F9FF", Color.FromArgb(255, 3, 105, 161), Color.FromArgb(255, 240, 249, 255)),
            3 => ("#047857", "#ECFDF5", Color.FromArgb(255, 4, 120, 87), Color.FromArgb(255, 236, 253, 245)),
            4 => ("#F8FAFC", "#0F172A", Color.FromArgb(255, 248, 250, 252), Color.FromArgb(255, 15, 23, 42)),
            _ => ("#000000", "#FFFFFF", Colors.Black, Colors.White)
        };
    }

    private void RenderQr()
    {
        string payload = _qrTypeCombo.SelectedIndex switch
        {
            1 => QrCodeGenerator.BuildWifiPayload(
                _qrWifiSsidBox.Text,
                _qrWifiPassBox.Text,
                _qrWifiEncCombo.SelectedItem as string ?? "WPA",
                _qrWifiHiddenCheck.IsChecked == true),
            2 => QrCodeGenerator.BuildVCardPayload(
                _qrVCardNameBox.Text,
                _qrVCardOrgBox.Text,
                _qrVCardPhoneBox.Text,
                _qrVCardEmailBox.Text,
                _qrVCardUrlBox.Text),
            _ => QrCodeGenerator.BuildUrlOrTextPayload(_qrUrlBox.Text)
        };

        _qrPayloadPreviewBox.Text = payload;

        QrEccLevel ecc = _qrEccCombo.SelectedIndex switch
        {
            0 => QrEccLevel.L,
            2 => QrEccLevel.Q,
            3 => QrEccLevel.H,
            _ => QrEccLevel.M
        };

        try
        {
            QrMatrix matrix = QrCodeGenerator.Encode(payload, ecc);
            _currentMatrix = matrix;

            (_, _, Color fgColor, Color bgColor) = GetQrColors();
            _qrCanvasHost.Background = new SolidColorBrush(bgColor);
            _qrCanvasHost.BorderBrush = CryptoQrTheme.CardBorder(this);

            const double canvasDim = 280.0;
            double modulePx = canvasDim / matrix.Size;

            _qrCanvas.Children.Clear();
            var fgBrush = new SolidColorBrush(fgColor);

            for (int r = 0; r < matrix.Size; r++)
            {
                for (int c = 0; c < matrix.Size; c++)
                {
                    if (!matrix.Modules[r, c]) continue;
                    var rect = new Rectangle
                    {
                        Width = Math.Ceiling(modulePx),
                        Height = Math.Ceiling(modulePx),
                        Fill = fgBrush
                    };
                    Canvas.SetLeft(rect, Math.Floor(c * modulePx));
                    Canvas.SetTop(rect, Math.Floor(r * modulePx));
                    _qrCanvas.Children.Add(rect);
                }
            }

            _qrInfoText.Text = $"Version {matrix.Version} · {matrix.Size}×{matrix.Size} modules · ECC {ecc}";
            _qrInfoText.Foreground = CryptoQrTheme.SecondaryText(this);
        }
        catch (Exception ex)
        {
            _currentMatrix = null;
            _qrCanvas.Children.Clear();
            _qrInfoText.Text = ex.Message;
            _qrInfoText.Foreground = CryptoQrTheme.ErrorForeground(this);
        }
    }

    private void CopyQrSvg()
    {
        if (_currentMatrix is null) return;
        (string fgHex, string bgHex, _, _) = GetQrColors();
        string svg = QrCodeGenerator.ToSvg(_currentMatrix, fgHex, bgHex);
        CopyText(svg, "QR SVG");
    }

    private async Task SaveQrSvgAsync()
    {
        if (_currentMatrix is null) return;
        (string fgHex, string bgHex, _, _) = GetQrColors();
        string svg = QrCodeGenerator.ToSvg(_currentMatrix, fgHex, bgHex);
        await SaveTextAsync(svg, "qrcode", "SVG Image", ".svg");
    }

    private async Task SaveQrPngAsync()
    {
        if (_currentMatrix is null) return;
        (_, _, Color fg, Color bg) = GetQrColors();
        byte[] png = QrCodeGenerator.ToPng(_currentMatrix, (fg.R, fg.G, fg.B), (bg.R, bg.G, bg.B), quietZone: 4, scale: 8);
        await SaveBytesAsync(png, "qrcode", "PNG Image", ".png");
    }

    private void GenerateKeysAndCert()
    {
        KeyAlgorithm alg = _keyAlgCombo.SelectedIndex switch
        {
            0 => KeyAlgorithm.Rsa2048,
            1 => KeyAlgorithm.Rsa3072,
            2 => KeyAlgorithm.Rsa4096,
            4 => KeyAlgorithm.EcdsaP384,
            5 => KeyAlgorithm.EcdsaP521,
            _ => KeyAlgorithm.EcdsaP256
        };

        int days = int.TryParse(_keyDaysBox.Text, out int parsedDays) && parsedDays > 0 ? parsedDays : 365;
        string cn = string.IsNullOrWhiteSpace(_keyCnBox.Text) ? "localhost" : _keyCnBox.Text.Trim();

        _currentKeyBundle = AsymmetricKeyService.GenerateBundle(alg, cn, days);
        _keyPublicPemBox.Text = _currentKeyBundle.PublicKeyPem;
        _keyFingerprintText.Text = $"SHA-256: {_currentKeyBundle.PublicKeyFingerprintSha256[..16]}…";
        RefreshPrivateKeyDisplay();
        RefreshCertOrCsrDisplay();
    }

    private void RefreshPrivateKeyDisplay()
    {
        if (_currentKeyBundle is null) return;
        if (_keyMaskPrivateCheck.IsChecked == true)
        {
            _keyPrivatePemBox.Text = "-----BEGIN PRIVATE KEY-----\r\n[MASKED — uncheck 'Mask Private Key' to reveal]\r\n-----END PRIVATE KEY-----";
        }
        else
        {
            _keyPrivatePemBox.Text = _currentKeyBundle.PrivateKeyPem;
        }
    }

    private void RefreshCertOrCsrDisplay()
    {
        if (_currentKeyBundle is null) return;
        _keyCertOrCsrBox.Text = _keyCertModeCombo.SelectedIndex == 0
            ? _currentKeyBundle.CertificatePem
            : _currentKeyBundle.CsrPem;
    }

    private Border BuildPemCard(string title, TextBox editor, Button copyBtn, Button saveBtn, UIElement? extraHeaderControl = null)
    {
        var headerGrid = new Grid { ColumnSpacing = 6 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(MakeSectionLabel(title));
        if (extraHeaderControl is not null)
        {
            leftHeader.Children.Add(extraHeaderControl);
        }
        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        actions.Children.Add(copyBtn);
        actions.Children.Add(saveBtn);
        Grid.SetColumn(actions, 1);
        headerGrid.Children.Add(actions);

        var cardGrid = new Grid { RowSpacing = 6 };
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(headerGrid, 0);
        Grid.SetRow(editor, 1);
        cardGrid.Children.Add(headerGrid);
        cardGrid.Children.Add(editor);

        return CryptoQrTheme.MakeCard(this, cardGrid, new Thickness(10));
    }

    private void RunAesEncrypt()
    {
        try
        {
            _aesCipherBox.Text = SymmetricCryptoService.EncryptAesGcm(_aesPlainBox.Text, _aesPassphraseBox.Text);
            _aesStatusText.Text = "Encrypted with AES-256-GCM (PBKDF2-SHA256, 100k iterations).";
            _aesStatusText.Foreground = CryptoQrTheme.SuccessForeground(this);
        }
        catch (Exception ex)
        {
            _aesStatusText.Text = ex.Message;
            _aesStatusText.Foreground = CryptoQrTheme.ErrorForeground(this);
        }
    }

    private void RunAesDecrypt()
    {
        try
        {
            _aesPlainBox.Text = SymmetricCryptoService.DecryptAesGcm(_aesCipherBox.Text, _aesPassphraseBox.Text);
            _aesStatusText.Text = "Decrypted & authentication tag verified.";
            _aesStatusText.Foreground = CryptoQrTheme.SuccessForeground(this);
        }
        catch (Exception ex)
        {
            _aesStatusText.Text = $"Decryption failed: {ex.Message}";
            _aesStatusText.Foreground = CryptoQrTheme.ErrorForeground(this);
        }
    }

    private HmacAlgorithm SelectedHmacAlgorithm => _hmacAlgCombo.SelectedIndex switch
    {
        1 => HmacAlgorithm.Sha384,
        2 => HmacAlgorithm.Sha512,
        _ => HmacAlgorithm.Sha256
    };

    private void UpdateHmac()
    {
        _hmacDigestBox.Text = SymmetricCryptoService.ComputeHmacHex(_hmacMsgBox.Text, _hmacKeyBox.Text, SelectedHmacAlgorithm);
        UpdateHmacVerify();
    }

    private void UpdateHmacVerify()
    {
        string expected = _hmacVerifyBox.Text.Trim();
        if (string.IsNullOrEmpty(expected))
        {
            _hmacVerifyLabel.Text = "IDLE";
            _hmacVerifyLabel.Foreground = CryptoQrTheme.SecondaryText(this);
            _hmacVerifyBadge.Background = CryptoQrTheme.SubtleSurface(this);
            _hmacVerifyBadge.BorderBrush = CryptoQrTheme.CardBorder(this);
            return;
        }

        bool valid = SymmetricCryptoService.VerifyHmacHex(_hmacMsgBox.Text, _hmacKeyBox.Text, expected, SelectedHmacAlgorithm);
        _hmacVerifyLabel.Text = valid ? "VALID" : "INVALID";
        _hmacVerifyLabel.Foreground = valid ? CryptoQrTheme.SuccessForeground(this) : CryptoQrTheme.ErrorForeground(this);
        _hmacVerifyBadge.Background = valid ? CryptoQrTheme.SuccessBackground(this) : CryptoQrTheme.ErrorBackground(this);
        _hmacVerifyBadge.BorderBrush = _hmacVerifyLabel.Foreground;
    }

    private void RunPbkdfHash()
    {
        _pbkdfHashBox.Text = SymmetricCryptoService.HashPassword(_pbkdfPassBox.Text);
        _pbkdfVerifyText.Text = "Generated PBKDF2-SHA256 hash";
        _pbkdfVerifyText.Foreground = CryptoQrTheme.SecondaryText(this);
    }

    private void RunPbkdfVerify()
    {
        bool ok = SymmetricCryptoService.VerifyPassword(_pbkdfPassBox.Text, _pbkdfHashBox.Text);
        _pbkdfVerifyText.Text = ok ? "Password matches hash" : "Password mismatch";
        _pbkdfVerifyText.Foreground = ok ? CryptoQrTheme.SuccessForeground(this) : CryptoQrTheme.ErrorForeground(this);
    }

    private void CopyText(string text, string label)
    {
        if (string.IsNullOrEmpty(text)) return;
        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification("Copied", $"Copied {label} to clipboard.", NotificationLevel.Success);
    }

    private async Task SaveTextAsync(string content, string suggestedName, string label, string singleDotExt)
    {
        if (string.IsNullOrEmpty(content)) return;
        try
        {
            StorageFile? file = await PickSaveFileAsync(suggestedName, label, singleDotExt);
            if (file is null) return;
            await File.WriteAllTextAsync(file.Path, content);
            _context.Workbench.ShowNotification("Saved", $"Saved '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("CryptoQrStudio", "Failed to save text file.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SaveBytesAsync(byte[] bytes, string suggestedName, string label, string singleDotExt)
    {
        if (bytes.Length == 0) return;
        try
        {
            StorageFile? file = await PickSaveFileAsync(suggestedName, label, singleDotExt);
            if (file is null) return;
            await File.WriteAllBytesAsync(file.Path, bytes);
            _context.Workbench.ShowNotification("Saved", $"Saved '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("CryptoQrStudio", "Failed to save binary file.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task<StorageFile?> PickSaveFileAsync(string suggestedName, string label, string singleDotExt)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        picker.FileTypeChoices.Add(label, [singleDotExt]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        return await picker.PickSaveFileAsync();
    }

    private TextBlock MakeSectionLabel(string text)
    {
        TextBlock tb = CryptoQrTheme.MakeSectionLabel(text, this);
        _sectionLabels.Add(tb);
        return tb;
    }

    private void ApplyTheme()
    {
        Brush secondary = CryptoQrTheme.SecondaryText(this);
        _topBarBorder.Background = CryptoQrTheme.CardBackground(this);
        _topBarBorder.BorderBrush = CryptoQrTheme.DividerBrush(this);
        _modeSummaryText.Foreground = secondary;
        _keyFingerprintText.Foreground = secondary;
        _qrInfoText.Foreground = secondary;
        _qrCanvasHost.BorderBrush = CryptoQrTheme.CardBorder(this);
        foreach (TextBlock label in _sectionLabels)
        {
            label.Foreground = secondary;
        }
        UpdateHmacVerify();
    }
}

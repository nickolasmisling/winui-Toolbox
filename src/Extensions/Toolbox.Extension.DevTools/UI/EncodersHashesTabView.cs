using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Active sub-section inside <see cref="EncodersHashesTabView"/>.
/// </summary>
internal enum EncodersTabSection
{
    Encoders,
    Hashes,
    Identifiers,
    Timestamps
}

/// <summary>
/// Pure-C# WinUI 3 tab combining:
/// 1. Live two-way Encoders &amp; Decoders (Base64, Base64Url, URL, HTML, Hex)
/// 2. Cryptographic Hash Calculator (MD5, SHA-1, SHA-256, SHA-512) for Text &amp; Files + Checksum Verifier
/// 3. Bulk UUID v4 &amp; ULID Generator + ULID Timestamp Decoder
/// 4. Unix Epoch (s/ms) &lt;-&gt; ISO-8601 / Local / UTC Timestamp Converter
/// </summary>
internal sealed class EncodersHashesTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivated;

    // Navigation buttons & section containers
    private readonly Button _navEncoders;
    private readonly Button _navHashes;
    private readonly Button _navIds;
    private readonly Button _navTimestamps;
    private readonly Grid _encodersSection;
    private readonly Grid _hashesSection;
    private readonly Grid _idsSection;
    private readonly Grid _timestampsSection;

    // Section 1: Encoders
    private readonly ComboBox _codecCombo;
    private readonly TextBox _plainBox;
    private readonly TextBox _encodedBox;
    private readonly Border _encodeErrorBanner;
    private readonly TextBlock _encodeErrorText;
    private bool _suppressCodecSync;

    // Section 2: Hashes
    private readonly TextBox _hashInputBox;
    private readonly CheckBox _hashUpperCheck;
    private readonly TextBlock _hashSourceLabel;
    private readonly TextBox _md5Box;
    private readonly TextBox _sha1Box;
    private readonly TextBox _sha256Box;
    private readonly TextBox _sha512Box;
    private readonly TextBox _verifyHashBox;
    private readonly Border _verifyResultBadge;
    private readonly TextBlock _verifyResultText;
    private HashBundle? _lastHashBundle;
    private CancellationTokenSource? _fileHashCts;

    // Section 3: UUID / ULID
    private readonly ComboBox _idCountCombo;
    private readonly CheckBox _uuidUpperCheck;
    private readonly CheckBox _uuidHyphensCheck;
    private readonly TextBox _generatedIdsBox;
    private readonly TextBox _ulidDecodeBox;
    private readonly TextBlock _ulidDecodedText;

    // Section 4: Timestamps
    private readonly TextBox _timestampInputBox;
    private readonly Border _timestampErrorBanner;
    private readonly TextBlock _timestampErrorText;
    private readonly StackPanel _timestampOutputPanel;

    private EncodersTabSection _currentSection = EncodersTabSection.Encoders;

    public EncodersHashesTabView(IExtensionContext context, Action<string>? onActivated = null)
    {
        _context = context;
        _onActivated = onActivated;

        var root = new Grid
        {
            Padding = new Thickness(14),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Sub-tab switcher
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Active panel

        // Navigation bar
        var navBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _navEncoders = DevToolsTheme.MakeIconTextButton("\uE8AB", "Encoders & Decoders");
        _navHashes = DevToolsTheme.MakeIconTextButton("\uE72E", "Hashes (MD5 / SHA)");
        _navIds = DevToolsTheme.MakeIconTextButton("\uE950", "UUID v4 & ULID");
        _navTimestamps = DevToolsTheme.MakeIconTextButton("\uE823", "Timestamps");

        _navEncoders.Click += (_, _) => SelectSection(EncodersTabSection.Encoders);
        _navHashes.Click += (_, _) => SelectSection(EncodersTabSection.Hashes);
        _navIds.Click += (_, _) => SelectSection(EncodersTabSection.Identifiers);
        _navTimestamps.Click += (_, _) => SelectSection(EncodersTabSection.Timestamps);

        navBar.Children.Add(_navEncoders);
        navBar.Children.Add(_navHashes);
        navBar.Children.Add(_navIds);
        navBar.Children.Add(_navTimestamps);

        var navScroll = new ScrollViewer
        {
            Content = navBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(navScroll, 0);
        root.Children.Add(navScroll);

        // Build all 4 sections
        (_encodersSection, _codecCombo, _plainBox, _encodedBox, _encodeErrorBanner, _encodeErrorText) = BuildEncodersSection();
        (_hashesSection, _hashInputBox, _hashUpperCheck, _hashSourceLabel, _md5Box, _sha1Box, _sha256Box, _sha512Box, _verifyHashBox, _verifyResultBadge, _verifyResultText) = BuildHashesSection();
        (_idsSection, _idCountCombo, _uuidUpperCheck, _uuidHyphensCheck, _generatedIdsBox, _ulidDecodeBox, _ulidDecodedText) = BuildIdsSection();
        (_timestampsSection, _timestampInputBox, _timestampErrorBanner, _timestampErrorText, _timestampOutputPanel) = BuildTimestampsSection();

        var contentHost = new Grid();
        contentHost.Children.Add(_encodersSection);
        contentHost.Children.Add(_hashesSection);
        contentHost.Children.Add(_idsSection);
        contentHost.Children.Add(_timestampsSection);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ActualThemeChanged += (_, _) => RefreshThemeDependentUi();
        Loaded += (_, _) =>
        {
            _onActivated?.Invoke("Encoders & Hashes");
            RefreshThemeDependentUi();
        };
        Unloaded += (_, _) =>
        {
            _fileHashCts?.Cancel();
            _fileHashCts?.Dispose();
            _fileHashCts = null;
        };

        // Initialize starter values (WinUI 3 does not raise TextChanged before Loaded, so invoke sync methods explicitly)
        _plainBox.Text = "Hello WinUI Toolbox! {\"status\":\"ready\",\"code\":200}";
        EncodeFromPlain();
        _hashInputBox.Text = "WinUI Toolbox DevTools Suite";
        ComputeTextHashes();
        GenerateIds(isUlid: false);
        _timestampInputBox.Text = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        UpdateTimestampConversion();

        SelectSection(EncodersTabSection.Encoders);
    }

    public void SelectSection(EncodersTabSection section)
    {
        _currentSection = section;
        _encodersSection.Visibility = section == EncodersTabSection.Encoders ? Visibility.Visible : Visibility.Collapsed;
        _hashesSection.Visibility = section == EncodersTabSection.Hashes ? Visibility.Visible : Visibility.Collapsed;
        _idsSection.Visibility = section == EncodersTabSection.Identifiers ? Visibility.Visible : Visibility.Collapsed;
        _timestampsSection.Visibility = section == EncodersTabSection.Timestamps ? Visibility.Visible : Visibility.Collapsed;

        UpdateNavButtonStyles();
    }

    public async Task HashFileAsync(string filePath)
    {
        SelectSection(EncodersTabSection.Hashes);
        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Cannot hash missing file: {filePath}", NotificationLevel.Error);
            return;
        }

        _fileHashCts?.Cancel();
        _fileHashCts?.Dispose();
        _fileHashCts = new CancellationTokenSource();
        CancellationToken ct = _fileHashCts.Token;

        bool uppercase = _hashUpperCheck.IsChecked == true;
        _hashSourceLabel.Text = $"Computing streaming hashes for {Path.GetFileName(filePath)}…";

        try
        {
            HashBundle bundle = await Task.Run(
                () => EncodingHashService.ComputeFileHashesAsync(filePath, uppercase, ct),
                ct);

            _context.Workbench.DispatchOnUIThread(() =>
            {
                _lastHashBundle = bundle;
                ApplyHashBundle(bundle, $"File: {filePath} ({FormatBytes(bundle.ByteCount)})");
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer file hash request.
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DevTools.Hash", $"Failed hashing file '{filePath}'.", ex);
            _context.Workbench.DispatchOnUIThread(() =>
            {
                _hashSourceLabel.Text = $"Hash failed: {ex.Message}";
                _context.Workbench.ShowNotification("File Hash Failed", ex.Message, NotificationLevel.Error);
            });
        }
    }

    // -------------------------------------------------------------------------
    // Section 1: Encoders & Decoders
    // -------------------------------------------------------------------------

    private (Grid, ComboBox, TextBox, TextBox, Border, TextBlock) BuildEncodersSection()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var topBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var codecCombo = new ComboBox
        {
            MinWidth = 170,
            Items = { "Base64", "Base64Url", "URL (RFC 3986)", "HTML Entities", "Hexadecimal" },
            SelectedIndex = 0
        };
        codecCombo.SelectionChanged += (_, _) => EncodeFromPlain();

        var copyEncodedBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Encoded");
        copyEncodedBtn.Click += (_, _) => CopyText(_encodedBox.Text, "Encoded text");

        var copyPlainBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Plain");
        copyPlainBtn.Click += (_, _) => CopyText(_plainBox.Text, "Plain text");

        var clearBtn = DevToolsTheme.MakeIconTextButton("\uE74D", "Clear");
        clearBtn.Click += (_, _) =>
        {
            _suppressCodecSync = true;
            _plainBox.Text = string.Empty;
            _encodedBox.Text = string.Empty;
            _encodeErrorBanner.Visibility = Visibility.Collapsed;
            _suppressCodecSync = false;
        };

        topBar.Children.Add(codecCombo);
        topBar.Children.Add(copyEncodedBtn);
        topBar.Children.Add(copyPlainBtn);
        topBar.Children.Add(clearBtn);
        Grid.SetRow(topBar, 0);
        grid.Children.Add(topBar);

        var errText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var errBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = errText
        };
        Grid.SetRow(errBanner, 1);
        grid.Children.Add(errBanner);

        var split = new Grid { ColumnSpacing = 12 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var plainPanel = new Grid { RowSpacing = 4 };
        plainPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        plainPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        plainPanel.Children.Add(DevToolsTheme.MakeSectionLabel("Decoded / Plain Text (Live Two-Way)", this));
        var plainBox = DevToolsTheme.MakeMonospaceEditor("Type plain text to encode…", minHeight: 200);
        plainBox.TextWrapping = TextWrapping.Wrap;
        plainBox.TextChanged += (_, _) => EncodeFromPlain();
        Grid.SetRow(plainBox, 1);
        plainPanel.Children.Add(plainBox);
        Grid.SetColumn(plainPanel, 0);
        split.Children.Add(plainPanel);

        var encPanel = new Grid { RowSpacing = 4 };
        encPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        encPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        encPanel.Children.Add(DevToolsTheme.MakeSectionLabel("Encoded Output (Edit to Decode)", this));
        var encodedBox = DevToolsTheme.MakeMonospaceEditor("Paste encoded text to decode…", minHeight: 200);
        encodedBox.TextWrapping = TextWrapping.Wrap;
        encodedBox.TextChanged += (_, _) => DecodeFromEncoded();
        Grid.SetRow(encodedBox, 1);
        encPanel.Children.Add(encodedBox);
        Grid.SetColumn(encPanel, 1);
        split.Children.Add(encPanel);

        Grid.SetRow(split, 2);
        grid.Children.Add(split);

        return (grid, codecCombo, plainBox, encodedBox, errBanner, errText);
    }

    private void EncodeFromPlain()
    {
        if (_suppressCodecSync)
        {
            return;
        }

        _suppressCodecSync = true;
        try
        {
            string input = _plainBox.Text ?? string.Empty;
            string encoded = _codecCombo.SelectedIndex switch
            {
                0 => EncodingHashService.Base64Encode(input),
                1 => EncodingHashService.Base64UrlEncode(input),
                2 => EncodingHashService.UrlEncode(input),
                3 => EncodingHashService.HtmlEncode(input),
                4 => EncodingHashService.HexEncode(input),
                _ => input
            };
            _encodedBox.Text = encoded;
            _encodeErrorBanner.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressCodecSync = false;
        }
    }

    private void DecodeFromEncoded()
    {
        if (_suppressCodecSync)
        {
            return;
        }

        _suppressCodecSync = true;
        try
        {
            string input = _encodedBox.Text ?? string.Empty;
            string? error = null;
            string decoded = string.Empty;
            bool ok = true;

            switch (_codecCombo.SelectedIndex)
            {
                case 0:
                    ok = EncodingHashService.TryBase64Decode(input, out decoded, out error);
                    break;
                case 1:
                    ok = EncodingHashService.TryBase64UrlDecode(input, out decoded, out error);
                    break;
                case 2:
                    try
                    {
                        decoded = EncodingHashService.UrlDecode(input);
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        error = ex.Message;
                    }
                    break;
                case 3:
                    decoded = EncodingHashService.HtmlDecode(input);
                    break;
                case 4:
                    ok = EncodingHashService.TryHexDecode(input, out decoded, out error);
                    break;
            }

            if (ok)
            {
                _plainBox.Text = decoded;
                _encodeErrorBanner.Visibility = Visibility.Collapsed;
            }
            else
            {
                _encodeErrorText.Text = $"Decode error: {error}";
                _encodeErrorBanner.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _suppressCodecSync = false;
        }
    }

    // -------------------------------------------------------------------------
    // Section 2: Cryptographic Hashes
    // -------------------------------------------------------------------------

    private (Grid, TextBox, CheckBox, TextBlock, TextBox, TextBox, TextBox, TextBox, TextBox, Border, TextBlock) BuildHashesSection()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.75, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.25, GridUnitType.Star) });

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var pickFileBtn = DevToolsTheme.MakeIconTextButton("\uE8E5", "Hash File…", accent: true, tooltip: "Compute MD5, SHA-1, SHA-256, and SHA-512 in a single streaming pass");
        pickFileBtn.Click += async (_, _) => await PickAndHashFileAsync();

        var upperCheck = new CheckBox { Content = "Uppercase Hex", MinWidth = 0 };
        upperCheck.Checked += (_, _) => ReformatOrRecomputeHashes();
        upperCheck.Unchecked += (_, _) => ReformatOrRecomputeHashes();

        var sourceLabel = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        toolbar.Children.Add(pickFileBtn);
        toolbar.Children.Add(upperCheck);
        toolbar.Children.Add(sourceLabel);
        Grid.SetRow(toolbar, 0);
        grid.Children.Add(toolbar);

        var inputGrid = new Grid { RowSpacing = 4 };
        inputGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inputGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inputGrid.Children.Add(DevToolsTheme.MakeSectionLabel("Text Input (or use Hash File… above)", this));
        var hashInputBox = DevToolsTheme.MakeMonospaceEditor("Enter text to hash in real time…", minHeight: 85);
        hashInputBox.TextWrapping = TextWrapping.Wrap;
        hashInputBox.TextChanged += (_, _) => ComputeTextHashes();
        Grid.SetRow(hashInputBox, 1);
        inputGrid.Children.Add(hashInputBox);
        Grid.SetRow(inputGrid, 1);
        grid.Children.Add(inputGrid);

        // Digest output rows + Verifier
        var digestsStack = new StackPanel { Spacing = 8 };
        TextBox md5Box = AddHashOutputRow(digestsStack, "MD5");
        TextBox sha1Box = AddHashOutputRow(digestsStack, "SHA-1");
        TextBox sha256Box = AddHashOutputRow(digestsStack, "SHA-256");
        TextBox sha512Box = AddHashOutputRow(digestsStack, "SHA-512");

        // Verify expected hash bar
        var verifyGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        verifyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        verifyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        verifyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var verifyLabel = new TextBlock
        {
            Text = "Verify Hash",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(verifyLabel, 0);

        var verifyBox = new TextBox
        {
            PlaceholderText = "Paste an expected MD5 / SHA-1 / SHA-256 / SHA-512 digest to verify…",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12
        };
        verifyBox.TextChanged += (_, _) => UpdateHashVerification();
        Grid.SetColumn(verifyBox, 1);

        var verifyText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        var verifyBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 4, 8, 4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = verifyText
        };
        Grid.SetColumn(verifyBadge, 2);

        verifyGrid.Children.Add(verifyLabel);
        verifyGrid.Children.Add(verifyBox);
        verifyGrid.Children.Add(verifyBadge);
        digestsStack.Children.Add(verifyGrid);

        var scroll = new ScrollViewer
        {
            Content = DevToolsTheme.MakeCard(this, digestsStack, new Thickness(12)),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);

        return (grid, hashInputBox, upperCheck, sourceLabel, md5Box, sha1Box, sha256Box, sha512Box, verifyBox, verifyBadge, verifyText);
    }

    private TextBox AddHashOutputRow(StackPanel parent, string algorithm)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = algorithm,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 0);

        var box = new TextBox
        {
            IsReadOnly = true,
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12
        };
        Grid.SetColumn(box, 1);

        var copyBtn = DevToolsTheme.MakeCompactIconButton("\uE8C8", $"Copy {algorithm}");
        copyBtn.Click += (_, _) => CopyText(box.Text, $"{algorithm} digest");
        Grid.SetColumn(copyBtn, 2);

        row.Children.Add(label);
        row.Children.Add(box);
        row.Children.Add(copyBtn);
        parent.Children.Add(row);
        return box;
    }

    private void ComputeTextHashes()
    {
        bool upper = _hashUpperCheck.IsChecked == true;
        HashBundle bundle = EncodingHashService.ComputeTextHashes(_hashInputBox.Text ?? string.Empty, upper);
        _lastHashBundle = bundle;
        ApplyHashBundle(bundle, $"UTF-8 Text ({FormatBytes(bundle.ByteCount)})");
    }

    private void ReformatOrRecomputeHashes()
    {
        if (_lastHashBundle is null)
        {
            ComputeTextHashes();
            return;
        }

        bool upper = _hashUpperCheck.IsChecked == true;
        string ConvertCase(string s) => upper ? s.ToUpperInvariant() : s.ToLowerInvariant();
        _lastHashBundle = _lastHashBundle with
        {
            Md5 = ConvertCase(_lastHashBundle.Md5),
            Sha1 = ConvertCase(_lastHashBundle.Sha1),
            Sha256 = ConvertCase(_lastHashBundle.Sha256),
            Sha512 = ConvertCase(_lastHashBundle.Sha512)
        };
        ApplyHashBundle(_lastHashBundle, _hashSourceLabel.Text);
    }

    private void ApplyHashBundle(HashBundle bundle, string sourceDescription)
    {
        _hashSourceLabel.Text = sourceDescription;
        _md5Box.Text = bundle.Md5;
        _sha1Box.Text = bundle.Sha1;
        _sha256Box.Text = bundle.Sha256;
        _sha512Box.Text = bundle.Sha512;
        UpdateHashVerification();
    }

    private void UpdateHashVerification()
    {
        string expected = (_verifyHashBox.Text ?? string.Empty).Trim();
        if (expected.Length == 0 || _lastHashBundle is null)
        {
            _verifyResultBadge.Visibility = Visibility.Collapsed;
            return;
        }

        string? matchedAlgo = null;
        if (string.Equals(expected, _lastHashBundle.Md5, StringComparison.OrdinalIgnoreCase)) matchedAlgo = "MD5";
        else if (string.Equals(expected, _lastHashBundle.Sha1, StringComparison.OrdinalIgnoreCase)) matchedAlgo = "SHA-1";
        else if (string.Equals(expected, _lastHashBundle.Sha256, StringComparison.OrdinalIgnoreCase)) matchedAlgo = "SHA-256";
        else if (string.Equals(expected, _lastHashBundle.Sha512, StringComparison.OrdinalIgnoreCase)) matchedAlgo = "SHA-512";

        _verifyResultBadge.Visibility = Visibility.Visible;
        if (matchedAlgo is not null)
        {
            _verifyResultBadge.Background = DevToolsTheme.SuccessBackground(this);
            _verifyResultBadge.BorderBrush = DevToolsTheme.SuccessForeground(this);
            _verifyResultText.Foreground = DevToolsTheme.SuccessForeground(this);
            _verifyResultText.Text = $"✓ Matches {matchedAlgo}";
        }
        else
        {
            _verifyResultBadge.Background = DevToolsTheme.ErrorBackground(this);
            _verifyResultBadge.BorderBrush = DevToolsTheme.ErrorForeground(this);
            _verifyResultText.Foreground = DevToolsTheme.ErrorForeground(this);
            _verifyResultText.Text = "✕ No Match";
        }
    }

    private async Task PickAndHashFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                await HashFileAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DevTools.Hash", "Failed to open file picker.", ex);
            _context.Workbench.ShowNotification("File Picker Error", ex.Message, NotificationLevel.Error);
        }
    }

    // -------------------------------------------------------------------------
    // Section 3: UUID v4 & ULID Generator
    // -------------------------------------------------------------------------

    private (Grid, ComboBox, CheckBox, CheckBox, TextBox, TextBox, TextBlock) BuildIdsSection()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var countCombo = new ComboBox
        {
            Width = 96,
            Items = { "1", "5", "10", "25", "50", "100" },
            SelectedIndex = 2
        };

        var upperCheck = new CheckBox { Content = "Uppercase", MinWidth = 0 };
        var hyphensCheck = new CheckBox { Content = "Hyphens (UUID)", IsChecked = true, MinWidth = 0 };

        var btnUuid = DevToolsTheme.MakeIconTextButton("\uE950", "Generate UUID v4", accent: true);
        btnUuid.Click += (_, _) => GenerateIds(isUlid: false);

        var btnUlid = DevToolsTheme.MakeIconTextButton("\uE950", "Generate ULID");
        btnUlid.Click += (_, _) => GenerateIds(isUlid: true);

        var btnCopyAll = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy All");
        btnCopyAll.Click += (_, _) => CopyText(_generatedIdsBox.Text, "Generated identifiers");

        controls.Children.Add(countCombo);
        controls.Children.Add(btnUuid);
        controls.Children.Add(btnUlid);
        controls.Children.Add(upperCheck);
        controls.Children.Add(hyphensCheck);
        controls.Children.Add(btnCopyAll);

        var controlsScroll = new ScrollViewer
        {
            Content = controls,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(controlsScroll, 0);
        grid.Children.Add(controlsScroll);

        var outputBox = DevToolsTheme.MakeMonospaceEditor("Generated UUIDs / ULIDs appear here…", isReadOnly: true, minHeight: 180);
        Grid.SetRow(outputBox, 1);
        grid.Children.Add(outputBox);

        // ULID Timestamp Decoder card
        var ulidStack = new StackPanel { Spacing = 6 };
        ulidStack.Children.Add(DevToolsTheme.MakeSectionLabel("ULID Timestamp Inspector", this));
        var ulidBox = new TextBox
        {
            PlaceholderText = "Paste any 26-char ULID to inspect its embedded 48-bit millisecond timestamp…",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12.5
        };
        var ulidResultText = new TextBlock
        {
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        ulidBox.TextChanged += (_, _) => UpdateUlidDecodedText();

        ulidStack.Children.Add(ulidBox);
        ulidStack.Children.Add(ulidResultText);
        var ulidCard = DevToolsTheme.MakeCard(this, ulidStack, new Thickness(10));
        Grid.SetRow(ulidCard, 2);
        grid.Children.Add(ulidCard);

        return (grid, countCombo, upperCheck, hyphensCheck, outputBox, ulidBox, ulidResultText);
    }

    private void UpdateUlidDecodedText()
    {
        string val = (_ulidDecodeBox.Text ?? string.Empty).Trim();
        if (val.Length == 0)
        {
            _ulidDecodedText.Text = string.Empty;
            return;
        }

        if (EncodingHashService.TryExtractUlidTimestamp(val, out DateTimeOffset ts))
        {
            _ulidDecodedText.Foreground = DevToolsTheme.SuccessForeground(this);
            _ulidDecodedText.Text = $"UTC: {ts:yyyy-MM-dd HH:mm:ss.fff}Z   |   Local: {ts.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff zzz}   |   Unix ms: {ts.ToUnixTimeMilliseconds()}";
        }
        else
        {
            _ulidDecodedText.Foreground = DevToolsTheme.ErrorForeground(this);
            _ulidDecodedText.Text = "Not a valid 26-character Crockford Base32 ULID.";
        }
    }

    private void GenerateIds(bool isUlid)
    {
        int count = 10;
        if (_idCountCombo.SelectedItem is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            count = parsed;
        }

        IReadOnlyList<string> ids = isUlid
            ? EncodingHashService.GenerateUlidBatch(count)
            : EncodingHashService.GenerateUuidV4Batch(count, _uuidUpperCheck.IsChecked == true, _uuidHyphensCheck.IsChecked != false);

        _generatedIdsBox.Text = string.Join(Environment.NewLine, ids);
        if (isUlid && ids.Count > 0)
        {
            _ulidDecodeBox.Text = ids[0];
            UpdateUlidDecodedText();
        }
    }

    // -------------------------------------------------------------------------
    // Section 4: Timestamps
    // -------------------------------------------------------------------------

    private (Grid, TextBox, Border, TextBlock, StackPanel) BuildTimestampsSection()
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var inputBar = new Grid { ColumnSpacing = 8 };
        inputBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var inputBox = new TextBox
        {
            PlaceholderText = "Enter Unix seconds (1764374400), Unix ms (1764374400000), or ISO-8601 (2026-11-29T00:00:00Z)…",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 13
        };
        inputBox.TextChanged += (_, _) => UpdateTimestampConversion();
        Grid.SetColumn(inputBox, 0);

        var nowSecBtn = DevToolsTheme.MakeIconTextButton("\uE823", "Now (sec)", accent: true);
        nowSecBtn.Click += (_, _) =>
        {
            inputBox.Text = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            UpdateTimestampConversion();
        };
        Grid.SetColumn(nowSecBtn, 1);

        var nowIsoBtn = DevToolsTheme.MakeIconTextButton("\uE823", "Now (ISO)");
        nowIsoBtn.Click += (_, _) =>
        {
            inputBox.Text = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            UpdateTimestampConversion();
        };
        Grid.SetColumn(nowIsoBtn, 2);

        inputBar.Children.Add(inputBox);
        inputBar.Children.Add(nowSecBtn);
        inputBar.Children.Add(nowIsoBtn);
        Grid.SetRow(inputBar, 0);
        grid.Children.Add(inputBar);

        var errText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var errBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = errText
        };
        Grid.SetRow(errBanner, 1);
        grid.Children.Add(errBanner);

        var outputPanel = new StackPanel { Spacing = 8 };
        var scroll = new ScrollViewer
        {
            Content = outputPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 2);
        grid.Children.Add(scroll);

        return (grid, inputBox, errBanner, errText, outputPanel);
    }

    private void UpdateTimestampConversion()
    {
        _timestampOutputPanel.Children.Clear();
        TimestampConversionResult result = EncodingHashService.ParseTimestamp(_timestampInputBox.Text);

        if (!result.IsValid)
        {
            _timestampErrorText.Text = result.ErrorMessage ?? "Invalid timestamp.";
            _timestampErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        _timestampErrorBanner.Visibility = Visibility.Collapsed;

        AddTimestampRow("ISO-8601 (UTC)", result.Iso8601Utc);
        AddTimestampRow("ISO-8601 (Local)", result.Iso8601Local);
        AddTimestampRow("Unix Epoch (Seconds)", result.UnixSeconds.ToString(CultureInfo.InvariantCulture));
        AddTimestampRow("Unix Epoch (Milliseconds)", result.UnixMilliseconds.ToString(CultureInfo.InvariantCulture));
        AddTimestampRow("RFC 1123 (HTTP Date)", result.Rfc1123);
        AddTimestampRow("Relative Time", result.RelativeDescription);
    }

    private void AddTimestampRow(string label, string value)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DevToolsTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lbl, 0);

        var val = new TextBlock
        {
            Text = value,
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 13,
            Foreground = DevToolsTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true
        };
        Grid.SetColumn(val, 1);

        var copyBtn = DevToolsTheme.MakeCompactIconButton("\uE8C8", $"Copy {label}");
        copyBtn.Click += (_, _) => CopyText(value, label);
        Grid.SetColumn(copyBtn, 2);

        row.Children.Add(lbl);
        row.Children.Add(val);
        row.Children.Add(copyBtn);

        _timestampOutputPanel.Children.Add(DevToolsTheme.MakeCard(this, row, new Thickness(10, 8, 10, 8)));
    }

    private void UpdateNavButtonStyles()
    {
        Style? accentStyle = DevToolsTheme.TryGetStyle("AccentButtonStyle");
        Style? defaultStyle = DevToolsTheme.TryGetStyle("DefaultButtonStyle");

        void ApplyStyle(Button btn, bool active)
        {
            btn.Style = active ? accentStyle : defaultStyle;
        }

        ApplyStyle(_navEncoders, _currentSection == EncodersTabSection.Encoders);
        ApplyStyle(_navHashes, _currentSection == EncodersTabSection.Hashes);
        ApplyStyle(_navIds, _currentSection == EncodersTabSection.Identifiers);
        ApplyStyle(_navTimestamps, _currentSection == EncodersTabSection.Timestamps);
    }

    private void RefreshThemeDependentUi()
    {
        _encodeErrorBanner.Background = DevToolsTheme.ErrorBackground(this);
        _encodeErrorBanner.BorderBrush = DevToolsTheme.ErrorForeground(this);
        _encodeErrorText.Foreground = DevToolsTheme.ErrorForeground(this);

        _timestampErrorBanner.Background = DevToolsTheme.ErrorBackground(this);
        _timestampErrorBanner.BorderBrush = DevToolsTheme.ErrorForeground(this);
        _timestampErrorText.Foreground = DevToolsTheme.ErrorForeground(this);

        _hashSourceLabel.Foreground = DevToolsTheme.SecondaryText(this);
        UpdateHashVerification();
        UpdateTimestampConversion();
    }

    private void CopyText(string? text, string label)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification("Copied", $"Copied {label} to clipboard.", NotificationLevel.Success);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.##} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.##} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB";
    }
}

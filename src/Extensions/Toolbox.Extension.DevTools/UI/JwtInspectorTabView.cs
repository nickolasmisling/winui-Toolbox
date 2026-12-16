using System;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.Core;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Pure-C# WinUI 3 JSON Web Token (JWT) Inspector with Base64Url decoding,
/// claim expiry badge, human-readable timestamp table, and cross-extension
/// "Send Payload to JSON Schema Builder" action.
/// </summary>
internal sealed class JwtInspectorTabView : UserControl
{
    private const string JsonSchemaFromTextCommand = "jsonSchema.generateFromJsonText";

    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivated;

    private readonly TextBox _tokenBox;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly StackPanel _quickClaimsStrip;

    private readonly TextBox _headerJsonBox;
    private readonly TextBox _payloadJsonBox;
    private readonly TextBox _signatureBox;
    private readonly TextBlock _signatureMetaText;
    private readonly StackPanel _claimsTablePanel;
    private readonly Button _sendToSchemaButton;

    private JwtInspectionResult? _lastResult;

    public JwtInspectorTabView(IExtensionContext context, Action<string>? onActivated = null)
    {
        _context = context;
        _onActivated = onActivated;

        var root = new Grid
        {
            Padding = new Thickness(14),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Token Input
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Validity banner & summary pills
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Decoded panes

        // Row 0: Toolbar
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var btnValidSample = DevToolsTheme.MakeIconTextButton("\uE73E", "Valid Sample", tooltip: "Load a valid sample JWT token");
        btnValidSample.Click += (_, _) =>
        {
            if (_tokenBox is not null)
            {
                _tokenBox.Text = JwtInspectorService.CreateSampleJwt(expired: false);
                InspectCurrentToken();
            }
        };

        var btnExpiredSample = DevToolsTheme.MakeIconTextButton("\uE7BA", "Expired Sample", tooltip: "Load an expired sample JWT token");
        btnExpiredSample.Click += (_, _) =>
        {
            if (_tokenBox is not null)
            {
                _tokenBox.Text = JwtInspectorService.CreateSampleJwt(expired: true);
                InspectCurrentToken();
            }
        };

        var btnCopyHeader = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Header");
        btnCopyHeader.Click += (_, _) => CopyIfPresent(_lastResult?.HeaderJson, "JWT Header");

        var btnCopyPayload = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Payload");
        btnCopyPayload.Click += (_, _) => CopyIfPresent(_lastResult?.PayloadJson, "JWT Payload");

        _sendToSchemaButton = DevToolsTheme.MakeIconTextButton(
            "\uE943",
            "Send Payload to JSON Schema Builder",
            accent: true,
            tooltip: "Cross-extension action: infer a JSON Schema from this JWT's decoded payload");
        _sendToSchemaButton.Click += async (_, _) => await SendPayloadToSchemaBuilderAsync();

        var btnClear = DevToolsTheme.MakeIconTextButton("\uE74D", "Clear");
        btnClear.Click += (_, _) =>
        {
            if (_tokenBox is not null)
            {
                _tokenBox.Text = string.Empty;
                InspectCurrentToken();
            }
        };

        toolbar.Children.Add(btnValidSample);
        toolbar.Children.Add(btnExpiredSample);
        toolbar.Children.Add(btnCopyHeader);
        toolbar.Children.Add(btnCopyPayload);
        toolbar.Children.Add(_sendToSchemaButton);
        toolbar.Children.Add(btnClear);

        var toolbarScroll = new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(toolbarScroll, 0);
        root.Children.Add(toolbarScroll);

        // Row 1: Encoded JWT Input
        var tokenSection = new StackPanel { Spacing = 4 };
        tokenSection.Children.Add(DevToolsTheme.MakeSectionLabel("Encoded JWT (Bearer prefix supported · decoded locally offline)", this));
        _tokenBox = DevToolsTheme.MakeMonospaceEditor("Paste eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9…", acceptsReturn: true, minHeight: 74);
        _tokenBox.MaxHeight = 110;
        _tokenBox.TextWrapping = TextWrapping.Wrap;
        _tokenBox.TextChanged += (_, _) => InspectCurrentToken();
        tokenSection.Children.Add(_tokenBox);
        Grid.SetRow(tokenSection, 1);
        root.Children.Add(tokenSection);

        // Row 2: Validity Status Banner + Quick Claim Chips
        var statusStack = new StackPanel { Spacing = 6 };
        _statusText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _statusBanner = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(1),
            Child = _statusText
        };
        _quickClaimsStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        statusStack.Children.Add(_statusBanner);
        statusStack.Children.Add(new ScrollViewer
        {
            Content = _quickClaimsStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Grid.SetRow(statusStack, 2);
        root.Children.Add(statusStack);

        // Row 3: Two-column decoded view (Left: Header + Signature + Claims Table; Right: Payload JSON)
        var mainGrid = new Grid { ColumnSpacing = 12 };
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left column: Header JSON + Signature
        var leftGrid = new Grid { RowSpacing = 10 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.85, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.25, GridUnitType.Star) });

        // Header JSON
        var headerBoxGrid = new Grid { RowSpacing = 4 };
        headerBoxGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        headerBoxGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        headerBoxGrid.Children.Add(DevToolsTheme.MakeSectionLabel("Header (JOSE)", this));
        _headerJsonBox = DevToolsTheme.MakeMonospaceEditor("Decoded Header JSON…", isReadOnly: true, minHeight: 80);
        Grid.SetRow(_headerJsonBox, 1);
        headerBoxGrid.Children.Add(_headerJsonBox);
        Grid.SetRow(headerBoxGrid, 0);
        leftGrid.Children.Add(headerBoxGrid);

        // Signature section
        var sigStack = new StackPanel { Spacing = 4 };
        var sigHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sigHeader.Children.Add(DevToolsTheme.MakeSectionLabel("Signature (Base64Url)", this));
        _signatureMetaText = new TextBlock { FontSize = 11.5 };
        sigHeader.Children.Add(_signatureMetaText);
        sigStack.Children.Add(sigHeader);

        _signatureBox = new TextBox
        {
            IsReadOnly = true,
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12,
            PlaceholderText = "Signature segment…",
            TextWrapping = TextWrapping.Wrap
        };
        sigStack.Children.Add(_signatureBox);
        Grid.SetRow(sigStack, 1);
        leftGrid.Children.Add(sigStack);

        // Claims Analysis Table
        var claimsOuter = new Grid { RowSpacing = 4 };
        claimsOuter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        claimsOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        claimsOuter.Children.Add(DevToolsTheme.MakeSectionLabel("Claim Inspector (Timestamps & Standard Claims)", this));

        _claimsTablePanel = new StackPanel { Spacing = 2 };
        var claimsCard = DevToolsTheme.MakeCard(this, new ScrollViewer
        {
            Content = _claimsTablePanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, new Thickness(8));
        Grid.SetRow(claimsCard, 1);
        claimsOuter.Children.Add(claimsCard);
        Grid.SetRow(claimsOuter, 2);
        leftGrid.Children.Add(claimsOuter);

        Grid.SetColumn(leftGrid, 0);
        mainGrid.Children.Add(leftGrid);

        // Right column: Payload JSON
        var payloadGrid = new Grid { RowSpacing = 4 };
        payloadGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        payloadGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        payloadGrid.Children.Add(DevToolsTheme.MakeSectionLabel("Payload (Claims JSON)", this));
        _payloadJsonBox = DevToolsTheme.MakeMonospaceEditor("Decoded Payload JSON…", isReadOnly: true, minHeight: 180);
        Grid.SetRow(_payloadJsonBox, 1);
        payloadGrid.Children.Add(_payloadJsonBox);
        Grid.SetColumn(payloadGrid, 1);
        mainGrid.Children.Add(payloadGrid);

        Grid.SetRow(mainGrid, 3);
        root.Children.Add(mainGrid);

        Content = root;
        ActualThemeChanged += (_, _) => RenderResult();
        Loaded += (_, _) =>
        {
            _onActivated?.Invoke("JWT Inspector");
            if (_lastResult is null)
            {
                InspectCurrentToken();
            }
            else
            {
                RenderResult();
            }
        };

        // Preload a realistic valid sample JWT so the inspector looks immediately alive.
        // WinUI 3 does not fire TextBox.TextChanged before Loaded, so invoke InspectCurrentToken explicitly.
        _tokenBox.Text = JwtInspectorService.CreateSampleJwt(expired: false);
        InspectCurrentToken();
    }

    private void InspectCurrentToken()
    {
        _lastResult = JwtInspectorService.Inspect(_tokenBox.Text);
        RenderResult();
    }

    private void RenderResult()
    {
        _quickClaimsStrip.Children.Clear();
        _claimsTablePanel.Children.Clear();
        _signatureMetaText.Foreground = DevToolsTheme.SecondaryText(this);

        if (_lastResult is null)
        {
            return;
        }

        _sendToSchemaButton.IsEnabled = _lastResult.IsValid && !string.IsNullOrWhiteSpace(_lastResult.PayloadJson);

        if (!_lastResult.IsValid)
        {
            _statusBanner.Background = DevToolsTheme.ErrorBackground(this);
            _statusBanner.BorderBrush = DevToolsTheme.ErrorForeground(this);
            _statusText.Foreground = DevToolsTheme.ErrorForeground(this);
            _statusText.Text = _lastResult.ErrorMessage ?? "Invalid JWT.";

            _headerJsonBox.Text = _lastResult.RawHeader;
            _payloadJsonBox.Text = _lastResult.RawPayload;
            _signatureBox.Text = _lastResult.Signature;
            _signatureMetaText.Text = string.Empty;
            return;
        }

        (Brush bg, Brush fg, string icon) = _lastResult.Status switch
        {
            JwtValidityStatus.Valid => (DevToolsTheme.SuccessBackground(this), DevToolsTheme.SuccessForeground(this), "✓"),
            JwtValidityStatus.Expired => (DevToolsTheme.ErrorBackground(this), DevToolsTheme.ErrorForeground(this), "✕"),
            JwtValidityStatus.NotYetValid => (DevToolsTheme.WarningBackground(this), DevToolsTheme.WarningForeground(this), "⏳"),
            _ => (DevToolsTheme.InfoBackground(this), DevToolsTheme.InfoForeground(this), "ℹ")
        };

        _statusBanner.Background = bg;
        _statusBanner.BorderBrush = fg;
        _statusText.Foreground = fg;
        _statusText.Text = $"{icon}  {_lastResult.StatusSummary}";

        _headerJsonBox.Text = _lastResult.HeaderJson;
        _payloadJsonBox.Text = _lastResult.PayloadJson;
        _signatureBox.Text = string.IsNullOrEmpty(_lastResult.Signature) ? "(unsigned)" : _lastResult.Signature;
        _signatureMetaText.Text = _lastResult.SignatureByteLength > 0
            ? $"{_lastResult.SignatureByteLength} bytes · decoded offline (not cryptographically verified)"
            : "Empty signature";

        // Quick claim pills
        if (!string.IsNullOrEmpty(_lastResult.Algorithm))
        {
            _quickClaimsStrip.Children.Add(DevToolsTheme.MakePillBadge($"alg: {_lastResult.Algorithm}", this, DevToolsTheme.InfoForeground(this), DevToolsTheme.InfoBackground(this)));
        }
        if (!string.IsNullOrEmpty(_lastResult.TokenType))
        {
            _quickClaimsStrip.Children.Add(DevToolsTheme.MakePillBadge($"typ: {_lastResult.TokenType}", this));
        }
        if (!string.IsNullOrEmpty(_lastResult.Subject))
        {
            _quickClaimsStrip.Children.Add(DevToolsTheme.MakePillBadge($"sub: {_lastResult.Subject}", this));
        }
        if (!string.IsNullOrEmpty(_lastResult.Issuer))
        {
            _quickClaimsStrip.Children.Add(DevToolsTheme.MakePillBadge($"iss: {_lastResult.Issuer}", this));
        }
        if (_lastResult.Audience.Count > 0)
        {
            _quickClaimsStrip.Children.Add(DevToolsTheme.MakePillBadge($"aud: {string.Join(", ", _lastResult.Audience)}", this));
        }

        // Claims table header
        _claimsTablePanel.Children.Add(BuildClaimRow("Section", "Claim", "Decoded Value", isHeader: true));
        foreach (JwtClaimInfo claim in _lastResult.Claims)
        {
            string claimDisplay = string.Equals(claim.Name, claim.FriendlyName, StringComparison.OrdinalIgnoreCase)
                ? claim.Name
                : $"{claim.Name} ({claim.FriendlyName})";
            _claimsTablePanel.Children.Add(BuildClaimRow(claim.Section, claimDisplay, claim.FormattedValue, isHeader: false));
        }
    }

    private Grid BuildClaimRow(string section, string claim, string value, bool isHeader)
    {
        var g = new Grid
        {
            Padding = new Thickness(6, 4, 6, 4),
            Background = isHeader ? DevToolsTheme.SubtleSurface(this) : null,
            BorderBrush = DevToolsTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var c0 = new TextBlock
        {
            Text = section,
            FontSize = isHeader ? 11 : 11.5,
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = DevToolsTheme.SecondaryText(this)
        };
        var c1 = new TextBlock
        {
            Text = claim,
            FontFamily = isHeader ? FontFamily : DevToolsTheme.MonospaceFont,
            FontSize = isHeader ? 11 : 11.5,
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.SemiBold,
            Foreground = isHeader ? DevToolsTheme.SecondaryText(this) : DevToolsTheme.AccentText(this),
            TextWrapping = TextWrapping.Wrap
        };
        var c2 = new TextBlock
        {
            Text = value,
            FontFamily = isHeader ? FontFamily : DevToolsTheme.MonospaceFont,
            FontSize = isHeader ? 11 : 11.5,
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isHeader ? DevToolsTheme.SecondaryText(this) : DevToolsTheme.PrimaryText(this),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = !isHeader
        };

        Grid.SetColumn(c0, 0);
        Grid.SetColumn(c1, 1);
        Grid.SetColumn(c2, 2);
        g.Children.Add(c0);
        g.Children.Add(c1);
        g.Children.Add(c2);
        return g;
    }

    private void CopyIfPresent(string? text, string label)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification("Copied", $"Copied {label} to clipboard.", NotificationLevel.Success);
    }

    private async Task SendPayloadToSchemaBuilderAsync()
    {
        if (_lastResult is null || !_lastResult.IsValid || string.IsNullOrWhiteSpace(_lastResult.PayloadJson))
        {
            return;
        }

        if (!_context.Commands.HasCommand(JsonSchemaFromTextCommand))
        {
            _context.Workbench.ShowNotification(
                "JSON Schema Builder Not Loaded",
                $"Command '{JsonSchemaFromTextCommand}' is not currently registered. Ensure the JSON Schema Builder extension is enabled.",
                NotificationLevel.Warning);
            return;
        }

        try
        {
            await _context.Commands.ExecuteCommandAsync(JsonSchemaFromTextCommand, _lastResult.PayloadJson);
            _context.Workbench.ShowNotification(
                "Sent to JSON Schema Builder",
                "Inferred JSON Schema from decoded JWT payload.",
                NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DevTools.Jwt", "Failed to send JWT payload to JSON Schema Builder.", ex);
            _context.Workbench.ShowNotification("Cross-Extension Error", ex.Message, NotificationLevel.Error);
        }
    }
}

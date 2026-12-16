using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;

namespace Toolbox.Extension.UtilitiesHub.UI;

internal enum UtilitiesMode
{
    Calculator = 0,
    PasswordGenerator = 1,
    ScratchDisk = 2,
    WebViewer = 3
}

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Utilities Hub housing the 4 daily-driver tools:
/// Calculator &amp; Programmer, Password &amp; Passphrase, Scratch Disk, and Lightweight Web Viewer.
/// </summary>
internal sealed class UtilitiesHubTabView : UserControl
{
    private readonly Action<string>? _onStatusChanged;
    private readonly Dictionary<UtilitiesMode, (Button Button, Border Indicator, UIElement Panel)> _modeTabs = new();

    private readonly Border _topBarBorder;
    private readonly TextBlock _titleText;

    private readonly CalculatorPanel _calculatorPanel;
    private readonly PasswordGeneratorPanel _passwordPanel;
    private readonly ScratchDiskPanel _scratchDiskPanel;
    private readonly WebViewerPanel _webViewerPanel;

    private UtilitiesMode _activeMode = UtilitiesMode.Calculator;

    public UtilitiesHubTabView(
        IExtensionContext context,
        DecimalCalculatorService calcService,
        ScratchDiskService scratchDisk,
        LightweightWebViewerService webService,
        Action<string>? onStatusChanged = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calcService);
        ArgumentNullException.ThrowIfNull(scratchDisk);
        ArgumentNullException.ThrowIfNull(webService);
        _onStatusChanged = onStatusChanged;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Mode strip
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Active panel

        _calculatorPanel = new CalculatorPanel(context, calcService, s => _onStatusChanged?.Invoke(s));
        _passwordPanel = new PasswordGeneratorPanel(context, s => _onStatusChanged?.Invoke(s));
        _scratchDiskPanel = new ScratchDiskPanel(context, scratchDisk, s => _onStatusChanged?.Invoke(s));
        _webViewerPanel = new WebViewerPanel(context, webService, s => _onStatusChanged?.Invoke(s));

        // Top mode bar
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        RegisterModeTab(tabStrip, UtilitiesMode.Calculator, "\uE8EF", "Calculator & Programmer", _calculatorPanel);
        RegisterModeTab(tabStrip, UtilitiesMode.PasswordGenerator, "\uE72E", "Password & Passphrase", _passwordPanel);
        RegisterModeTab(tabStrip, UtilitiesMode.ScratchDisk, "\uEDA2", "Scratch Disk", _scratchDiskPanel);
        RegisterModeTab(tabStrip, UtilitiesMode.WebViewer, "\uE774", "Lightweight Web Viewer", _webViewerPanel);

        var tabScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(tabScroll, 0);
        topBarGrid.Children.Add(tabScroll);

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = "Utilities Hub",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(UtilitiesTheme.MakePillBadge("4 Tools", this, UtilitiesTheme.InfoForeground(this), UtilitiesTheme.InfoBackground(this)));
        Grid.SetColumn(titleStack, 1);
        topBarGrid.Children.Add(titleStack);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        var contentHost = new Grid();
        contentHost.Children.Add(_calculatorPanel);
        contentHost.Children.Add(_passwordPanel);
        contentHost.Children.Add(_scratchDiskPanel);
        contentHost.Children.Add(_webViewerPanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();

        SwitchMode(UtilitiesMode.Calculator);
        ApplyTheme();
    }

    public void SwitchMode(UtilitiesMode mode)
    {
        _activeMode = mode;
        foreach (var (m, (_, _, panel)) in _modeTabs)
        {
            panel.Visibility = m == mode ? Visibility.Visible : Visibility.Collapsed;
        }

        if (mode == UtilitiesMode.ScratchDisk)
        {
            _scratchDiskPanel.RefreshAll();
        }

        UpdateModeTabVisuals();
    }

    public Task OpenWebTargetAsync(string? urlOrPath)
    {
        SwitchMode(UtilitiesMode.WebViewer);
        if (string.IsNullOrWhiteSpace(urlOrPath))
        {
            return Task.CompletedTask;
        }

        return _webViewerPanel.NavigateAsync(urlOrPath, pushHistory: true);
    }

    public void CancelPendingOperations()
    {
        _webViewerPanel.CancelPendingNavigation();
    }

    private void RegisterModeTab(
        StackPanel host,
        UtilitiesMode mode,
        string glyph,
        string label,
        UIElement panel)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(UtilitiesTheme.MakeIcon(glyph, 13));
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = content,
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(0),
            Background = null
        };
        btn.Click += (_, _) => SwitchMode(mode);

        var indicator = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Margin = new Thickness(4, 0, 4, 0)
        };

        var tabStack = new StackPanel { Spacing = 2 };
        tabStack.Children.Add(btn);
        tabStack.Children.Add(indicator);

        _modeTabs[mode] = (btn, indicator, panel);
        host.Children.Add(tabStack);
    }

    private void UpdateModeTabVisuals()
    {
        var accent = UtilitiesTheme.AccentBrush(this);
        var primary = UtilitiesTheme.PrimaryText(this);
        var secondary = UtilitiesTheme.SecondaryText(this);

        foreach (var (mode, (btn, indicator, _)) in _modeTabs)
        {
            bool active = mode == _activeMode;
            indicator.Background = active ? accent : null;
            if (btn.Content is StackPanel sp)
            {
                foreach (UIElement child in sp.Children)
                {
                    if (child is FontIcon fi) fi.Foreground = active ? accent : secondary;
                    else if (child is TextBlock tb)
                    {
                        tb.Foreground = active ? primary : secondary;
                        tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                    }
                }
            }
        }
    }

    private void ApplyTheme()
    {
        _topBarBorder.Background = UtilitiesTheme.PageBackground(this);
        _topBarBorder.BorderBrush = UtilitiesTheme.DividerBrush(this);
        _titleText.Foreground = UtilitiesTheme.SecondaryText(this);
        UpdateModeTabVisuals();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.HexCompression.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.HexCompression.UI;

internal enum HexLabMode
{
    HexInspector = 0,
    CompressionLab = 1
}

/// <summary>
/// Pure-C# WinUI 3 main workspace tab for Hex Inspector &amp; Compression Lab:
/// 1. Hex Inspector: Paged 4 KB hex dump, Magic Signature pill, Go-to-Offset, Hex/ASCII Search, Little/Big Endian Data Inspector.
/// 2. Compression Lab: UTF-8/Base64 input, Compress/Decompress, Compare All 4 (GZip/Deflate/ZLib/Brotli) or single algorithm, live benchmark cards + Base64/Hex output.
/// </summary>
internal sealed class HexCompressionTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onStatusChanged;

    private HexLabMode _activeMode = HexLabMode.HexInspector;
    private string? _currentFilePath;
    private byte[]? _currentMemoryBytes;
    private string _sourceDisplayName = "PE32+ Header (x64)";
    private MagicSignatureMatch _currentSignature = new();
    private HexDumpPage? _currentPage;
    private long _selectedOffset;
    private bool _isBigEndian;
    private IReadOnlyList<long> _searchMatches = Array.Empty<long>();
    private int _searchMatchIndex = -1;
    private CompressionResult? _lastSingleCompression;

    // Top bar
    private readonly Border _topBarBorder;
    private readonly TextBlock _titleText;
    private readonly StackPanel _headerBadgeHost;
    private readonly Dictionary<HexLabMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // Hex Inspector UI
    private readonly ComboBox _sampleCombo;
    private readonly StackPanel _signatureBadgeHost;
    private readonly TextBlock _fileStatsText;
    private readonly Button _prevPageBtn;
    private readonly Button _nextPageBtn;
    private readonly TextBlock _pageLabel;
    private readonly TextBox _gotoOffsetBox;
    private readonly TextBox _searchQueryBox;
    private readonly ComboBox _searchModeCombo;
    private readonly TextBlock _searchStatusText;
    private readonly StackPanel _searchChipsPanel;
    private readonly Border _hexCard;
    private readonly Border _hexHeaderBar;
    private readonly StackPanel _hexRowsPanel;
    private readonly Border _inspectorCard;
    private readonly TextBlock _inspectorOffsetLabel;
    private readonly ToggleSwitch _endianToggle;
    private readonly Grid _inspectorGrid;

    // Compression Lab UI
    private readonly ComboBox _compInputTypeCombo;
    private readonly ComboBox _compOpCombo;
    private readonly ComboBox _compAlgoCombo;
    private readonly ComboBox _compLevelCombo;
    private readonly TextBox _compInputBox;
    private readonly Border _compErrorBanner;
    private readonly TextBlock _compErrorText;
    private readonly StackPanel _compCardsPanel;
    private readonly TextBox _compBase64Box;
    private readonly TextBox _compHexBox;

    public HexCompressionTabView(IExtensionContext context, Action<string>? onStatusChanged = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _onStatusChanged = onStatusChanged;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top Mode Bar
        var topBarGrid = new Grid { ColumnSpacing = 10 };
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Grid hexPanel = BuildHexInspectorPanel(
            out _sampleCombo,
            out _signatureBadgeHost,
            out _fileStatsText,
            out _prevPageBtn,
            out _nextPageBtn,
            out _pageLabel,
            out _gotoOffsetBox,
            out _searchQueryBox,
            out _searchModeCombo,
            out _searchStatusText,
            out _searchChipsPanel,
            out _hexCard,
            out _hexHeaderBar,
            out _hexRowsPanel,
            out _inspectorCard,
            out _inspectorOffsetLabel,
            out _endianToggle,
            out _inspectorGrid);

        Grid compPanel = BuildCompressionLabPanel(
            out _compInputTypeCombo,
            out _compOpCombo,
            out _compAlgoCombo,
            out _compLevelCombo,
            out _compInputBox,
            out _compErrorBanner,
            out _compErrorText,
            out _compCardsPanel,
            out _compBase64Box,
            out _compHexBox);

        RegisterModeTab(tabStrip, HexLabMode.HexInspector, "\uE946", "Hex Inspector", hexPanel);
        RegisterModeTab(tabStrip, HexLabMode.CompressionLab, "\uE7B8", "Compression Lab", compPanel);

        Grid.SetColumn(tabStrip, 0);
        topBarGrid.Children.Add(tabStrip);

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _titleText = new TextBlock
        {
            Text = _sourceDisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 260
        };
        _headerBadgeHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightHeader.Children.Add(_titleText);
        rightHeader.Children.Add(_headerBadgeHost);
        Grid.SetColumn(rightHeader, 1);
        topBarGrid.Children.Add(rightHeader);

        _topBarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topBarGrid
        };
        Grid.SetRow(_topBarBorder, 0);
        root.Children.Add(_topBarBorder);

        var contentHost = new Grid();
        contentHost.Children.Add(hexPanel);
        contentHost.Children.Add(compPanel);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(contentHost);

        Content = root;

        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RenderHexPage();
            RunCompressionLab();
            NotifyStatusBar();
        };

        // Explicit initial render in constructor
        LoadSamplePreset(HexCompressionPresets.BinarySamples[0]);
        RunCompressionLab();
    }

    public void SwitchMode(HexLabMode mode)
    {
        _activeMode = mode;
        foreach (KeyValuePair<HexLabMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            bool active = entry.Key == mode;
            entry.Value.Panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Value.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (mode == HexLabMode.CompressionLab)
        {
            RunCompressionLab();
        }
        else
        {
            RenderHexPage();
        }

        ApplyTheme();
        NotifyStatusBar();
    }

    public void LoadFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        _currentFilePath = filePath;
        _currentMemoryBytes = null;
        _sourceDisplayName = Path.GetFileName(filePath);
        _selectedOffset = 0;
        _searchMatches = Array.Empty<long>();
        _searchMatchIndex = -1;
        _searchChipsPanel.Children.Clear();
        _searchStatusText.Text = string.Empty;

        _currentSignature = MagicSignatureDetector.DetectFromFile(filePath);
        _currentPage = HexInspectorService.ReadPageFromFile(filePath, 0);
        _titleText.Text = _sourceDisplayName;

        SwitchMode(HexLabMode.HexInspector);
    }

    public void LoadSamplePreset(BinarySamplePreset sample)
    {
        _currentFilePath = null;
        _currentMemoryBytes = sample.Data;
        _sourceDisplayName = sample.Name;
        _selectedOffset = 0;
        _searchMatches = Array.Empty<long>();
        _searchMatchIndex = -1;
        _searchChipsPanel.Children.Clear();
        _searchStatusText.Text = string.Empty;

        _currentSignature = MagicSignatureDetector.Detect(sample.Data);
        _currentPage = HexInspectorService.ReadPageFromBytes(sample.Data, 0);
        _titleText.Text = _sourceDisplayName;

        RenderHexPage();
        NotifyStatusBar();
    }

    private void RegisterModeTab(StackPanel host, HexLabMode mode, string glyph, string label, Grid panel)
    {
        panel.Visibility = mode == _activeMode ? Visibility.Visible : Visibility.Collapsed;

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(HexCompressionTheme.MakeIcon(glyph, 13));
        content.Children.Add(new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            FontWeight = mode == _activeMode ? FontWeights.SemiBold : FontWeights.Normal
        };
        btn.Click += (_, _) => SwitchMode(mode);

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            Visibility = mode == _activeMode ? Visibility.Visible : Visibility.Collapsed
        };

        var tabItem = new StackPanel { Spacing = 0 };
        tabItem.Children.Add(btn);
        tabItem.Children.Add(indicator);

        _modeTabs[mode] = (btn, indicator, panel);
        host.Children.Add(tabItem);
    }

    // =========================================================================
    // MODE 1: HEX INSPECTOR
    // =========================================================================

    private Grid BuildHexInspectorPanel(
        out ComboBox sampleCombo,
        out StackPanel signatureBadgeHost,
        out TextBlock fileStatsText,
        out Button prevPageBtn,
        out Button nextPageBtn,
        out TextBlock pageLabel,
        out TextBox gotoOffsetBox,
        out TextBox searchQueryBox,
        out ComboBox searchModeCombo,
        out TextBlock searchStatusText,
        out StackPanel searchChipsPanel,
        out Border hexCard,
        out Border hexHeaderBar,
        out StackPanel hexRowsPanel,
        out Border inspectorCard,
        out TextBlock inspectorOffsetLabel,
        out ToggleSwitch endianToggle,
        out Grid inspectorGrid)
    {
        var panel = new Grid { Padding = new Thickness(12, 10, 12, 10), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Paging & Search
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Hex dump
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Data Inspector

        // Row 0: Toolbar
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button openBtn = HexCompressionTheme.MakeIconTextButton("\uE8E5", "Open File…", accent: true, "Open a binary file from disk");
        openBtn.Click += async (_, _) => await _context.Commands.ExecuteCommandAsync(HexCompressionExtension.CmdOpenFile);
        toolbar.Children.Add(openBtn);

        sampleCombo = new ComboBox { MinWidth = 175 };
        foreach (BinarySamplePreset sample in HexCompressionPresets.BinarySamples)
        {
            sampleCombo.Items.Add(new ComboBoxItem { Content = $"Sample: {sample.Name}", Tag = sample });
        }
        sampleCombo.SelectedIndex = 0;
        ComboBox localSampleCombo = sampleCombo;
        sampleCombo.SelectionChanged += (_, _) =>
        {
            if (localSampleCombo.SelectedItem is ComboBoxItem { Tag: BinarySamplePreset s })
            {
                LoadSamplePreset(s);
            }
        };
        toolbar.Children.Add(sampleCombo);

        Button exportHexBtn = HexCompressionTheme.MakeIconTextButton("\uE74E", "Export Hex", tooltip: "Save current page as .hex / .txt");
        exportHexBtn.Click += async (_, _) => await ExportCurrentHexPageAsync();
        toolbar.Children.Add(exportHexBtn);

        signatureBadgeHost = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        toolbar.Children.Add(signatureBadgeHost);

        fileStatsText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        toolbar.Children.Add(fileStatsText);

        Grid.SetRow(toolbar, 0);
        panel.Children.Add(toolbar);

        // Row 1: Paging & Search
        var navGrid = new Grid { ColumnSpacing = 12 };
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pagingBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        prevPageBtn = new Button { Content = "◀ Prev", Padding = new Thickness(8, 4, 8, 4) };
        prevPageBtn.Click += (_, _) => NavigatePage((_currentPage?.PageIndex ?? 0) - 1);
        nextPageBtn = new Button { Content = "Next ▶", Padding = new Thickness(8, 4, 8, 4) };
        nextPageBtn.Click += (_, _) => NavigatePage((_currentPage?.PageIndex ?? 0) + 1);
        pageLabel = new TextBlock { Text = "Page 1 of 1", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

        gotoOffsetBox = new TextBox
        {
            AcceptsReturn = false,
            PlaceholderText = "0x0000",
            Width = 96,
            FontFamily = HexCompressionTheme.MonospaceFont,
            FontSize = 12
        };
        var gotoBtn = new Button { Content = "Go", Padding = new Thickness(8, 4, 8, 4) };
        gotoBtn.Click += (_, _) => GoToHexOffset();

        pagingBar.Children.Add(prevPageBtn);
        pagingBar.Children.Add(pageLabel);
        pagingBar.Children.Add(nextPageBtn);
        pagingBar.Children.Add(gotoOffsetBox);
        pagingBar.Children.Add(gotoBtn);
        Grid.SetColumn(pagingBar, 0);
        navGrid.Children.Add(pagingBar);

        var searchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        searchModeCombo = new ComboBox { Width = 110 };
        searchModeCombo.Items.Add(new ComboBoxItem { Content = "Hex", Tag = ByteSearchMode.Hex });
        searchModeCombo.Items.Add(new ComboBoxItem { Content = "ASCII", Tag = ByteSearchMode.Ascii });
        searchModeCombo.Items.Add(new ComboBoxItem { Content = "ASCII (i)", Tag = ByteSearchMode.AsciiIgnoreCase });
        searchModeCombo.SelectedIndex = 0;

        searchQueryBox = new TextBox
        {
            AcceptsReturn = false,
            PlaceholderText = "Search 4D 5A 90 or ASCII…",
            Width = 200,
            FontFamily = HexCompressionTheme.MonospaceFont,
            FontSize = 12
        };

        var findBtn = new Button { Content = "Find All", Padding = new Thickness(8, 4, 8, 4) };
        findBtn.Click += (_, _) => RunByteSearch();
        var nextMatchBtn = new Button { Content = "Next", Padding = new Thickness(8, 4, 8, 4) };
        nextMatchBtn.Click += (_, _) => JumpToNextMatch();
        searchStatusText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };

        searchRow.Children.Add(searchModeCombo);
        searchRow.Children.Add(searchQueryBox);
        searchRow.Children.Add(findBtn);
        searchRow.Children.Add(nextMatchBtn);
        searchRow.Children.Add(searchStatusText);
        Grid.SetColumn(searchRow, 1);
        navGrid.Children.Add(searchRow);

        var navWrapper = new StackPanel { Spacing = 4 };
        navWrapper.Children.Add(navGrid);
        searchChipsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        navWrapper.Children.Add(searchChipsPanel);

        Grid.SetRow(navWrapper, 1);
        panel.Children.Add(navWrapper);

        // Row 2: Monospace Hex Dump Viewer
        var hexInner = new Grid();
        hexInner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        hexInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        hexHeaderBar = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new TextBlock
            {
                Text = "Offset    00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F  ASCII",
                FontFamily = HexCompressionTheme.MonospaceFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            }
        };
        Grid.SetRow(hexHeaderBar, 0);
        hexInner.Children.Add(hexHeaderBar);

        hexRowsPanel = new StackPanel { Spacing = 0 };
        var hexScroll = new ScrollViewer
        {
            Content = hexRowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(hexScroll, 1);
        hexInner.Children.Add(hexScroll);

        hexCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = hexInner
        };
        Grid.SetRow(hexCard, 2);
        panel.Children.Add(hexCard);

        // Row 3: Byte Data Inspector
        var inspRoot = new StackPanel { Spacing = 6 };
        var inspHeader = new Grid();
        inspHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inspHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inspHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var inspTitleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        inspTitleStack.Children.Add(HexCompressionTheme.MakeSectionLabel("Data Inspector", this));
        inspectorOffsetLabel = new TextBlock
        {
            Text = "Offset: 0x00000000",
            FontFamily = HexCompressionTheme.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        var stepBack = new Button { Content = "-1B", Padding = new Thickness(6, 2, 6, 2), FontSize = 11 };
        stepBack.Click += (_, _) => SelectOffset(Math.Max(0, _selectedOffset - 1));
        var stepFwd = new Button { Content = "+1B", Padding = new Thickness(6, 2, 6, 2), FontSize = 11 };
        stepFwd.Click += (_, _) => SelectOffset(_selectedOffset + 1);
        inspTitleStack.Children.Add(inspectorOffsetLabel);
        inspTitleStack.Children.Add(stepBack);
        inspTitleStack.Children.Add(stepFwd);
        Grid.SetColumn(inspTitleStack, 0);
        inspHeader.Children.Add(inspTitleStack);

        endianToggle = new ToggleSwitch
        {
            OffContent = "Little Endian",
            OnContent = "Big Endian",
            IsOn = false,
            MinWidth = 0
        };
        endianToggle.Toggled += (_, _) =>
        {
            _isBigEndian = _endianToggle.IsOn;
            RenderDataInspector();
        };
        Grid.SetColumn(endianToggle, 2);
        inspHeader.Children.Add(endianToggle);
        inspRoot.Children.Add(inspHeader);

        inspectorGrid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        for (int c = 0; c < 4; c++)
        {
            inspectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int r = 0; r < 3; r++)
        {
            inspectorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        inspRoot.Children.Add(inspectorGrid);

        inspectorCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Child = inspRoot
        };
        Grid.SetRow(inspectorCard, 3);
        panel.Children.Add(inspectorCard);

        return panel;
    }

    private void NavigatePage(int pageIndex)
    {
        if (_currentPage is null) return;
        int clamped = Math.Clamp(pageIndex, 0, Math.Max(0, _currentPage.TotalPages - 1));

        _currentPage = !string.IsNullOrEmpty(_currentFilePath)
            ? HexInspectorService.ReadPageFromFile(_currentFilePath, clamped)
            : HexInspectorService.ReadPageFromBytes(_currentMemoryBytes ?? Array.Empty<byte>(), clamped);

        _selectedOffset = _currentPage.StartOffset;
        RenderHexPage();
    }

    private void GoToHexOffset()
    {
        string raw = _gotoOffsetBox.Text.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[2..];
        }

        if (!long.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long offset) || offset < 0)
        {
            return;
        }

        JumpToOffset(offset);
    }

    private void JumpToOffset(long offset)
    {
        long totalSize = _currentPage?.TotalFileSize ?? 0;
        if (totalSize == 0) return;

        long clamped = Math.Clamp(offset, 0, totalSize - 1);
        int targetPage = (int)(clamped / HexInspectorService.DefaultPageSize);

        if (_currentPage is null || _currentPage.PageIndex != targetPage)
        {
            _currentPage = !string.IsNullOrEmpty(_currentFilePath)
                ? HexInspectorService.ReadPageFromFile(_currentFilePath, targetPage)
                : HexInspectorService.ReadPageFromBytes(_currentMemoryBytes ?? Array.Empty<byte>(), targetPage);
        }

        _selectedOffset = clamped;
        RenderHexPage();
    }

    private void SelectOffset(long offset)
    {
        long totalSize = _currentPage?.TotalFileSize ?? 0;
        if (totalSize == 0) return;
        JumpToOffset(Math.Clamp(offset, 0, totalSize - 1));
    }

    private void RunByteSearch()
    {
        ByteSearchMode mode = (_searchModeCombo.SelectedItem as ComboBoxItem)?.Tag is ByteSearchMode m
            ? m
            : ByteSearchMode.Hex;

        ByteSearchResult res = !string.IsNullOrEmpty(_currentFilePath)
            ? HexInspectorService.SearchFile(_currentFilePath, _searchQueryBox.Text, mode)
            : HexInspectorService.SearchBytes(_currentMemoryBytes ?? Array.Empty<byte>(), _searchQueryBox.Text, mode);

        _searchChipsPanel.Children.Clear();
        if (!res.IsValidPattern)
        {
            _searchStatusText.Text = res.ErrorMessage ?? "Invalid pattern";
            _searchMatches = Array.Empty<long>();
            _searchMatchIndex = -1;
            return;
        }

        _searchMatches = res.Offsets;
        _searchMatchIndex = res.Offsets.Count > 0 ? 0 : -1;
        _searchStatusText.Text = res.Offsets.Count == 0
            ? "0 matches"
            : $"{res.Offsets.Count}{(res.Truncated ? "+" : "")} match(es)";

        int chipCount = Math.Min(12, res.Offsets.Count);
        for (int i = 0; i < chipCount; i++)
        {
            long off = res.Offsets[i];
            var btn = new Button
            {
                Content = new TextBlock { Text = $"0x{off:X}", FontFamily = HexCompressionTheme.MonospaceFont, FontSize = 11 },
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(10)
            };
            long captured = off;
            btn.Click += (_, _) => JumpToOffset(captured);
            _searchChipsPanel.Children.Add(btn);
        }

        if (_searchMatchIndex >= 0)
        {
            JumpToOffset(_searchMatches[_searchMatchIndex]);
        }
    }

    private void JumpToNextMatch()
    {
        if (_searchMatches.Count == 0)
        {
            RunByteSearch();
            return;
        }

        _searchMatchIndex = (_searchMatchIndex + 1) % _searchMatches.Count;
        JumpToOffset(_searchMatches[_searchMatchIndex]);
    }

    private void RenderHexPage()
    {
        _signatureBadgeHost.Children.Clear();
        _signatureBadgeHost.Children.Add(HexCompressionTheme.MakePillBadge(
            _currentSignature.FormatName,
            this,
            _currentSignature.IsKnown ? HexCompressionTheme.InfoForeground(this) : HexCompressionTheme.SecondaryText(this),
            _currentSignature.IsKnown ? HexCompressionTheme.InfoBackground(this) : HexCompressionTheme.SubtleSurface(this)));

        _headerBadgeHost.Children.Clear();
        _headerBadgeHost.Children.Add(HexCompressionTheme.MakePillBadge(
            _currentSignature.IsKnown ? _currentSignature.Category : "Raw",
            this));

        if (_currentPage is null)
        {
            _fileStatsText.Text = "0 B";
            _pageLabel.Text = "Page 0 of 0";
            _hexRowsPanel.Children.Clear();
            RenderDataInspector();
            return;
        }

        _fileStatsText.Text = $"{HexInspectorService.FormatByteSize(_currentPage.TotalFileSize)} ({_currentPage.TotalFileSize:N0} bytes)";
        _pageLabel.Text = $"Page {_currentPage.PageIndex + 1} of {_currentPage.TotalPages}";
        _prevPageBtn.IsEnabled = _currentPage.PageIndex > 0;
        _nextPageBtn.IsEnabled = _currentPage.PageIndex < _currentPage.TotalPages - 1;

        _hexRowsPanel.Children.Clear();
        long selectedRowOffset = (_selectedOffset / HexInspectorService.BytesPerRow) * HexInspectorService.BytesPerRow;

        for (int i = 0; i < _currentPage.Rows.Count; i++)
        {
            HexDumpRow row = _currentPage.Rows[i];
            bool isSelected = row.Offset == selectedRowOffset;

            var rowText = new TextBlock
            {
                Text = $"{row.OffsetHex}  {row.HexBytes}  {row.AsciiText}",
                FontFamily = HexCompressionTheme.MonospaceFont,
                FontSize = 12,
                Foreground = HexCompressionTheme.PrimaryText(this)
            };

            var rowBorder = new Border
            {
                Padding = new Thickness(10, 2, 10, 2),
                Background = isSelected
                    ? HexCompressionTheme.SelectedRowBackground(this)
                    : (i % 2 == 1 ? HexCompressionTheme.ZebraRowBackground(this) : new SolidColorBrush(Microsoft.UI.Colors.Transparent)),
                Child = rowText
            };

            long capturedRowOffset = row.Offset;
            rowBorder.Tapped += (_, _) =>
            {
                _selectedOffset = capturedRowOffset;
                RenderHexPage();
            };

            _hexRowsPanel.Children.Add(rowBorder);
        }

        RenderDataInspector();
    }

    private void RenderDataInspector()
    {
        _inspectorOffsetLabel.Text = $"Offset: 0x{_selectedOffset:X8} ({_selectedOffset:N0})";
        DataInspectorValues values = !string.IsNullOrEmpty(_currentFilePath)
            ? HexInspectorService.InspectFileOffset(_currentFilePath, _selectedOffset, _isBigEndian)
            : HexInspectorService.InspectMemoryOffset(_currentMemoryBytes ?? Array.Empty<byte>(), _selectedOffset, _isBigEndian);

        _inspectorGrid.Children.Clear();
        (string Label, string Value)[] fields =
        [
            ("Int8", values.Int8),
            ("UInt8", values.UInt8),
            ("Int16", values.Int16),
            ("UInt16", values.UInt16),
            ("Int32", values.Int32),
            ("UInt32", values.UInt32),
            ("Int64", values.Int64),
            ("UInt64", values.UInt64),
            ("Float32", values.Float32),
            ("Float64", values.Float64),
            ("Binary 8", values.Binary8),
            ("UTF-8 Char", values.Utf8Char)
        ];

        for (int i = 0; i < fields.Length; i++)
        {
            int col = i % 4;
            int row = i / 4;

            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            cell.Children.Add(new TextBlock
            {
                Text = $"{fields[i].Label}:",
                FontSize = 11.5,
                Width = 68,
                Foreground = HexCompressionTheme.SecondaryText(this)
            });
            cell.Children.Add(new TextBlock
            {
                Text = fields[i].Value,
                FontFamily = HexCompressionTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = HexCompressionTheme.PrimaryText(this),
                IsTextSelectionEnabled = true
            });

            Grid.SetColumn(cell, col);
            Grid.SetRow(cell, row);
            _inspectorGrid.Children.Add(cell);
        }
    }

    // =========================================================================
    // MODE 2: COMPRESSION LAB
    // =========================================================================

    private Grid BuildCompressionLabPanel(
        out ComboBox inputTypeCombo,
        out ComboBox opCombo,
        out ComboBox algoCombo,
        out ComboBox levelCombo,
        out TextBox inputBox,
        out Border errorBanner,
        out TextBlock errorText,
        out StackPanel cardsPanel,
        out TextBox base64Box,
        out TextBox hexBox)
    {
        var panel = new Grid { Padding = new Thickness(12, 10, 12, 10), RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Controls
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split input / output

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        inputTypeCombo = new ComboBox { Width = 135 };
        inputTypeCombo.Items.Add(new ComboBoxItem { Content = "UTF-8 Text", Tag = "text" });
        inputTypeCombo.Items.Add(new ComboBoxItem { Content = "Base64 Bytes", Tag = "base64" });
        inputTypeCombo.SelectedIndex = 0;
        inputTypeCombo.SelectionChanged += (_, _) => RunCompressionLab();

        opCombo = new ComboBox { Width = 130 };
        opCombo.Items.Add(new ComboBoxItem { Content = "Compress", Tag = "compress" });
        opCombo.Items.Add(new ComboBoxItem { Content = "Decompress", Tag = "decompress" });
        opCombo.SelectedIndex = 0;
        opCombo.SelectionChanged += (_, _) => RunCompressionLab();

        algoCombo = new ComboBox { Width = 155 };
        algoCombo.Items.Add(new ComboBoxItem { Content = "Compare All 4", Tag = "all" });
        algoCombo.Items.Add(new ComboBoxItem { Content = "GZip", Tag = CompressionAlgorithm.GZip });
        algoCombo.Items.Add(new ComboBoxItem { Content = "Brotli", Tag = CompressionAlgorithm.Brotli });
        algoCombo.Items.Add(new ComboBoxItem { Content = "Deflate", Tag = CompressionAlgorithm.Deflate });
        algoCombo.Items.Add(new ComboBoxItem { Content = "ZLib", Tag = CompressionAlgorithm.ZLib });
        algoCombo.SelectedIndex = 0;
        algoCombo.SelectionChanged += (_, _) => RunCompressionLab();

        levelCombo = new ComboBox { Width = 135 };
        levelCombo.Items.Add(new ComboBoxItem { Content = "Optimal", Tag = CompressionLevel.Optimal });
        levelCombo.Items.Add(new ComboBoxItem { Content = "Fastest", Tag = CompressionLevel.Fastest });
        levelCombo.Items.Add(new ComboBoxItem { Content = "SmallestSize", Tag = CompressionLevel.SmallestSize });
        levelCombo.SelectedIndex = 0;
        levelCombo.SelectionChanged += (_, _) => RunCompressionLab();

        Button saveBtn = HexCompressionTheme.MakeIconTextButton("\uE74E", "Save Output…", tooltip: "Save compressed/decompressed bytes (.gz, .br, .txt)");
        saveBtn.Click += async (_, _) => await SaveCompressionOutputAsync();

        controls.Children.Add(inputTypeCombo);
        controls.Children.Add(opCombo);
        controls.Children.Add(algoCombo);
        controls.Children.Add(levelCombo);
        controls.Children.Add(saveBtn);
        Grid.SetRow(controls, 0);
        panel.Children.Add(controls);

        errorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = errorText
        };
        Grid.SetRow(errorBanner, 1);
        panel.Children.Add(errorBanner);

        var split = new Grid { ColumnSpacing = 12 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left: Input Editor (AcceptsReturn = true BEFORE .Text!)
        var leftStack = new Grid { RowSpacing = 6 };
        leftStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftStack.Children.Add(HexCompressionTheme.MakeSectionLabel("Input Payload", this));

        inputBox = HexCompressionTheme.MakeMonospaceEditor("Enter text, JSON, or Base64 payload…", acceptsReturn: true, isReadOnly: false, minHeight: 200);
        inputBox.Text = HexCompressionPresets.SampleCompressionJson;
        inputBox.TextChanged += (_, _) => RunCompressionLab();
        Grid.SetRow(inputBox, 1);
        leftStack.Children.Add(inputBox);
        Grid.SetColumn(leftStack, 0);
        split.Children.Add(leftStack);

        // Right: Benchmark Cards + Base64 / Hex Output
        var rightStack = new Grid { RowSpacing = 8 };
        rightStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Label
        rightStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Cards
        rightStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Base64
        rightStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.7, GridUnitType.Star) }); // Hex

        rightStack.Children.Add(HexCompressionTheme.MakeSectionLabel("Benchmark & Output", this));

        cardsPanel = new StackPanel { Spacing = 6 };
        Grid.SetRow(cardsPanel, 1);
        rightStack.Children.Add(cardsPanel);

        base64Box = HexCompressionTheme.MakeMonospaceEditor("Base64 / UTF-8 output…", acceptsReturn: true, isReadOnly: true, minHeight: 90);
        base64Box.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(base64Box, 2);
        rightStack.Children.Add(base64Box);

        hexBox = HexCompressionTheme.MakeMonospaceEditor("Hex byte preview…", acceptsReturn: true, isReadOnly: true, minHeight: 70);
        hexBox.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(hexBox, 3);
        rightStack.Children.Add(hexBox);

        Grid.SetColumn(rightStack, 1);
        split.Children.Add(rightStack);

        Grid.SetRow(split, 2);
        panel.Children.Add(split);

        return panel;
    }

    private void RunCompressionLab()
    {
        bool isBase64Input = (_compInputTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "base64";
        bool isDecompress = (_compOpCombo.SelectedItem as ComboBoxItem)?.Tag as string == "decompress";
        object? algoTag = (_compAlgoCombo.SelectedItem as ComboBoxItem)?.Tag;
        CompressionLevel level = (_compLevelCombo.SelectedItem as ComboBoxItem)?.Tag is CompressionLevel lvl
            ? lvl
            : CompressionLevel.Optimal;

        string rawInput = _compInputBox.Text ?? string.Empty;
        _compCardsPanel.Children.Clear();
        _compErrorBanner.Visibility = Visibility.Collapsed;

        byte[] inputBytes;
        if (isBase64Input || isDecompress)
        {
            if (isBase64Input || (isDecompress && algoTag is CompressionAlgorithm))
            {
                try
                {
                    inputBytes = string.IsNullOrWhiteSpace(rawInput) ? Array.Empty<byte>() : Convert.FromBase64String(rawInput.Trim());
                }
                catch (FormatException)
                {
                    _compErrorText.Text = "Input must be valid Base64 when Base64 input or Decompress mode is selected.";
                    _compErrorBanner.Visibility = Visibility.Visible;
                    _compBase64Box.Text = string.Empty;
                    _compHexBox.Text = string.Empty;
                    return;
                }
            }
            else
            {
                inputBytes = Encoding.UTF8.GetBytes(rawInput);
            }
        }
        else
        {
            inputBytes = Encoding.UTF8.GetBytes(rawInput);
        }

        if (isDecompress)
        {
            CompressionAlgorithm algo = algoTag is CompressionAlgorithm a ? a : CompressionAlgorithm.GZip;
            CompressionResult dec = CompressionLabService.DecompressBytes(inputBytes, algo);
            _lastSingleCompression = dec;
            if (!dec.Succeeded)
            {
                _compErrorText.Text = dec.ErrorMessage ?? "Decompression failed.";
                _compErrorBanner.Visibility = Visibility.Visible;
                _compBase64Box.Text = string.Empty;
                _compHexBox.Text = string.Empty;
                return;
            }

            AddComparisonCard(dec, isWinner: true);
            _compBase64Box.Text = dec.TextOutput;
            _compHexBox.Text = dec.HexPreview;
            return;
        }

        if (algoTag is CompressionAlgorithm singleAlgo)
        {
            CompressionResult res = CompressionLabService.CompressBytes(inputBytes, singleAlgo, level);
            _lastSingleCompression = res;
            AddComparisonCard(res, isWinner: true);
            _compBase64Box.Text = res.Base64Output;
            _compHexBox.Text = res.HexPreview;
        }
        else
        {
            IReadOnlyList<CompressionResult> bench = CompressionLabService.BenchmarkAll(inputBytes, level);
            CompressionResult? best = bench.Where(r => r.Succeeded).OrderBy(r => r.OutputBytes).FirstOrDefault();
            _lastSingleCompression = best;

            foreach (CompressionResult res in bench)
            {
                bool winner = best is not null && res.Algorithm == best.Algorithm && res.OutputBytes == best.OutputBytes;
                AddComparisonCard(res, winner);
            }

            if (best is not null)
            {
                _compBase64Box.Text = $"[{best.Algorithm} Best]\r\n{best.Base64Output}";
                _compHexBox.Text = best.HexPreview;
            }
        }
    }

    private void AddComparisonCard(CompressionResult res, bool isWinner)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var algoTb = new TextBlock
        {
            Text = res.Algorithm.ToString(),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            Foreground = isWinner ? HexCompressionTheme.SuccessForeground(this) : HexCompressionTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(algoTb, 0);
        row.Children.Add(algoTb);

        string metrics = res.IsDecompress
            ? $"{res.InputBytes:N0} B → {res.OutputBytes:N0} B · {res.ElapsedMs:F2} ms"
            : $"{res.InputBytes:N0} B → {res.OutputBytes:N0} B ({res.RatioPercent:F1}%) · {res.ElapsedMs:F2} ms";

        var metricsTb = new TextBlock
        {
            Text = metrics,
            FontFamily = HexCompressionTheme.MonospaceFont,
            FontSize = 11.5,
            Foreground = HexCompressionTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(metricsTb, 1);
        row.Children.Add(metricsTb);

        string pillText = res.IsDecompress ? "Decoded" : $"{(res.SavingsPercent >= 0 ? "-" : "+")}{Math.Abs(res.SavingsPercent):F1}%";
        Border pill = HexCompressionTheme.MakePillBadge(
            pillText,
            this,
            isWinner ? HexCompressionTheme.SuccessForeground(this) : HexCompressionTheme.InfoForeground(this),
            isWinner ? HexCompressionTheme.SuccessBackground(this) : HexCompressionTheme.InfoBackground(this));
        Grid.SetColumn(pill, 2);
        row.Children.Add(pill);

        var card = new Border
        {
            Background = HexCompressionTheme.CardBackground(this),
            BorderBrush = isWinner ? HexCompressionTheme.SuccessForeground(this) : HexCompressionTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Child = row
        };
        _compCardsPanel.Children.Add(card);
    }

    // =========================================================================
    // FILE EXPORT HELPERS (Single-dot extensions ONLY in FileSavePicker!)
    // =========================================================================

    private async Task ExportCurrentHexPageAsync()
    {
        if (_currentPage is null) return;

        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("Hex Dump", new List<string> { ".hex" });
        picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
        picker.SuggestedFileName = "hexdump";
        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;

        string formatted = HexInspectorService.FormatHexDumpText(_currentPage);
        await File.WriteAllTextAsync(file.Path, formatted);
        _context.Workbench.ShowNotification("Hex Exported", $"Saved page to '{Path.GetFileName(file.Path)}'.", NotificationLevel.Success);
    }

    private async Task SaveCompressionOutputAsync()
    {
        if (_lastSingleCompression is null || !_lastSingleCompression.Succeeded) return;

        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("GZip Archive", new List<string> { ".gz" });
        picker.FileTypeChoices.Add("Brotli Archive", new List<string> { ".br" });
        picker.FileTypeChoices.Add("Text File", new List<string> { ".txt" });
        picker.SuggestedFileName = _lastSingleCompression.IsDecompress ? "decompressed" : "compressed";
        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null) return;

        await File.WriteAllBytesAsync(file.Path, _lastSingleCompression.RawOutput);
        _context.Workbench.ShowNotification("Saved Output", $"Wrote {_lastSingleCompression.RawOutput.Length:N0} bytes to '{Path.GetFileName(file.Path)}'.", NotificationLevel.Success);
    }

    private void ApplyTheme()
    {
        _topBarBorder.BorderBrush = HexCompressionTheme.DividerBrush(this);
        _titleText.Foreground = HexCompressionTheme.PrimaryText(this);
        _fileStatsText.Foreground = HexCompressionTheme.SecondaryText(this);
        _pageLabel.Foreground = HexCompressionTheme.SecondaryText(this);
        _searchStatusText.Foreground = HexCompressionTheme.SecondaryText(this);

        _hexCard.Background = HexCompressionTheme.CodeSurface(this);
        _hexCard.BorderBrush = HexCompressionTheme.CardBorder(this);
        _hexHeaderBar.Background = HexCompressionTheme.CardBackground(this);
        _hexHeaderBar.BorderBrush = HexCompressionTheme.DividerBrush(this);

        _inspectorCard.Background = HexCompressionTheme.CardBackground(this);
        _inspectorCard.BorderBrush = HexCompressionTheme.CardBorder(this);
        _inspectorOffsetLabel.Foreground = HexCompressionTheme.AccentText(this);

        _compErrorBanner.Background = HexCompressionTheme.ErrorBackground(this);
        _compErrorText.Foreground = HexCompressionTheme.ErrorForeground(this);

        foreach (KeyValuePair<HexLabMode, (Button Button, Border Indicator, Grid Panel)> entry in _modeTabs)
        {
            entry.Value.Button.Foreground = entry.Key == _activeMode
                ? HexCompressionTheme.PrimaryText(this)
                : HexCompressionTheme.SecondaryText(this);
            entry.Value.Indicator.Background = HexCompressionTheme.AccentText(this);
        }
    }

    private void NotifyStatusBar()
    {
        if (_currentPage is null)
        {
            _onStatusChanged?.Invoke("Hex: Ready");
            return;
        }

        string sig = _currentSignature.IsKnown ? $" · {_currentSignature.FormatName}" : string.Empty;
        _onStatusChanged?.Invoke($"Hex: {_sourceDisplayName} ({HexInspectorService.FormatByteSize(_currentPage.TotalFileSize)}{sig})");
    }
}

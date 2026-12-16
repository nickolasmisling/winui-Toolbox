using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.PublishingStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.PublishingStudio.UI;

public sealed class TranscriptWorkspacePanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string, string> _sendSummaryToComposer;
    private readonly Action<string> _recordRecentTranscript;

    private TranscriptDocument _doc;
    private IReadOnlyList<TranscriptSearchMatch> _matches = Array.Empty<TranscriptSearchMatch>();
    private int _currentMatchIndex = -1;

    private readonly TextBox _pasteInputBox;
    private readonly TextBox _searchBox;
    private readonly CheckBox _regexCheck;
    private readonly TextBlock _searchCountText;
    private readonly StackPanel _segmentsPanel;
    private readonly StackPanel _statsPanel;
    private readonly StackPanel _keywordsPanel;
    private readonly ComboBox _renameFromCombo;
    private readonly TextBox _renameToBox;
    private Border? _segCard;
    private Border? _statsCard;
    private readonly List<TextBlock> _sectionHeaders = new();

    public TranscriptWorkspacePanel(
        IExtensionContext context,
        Action<string, string> sendSummaryToComposer,
        Action<string> recordRecentTranscript)
    {
        _context = context;
        _sendSummaryToComposer = sendSummaryToComposer;
        _recordRecentTranscript = recordRecentTranscript;

        _doc = TranscriptParser.Parse(
            "[00:00:05] Alice: Welcome to the architecture review for Publishing Studio.\n" +
            "[00:00:18] Bob: Let's verify SRT, WebVTT, and speaker analytics.\n" +
            "[00:00:32] Alice: Sounds great — we also need ReDoS-safe search and Meeting Summary export.",
            title: "Sample Architecture Review");

        _pasteInputBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Paste SRT, WebVTT, or 'Speaker: text' transcript here and click Parse...",
            Height = 76,
            FontFamily = PublishingStudioTheme.MonospaceFont,
            FontSize = 12
        };

        _searchBox = new TextBox { PlaceholderText = "Search transcript...", Width = 210 };
        _regexCheck = new CheckBox { Content = "Regex", VerticalAlignment = VerticalAlignment.Center };
        _searchCountText = new TextBlock
        {
            Text = "0 hits",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        _segmentsPanel = new StackPanel { Spacing = 6 };
        _statsPanel = new StackPanel { Spacing = 8 };
        _keywordsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _renameFromCombo = new ComboBox { PlaceholderText = "Speaker...", Width = 130 };
        _renameToBox = new TextBox { PlaceholderText = "New / merge name...", Width = 140 };

        WireEvents();
        BuildLayout();
        RenderAll();

        Loaded += (_, _) =>
        {
            ApplyTheme();
            RenderAll();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RenderAll();
        };
    }

    public void LoadFromFile(string filePath)
    {
        try
        {
            string raw = File.ReadAllText(filePath, Encoding.UTF8);
            _doc = TranscriptParser.Parse(raw, filePath: filePath);
            _recordRecentTranscript(filePath);
            _matches = Array.Empty<TranscriptSearchMatch>();
            _currentMatchIndex = -1;
            RenderAll();
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Open Transcript Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void WireEvents()
    {
        _searchBox.TextChanged += (_, _) => RunSearch();
        _regexCheck.Checked += (_, _) => RunSearch();
        _regexCheck.Unchecked += (_, _) => RunSearch();
    }

    private void BuildLayout()
    {
        var root = new Grid { RowSpacing = 8, Padding = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top action bar
        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button openBtn = PublishingStudioTheme.MakeIconTextButton("\uE8E5", "Open SRT / VTT / TXT");
        openBtn.Click += async (_, _) => await OpenFilePickerAsync();

        Button sendBtn = PublishingStudioTheme.MakeIconTextButton("\uE724", "Send to Report Composer", accent: true);
        sendBtn.Click += (_, _) =>
        {
            string md = TranscriptAnalytics.BuildMeetingSummaryMarkdown(_doc);
            _sendSummaryToComposer($"Meeting Summary: {_doc.Title}", md);
        };

        leftActions.Children.Add(openBtn);
        leftActions.Children.Add(_searchBox);
        leftActions.Children.Add(_regexCheck);
        leftActions.Children.Add(_searchCountText);

        Button prevBtn = PublishingStudioTheme.MakeIconButton("\uE74A", "Previous match");
        prevBtn.Click += (_, _) => StepMatch(-1);
        Button nextBtn = PublishingStudioTheme.MakeIconButton("\uE74B", "Next match");
        nextBtn.Click += (_, _) => StepMatch(1);
        leftActions.Children.Add(prevBtn);
        leftActions.Children.Add(nextBtn);

        var rightExports = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        rightExports.Children.Add(MakeExportButton("SRT", ".srt", () => TranscriptParser.ExportSrt(_doc)));
        rightExports.Children.Add(MakeExportButton("VTT", ".vtt", () => TranscriptParser.ExportVtt(_doc)));
        rightExports.Children.Add(MakeExportButton("MD", ".md", () => TranscriptParser.ExportMarkdown(_doc)));
        rightExports.Children.Add(MakeExportButton("TXT", ".txt", () => TranscriptParser.ExportPlainText(_doc)));
        rightExports.Children.Add(MakeExportButton("JSON", ".json", () => TranscriptParser.ExportJson(_doc)));
        rightExports.Children.Add(sendBtn);

        Grid.SetColumn(rightExports, 1);
        topBar.Children.Add(leftActions);
        topBar.Children.Add(rightExports);
        root.Children.Add(topBar);

        // Paste & Parse bar
        var pasteGrid = new Grid { ColumnSpacing = 8 };
        pasteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pasteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pasteGrid.Children.Add(_pasteInputBox);
        Button parseBtn = PublishingStudioTheme.MakeIconTextButton("\uE768", "Parse Pasted Text");
        parseBtn.VerticalAlignment = VerticalAlignment.Stretch;
        parseBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_pasteInputBox.Text)) return;
            _doc = TranscriptParser.Parse(_pasteInputBox.Text, title: "Pasted Transcript");
            _matches = Array.Empty<TranscriptSearchMatch>();
            _currentMatchIndex = -1;
            RenderAll();
        };
        Grid.SetColumn(parseBtn, 1);
        pasteGrid.Children.Add(parseBtn);
        Grid.SetRow(pasteGrid, 1);
        root.Children.Add(pasteGrid);

        // Main split: Segments (left) | Analytics & Speaker Tools (right)
        var splitGrid = new Grid { ColumnSpacing = 10 };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });

        var segCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8)
        };
        _segCard = segCard;
        segCard.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _segmentsPanel
        };
        splitGrid.Children.Add(segCard);

        var statsCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10)
        };
        _statsCard = statsCard;
        var rightStack = new StackPanel { Spacing = 10 };
        TextBlock h1 = PublishingStudioTheme.MakeSectionHeader(this, "SPEAKER ANALYTICS");
        _sectionHeaders.Add(h1);
        rightStack.Children.Add(h1);
        rightStack.Children.Add(_statsPanel);

        TextBlock h2 = PublishingStudioTheme.MakeSectionHeader(this, "RENAME / MERGE SPEAKER");
        _sectionHeaders.Add(h2);
        rightStack.Children.Add(h2);
        var renameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        renameRow.Children.Add(_renameFromCombo);
        renameRow.Children.Add(_renameToBox);
        Button renameBtn = PublishingStudioTheme.MakeIconTextButton("\uE8AC", "Apply");
        renameBtn.Click += (_, _) =>
        {
            if (_renameFromCombo.SelectedItem is string oldSp && !string.IsNullOrWhiteSpace(_renameToBox.Text))
            {
                int count = TranscriptAnalytics.RenameSpeaker(_doc, oldSp, _renameToBox.Text);
                _renameToBox.Text = string.Empty;
                RenderAll();
                _context.Workbench.ShowNotification("Speaker Updated", $"Updated {count} segments.", NotificationLevel.Info);
            }
        };
        rightStack.Children.Add(renameRow);
        rightStack.Children.Add(renameBtn);

        TextBlock h3 = PublishingStudioTheme.MakeSectionHeader(this, "TOP KEYWORDS");
        _sectionHeaders.Add(h3);
        rightStack.Children.Add(h3);
        rightStack.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _keywordsPanel
        });

        statsCard.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rightStack
        };
        Grid.SetColumn(statsCard, 1);
        splitGrid.Children.Add(statsCard);

        Grid.SetRow(splitGrid, 2);
        root.Children.Add(splitGrid);
        Content = root;
    }

    private void ApplyTheme()
    {
        var cardBg = PublishingStudioTheme.CardBackground(this);
        var cardBorder = PublishingStudioTheme.CardBorder(this);
        if (_segCard is not null)
        {
            _segCard.Background = cardBg;
            _segCard.BorderBrush = cardBorder;
        }
        if (_statsCard is not null)
        {
            _statsCard.Background = cardBg;
            _statsCard.BorderBrush = cardBorder;
        }
        var secText = PublishingStudioTheme.SecondaryText(this);
        foreach (TextBlock header in _sectionHeaders)
        {
            header.Foreground = secText;
        }
    }

    private Button MakeExportButton(string label, string ext, Func<string> generate)
    {
        var btn = new Button
        {
            Content = label,
            Padding = new Thickness(8, 4, 8, 4),
            FontSize = 11.5
        };
        btn.Click += async (_, _) => await ExportAsync(ext, generate());
        return btn;
    }

    private void RunSearch()
    {
        try
        {
            _matches = TranscriptAnalytics.Search(_doc, _searchBox.Text, _regexCheck.IsChecked == true);
            _currentMatchIndex = _matches.Count > 0 ? 0 : -1;
            _searchCountText.Text = _matches.Count == 1 ? "1 hit" : $"{_matches.Count} hits";
            _searchCountText.Foreground = PublishingStudioTheme.SecondaryText(this);
            RenderSegments();
        }
        catch (Exception ex)
        {
            _matches = Array.Empty<TranscriptSearchMatch>();
            _currentMatchIndex = -1;
            _searchCountText.Text = "Regex error";
            _searchCountText.Foreground = PublishingStudioTheme.ErrorForeground(this);
            ToolTipService.SetToolTip(_searchCountText, ex.Message);
        }
    }

    private void StepMatch(int delta)
    {
        if (_matches.Count == 0) return;
        _currentMatchIndex = (_currentMatchIndex + delta + _matches.Count) % _matches.Count;
        _searchCountText.Text = $"{_currentMatchIndex + 1}/{_matches.Count} hits";
        RenderSegments();
    }

    private void RenderAll()
    {
        RenderSegments();
        RenderAnalytics();
    }

    private void RenderSegments()
    {
        _segmentsPanel.Children.Clear();
        int? activeMatchSegment = _currentMatchIndex >= 0 && _currentMatchIndex < _matches.Count
            ? _matches[_currentMatchIndex].SegmentIndex
            : null;
        var matchedSegments = new HashSet<int>(_matches.Select(m => m.SegmentIndex));

        for (int i = 0; i < _doc.Segments.Count; i++)
        {
            TranscriptSegment seg = _doc.Segments[i];
            bool isCurrentHit = activeMatchSegment == i;
            bool isAnyHit = matchedSegments.Contains(i);

            var rowCard = new Border
            {
                Background = isCurrentHit
                    ? PublishingStudioTheme.SelectedRowBackground(this)
                    : (isAnyHit ? PublishingStudioTheme.WarningBackground(this) : PublishingStudioTheme.SubtleSurface(this)),
                BorderBrush = isCurrentHit ? PublishingStudioTheme.AccentBrush(this) : PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6)
            };

            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            grid.Children.Add(new TextBlock
            {
                Text = $"{seg.Start:hh\\:mm\\:ss}",
                FontFamily = PublishingStudioTheme.MonospaceFont,
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });

            var speakerBox = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(seg.Speaker) ? "Unattributed" : seg.Speaker,
                FontSize = 11.5,
                Padding = new Thickness(6, 3, 6, 3),
                VerticalAlignment = VerticalAlignment.Center
            };
            speakerBox.TextChanged += (_, _) =>
            {
                seg.Speaker = speakerBox.Text;
                RenderAnalytics();
            };
            Grid.SetColumn(speakerBox, 1);
            grid.Children.Add(speakerBox);

            var textBox = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Text = seg.Text,
                FontSize = 12.5,
                Padding = new Thickness(6, 3, 6, 3)
            };
            textBox.TextChanged += (_, _) =>
            {
                seg.Text = textBox.Text;
                RenderAnalytics();
            };
            Grid.SetColumn(textBox, 2);
            grid.Children.Add(textBox);

            rowCard.Child = grid;
            _segmentsPanel.Children.Add(rowCard);
        }
    }

    private void RenderAnalytics()
    {
        _statsPanel.Children.Clear();
        _keywordsPanel.Children.Clear();

        TranscriptAnalyticsResult result = TranscriptAnalytics.Analyze(_doc);

        _statsPanel.Children.Add(new TextBlock
        {
            Text = $"Duration: {result.TotalDuration:hh\\:mm\\:ss} · {result.TotalSegments} segments · {result.TotalWords} words · {result.OverallWordsPerMinute:F0} WPM",
            FontSize = 12,
            Foreground = PublishingStudioTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap
        });

        string? prevSelected = _renameFromCombo.SelectedItem as string;
        _renameFromCombo.Items.Clear();

        foreach (SpeakerStats sp in result.Speakers)
        {
            _renameFromCombo.Items.Add(sp.Speaker);

            var card = new Border
            {
                Background = PublishingStudioTheme.SubtleSurface(this),
                BorderBrush = PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6)
            };
            var stack = new StackPanel { Spacing = 4 };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock { Text = sp.Speaker, FontWeight = FontWeights.SemiBold, FontSize = 12.5 });
            var pctBlock = new TextBlock
            {
                Text = $"{sp.TalkTimePercent:F1}% ({sp.WordCount}w · {sp.WordsPerMinute:F0} WPM)",
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.SecondaryText(this)
            };
            Grid.SetColumn(pctBlock, 1);
            header.Children.Add(pctBlock);

            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Clamp(sp.TalkTimePercent, 0, 100),
                Height = 6
            };

            stack.Children.Add(header);
            stack.Children.Add(bar);
            card.Child = stack;
            _statsPanel.Children.Add(card);
        }

        if (prevSelected is not null && _renameFromCombo.Items.Contains(prevSelected))
        {
            _renameFromCombo.SelectedItem = prevSelected;
        }
        else if (_renameFromCombo.Items.Count > 0)
        {
            _renameFromCombo.SelectedIndex = 0;
        }

        foreach (KeywordCount kw in result.TopKeywords)
        {
            _keywordsPanel.Children.Add(PublishingStudioTheme.MakeBadge(this, $"{kw.Word} ({kw.Count})"));
        }
    }

    private async Task OpenFilePickerAsync()
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(".srt");
        picker.FileTypeFilter.Add(".vtt");
        picker.FileTypeFilter.Add(".txt");
        InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            LoadFromFile(file.Path);
        }
    }

    private async Task ExportAsync(string ext, string content)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = string.IsNullOrWhiteSpace(_doc.Title) ? "transcript" : _doc.Title
            };
            picker.FileTypeChoices.Add($"{ext.TrimStart('.').ToUpperInvariant()} File", new List<string> { ext });
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            File.WriteAllText(file.Path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _context.Workbench.ShowNotification("Transcript Exported", $"Exported to '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }
}

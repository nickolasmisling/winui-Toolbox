using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.Core;

namespace Toolbox.Extension.DevTools.UI;

/// <summary>
/// Pure-C# WinUI 3 Live Regex Lab with ReDoS timeout protection, recipe chips,
/// live highlighted match preview, capture groups breakdown, and replacement preview.
/// </summary>
internal sealed class RegexLabTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly Action<string>? _onActivated;

    private readonly TextBox _patternBox;
    private readonly TextBox _inputBox;
    private readonly TextBox _replacementBox;
    private readonly TextBox _replacedOutputBox;

    private readonly CheckBox _optIgnoreCase;
    private readonly CheckBox _optMultiline;
    private readonly CheckBox _optSingleline;
    private readonly CheckBox _optIgnoreWhitespace;
    private readonly CheckBox _optExplicitCapture;

    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBlock _recipeDescriptionText;
    private readonly Border _highlightCard;
    private readonly RichTextBlock _highlightedPreview;
    private readonly StackPanel _matchesPanel;
    private readonly StackPanel _groupsPanel;

    private RegexEvaluationResult? _lastResult;
    private bool _suppressEval;

    public RegexLabTabView(IExtensionContext context, Action<string>? onActivated = null)
    {
        _context = context;
        _onActivated = onActivated;

        var root = new Grid
        {
            Padding = new Thickness(14),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Recipes strip
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Pattern & flags
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status banner
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Main split

        // Row 0: Recipe chips
        var recipeOuter = new StackPanel { Spacing = 4 };
        var recipeHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        recipeHeader.Children.Add(DevToolsTheme.MakeSectionLabel("Recipes", this));
        _recipeDescriptionText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        recipeHeader.Children.Add(_recipeDescriptionText);
        recipeOuter.Children.Add(recipeHeader);

        var chipBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (RegexRecipe recipe in RegexLabService.Recipes)
        {
            var chip = DevToolsTheme.MakeChipButton(recipe.Name, recipe.Description);
            chip.Click += (_, _) => ApplyRecipe(recipe);
            chipBar.Children.Add(chip);
        }

        recipeOuter.Children.Add(new ScrollViewer
        {
            Content = chipBar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Grid.SetRow(recipeOuter, 0);
        root.Children.Add(recipeOuter);

        // Row 1: Pattern + Flags
        var patternCardStack = new StackPanel { Spacing = 8 };

        var patternRow = new Grid { ColumnSpacing = 8 };
        patternRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        patternRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        patternRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var slashLabel = new TextBlock
        {
            Text = "Pattern",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(slashLabel, 0);

        _patternBox = new TextBox
        {
            PlaceholderText = "Enter .NET regex pattern (2s ReDoS timeout active)…",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 13
        };
        _patternBox.TextChanged += (_, _) => TriggerEvaluate();
        Grid.SetColumn(_patternBox, 1);

        var copyPatternBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Pattern");
        copyPatternBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_patternBox.Text ?? string.Empty);
            _context.Workbench.ShowNotification("Pattern Copied", "Copied regex pattern to clipboard.", NotificationLevel.Success);
        };
        Grid.SetColumn(copyPatternBtn, 2);

        patternRow.Children.Add(slashLabel);
        patternRow.Children.Add(_patternBox);
        patternRow.Children.Add(copyPatternBtn);

        var flagsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        _optIgnoreCase = new CheckBox { Content = "IgnoreCase (i)", MinWidth = 0 };
        _optMultiline = new CheckBox { Content = "Multiline (m)", MinWidth = 0 };
        _optSingleline = new CheckBox { Content = "Singleline (s)", MinWidth = 0 };
        _optIgnoreWhitespace = new CheckBox { Content = "IgnoreWhitespace (x)", MinWidth = 0 };
        _optExplicitCapture = new CheckBox { Content = "ExplicitCapture (n)", MinWidth = 0 };

        foreach (CheckBox cb in new[] { _optIgnoreCase, _optMultiline, _optSingleline, _optIgnoreWhitespace, _optExplicitCapture })
        {
            cb.Checked += (_, _) => TriggerEvaluate();
            cb.Unchecked += (_, _) => TriggerEvaluate();
            flagsRow.Children.Add(cb);
        }

        var flagsScroll = new ScrollViewer
        {
            Content = flagsRow,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        patternCardStack.Children.Add(patternRow);
        patternCardStack.Children.Add(flagsScroll);

        var patternCard = DevToolsTheme.MakeCard(this, patternCardStack, new Thickness(10));
        Grid.SetRow(patternCard, 1);
        root.Children.Add(patternCard);

        // Row 2: Status Banner
        _statusText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _statusBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            Child = _statusText
        };
        Grid.SetRow(_statusBanner, 2);
        root.Children.Add(_statusBanner);

        // Row 3: Two-Column Workspace
        var splitGrid = new Grid { ColumnSpacing = 12 };
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });

        // Left column: Test Input + Highlighted Preview + Replace
        var leftGrid = new Grid { RowSpacing = 10 };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.85, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

        // Test Input
        var inputSection = new Grid { RowSpacing = 4 };
        inputSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inputSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inputSection.Children.Add(DevToolsTheme.MakeSectionLabel("Test Input", this));
        _inputBox = DevToolsTheme.MakeMonospaceEditor("Enter text to match against…", minHeight: 90);
        _inputBox.TextWrapping = TextWrapping.Wrap;
        _inputBox.TextChanged += (_, _) => TriggerEvaluate();
        Grid.SetRow(_inputBox, 1);
        inputSection.Children.Add(_inputBox);
        Grid.SetRow(inputSection, 0);
        leftGrid.Children.Add(inputSection);

        // Highlighted Matches Preview
        var hlSection = new Grid { RowSpacing = 4 };
        hlSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        hlSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        hlSection.Children.Add(DevToolsTheme.MakeSectionLabel("Match Highlight Preview", this));
        _highlightedPreview = new RichTextBlock
        {
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        _highlightCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                Content = _highlightedPreview,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };
        Grid.SetRow(_highlightCard, 1);
        hlSection.Children.Add(_highlightCard);
        Grid.SetRow(hlSection, 1);
        leftGrid.Children.Add(hlSection);

        // Replacement Section
        var replaceSection = new Grid { RowSpacing = 6 };
        replaceSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        replaceSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        replaceSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var replaceHeader = new Grid();
        replaceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        replaceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        replaceHeader.Children.Add(DevToolsTheme.MakeSectionLabel("Replacement Pattern & Live Output", this));

        var copyReplaceBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Output");
        copyReplaceBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_replacedOutputBox?.Text ?? string.Empty);
            _context.Workbench.ShowNotification("Replacement Copied", "Copied regex replacement output to clipboard.", NotificationLevel.Success);
        };
        Grid.SetColumn(copyReplaceBtn, 1);
        replaceHeader.Children.Add(copyReplaceBtn);
        Grid.SetRow(replaceHeader, 0);
        replaceSection.Children.Add(replaceHeader);

        _replacementBox = new TextBox
        {
            PlaceholderText = "Replacement template (e.g. $1, ${name}, $0)…",
            FontFamily = DevToolsTheme.MonospaceFont,
            FontSize = 12.5
        };
        _replacementBox.TextChanged += (_, _) => TriggerEvaluate();
        Grid.SetRow(_replacementBox, 1);
        replaceSection.Children.Add(_replacementBox);

        _replacedOutputBox = DevToolsTheme.MakeMonospaceEditor("Replacement output appears here…", isReadOnly: true, minHeight: 70);
        _replacedOutputBox.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_replacedOutputBox, 2);
        replaceSection.Children.Add(_replacedOutputBox);

        Grid.SetRow(replaceSection, 2);
        leftGrid.Children.Add(replaceSection);

        Grid.SetColumn(leftGrid, 0);
        splitGrid.Children.Add(leftGrid);

        // Right column: Matches List + Capture Groups Table
        var rightGrid = new Grid { RowSpacing = 10 };
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star) });

        // Matches card
        var matchesOuter = new Grid { RowSpacing = 4 };
        matchesOuter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        matchesOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var matchHeaderRow = new Grid();
        matchHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        matchHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        matchHeaderRow.Children.Add(DevToolsTheme.MakeSectionLabel("Matches & Line/Column Spans", this));

        var copyMatchesBtn = DevToolsTheme.MakeIconTextButton("\uE8C8", "Copy Matches");
        copyMatchesBtn.Click += (_, _) => CopyMatchesToClipboard();
        Grid.SetColumn(copyMatchesBtn, 1);
        matchHeaderRow.Children.Add(copyMatchesBtn);
        Grid.SetRow(matchHeaderRow, 0);
        matchesOuter.Children.Add(matchHeaderRow);

        _matchesPanel = new StackPanel { Spacing = 6 };
        var matchesCard = DevToolsTheme.MakeCard(this, new ScrollViewer
        {
            Content = _matchesPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, new Thickness(8));
        Grid.SetRow(matchesCard, 1);
        matchesOuter.Children.Add(matchesCard);
        Grid.SetRow(matchesOuter, 0);
        rightGrid.Children.Add(matchesOuter);

        // Capture Groups Table
        var groupsOuter = new Grid { RowSpacing = 4 };
        groupsOuter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        groupsOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        groupsOuter.Children.Add(DevToolsTheme.MakeSectionLabel("Capture Groups (Named & Numbered)", this));

        _groupsPanel = new StackPanel { Spacing = 4 };
        var groupsCard = DevToolsTheme.MakeCard(this, new ScrollViewer
        {
            Content = _groupsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, new Thickness(8));
        Grid.SetRow(groupsCard, 1);
        groupsOuter.Children.Add(groupsCard);
        Grid.SetRow(groupsOuter, 1);
        rightGrid.Children.Add(groupsOuter);

        Grid.SetColumn(rightGrid, 1);
        splitGrid.Children.Add(rightGrid);

        Grid.SetRow(splitGrid, 3);
        root.Children.Add(splitGrid);

        Content = root;
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RenderResults();
        };
        Loaded += (_, _) =>
        {
            _onActivated?.Invoke("Regex Lab");
            ApplyTheme();
            RenderResults();
        };

        ApplyRecipe(RegexLabService.Recipes[0]);
        ApplyTheme();
    }

    private void ApplyRecipe(RegexRecipe recipe)
    {
        _suppressEval = true;
        try
        {
            _patternBox.Text = recipe.Pattern;
            _inputBox.Text = recipe.SampleInput;
            _replacementBox.Text = recipe.SampleReplacement;
            _recipeDescriptionText.Text = recipe.Description;

            _optIgnoreCase.IsChecked = recipe.RecommendedOptions.HasFlag(RegexOptions.IgnoreCase);
            _optMultiline.IsChecked = recipe.RecommendedOptions.HasFlag(RegexOptions.Multiline);
            _optSingleline.IsChecked = recipe.RecommendedOptions.HasFlag(RegexOptions.Singleline);
            _optIgnoreWhitespace.IsChecked = recipe.RecommendedOptions.HasFlag(RegexOptions.IgnorePatternWhitespace);
            _optExplicitCapture.IsChecked = recipe.RecommendedOptions.HasFlag(RegexOptions.ExplicitCapture);
        }
        finally
        {
            _suppressEval = false;
        }

        TriggerEvaluate();
    }

    private RegexOptions CollectOptions()
    {
        RegexOptions opts = RegexOptions.None;
        if (_optIgnoreCase.IsChecked == true) opts |= RegexOptions.IgnoreCase;
        if (_optMultiline.IsChecked == true) opts |= RegexOptions.Multiline;
        if (_optSingleline.IsChecked == true) opts |= RegexOptions.Singleline;
        if (_optIgnoreWhitespace.IsChecked == true) opts |= RegexOptions.IgnorePatternWhitespace;
        if (_optExplicitCapture.IsChecked == true) opts |= RegexOptions.ExplicitCapture;
        return opts;
    }

    private void TriggerEvaluate()
    {
        if (_suppressEval)
        {
            return;
        }

        _lastResult = RegexLabService.Evaluate(
            _patternBox.Text,
            _inputBox.Text,
            CollectOptions(),
            replacement: _replacementBox.Text);

        RenderResults();
    }

    private void ApplyTheme()
    {
        _recipeDescriptionText.Foreground = DevToolsTheme.SecondaryText(this);
        _highlightCard.Background = DevToolsTheme.CodeSurface(this);
        _highlightCard.BorderBrush = DevToolsTheme.CardBorder(this);
    }

    private void RenderResults()
    {
        _matchesPanel.Children.Clear();
        _groupsPanel.Children.Clear();
        _highlightedPreview.Blocks.Clear();

        if (_lastResult is null)
        {
            return;
        }

        // Update status banner
        if (_lastResult.TimedOut)
        {
            _statusBanner.Background = DevToolsTheme.WarningBackground(this);
            _statusBanner.BorderBrush = DevToolsTheme.WarningForeground(this);
            _statusText.Foreground = DevToolsTheme.WarningForeground(this);
            _statusText.Text = $"⏱ {_lastResult.ErrorMessage}";
        }
        else if (!_lastResult.IsValid)
        {
            _statusBanner.Background = DevToolsTheme.ErrorBackground(this);
            _statusBanner.BorderBrush = DevToolsTheme.ErrorForeground(this);
            _statusText.Foreground = DevToolsTheme.ErrorForeground(this);
            _statusText.Text = $"Regex syntax error: {_lastResult.ErrorMessage}";
        }
        else
        {
            string truncNote = _lastResult.IsTruncated ? " (truncated at max cap)" : string.Empty;
            string groupSummary = _lastResult.GroupNames.Count > 0
                ? $" · Groups: {string.Join(", ", _lastResult.GroupNames)}"
                : string.Empty;
            _statusBanner.Background = _lastResult.Matches.Count > 0
                ? DevToolsTheme.SuccessBackground(this)
                : DevToolsTheme.SubtleSurface(this);
            _statusBanner.BorderBrush = _lastResult.Matches.Count > 0
                ? DevToolsTheme.SuccessForeground(this)
                : DevToolsTheme.CardBorder(this);
            _statusText.Foreground = _lastResult.Matches.Count > 0
                ? DevToolsTheme.SuccessForeground(this)
                : DevToolsTheme.SecondaryText(this);
            _statusText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"{_lastResult.Matches.Count} match{(_lastResult.Matches.Count == 1 ? "" : "es")}{truncNote} · {_lastResult.ElapsedMs:0.00} ms{groupSummary}");
        }

        _replacedOutputBox.Text = _lastResult.ReplacedOutput ?? string.Empty;

        // Render highlighted preview
        RenderHighlightedInput(_inputBox.Text ?? string.Empty, _lastResult);

        if (_lastResult.Matches.Count == 0)
        {
            _matchesPanel.Children.Add(new TextBlock
            {
                Text = _lastResult.IsValid ? "No matches found in input." : "Fix pattern error to evaluate matches.",
                FontSize = 12,
                Foreground = DevToolsTheme.SecondaryText(this),
                Margin = new Thickness(4, 6, 4, 6)
            });

            _groupsPanel.Children.Add(new TextBlock
            {
                Text = "Capture groups from matches will appear here.",
                FontSize = 12,
                Foreground = DevToolsTheme.SecondaryText(this),
                Margin = new Thickness(4, 6, 4, 6)
            });
            return;
        }

        // Render Matches list (cap UI cards to 200 to keep layout snappy)
        const int maxUiMatches = 200;
        int renderedMatches = 0;

        foreach (RegexMatchInfo match in _lastResult.Matches)
        {
            if (renderedMatches >= maxUiMatches)
            {
                _matchesPanel.Children.Add(new TextBlock
                {
                    Text = $"… and {_lastResult.Matches.Count - maxUiMatches} more matches.",
                    FontSize = 11.5,
                    Foreground = DevToolsTheme.SecondaryText(this),
                    Margin = new Thickness(4)
                });
                break;
            }
            renderedMatches++;

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var numBadge = DevToolsTheme.MakePillBadge(
                $"#{match.MatchNumber}",
                this,
                DevToolsTheme.InfoForeground(this),
                DevToolsTheme.InfoBackground(this));
            Grid.SetColumn(numBadge, 0);

            var valText = new TextBlock
            {
                Text = match.Value.Length == 0 ? "(empty match)" : match.Value,
                FontFamily = DevToolsTheme.MonospaceFont,
                FontSize = 12,
                Foreground = DevToolsTheme.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(valText, 1);

            var spanText = new TextBlock
            {
                Text = $"Ln {match.Line}, Col {match.Column} (len {match.Length})",
                FontSize = 11,
                Foreground = DevToolsTheme.SecondaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(spanText, 2);

            row.Children.Add(numBadge);
            row.Children.Add(valText);
            row.Children.Add(spanText);

            _matchesPanel.Children.Add(new Border
            {
                Background = DevToolsTheme.SubtleSurface(this),
                BorderBrush = DevToolsTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 8, 5),
                Child = row
            });
        }

        // Render Capture Groups table header
        _groupsPanel.Children.Add(BuildGroupRow("Match", "Group", "Span", "Value", isHeader: true));

        int groupRows = 0;
        const int maxGroupRows = 300;
        foreach (RegexMatchInfo match in _lastResult.Matches)
        {
            foreach (RegexGroupInfo g in match.Groups)
            {
                if (g.GroupNumber == 0 && match.Groups.Count > 1)
                {
                    continue; // Show capture groups > 0 when groups exist
                }

                if (groupRows >= maxGroupRows)
                {
                    break;
                }
                groupRows++;

                string groupLabel = string.Equals(g.Name, g.GroupNumber.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    ? $"${g.GroupNumber}"
                    : $"${g.GroupNumber} ({g.Name})";

                string span = g.Success ? $"{g.Index}..{g.Index + g.Length}" : "unmatched";
                string val = g.Success ? g.Value : "—";
                _groupsPanel.Children.Add(BuildGroupRow($"#{match.MatchNumber}", groupLabel, span, val, isHeader: false, matched: g.Success));
            }
        }
    }

    private Grid BuildGroupRow(string matchCol, string groupCol, string spanCol, string valueCol, bool isHeader, bool matched = true)
    {
        var g = new Grid
        {
            Padding = new Thickness(6, 4, 6, 4),
            Background = isHeader ? DevToolsTheme.SubtleSurface(this) : null,
            BorderBrush = DevToolsTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Brush fg = isHeader
            ? DevToolsTheme.SecondaryText(this)
            : matched
                ? DevToolsTheme.PrimaryText(this)
                : DevToolsTheme.SecondaryText(this);

        TextBlock MakeCell(string text, bool mono) => new()
        {
            Text = text,
            FontFamily = mono && !isHeader ? DevToolsTheme.MonospaceFont : FontFamily,
            FontSize = isHeader ? 11 : 12,
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = !isHeader
        };

        var c0 = MakeCell(matchCol, false);
        var c1 = MakeCell(groupCol, true);
        var c2 = MakeCell(spanCol, true);
        var c3 = MakeCell(valueCol, true);
        c3.TextWrapping = TextWrapping.Wrap;

        Grid.SetColumn(c0, 0);
        Grid.SetColumn(c1, 1);
        Grid.SetColumn(c2, 2);
        Grid.SetColumn(c3, 3);

        g.Children.Add(c0);
        g.Children.Add(c1);
        g.Children.Add(c2);
        g.Children.Add(c3);
        return g;
    }

    private void RenderHighlightedInput(string text, RegexEvaluationResult result)
    {
        var para = new Paragraph();
        Brush normalFg = DevToolsTheme.PrimaryText(this);
        Brush matchFg = DevToolsTheme.AccentText(this);

        if (!result.IsValid || result.Matches.Count == 0 || text.Length == 0)
        {
            para.Inlines.Add(new Run { Text = text, Foreground = normalFg });
            _highlightedPreview.Blocks.Add(para);
            return;
        }

        int cursor = 0;
        foreach (RegexMatchInfo m in result.Matches.OrderBy(x => x.Index))
        {
            if (m.Index < cursor || m.Index > text.Length)
            {
                continue;
            }

            if (m.Index > cursor)
            {
                para.Inlines.Add(new Run
                {
                    Text = text.Substring(cursor, m.Index - cursor),
                    Foreground = normalFg
                });
            }

            int len = Math.Min(m.Length, text.Length - m.Index);
            string segment = len > 0 ? text.Substring(m.Index, len) : "‖";
            para.Inlines.Add(new Run
            {
                Text = $"[{segment}]",
                Foreground = matchFg,
                FontWeight = FontWeights.Bold
            });

            cursor = m.Index + len;
        }

        if (cursor < text.Length)
        {
            para.Inlines.Add(new Run
            {
                Text = text.Substring(cursor),
                Foreground = normalFg
            });
        }

        _highlightedPreview.Blocks.Add(para);
    }

    private void CopyMatchesToClipboard()
    {
        if (_lastResult is null || _lastResult.Matches.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        foreach (RegexMatchInfo m in _lastResult.Matches)
        {
            sb.AppendLine(m.Value);
        }

        _context.Workbench.CopyToClipboard(sb.ToString());
        _context.Workbench.ShowNotification("Matches Copied", $"Copied {_lastResult.Matches.Count} matches to clipboard.", NotificationLevel.Success);
    }
}

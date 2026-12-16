using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.GitWorkbench.Core;

namespace Toolbox.Extension.GitWorkbench.UI;

/// <summary>
/// Pure-C# WinUI 3 color-coded unified diff viewer (zero XAML/XBF).
/// Renders line numbers, prefix signs, and syntax-tinted added/removed/hunk/header rows
/// that dynamically adapt to Light and Dark Fluent themes.
/// </summary>
internal sealed class GitDiffViewerControl : UserControl
{
    private const int UiRenderLineCap = 1200;

    private readonly Border _surfaceBorder;
    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _rowsPanel;
    private readonly StackPanel _emptyPanel;
    private readonly FontIcon _emptyIcon;
    private readonly TextBlock _emptyTitleText;
    private readonly TextBlock _emptySubtitleText;

    private IReadOnlyList<GitDiffLine> _lines = Array.Empty<GitDiffLine>();
    private bool _isTruncated;
    private bool _isBinary;
    private string _emptyTitle = "Select a file to inspect its diff";
    private string _emptySubtitle = "Click any staged or working tree file to view color-coded line additions and deletions.";

    public GitDiffViewerControl()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        _rowsPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 4, 0, 8)
        };

        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            Content = _rowsPanel,
            Visibility = Visibility.Collapsed
        };

        _emptyIcon = GitThemeHelper.MakeIcon("\uE8AB", 28);
        _emptyIcon.HorizontalAlignment = HorizontalAlignment.Center;

        _emptyTitleText = new TextBlock
        {
            Text = _emptyTitle,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };

        _emptySubtitleText = new TextBlock
        {
            Text = _emptySubtitle,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420
        };

        _emptyPanel = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24)
        };
        _emptyPanel.Children.Add(_emptyIcon);
        _emptyPanel.Children.Add(_emptyTitleText);
        _emptyPanel.Children.Add(_emptySubtitleText);

        var rootGrid = new Grid();
        rootGrid.Children.Add(_scrollViewer);
        rootGrid.Children.Add(_emptyPanel);

        _surfaceBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = rootGrid
        };

        Content = _surfaceBorder;

        Loaded += (_, _) => ApplyThemeAndRender();
        ActualThemeChanged += (_, _) => ApplyThemeAndRender();
    }

    public void ShowEmpty(string title, string subtitle)
    {
        _lines = Array.Empty<GitDiffLine>();
        _isTruncated = false;
        _isBinary = false;
        _emptyTitle = title;
        _emptySubtitle = subtitle;
        ApplyThemeAndRender();
    }

    public void SetDiffLines(IReadOnlyList<GitDiffLine> lines, bool isTruncated = false, bool isBinary = false, string? emptyMessage = null)
    {
        _lines = lines ?? Array.Empty<GitDiffLine>();
        _isTruncated = isTruncated;
        _isBinary = isBinary;
        if (!string.IsNullOrWhiteSpace(emptyMessage))
        {
            _emptyTitle = emptyMessage;
            _emptySubtitle = "No textual line changes were reported by git diff for this selection.";
        }

        ApplyThemeAndRender();
        _scrollViewer.ChangeView(0, 0, null, disableAnimation: true);
    }

    public void RefreshTheme()
    {
        ApplyThemeAndRender();
    }

    private void ApplyThemeAndRender()
    {
        _surfaceBorder.Background = GitThemeHelper.DiffSurfaceBackground(this);
        _surfaceBorder.BorderBrush = GitThemeHelper.CardBorder(this);
        _emptyIcon.Foreground = GitThemeHelper.SecondaryText(this);
        _emptyTitleText.Text = _emptyTitle;
        _emptyTitleText.Foreground = GitThemeHelper.PrimaryText(this);
        _emptySubtitleText.Text = _emptySubtitle;
        _emptySubtitleText.Foreground = GitThemeHelper.SecondaryText(this);

        _rowsPanel.Children.Clear();

        if (_lines.Count == 0)
        {
            _scrollViewer.Visibility = Visibility.Collapsed;
            _emptyPanel.Visibility = Visibility.Visible;
            return;
        }

        _emptyPanel.Visibility = Visibility.Collapsed;
        _scrollViewer.Visibility = Visibility.Visible;

        Brush addedBg = GitThemeHelper.DiffAddedBackground(this);
        Brush addedFg = GitThemeHelper.DiffAddedForeground(this);
        Brush removedBg = GitThemeHelper.DiffRemovedBackground(this);
        Brush removedFg = GitThemeHelper.DiffRemovedForeground(this);
        Brush hunkBg = GitThemeHelper.DiffHunkBackground(this);
        Brush hunkFg = GitThemeHelper.DiffHunkForeground(this);
        Brush headerBg = GitThemeHelper.DiffHeaderBackground(this);
        Brush headerFg = GitThemeHelper.DiffHeaderForeground(this);
        Brush contextFg = GitThemeHelper.PrimaryText(this);
        Brush gutterFg = GitThemeHelper.DiffGutterForeground(this);
        Brush transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        int renderCount = Math.Min(_lines.Count, UiRenderLineCap);

        for (int i = 0; i < renderCount; i++)
        {
            GitDiffLine line = _lines[i];
            if (line.Kind == GitDiffLineKind.Hunk || line.Kind == GitDiffLineKind.Header)
            {
                var banner = new Border
                {
                    Background = line.Kind == GitDiffLineKind.Hunk ? hunkBg : headerBg,
                    Padding = new Thickness(10, 3, 12, 3),
                    Child = new TextBlock
                    {
                        Text = line.Text,
                        FontFamily = GitThemeHelper.MonospaceFont,
                        FontSize = 12,
                        FontWeight = line.Kind == GitDiffLineKind.Hunk ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = line.Kind == GitDiffLineKind.Hunk ? hunkFg : headerFg,
                        IsTextSelectionEnabled = true
                    }
                };
                _rowsPanel.Children.Add(banner);
                continue;
            }

            Brush rowBg;
            Brush codeFg;
            string sign;
            switch (line.Kind)
            {
                case GitDiffLineKind.Added:
                    rowBg = addedBg;
                    codeFg = addedFg;
                    sign = "+";
                    break;
                case GitDiffLineKind.Removed:
                    rowBg = removedBg;
                    codeFg = removedFg;
                    sign = "-";
                    break;
                default:
                    rowBg = transparent;
                    codeFg = contextFg;
                    sign = " ";
                    break;
            }

            var rowGrid = new Grid
            {
                Background = rowBg,
                Padding = new Thickness(6, 1, 12, 1),
                ColumnSpacing = 6
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var oldNo = new TextBlock
            {
                Text = line.OldLineNo.HasValue ? line.OldLineNo.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = gutterFg,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(oldNo, 0);
            rowGrid.Children.Add(oldNo);

            var newNo = new TextBlock
            {
                Text = line.NewLineNo.HasValue ? line.NewLineNo.Value.ToString(CultureInfo.InvariantCulture) : string.Empty,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = gutterFg,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(newNo, 1);
            rowGrid.Children.Add(newNo);

            var signText = new TextBlock
            {
                Text = sign,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = codeFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(signText, 2);
            rowGrid.Children.Add(signText);

            var codeText = new TextBlock
            {
                Text = line.Text,
                FontFamily = GitThemeHelper.MonospaceFont,
                FontSize = 12,
                Foreground = codeFg,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true
            };
            Grid.SetColumn(codeText, 3);
            rowGrid.Children.Add(codeText);

            _rowsPanel.Children.Add(rowGrid);
        }

        if (_isTruncated || _lines.Count > renderCount)
        {
            var note = new Border
            {
                Background = headerBg,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = $"Diff preview truncated to {renderCount:N0} lines for responsive rendering.",
                    FontSize = 11.5,
                    Foreground = GitThemeHelper.SecondaryText(this),
                    FontStyle = Windows.UI.Text.FontStyle.Italic
                }
            };
            _rowsPanel.Children.Add(note);
        }
        else if (_isBinary)
        {
            var note = new Border
            {
                Background = headerBg,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = "Binary file detected — line-by-line text diff is unavailable.",
                    FontSize = 11.5,
                    Foreground = GitThemeHelper.SecondaryText(this)
                }
            };
            _rowsPanel.Children.Add(note);
        }
    }
}

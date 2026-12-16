using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.LogInspector.Core;

namespace Toolbox.Extension.LogInspector.UI;

/// <summary>
/// Pure-C# WinUI 3 stacked vertical bar chart displaying time-series log distribution
/// (Error/Fatal in red, Warn in amber, Info/Debug/Trace in blue). Clicking any bar
/// filters the log view to that time slice; clicking the active bar clears the slice.
/// </summary>
internal sealed class LogHistogramControl : UserControl
{
    private const double MaxBarHeight = 52.0;

    private readonly Border _cardBorder;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _rangeHint;
    private readonly TextBlock _scaleText;
    private readonly Grid _barsGrid;
    private readonly TextBlock _axisStartText;
    private readonly TextBlock _axisMidText;
    private readonly TextBlock _axisEndText;
    private readonly Border _baselineBorder;
    private readonly StackPanel _legendPanel;

    private IReadOnlyList<LogHistogramBucket> _buckets = Array.Empty<LogHistogramBucket>();
    private DateTimeOffset? _selectedStartUtc;
    private DateTimeOffset? _selectedEndUtc;
    private int? _selectedRowBucket;

    public event Action<LogHistogramBucket?>? BucketClicked;

    public LogHistogramControl()
    {
        var layout = new Grid { RowSpacing = 4 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MaxBarHeight + 8) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: Header + legend + scale
        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = "EVENT TIMELINE & ERROR SPIKES",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_headerTitle, 0);
        headerGrid.Children.Add(_headerTitle);

        _rangeHint = new TextBlock
        {
            Text = "Click any bar to isolate a time slice",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_rangeHint, 1);
        headerGrid.Children.Add(_rangeHint);

        _legendPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_legendPanel, 2);
        headerGrid.Children.Add(_legendPanel);

        _scaleText = new TextBlock
        {
            Text = "",
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_scaleText, 3);
        headerGrid.Children.Add(_scaleText);

        Grid.SetRow(headerGrid, 0);
        layout.Children.Add(headerGrid);

        // Row 1: Stacked bars container + baseline
        var chartHost = new Grid();
        _baselineBorder = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        chartHost.Children.Add(_baselineBorder);

        _barsGrid = new Grid
        {
            ColumnSpacing = 3,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0, 2, 0, 1)
        };
        chartHost.Children.Add(_barsGrid);

        Grid.SetRow(chartHost, 1);
        layout.Children.Add(chartHost);

        // Row 2: Axis timestamps (start / mid / end)
        var axisGrid = new Grid();
        axisGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        axisGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        axisGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _axisStartText = new TextBlock
        {
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        _axisMidText = new TextBlock
        {
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _axisEndText = new TextBlock
        {
            FontFamily = LogInspectorTheme.MonospaceFont,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        Grid.SetColumn(_axisStartText, 0);
        Grid.SetColumn(_axisMidText, 1);
        Grid.SetColumn(_axisEndText, 2);
        axisGrid.Children.Add(_axisStartText);
        axisGrid.Children.Add(_axisMidText);
        axisGrid.Children.Add(_axisEndText);

        Grid.SetRow(axisGrid, 2);
        layout.Children.Add(axisGrid);

        _cardBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Child = layout
        };

        Content = _cardBorder;
        ActualThemeChanged += (_, _) => Render();
        Loaded += (_, _) => Render();
        Render();
    }

    public void UpdateData(
        IReadOnlyList<LogHistogramBucket> buckets,
        LogFilterOptions filter)
    {
        _buckets = buckets ?? Array.Empty<LogHistogramBucket>();
        _selectedStartUtc = filter.BucketStartUtc;
        _selectedEndUtc = filter.BucketEndUtc;
        _selectedRowBucket = filter.RowBucketIndex;
        Render();
    }

    private void Render()
    {
        _cardBorder.Background = LogInspectorTheme.CardBackground(this);
        _cardBorder.BorderBrush = LogInspectorTheme.CardBorder(this);
        _headerTitle.Foreground = LogInspectorTheme.SecondaryText(this);
        _scaleText.Foreground = LogInspectorTheme.SecondaryText(this);
        _baselineBorder.Background = LogInspectorTheme.DividerBrush(this);
        _axisStartText.Foreground = LogInspectorTheme.SecondaryText(this);
        _axisMidText.Foreground = LogInspectorTheme.SecondaryText(this);
        _axisEndText.Foreground = LogInspectorTheme.SecondaryText(this);

        RebuildLegend();

        _barsGrid.Children.Clear();
        _barsGrid.ColumnDefinitions.Clear();

        if (_buckets.Count == 0)
        {
            _scaleText.Text = "max 0";
            _axisStartText.Text = "";
            _axisMidText.Text = "No timeline data";
            _axisEndText.Text = "";
            _rangeHint.Text = "Load a log stream to view time-series spikes";
            _rangeHint.Foreground = LogInspectorTheme.SecondaryText(this);
            return;
        }

        int maxTotal = Math.Max(1, _buckets.Max(b => b.TotalCount));
        _scaleText.Text = $"peak {maxTotal}/bin";

        _axisStartText.Text = _buckets[0].Label;
        _axisMidText.Text = _buckets[_buckets.Count / 2].Label;
        var last = _buckets[^1];
        _axisEndText.Text = last.StartIndex is int first
            ? $"Row {first + last.TotalCount}"
            : last.EndUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        if (_selectedRowBucket is int index && index < _buckets.Count)
        {
            _rangeHint.Text = $"{_buckets[index].RangeLabel} (click bar again to clear)";
            _rangeHint.Foreground = LogInspectorTheme.AccentText(this);
        }
        else if (_selectedStartUtc.HasValue && _selectedEndUtc.HasValue)
        {
            string s = _selectedStartUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string e = _selectedEndUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _rangeHint.Text = $"Slice active: {s} – {e} (click bar again to clear)";
            _rangeHint.Foreground = LogInspectorTheme.AccentText(this);
        }
        else
        {
            _rangeHint.Text = last.StartIndex.HasValue
                ? "Click a bar to filter by row range"
                : "Click any bar to filter by time window";
            _rangeHint.Foreground = LogInspectorTheme.SecondaryText(this);
        }

        Brush errFill = LogInspectorTheme.HistogramErrorFill(this);
        Brush warnFill = LogInspectorTheme.HistogramWarnFill(this);
        Brush infoFill = LogInspectorTheme.HistogramInfoFill(this);
        Brush selectedBg = LogInspectorTheme.HistogramSelectedBackground(this);
        Brush hoverBg = LogInspectorTheme.HistogramHoverBackground(this);
        Brush selectedOutline = LogInspectorTheme.HistogramSelectedOutline(this);
        Brush transparent = new SolidColorBrush(Colors.Transparent);

        for (int i = 0; i < _buckets.Count; i++)
        {
            _barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            LogHistogramBucket bucket = _buckets[i];

            bool isSelected = bucket.StartIndex.HasValue
                ? bucket.Index == _selectedRowBucket
                : bucket.StartUtc == _selectedStartUtc && bucket.EndUtc == _selectedEndUtc;

            double totalRatio = bucket.TotalCount / (double)maxTotal;
            double totalHeight = bucket.TotalCount == 0 ? 0 : Math.Max(4.0, totalRatio * MaxBarHeight);

            double errH = bucket.TotalCount > 0 ? totalHeight * (bucket.ErrorCount / (double)bucket.TotalCount) : 0;
            double warnH = bucket.TotalCount > 0 ? totalHeight * (bucket.WarnCount / (double)bucket.TotalCount) : 0;
            double infoH = bucket.TotalCount > 0 ? Math.Max(0, totalHeight - errH - warnH) : 0;

            if (bucket.ErrorCount > 0 && errH < 3.0) errH = 3.0;
            if (bucket.WarnCount > 0 && warnH < 2.5) warnH = 2.5;
            if (bucket.InfoCount > 0 && infoH < 2.0) infoH = 2.0;

            // Clamp combined stack to MaxBarHeight
            double sumH = errH + warnH + infoH;
            if (sumH > MaxBarHeight)
            {
                double scale = MaxBarHeight / sumH;
                errH *= scale;
                warnH *= scale;
                infoH *= scale;
            }

            // StackPanel top-to-bottom: Info (blue) -> Warn (amber) -> Error/Fatal (red at bottom for instant spike visibility)
            var barStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Spacing = 0.5
            };

            if (infoH > 0)
            {
                barStack.Children.Add(new Border
                {
                    Height = infoH,
                    Background = infoFill,
                    CornerRadius = new CornerRadius(2, 2, 0, 0)
                });
            }

            if (warnH > 0)
            {
                barStack.Children.Add(new Border
                {
                    Height = warnH,
                    Background = warnFill,
                    CornerRadius = infoH <= 0 ? new CornerRadius(2, 2, 0, 0) : new CornerRadius(0)
                });
            }

            if (errH > 0)
            {
                barStack.Children.Add(new Border
                {
                    Height = errH,
                    Background = errFill,
                    CornerRadius = (infoH <= 0 && warnH <= 0) ? new CornerRadius(2, 2, 0, 0) : new CornerRadius(0)
                });
            }

            if (bucket.TotalCount == 0)
            {
                barStack.Children.Add(new Border
                {
                    Height = 2,
                    Background = LogInspectorTheme.DividerBrush(this),
                    Opacity = 0.45
                });
            }

            var cell = new Border
            {
                Background = isSelected ? selectedBg : transparent,
                BorderBrush = isSelected ? selectedOutline : transparent,
                BorderThickness = new Thickness(isSelected ? 1 : 0),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(1, 2, 1, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
                Child = barStack
            };

            string tip = $"{bucket.RangeLabel}\nTotal: {bucket.TotalCount}  |  Errors: {bucket.ErrorCount}  |  Warns: {bucket.WarnCount}  |  Info/Other: {bucket.InfoCount}\n" +
                         (isSelected ? "Click to clear this filter" : "Click to filter to this range");
            ToolTipService.SetToolTip(cell, tip);

            LogHistogramBucket captured = bucket;
            bool capturedSelected = isSelected;
            cell.PointerEntered += (_, _) =>
            {
                if (!capturedSelected)
                {
                    cell.Background = hoverBg;
                }
            };
            cell.PointerExited += (_, _) =>
            {
                cell.Background = capturedSelected ? selectedBg : transparent;
            };
            cell.Tapped += (_, _) =>
            {
                BucketClicked?.Invoke(capturedSelected ? null : captured);
            };

            Grid.SetColumn(cell, i);
            _barsGrid.Children.Add(cell);
        }
    }

    private void RebuildLegend()
    {
        _legendPanel.Children.Clear();
        _legendPanel.Children.Add(MakeLegendDot("Error", LogInspectorTheme.HistogramErrorFill(this)));
        _legendPanel.Children.Add(MakeLegendDot("Warn", LogInspectorTheme.HistogramWarnFill(this)));
        _legendPanel.Children.Add(MakeLegendDot("Info", LogInspectorTheme.HistogramInfoFill(this)));
    }

    private StackPanel MakeLegendDot(string label, Brush fill)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        sp.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(2),
            Background = fill,
            VerticalAlignment = VerticalAlignment.Center
        });
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            Foreground = LogInspectorTheme.SecondaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });
        return sp;
    }
}

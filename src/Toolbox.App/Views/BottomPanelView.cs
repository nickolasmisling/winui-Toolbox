using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.App.Services;
using Toolbox.Contracts;
using Windows.ApplicationModel.DataTransfer;

namespace Toolbox.App.Views;

internal sealed class BottomPanelView : Grid
{
    private readonly ExtensionLogger _logger;
    private readonly NotificationHistoryService _notifications;
    private readonly Func<FluentPalette> _getPalette;
    private readonly Action _onCloseRequested;

    private readonly Border _headerBorder;
    private readonly Button _outputTabBtn;
    private readonly Button _notificationsTabBtn;
    private readonly TextBlock _notificationsTabLabel;
    private readonly StackPanel _outputToolbar;
    private readonly StackPanel _notificationsToolbar;
    private readonly ComboBox _levelFilter;
    private readonly TextBox _textFilterBox;

    private readonly ScrollViewer _outputScroll;
    private readonly StackPanel _entriesPanel;
    private readonly ScrollViewer _notificationsScroll;
    private readonly StackPanel _notificationsPanel;

    private LogLevel? _activeLevelFilter;
    private int _activeTabIndex; // 0 = Output, 1 = Activity & Notifications
    private int _fontSize = 12;

    public BottomPanelView(
        ExtensionLogger logger,
        NotificationHistoryService notifications,
        Func<FluentPalette> getPalette,
        Action onCloseRequested)
    {
        _logger = logger;
        _notifications = notifications;
        _getPalette = getPalette;
        _onCloseRequested = onCloseRequested;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header toolbar
        var headerGrid = new Grid
        {
            Padding = new Thickness(10, 4, 8, 4),
            ColumnSpacing = 8
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left: Panel Tabs (Output | Activity & Notifications)
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        _outputTabBtn = new Button
        {
            Content = new TextBlock { Text = "OUTPUT", FontSize = 11.5, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4)
        };
        _outputTabBtn.Click += (_, _) => SwitchTab(0);
        tabRow.Children.Add(_outputTabBtn);

        _notificationsTabLabel = new TextBlock
        {
            Text = "ACTIVITY & NOTIFICATIONS",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        _notificationsTabBtn = new Button
        {
            Content = _notificationsTabLabel,
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4)
        };
        _notificationsTabBtn.Click += (_, _) => SwitchTab(1);
        tabRow.Children.Add(_notificationsTabBtn);

        Grid.SetColumn(tabRow, 0);
        headerGrid.Children.Add(tabRow);

        // Right toolbars (context-specific + Close)
        var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        _outputToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _textFilterBox = new TextBox
        {
            PlaceholderText = "Filter output...",
            Width = 170,
            FontSize = 11.5
        };
        _textFilterBox.TextChanged += (_, _) => RebuildOutputEntries();
        _outputToolbar.Children.Add(_textFilterBox);

        _levelFilter = new ComboBox
        {
            MinWidth = 104,
            FontSize = 11.5,
            SelectedIndex = 0
        };
        _levelFilter.Items.Add("All Levels");
        _levelFilter.Items.Add("Info");
        _levelFilter.Items.Add("Warnings");
        _levelFilter.Items.Add("Errors");
        _levelFilter.SelectionChanged += (_, _) =>
        {
            _activeLevelFilter = _levelFilter.SelectedIndex switch
            {
                1 => LogLevel.Info,
                2 => LogLevel.Warning,
                3 => LogLevel.Error,
                _ => null
            };
            RebuildOutputEntries();
        };
        _outputToolbar.Children.Add(_levelFilter);

        var copyBtn = CreateIconButton("\uE8C8", "Copy filtered output");
        copyBtn.Click += (_, _) => CopyLogs();
        _outputToolbar.Children.Add(copyBtn);

        var clearOutputBtn = CreateIconButton("\uE74D", "Clear output log");
        clearOutputBtn.Click += (_, _) => ClearOutput();
        _outputToolbar.Children.Add(clearOutputBtn);
        rightStack.Children.Add(_outputToolbar);

        _notificationsToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var clearNotifBtn = CreateIconButton("\uE74D", "Clear notification history");
        clearNotifBtn.Click += (_, _) => _notifications.Clear();
        _notificationsToolbar.Children.Add(clearNotifBtn);
        rightStack.Children.Add(_notificationsToolbar);

        var closeBtn = CreateIconButton("\uE711", "Close panel (Ctrl+J)");
        closeBtn.Click += (_, _) => _onCloseRequested();
        rightStack.Children.Add(closeBtn);

        Grid.SetColumn(rightStack, 2);
        headerGrid.Children.Add(rightStack);

        _headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        Grid.SetRow(_headerBorder, 0);
        Children.Add(_headerBorder);

        // Output body
        _entriesPanel = new StackPanel { Spacing = 2, Padding = new Thickness(12, 8, 12, 12) };
        _outputScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _entriesPanel
        };
        Grid.SetRow(_outputScroll, 1);
        Children.Add(_outputScroll);

        // Activity & Notifications body
        _notificationsPanel = new StackPanel { Spacing = 6, Padding = new Thickness(12, 8, 12, 12) };
        _notificationsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _notificationsPanel,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_notificationsScroll, 1);
        Children.Add(_notificationsScroll);

        ActualThemeChanged += (_, _) => RefreshTheme();
        Loaded += (_, _) => RefreshTheme();
    }

    public void SetFontSize(int size)
    {
        _fontSize = Math.Clamp(size, 10, 20);
        RebuildOutputEntries();
    }

    public void RefreshTheme()
    {
        ApplyTabHeaderStyles();
        RebuildOutputEntries();
        RebuildNotificationEntries();
    }

    public void SwitchTab(int index)
    {
        _activeTabIndex = index == 1 ? 1 : 0;
        _outputScroll.Visibility = _activeTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        _outputToolbar.Visibility = _activeTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        _notificationsScroll.Visibility = _activeTabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        _notificationsToolbar.Visibility = _activeTabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabHeaderStyles();
    }

    public void AppendLogEntry(LogEntry entry)
    {
        if (!MatchesOutputFilter(entry))
        {
            return;
        }

        var palette = _getPalette();
        _entriesPanel.Children.Add(CreateLogBlock(entry, palette));
        _outputScroll.UpdateLayout();
        _outputScroll.ChangeView(null, _outputScroll.ScrollableHeight, null, disableAnimation: true);
    }

    public void AppendNotification(NotificationRecord record)
    {
        UpdateNotificationsTabLabel();
        RebuildNotificationEntries();
    }

    public void ClearOutput()
    {
        _logger.Clear();
        _entriesPanel.Children.Clear();
    }

    public void RefreshNotifications()
    {
        UpdateNotificationsTabLabel();
        RebuildNotificationEntries();
    }

    private void UpdateNotificationsTabLabel()
    {
        var count = _notifications.Count;
        _notificationsTabLabel.Text = count > 0
            ? $"ACTIVITY & NOTIFICATIONS ({count})"
            : "ACTIVITY & NOTIFICATIONS";
    }

    private void ApplyTabHeaderStyles()
    {
        var palette = _getPalette();
        _headerBorder.BorderBrush = palette.DividerBrush;

        _outputTabBtn.Background = _activeTabIndex == 0
            ? palette.AccentSubtleBackground
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _outputTabBtn.Foreground = _activeTabIndex == 0 ? palette.AccentBrush : palette.TextSecondary;

        _notificationsTabBtn.Background = _activeTabIndex == 1
            ? palette.AccentSubtleBackground
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _notificationsTabBtn.Foreground = _activeTabIndex == 1 ? palette.AccentBrush : palette.TextSecondary;
    }

    private bool MatchesOutputFilter(LogEntry entry)
    {
        if (_activeLevelFilter is not null && entry.Level != _activeLevelFilter.Value)
        {
            return false;
        }

        var query = _textFilterBox.Text?.Trim();
        if (!string.IsNullOrEmpty(query) &&
            !entry.FormattedLine.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private void RebuildOutputEntries()
    {
        var palette = _getPalette();
        _entriesPanel.Children.Clear();

        foreach (var entry in _logger.GetEntries())
        {
            if (MatchesOutputFilter(entry))
            {
                _entriesPanel.Children.Add(CreateLogBlock(entry, palette));
            }
        }

        _outputScroll.UpdateLayout();
        _outputScroll.ChangeView(null, _outputScroll.ScrollableHeight, null, disableAnimation: true);
    }

    private void RebuildNotificationEntries()
    {
        var palette = _getPalette();
        _notificationsPanel.Children.Clear();
        UpdateNotificationsTabLabel();

        var records = _notifications.GetRecords();
        if (records.Count == 0)
        {
            _notificationsPanel.Children.Add(new TextBlock
            {
                Text = "No notifications recorded yet. Activity from host actions and extensions will appear here.",
                FontSize = 12.5,
                Foreground = palette.TextMuted,
                Margin = new Thickness(4, 8, 4, 8)
            });
            return;
        }

        for (var i = records.Count - 1; i >= 0; i--)
        {
            var rec = records[i];
            var (glyph, bg, fg) = rec.Level switch
            {
                NotificationLevel.Success => ("\uE73E", palette.SuccessBackground, palette.SuccessForeground),
                NotificationLevel.Warning => ("\uE7BA", palette.WarningBackground, palette.WarningForeground),
                NotificationLevel.Error => ("\uEA39", palette.ErrorBackground, palette.ErrorForeground),
                _ => ("\uE946", palette.AccentSubtleBackground, palette.AccentBrush)
            };

            var row = new Border
            {
                Background = palette.CardBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7)
            };

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconPill = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = bg,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    FontFamily = ThemeHelper.IconFont,
                    Glyph = glyph,
                    FontSize = 12,
                    Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconPill, 0);
            grid.Children.Add(iconPill);

            var contentStack = new StackPanel { Spacing = 1 };
            contentStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(rec.Title) ? rec.Level.ToString() : rec.Title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.TextPrimary
            });
            contentStack.Children.Add(new TextBlock
            {
                Text = rec.Message,
                FontSize = 12,
                Foreground = palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(contentStack, 1);
            grid.Children.Add(contentStack);

            var timeBlock = new TextBlock
            {
                Text = rec.Timestamp.ToString("HH:mm:ss"),
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = palette.TextMuted,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(timeBlock, 2);
            grid.Children.Add(timeBlock);

            row.Child = grid;
            _notificationsPanel.Children.Add(row);
        }
    }

    private TextBlock CreateLogBlock(LogEntry entry, FluentPalette palette)
    {
        var brush = entry.Level switch
        {
            LogLevel.Warning => palette.WarningForeground,
            LogLevel.Error => palette.ErrorForeground,
            _ => palette.TextSecondary
        };

        return new TextBlock
        {
            Text = entry.FormattedLine,
            FontFamily = ThemeHelper.MonospaceFont,
            FontSize = _fontSize,
            Foreground = brush,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap
        };
    }

    private void CopyLogs()
    {
        var lines = _logger.GetEntries()
            .Where(MatchesOutputFilter)
            .Select(e => e.FormattedLine);

        var dp = new DataPackage();
        dp.SetText(string.Join(Environment.NewLine, lines));
        Clipboard.SetContent(dp);
    }

    private static Button CreateIconButton(string glyph, string tooltip)
    {
        var btn = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = glyph,
                FontSize = 12
            }
        };
        ToolTipService.SetToolTip(btn, tooltip);
        return btn;
    }
}

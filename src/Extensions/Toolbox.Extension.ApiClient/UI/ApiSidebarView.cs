using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.ApiClient.Core;

namespace Toolbox.Extension.ApiClient.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar View for API Studio.
/// Provides Environment switcher + Manage dialog, quick actions (New Request, Import cURL, Open .http),
/// Saved Collections, Built-in Presets, and Recent History with color-coded HTTP methods and status codes.
/// </summary>
internal sealed class ApiSidebarView : Grid
{
    private readonly ApiStateStore _store;
    private readonly Action _onNewRequest;
    private readonly Action _onImportCurl;
    private readonly Action _onOpenHttpFile;
    private readonly Action<HttpRequestDefinition, bool> _onOpenRequest;
    private readonly Action<HttpRequestDefinition> _onCopyAsCurl;
    private readonly Func<FrameworkElement, System.Threading.Tasks.Task> _onManageEnvironments;

    private readonly Border _headerBorder;
    private readonly TextBlock _subtitleText;
    private readonly ComboBox _envCombo;
    private readonly TextBlock _envVarCountText;
    private readonly StackPanel _collectionsPanel;
    private readonly StackPanel _presetsPanel;
    private readonly StackPanel _historyPanel;
    private readonly Button _clearHistoryBtn;
    private readonly List<TextBlock> _sectionLabels = new();
    private bool _suppressEnvSelection;

    public ApiSidebarView(
        ApiStateStore store,
        Action onNewRequest,
        Action onImportCurl,
        Action onOpenHttpFile,
        Action<HttpRequestDefinition, bool> onOpenRequest,
        Action<HttpRequestDefinition> onCopyAsCurl,
        Func<FrameworkElement, System.Threading.Tasks.Task> onManageEnvironments)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _onNewRequest = onNewRequest;
        _onImportCurl = onImportCurl;
        _onOpenHttpFile = onOpenHttpFile;
        _onOpenRequest = onOpenRequest;
        _onCopyAsCurl = onCopyAsCurl;
        _onManageEnvironments = onManageEnvironments;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Compact subtitle strip
        _headerBorder = new Border
        {
            Padding = new Thickness(12, 4, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        _subtitleText = new TextBlock
        {
            Text = "Send HTTP requests, manage collections & inspect responses",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _headerBorder.Child = _subtitleText;
        SetRow(_headerBorder, 0);
        Children.Add(_headerBorder);

        // Scrollable sidebar body
        var body = new StackPanel
        {
            Padding = new Thickness(12, 12, 12, 16),
            Spacing = 14
        };

        // 1. Environment selector
        var envSection = new StackPanel { Spacing = 6 };
        var envHeaderGrid = new Grid();
        envHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        envHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock envLabel = ApiThemeHelper.MakeSectionLabel("Environment", this);
        _sectionLabels.Add(envLabel);
        SetColumn(envLabel, 0);
        envHeaderGrid.Children.Add(envLabel);

        _envVarCountText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(_envVarCountText, 1);
        envHeaderGrid.Children.Add(_envVarCountText);
        envSection.Children.Add(envHeaderGrid);

        var envRow = new Grid { ColumnSpacing = 6 };
        envRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        envRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _envCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _envCombo.SelectionChanged += OnEnvironmentSelectionChanged;
        SetColumn(_envCombo, 0);
        envRow.Children.Add(_envCombo);

        Button manageEnvBtn = ApiThemeHelper.MakeIconButton("\uE713", "Manage Environments & Variables");
        manageEnvBtn.Click += async (_, _) => await _onManageEnvironments(this);
        SetColumn(manageEnvBtn, 1);
        envRow.Children.Add(manageEnvBtn);

        envSection.Children.Add(envRow);
        body.Children.Add(envSection);

        // 2. Quick Actions
        var actionsSection = new StackPanel { Spacing = 6 };
        TextBlock actionsLabel = ApiThemeHelper.MakeSectionLabel("Actions", this);
        _sectionLabels.Add(actionsLabel);
        actionsSection.Children.Add(actionsLabel);

        Button newReqBtn = MakeFullWidthActionButton("\uE710", "New Request", accent: true);
        newReqBtn.Click += (_, _) => _onNewRequest();
        actionsSection.Children.Add(newReqBtn);

        var secondaryActions = new Grid { ColumnSpacing = 6 };
        secondaryActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secondaryActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Button importCurlBtn = MakeCompactActionButton("\uE8B5", "Import cURL");
        importCurlBtn.Click += (_, _) => _onImportCurl();
        SetColumn(importCurlBtn, 0);
        secondaryActions.Children.Add(importCurlBtn);

        Button openHttpBtn = MakeCompactActionButton("\uE8E5", "Open .http");
        openHttpBtn.Click += (_, _) => _onOpenHttpFile();
        SetColumn(openHttpBtn, 1);
        secondaryActions.Children.Add(openHttpBtn);

        actionsSection.Children.Add(secondaryActions);
        body.Children.Add(actionsSection);

        // 3. Saved Collections
        var collectionsSection = new StackPanel { Spacing = 6 };
        TextBlock collectionsLabel = ApiThemeHelper.MakeSectionLabel("Collections", this);
        _sectionLabels.Add(collectionsLabel);
        collectionsSection.Children.Add(collectionsLabel);

        _collectionsPanel = new StackPanel { Spacing = 6 };
        collectionsSection.Children.Add(_collectionsPanel);
        body.Children.Add(collectionsSection);

        // 4. Built-in Presets
        var presetsSection = new StackPanel { Spacing = 6 };
        TextBlock presetsLabel = ApiThemeHelper.MakeSectionLabel("Sample Presets", this);
        _sectionLabels.Add(presetsLabel);
        presetsSection.Children.Add(presetsLabel);

        _presetsPanel = new StackPanel { Spacing = 5 };
        presetsSection.Children.Add(_presetsPanel);
        body.Children.Add(presetsSection);

        // 5. Recent History
        var historySection = new StackPanel { Spacing = 6 };
        var historyHeaderGrid = new Grid();
        historyHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        historyHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock historyLabel = ApiThemeHelper.MakeSectionLabel("Recent History", this);
        _sectionLabels.Add(historyLabel);
        historyLabel.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(historyLabel, 0);
        historyHeaderGrid.Children.Add(historyLabel);

        _clearHistoryBtn = new Button
        {
            Content = new TextBlock { Text = "Clear", FontSize = 11 },
            Padding = new Thickness(7, 2, 7, 2)
        };
        _clearHistoryBtn.Click += (_, _) => _store.ClearHistory();
        SetColumn(_clearHistoryBtn, 1);
        historyHeaderGrid.Children.Add(_clearHistoryBtn);

        historySection.Children.Add(historyHeaderGrid);

        _historyPanel = new StackPanel { Spacing = 5 };
        historySection.Children.Add(_historyPanel);
        body.Children.Add(historySection);

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = body
        };
        SetRow(scroller, 1);
        Children.Add(scroller);

        _store.StateChanged += OnStoreStateChanged;
        Unloaded += OnSidebarUnloaded;
        Loaded += OnSidebarLoaded;
        ActualThemeChanged += (_, _) => RefreshAll();

        RefreshAll();
    }

    public void RefreshAll()
    {
        ApplyThemeColors();
        RefreshEnvironments();
        RefreshCollections();
        RefreshPresets();
        RefreshHistory();
    }

    private void OnSidebarLoaded(object sender, RoutedEventArgs e)
    {
        _store.StateChanged -= OnStoreStateChanged;
        _store.StateChanged += OnStoreStateChanged;
        RefreshAll();
    }

    private void OnSidebarUnloaded(object sender, RoutedEventArgs e)
    {
        _store.StateChanged -= OnStoreStateChanged;
    }

    private void OnStoreStateChanged()
    {
        if (DispatcherQueue is not null && !DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(RefreshAll);
            return;
        }

        RefreshAll();
    }

    private void OnEnvironmentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEnvSelection)
        {
            return;
        }

        if (_envCombo.SelectedItem is ComboBoxItem item && item.Tag is string envId)
        {
            _store.SetActiveEnvironment(envId);
        }
    }

    private void RefreshEnvironments()
    {
        _suppressEnvSelection = true;
        try
        {
            _envCombo.Items.Clear();
            ApiEnvironment active = _store.ActiveEnvironment;
            int selectedIndex = 0;

            for (int i = 0; i < _store.Environments.Count; i++)
            {
                ApiEnvironment env = _store.Environments[i];
                _envCombo.Items.Add(new ComboBoxItem
                {
                    Content = env.Name,
                    Tag = env.Id
                });

                if (string.Equals(env.Id, active.Id, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i;
                }
            }

            if (_envCombo.Items.Count > 0)
            {
                _envCombo.SelectedIndex = selectedIndex;
            }

            int varCount = active.Variables.Count;
            _envVarCountText.Text = varCount == 1 ? "1 var" : $"{varCount} vars";
        }
        finally
        {
            _suppressEnvSelection = false;
        }
    }

    private void RefreshCollections()
    {
        _collectionsPanel.Children.Clear();

        int totalSaved = _store.Collections.Sum(c => c.Requests.Count);
        if (totalSaved == 0)
        {
            var emptyBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Background = ApiThemeHelper.CardBackground(this),
                BorderBrush = ApiThemeHelper.CardBorder(this),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "No saved requests yet. Click \"Save\" inside any request tab to organize endpoints into collections.",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ApiThemeHelper.SecondaryText(this)
                }
            };
            _collectionsPanel.Children.Add(emptyBorder);
            return;
        }

        foreach (ApiCollection collection in _store.Collections)
        {
            if (collection.Requests.Count == 0)
            {
                continue;
            }

            var groupStack = new StackPanel { Spacing = 4 };

            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(2, 2, 2, 0)
            };
            FontIcon folderIcon = ApiThemeHelper.MakeIcon("\uE8B7", 12);
            folderIcon.Foreground = ApiThemeHelper.AccentText(this);
            headerRow.Children.Add(folderIcon);
            headerRow.Children.Add(new TextBlock
            {
                Text = collection.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ApiThemeHelper.PrimaryText(this),
                VerticalAlignment = VerticalAlignment.Center
            });
            headerRow.Children.Add(ApiThemeHelper.MakePillBadge(collection.Requests.Count.ToString(), this));
            groupStack.Children.Add(headerRow);

            foreach (HttpRequestDefinition req in collection.Requests)
            {
                HttpRequestDefinition capturedReq = req;
                string capturedColId = collection.Id;
                groupStack.Children.Add(BuildRequestItemButton(
                    capturedReq,
                    subtitle: capturedReq.Url,
                    collectionId: capturedColId));
            }

            _collectionsPanel.Children.Add(groupStack);
        }
    }

    private void RefreshPresets()
    {
        _presetsPanel.Children.Clear();

        foreach (HttpRequestDefinition preset in ApiPresets.GetBuiltInPresets())
        {
            HttpRequestDefinition captured = preset;
            _presetsPanel.Children.Add(BuildRequestItemButton(
                captured,
                subtitle: captured.Description,
                collectionId: null));
        }
    }

    private void RefreshHistory()
    {
        _historyPanel.Children.Clear();
        _clearHistoryBtn.Visibility = _store.History.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_store.History.Count == 0)
        {
            _historyPanel.Children.Add(new TextBlock
            {
                Text = "Sent requests will appear here with status code and latency.",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ApiThemeHelper.SecondaryText(this),
                Margin = new Thickness(2, 0, 2, 0)
            });
            return;
        }

        foreach (RequestHistoryEntry entry in _store.History.Take(15))
        {
            RequestHistoryEntry captured = entry;

            var cardGrid = new Grid { RowSpacing = 3, ColumnSpacing = 6 };
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border methodPill = ApiThemeHelper.MakeMethodPill(captured.Method, this, minWidth: 42);
            SetRow(methodPill, 0);
            SetColumn(methodPill, 0);
            cardGrid.Children.Add(methodPill);

            bool hasErr = !string.IsNullOrEmpty(captured.ErrorMessage);
            string statusText = hasErr ? "ERR" : captured.StatusCode.ToString();
            (Microsoft.UI.Xaml.Media.Brush fg, Microsoft.UI.Xaml.Media.Brush bg) =
                ApiThemeHelper.GetStatusBrushes(this, captured.StatusCode, hasErr);
            Border statusPill = ApiThemeHelper.MakePillBadge(statusText, this, fg, bg);
            SetRow(statusPill, 0);
            SetColumn(statusPill, 1);
            cardGrid.Children.Add(statusPill);

            var metaText = new TextBlock
            {
                Text = $"{captured.ElapsedMs} ms",
                FontSize = 10.5,
                Foreground = ApiThemeHelper.SecondaryText(this),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            SetRow(metaText, 0);
            SetColumn(metaText, 2);
            cardGrid.Children.Add(metaText);

            var urlText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(captured.Url) ? captured.ResolvedUrl : captured.Url,
                FontSize = 11,
                FontFamily = ApiThemeHelper.MonospaceFont,
                Foreground = ApiThemeHelper.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            SetRow(urlText, 1);
            SetColumn(urlText, 0);
            SetColumnSpan(urlText, 3);
            cardGrid.Children.Add(urlText);

            var btn = new Button
            {
                Content = cardGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
                Background = ApiThemeHelper.CardBackground(this),
                BorderBrush = ApiThemeHelper.CardBorder(this),
                BorderThickness = new Thickness(1)
            };
            ToolTipService.SetToolTip(btn, $"{captured.Method} {captured.ResolvedUrl} ({statusText}, {captured.ElapsedMs} ms)");
            btn.Click += (_, _) => _onOpenRequest(captured.RequestSnapshot.Clone(preserveId: false), false);

            var flyout = new MenuFlyout();
            var openItem = new MenuFlyoutItem { Text = "Open in Tab", Icon = ApiThemeHelper.MakeIcon("\uE8A7", 13) };
            openItem.Click += (_, _) => _onOpenRequest(captured.RequestSnapshot.Clone(preserveId: false), false);
            flyout.Items.Add(openItem);

            var splitItem = new MenuFlyoutItem { Text = "Open in Split Pane", Icon = ApiThemeHelper.MakeIcon("\uE737", 13) };
            splitItem.Click += (_, _) => _onOpenRequest(captured.RequestSnapshot.Clone(preserveId: false), true);
            flyout.Items.Add(splitItem);

            var copyCurlItem = new MenuFlyoutItem { Text = "Copy as cURL", Icon = ApiThemeHelper.MakeIcon("\uE8C8", 13) };
            copyCurlItem.Click += (_, _) => _onCopyAsCurl(captured.RequestSnapshot);
            flyout.Items.Add(copyCurlItem);

            btn.ContextFlyout = flyout;
            _historyPanel.Children.Add(btn);
        }
    }

    private Button BuildRequestItemButton(HttpRequestDefinition req, string subtitle, string? collectionId)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Border pill = ApiThemeHelper.MakeMethodPill(req.Method, this, minWidth: 44);
        SetRow(pill, 0);
        SetRowSpan(pill, 2);
        SetColumn(pill, 0);
        grid.Children.Add(pill);

        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(req.Name) ? req.Url : req.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ApiThemeHelper.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
        SetRow(title, 0);
        SetColumn(title, 1);
        grid.Children.Add(title);

        var desc = new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Foreground = ApiThemeHelper.SecondaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
        SetRow(desc, 1);
        SetColumn(desc, 1);
        grid.Children.Add(desc);

        var btn = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Background = ApiThemeHelper.CardBackground(this),
            BorderBrush = ApiThemeHelper.CardBorder(this),
            BorderThickness = new Thickness(1)
        };
        ToolTipService.SetToolTip(btn, $"{req.Method} {req.Url}");

        btn.Click += (_, _) => _onOpenRequest(req.Clone(preserveId: collectionId is not null), false);

        var flyout = new MenuFlyout();
        var openItem = new MenuFlyoutItem { Text = "Open Request", Icon = ApiThemeHelper.MakeIcon("\uE8A7", 13) };
        openItem.Click += (_, _) => _onOpenRequest(req.Clone(preserveId: collectionId is not null), false);
        flyout.Items.Add(openItem);

        var splitItem = new MenuFlyoutItem { Text = "Open in Split Pane", Icon = ApiThemeHelper.MakeIcon("\uE737", 13) };
        splitItem.Click += (_, _) => _onOpenRequest(req.Clone(preserveId: collectionId is not null), true);
        flyout.Items.Add(splitItem);

        var copyCurlItem = new MenuFlyoutItem { Text = "Copy as cURL", Icon = ApiThemeHelper.MakeIcon("\uE8C8", 13) };
        copyCurlItem.Click += (_, _) => _onCopyAsCurl(req);
        flyout.Items.Add(copyCurlItem);

        if (collectionId is not null)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            var deleteItem = new MenuFlyoutItem { Text = "Delete from Collection", Icon = ApiThemeHelper.MakeIcon("\uE74D", 13) };
            deleteItem.Click += (_, _) => _store.DeleteRequestFromCollection(collectionId, req.Id);
            flyout.Items.Add(deleteItem);
        }

        btn.ContextFlyout = flyout;
        return btn;
    }

    private static Button MakeFullWidthActionButton(string glyph, string text, bool accent)
    {
        Button btn = ApiThemeHelper.MakeIconTextButton(glyph, text, accent);
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        return btn;
    }

    private static Button MakeCompactActionButton(string glyph, string text)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        panel.Children.Add(ApiThemeHelper.MakeIcon(glyph, 12));
        panel.Children.Add(new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });

        return new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 5, 6, 5)
        };
    }

    private void ApplyThemeColors()
    {
        _headerBorder.BorderBrush = ApiThemeHelper.DividerBrush(this);
        _subtitleText.Foreground = ApiThemeHelper.SecondaryText(this);
        _envVarCountText.Foreground = ApiThemeHelper.AccentText(this);

        foreach (TextBlock label in _sectionLabels)
        {
            label.Foreground = ApiThemeHelper.SecondaryText(this);
        }
    }
}

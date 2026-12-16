using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.ApiClient.Core;

namespace Toolbox.Extension.ApiClient.UI;

/// <summary>
/// Pure-C# WinUI 3 reusable key-value row editor (Query Params, Request Headers, Form Fields)
/// with enable checkboxes, delete buttons, add-row action, and optional quick-insert chips.
/// </summary>
internal sealed class KeyValueEditorControl : Grid
{
    private sealed class RowState
    {
        public required Grid RowGrid { get; init; }
        public required CheckBox EnabledCheck { get; init; }
        public required TextBox KeyBox { get; init; }
        public required TextBox ValueBox { get; init; }
    }

    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _emptyHint;
    private readonly TextBlock _keyHeader;
    private readonly TextBlock _valueHeader;
    private readonly Border _headerStrip;
    private readonly List<RowState> _rows = new();
    private readonly string _keyPlaceholder;
    private readonly string _valuePlaceholder;
    private bool _suppressEvents;

    public event Action? EntriesChanged;

    public KeyValueEditorControl(
        string keyHeader = "KEY",
        string valueHeader = "VALUE",
        string keyPlaceholder = "Key",
        string valuePlaceholder = "Value (supports {{variable}})",
        string emptyHintText = "No items yet. Click \"+ Add Row\" to create one.",
        IReadOnlyList<(string Label, string Key, string Value)>? quickAddChips = null)
    {
        _keyPlaceholder = keyPlaceholder;
        _valuePlaceholder = valuePlaceholder;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Column headers
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Scrollable rows
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer toolbar

        // Column header strip
        var headerGrid = new Grid
        {
            ColumnSpacing = 8,
            Padding = new Thickness(8, 5, 8, 5)
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        _keyHeader = new TextBlock
        {
            Text = keyHeader,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50
        };
        SetColumn(_keyHeader, 1);
        headerGrid.Children.Add(_keyHeader);

        _valueHeader = new TextBlock
        {
            Text = valueHeader,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 50
        };
        SetColumn(_valueHeader, 2);
        headerGrid.Children.Add(_valueHeader);

        _headerStrip = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        SetRow(_headerStrip, 0);
        Children.Add(_headerStrip);

        // Scrollable rows container
        var contentStack = new StackPanel
        {
            Padding = new Thickness(8, 6, 8, 6),
            Spacing = 6
        };

        _rowsPanel = new StackPanel { Spacing = 6 };
        contentStack.Children.Add(_rowsPanel);

        _emptyHint = new TextBlock
        {
            Text = emptyHintText,
            FontSize = 12,
            Margin = new Thickness(4, 6, 4, 6),
            TextWrapping = TextWrapping.Wrap
        };
        contentStack.Children.Add(_emptyHint);

        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = contentStack
        };
        SetRow(scrollViewer, 1);
        Children.Add(scrollViewer);

        // Footer bar with + Add Row and optional quick chips
        var footerBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Padding = new Thickness(8, 6, 8, 6)
        };

        Button addBtn = ApiThemeHelper.MakeIconTextButton("\uE710", "Add Row", accent: false, tooltip: "Append a new key-value row");
        addBtn.Click += (_, _) =>
        {
            AddRow(new KeyValueEntry(), focusKey: true);
            NotifyChanged();
        };
        footerBar.Children.Add(addBtn);

        if (quickAddChips is { Count: > 0 })
        {
            foreach ((string label, string key, string value) in quickAddChips)
            {
                string capturedKey = key;
                string capturedValue = value;
                var chipBtn = new Button
                {
                    Content = new TextBlock { Text = $"+ {label}", FontSize = 11.5 },
                    Padding = new Thickness(8, 4, 8, 4)
                };
                ToolTipService.SetToolTip(chipBtn, $"Add {capturedKey}: {capturedValue}");
                chipBtn.Click += (_, _) =>
                {
                    UpsertRow(capturedKey, capturedValue);
                    NotifyChanged();
                };
                footerBar.Children.Add(chipBtn);
            }
        }

        var footerScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = footerBar
        };
        SetRow(footerScroll, 2);
        Children.Add(footerScroll);

        ApplyThemeColors();
        Loaded += (_, _) => ApplyThemeColors();
        ActualThemeChanged += (_, _) => ApplyThemeColors();
    }

    public int EnabledCount => _rows.Count(r => r.EnabledCheck.IsChecked == true && !string.IsNullOrWhiteSpace(r.KeyBox.Text));

    public void SetEntries(IEnumerable<KeyValueEntry>? entries)
    {
        _suppressEvents = true;
        try
        {
            _rows.Clear();
            _rowsPanel.Children.Clear();

            if (entries is not null)
            {
                foreach (KeyValueEntry entry in entries)
                {
                    AddRow(entry, focusKey: false);
                }
            }

            UpdateEmptyHint();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public List<KeyValueEntry> GetEntries()
    {
        var result = new List<KeyValueEntry>(_rows.Count);
        foreach (RowState row in _rows)
        {
            result.Add(new KeyValueEntry(
                row.KeyBox.Text ?? string.Empty,
                row.ValueBox.Text ?? string.Empty,
                row.EnabledCheck.IsChecked == true));
        }

        return result;
    }

    public void UpsertRow(string key, string value)
    {
        RowState? existing = _rows.FirstOrDefault(r =>
            string.Equals(r.KeyBox.Text?.Trim(), key, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            _suppressEvents = true;
            try
            {
                existing.EnabledCheck.IsChecked = true;
                existing.ValueBox.Text = value;
            }
            finally
            {
                _suppressEvents = false;
            }
        }
        else
        {
            AddRow(new KeyValueEntry(key, value, enabled: true), focusKey: false);
        }
    }

    private void AddRow(KeyValueEntry entry, bool focusKey)
    {
        var rowGrid = new Grid { ColumnSpacing = 8 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        var enabledCheck = new CheckBox
        {
            IsChecked = entry.Enabled,
            MinWidth = 28,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        SetColumn(enabledCheck, 0);
        rowGrid.Children.Add(enabledCheck);

        var keyBox = new TextBox
        {
            Text = entry.Key ?? string.Empty,
            PlaceholderText = _keyPlaceholder,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(keyBox, 1);
        rowGrid.Children.Add(keyBox);

        var valueBox = new TextBox
        {
            Text = entry.Value ?? string.Empty,
            PlaceholderText = _valuePlaceholder,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(valueBox, 2);
        rowGrid.Children.Add(valueBox);

        Button removeBtn = ApiThemeHelper.MakeIconButton("\uE74D", "Remove row", fontSize: 12);
        removeBtn.VerticalAlignment = VerticalAlignment.Center;
        removeBtn.HorizontalAlignment = HorizontalAlignment.Center;
        SetColumn(removeBtn, 3);
        rowGrid.Children.Add(removeBtn);

        var state = new RowState
        {
            RowGrid = rowGrid,
            EnabledCheck = enabledCheck,
            KeyBox = keyBox,
            ValueBox = valueBox
        };

        enabledCheck.Checked += (_, _) => NotifyChanged();
        enabledCheck.Unchecked += (_, _) => NotifyChanged();
        keyBox.TextChanged += (_, _) => NotifyChanged();
        valueBox.TextChanged += (_, _) => NotifyChanged();
        removeBtn.Click += (_, _) =>
        {
            _rows.Remove(state);
            _rowsPanel.Children.Remove(rowGrid);
            UpdateEmptyHint();
            NotifyChanged();
        };

        _rows.Add(state);
        _rowsPanel.Children.Add(rowGrid);
        UpdateEmptyHint();

        if (focusKey)
        {
            keyBox.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateEmptyHint()
    {
        _emptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NotifyChanged()
    {
        if (!_suppressEvents)
        {
            EntriesChanged?.Invoke();
        }
    }

    private void ApplyThemeColors()
    {
        _headerStrip.Background = ApiThemeHelper.SubtleSurface(this);
        _headerStrip.BorderBrush = ApiThemeHelper.DividerBrush(this);
        _keyHeader.Foreground = ApiThemeHelper.SecondaryText(this);
        _valueHeader.Foreground = ApiThemeHelper.SecondaryText(this);
        _emptyHint.Foreground = ApiThemeHelper.SecondaryText(this);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.UtilitiesHub.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.UtilitiesHub.UI;

/// <summary>
/// Mode 3: Persisted multi-slot Scratch Disk Manager with storage quota gauge,
/// slot search, pin/unpin, baseline diff status pill, Save Baseline, Revert,
/// Duplicate, Purge Unpinned, and Export (.txt / .json).
/// </summary>
internal sealed class ScratchDiskPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly ScratchDiskService _scratchDisk;
    private readonly Action<string>? _onActivity;

    private string? _selectedSlotId;
    private bool _suppressEditorUpdates;

    // Quota bar
    private readonly TextBlock _quotaSummaryText;
    private readonly ProgressBar _quotaBar;
    private readonly TextBlock _diskPathText;

    // Slot list
    private readonly TextBox _searchBox;
    private readonly StackPanel _slotListPanel;

    // Editor area
    private readonly TextBox _slotNameBox;
    private readonly TextBox _slotTagsBox;
    private readonly Border _baselineStatusBadge;
    private readonly TextBlock _baselineStatusText;
    private readonly Button _pinButton;
    private readonly Button _saveBaselineButton;
    private readonly Button _revertButton;
    private readonly TextBox _editorBox;
    private readonly TextBlock _editorStatsText;
    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;

    public ScratchDiskPanel(
        IExtensionContext context,
        ScratchDiskService scratchDisk,
        Action<string>? onActivity = null)
    {
        _context = context;
        _scratchDisk = scratchDisk;
        _onActivity = onActivity;

        var root = new Grid
        {
            Padding = new Thickness(12, 10, 12, 12),
            RowSpacing = 10
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Quota + actions
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split list + editor

        // ==================== TOP QUOTA & ACTIONS CARD ====================
        var topGrid = new Grid { ColumnSpacing = 12 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var gaugeStack = new StackPanel { Spacing = 4 };
        var gaugeHeader = new Grid { ColumnSpacing = 8 };
        gaugeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        gaugeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        gaugeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleStack.Children.Add(UtilitiesTheme.MakeIcon("\uEDA2", 15, UtilitiesTheme.AccentText(this)));
        titleStack.Children.Add(new TextBlock
        {
            Text = "Dedicated Scratch Disk",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(titleStack, 0);
        gaugeHeader.Children.Add(titleStack);

        _diskPathText = new TextBlock
        {
            Text = _scratchDisk.RootDirectory,
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_diskPathText, 1);
        gaugeHeader.Children.Add(_diskPathText);

        _quotaSummaryText = new TextBlock
        {
            Text = "0 B / 10 MB",
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_quotaSummaryText, 2);
        gaugeHeader.Children.Add(_quotaSummaryText);
        gaugeStack.Children.Add(gaugeHeader);

        _quotaBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 6 };
        gaugeStack.Children.Add(_quotaBar);

        Grid.SetColumn(gaugeStack, 0);
        topGrid.Children.Add(gaugeStack);

        var topButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Button newSlotBtn = UtilitiesTheme.MakeIconTextButton("\uE710", "New Slot", accent: true, "Create a new persisted scratch slot");
        newSlotBtn.Click += (_, _) => CreateNewSlot();
        topButtons.Children.Add(newSlotBtn);

        Button purgeBtn = UtilitiesTheme.MakeIconTextButton("\uE74D", "Purge Unpinned", accent: false, "Delete all unpinned scratch slots");
        purgeBtn.Click += (_, _) => PurgeUnpinnedSlots();
        topButtons.Children.Add(purgeBtn);

        Grid.SetColumn(topButtons, 1);
        topGrid.Children.Add(topButtons);

        Border topCard = UtilitiesTheme.MakeCard(this, topGrid, new Thickness(12, 8, 12, 8));
        Grid.SetRow(topCard, 0);
        root.Children.Add(topCard);

        // ==================== SPLIT BODY: SLOT LIST + EDITOR ====================
        var bodyGrid = new Grid { ColumnSpacing = 12 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270), MinWidth = 220 });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: Search + Slot List
        var listCardGrid = new Grid { RowSpacing = 8 };
        listCardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listCardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _searchBox = new TextBox
        {
            PlaceholderText = "Search slots by name, tag, or text..."
        };
        _searchBox.TextChanged += (_, _) => RebuildSlotList();
        Grid.SetRow(_searchBox, 0);
        listCardGrid.Children.Add(_searchBox);

        _slotListPanel = new StackPanel { Spacing = 5 };
        var listScroll = new ScrollViewer
        {
            Content = _slotListPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(listScroll, 1);
        listCardGrid.Children.Add(listScroll);

        Border leftCard = UtilitiesTheme.MakeCard(this, listCardGrid, new Thickness(10));
        Grid.SetColumn(leftCard, 0);
        bodyGrid.Children.Add(leftCard);

        // Right: Editor Card
        var editorGrid = new Grid { RowSpacing = 8 };
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Slot metadata row
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action toolbar
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Error banner
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // TextBox
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer stats

        // Metadata row
        var metaRow = new Grid { ColumnSpacing = 8 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _slotNameBox = new TextBox { PlaceholderText = "Slot name" };
        _slotNameBox.LostFocus += (_, _) => CommitSlotMetadata();
        Grid.SetColumn(_slotNameBox, 0);
        metaRow.Children.Add(_slotNameBox);

        _slotTagsBox = new TextBox { PlaceholderText = "tags (comma-separated)" };
        _slotTagsBox.LostFocus += (_, _) => CommitSlotMetadata();
        Grid.SetColumn(_slotTagsBox, 1);
        metaRow.Children.Add(_slotTagsBox);

        _baselineStatusText = new TextBlock
        {
            Text = "Saved",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        _baselineStatusBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 4, 9, 4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _baselineStatusText
        };
        Grid.SetColumn(_baselineStatusBadge, 2);
        metaRow.Children.Add(_baselineStatusBadge);

        Grid.SetRow(metaRow, 0);
        editorGrid.Children.Add(metaRow);

        // Action toolbar
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _saveBaselineButton = UtilitiesTheme.MakeIconTextButton("\uE74E", "Save Baseline", accent: true, "Lock current text as saved baseline");
        _saveBaselineButton.Click += (_, _) => SaveCurrentBaseline();
        toolbar.Children.Add(_saveBaselineButton);

        _revertButton = UtilitiesTheme.MakeIconTextButton("\uE7A7", "Revert", accent: false, "Revert working text back to saved baseline");
        _revertButton.Click += (_, _) => RevertCurrentSlot();
        toolbar.Children.Add(_revertButton);

        _pinButton = UtilitiesTheme.MakeIconTextButton("\uE718", "Pin", accent: false, "Pin slot to protect from Purge Unpinned");
        _pinButton.Click += (_, _) => TogglePinCurrentSlot();
        toolbar.Children.Add(_pinButton);

        Button dupBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Duplicate", accent: false, "Duplicate this scratch slot");
        dupBtn.Click += (_, _) => DuplicateCurrentSlot();
        toolbar.Children.Add(dupBtn);

        Button copyBtn = UtilitiesTheme.MakeIconTextButton("\uE8C8", "Copy", accent: false, "Copy slot text to clipboard");
        copyBtn.Click += (_, _) =>
        {
            _context.Workbench.CopyToClipboard(_editorBox?.Text ?? string.Empty);
            _context.Workbench.ShowNotification("Copied Scratch", "Slot text copied to clipboard.", NotificationLevel.Success);
        };
        toolbar.Children.Add(copyBtn);

        Button exportBtn = UtilitiesTheme.MakeIconTextButton("\uEDE1", "Export…", accent: false, "Export slot to .txt or .json");
        exportBtn.Click += async (_, _) => await ExportCurrentSlotAsync();
        toolbar.Children.Add(exportBtn);

        Button deleteBtn = UtilitiesTheme.MakeIconTextButton("\uE74D", "Delete", accent: false, "Delete this slot");
        deleteBtn.Click += (_, _) => DeleteCurrentSlot();
        toolbar.Children.Add(deleteBtn);

        Grid.SetRow(toolbar, 1);
        editorGrid.Children.Add(new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        // Error banner
        _errorText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _errorBanner = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
            Child = _errorText
        };
        Grid.SetRow(_errorBanner, 2);
        editorGrid.Children.Add(_errorBanner);

        // Editor (AcceptsReturn set before .Text!)
        _editorBox = UtilitiesTheme.MakeMonospaceEditor(
            "Type or paste scratch notes, SQL, JSON, logs, or snippets. Changes persist automatically to Scratch Disk.",
            acceptsReturn: true,
            isReadOnly: false,
            minHeight: 240);
        _editorBox.TextChanged += (_, _) => HandleEditorTextChanged();
        Grid.SetRow(_editorBox, 3);
        editorGrid.Children.Add(_editorBox);

        _editorStatsText = new TextBlock
        {
            FontFamily = UtilitiesTheme.MonospaceFont,
            FontSize = 11.5
        };
        Grid.SetRow(_editorStatsText, 4);
        editorGrid.Children.Add(_editorStatsText);

        Border rightCard = UtilitiesTheme.MakeCard(this, editorGrid);
        Grid.SetColumn(rightCard, 1);
        bodyGrid.Children.Add(rightCard);

        Grid.SetRow(bodyGrid, 1);
        root.Children.Add(bodyGrid);

        Content = root;
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshAll();
        };

        RefreshAll();
        ApplyTheme();
    }

    public void RefreshAll()
    {
        IReadOnlyList<ScratchSlotInfo> slots = _scratchDisk.GetSlots();
        if (_selectedSlotId is null || !slots.Any(s => string.Equals(s.Id, _selectedSlotId, StringComparison.Ordinal)))
        {
            _selectedSlotId = slots.FirstOrDefault()?.Id;
        }

        UpdateQuotaHeader();
        RebuildSlotList();
        LoadSelectedSlotIntoEditor();
    }

    private void UpdateQuotaHeader()
    {
        ScratchQuotaStatus quota = _scratchDisk.GetQuotaStatus();
        _quotaSummaryText.Text = $"{quota.UsageSummary}  ·  {quota.SlotCount} slot{(quota.SlotCount == 1 ? string.Empty : "s")}";
        _quotaBar.Value = quota.UsageRatio * 100.0;
        _quotaBar.Foreground = UtilitiesTheme.GaugeFillBrush(this, quota.UsageRatio);
    }

    private void RebuildSlotList()
    {
        _slotListPanel.Children.Clear();
        IReadOnlyList<ScratchSlotInfo> filtered = _scratchDisk.SearchSlots(_searchBox.Text);

        if (filtered.Count == 0)
        {
            _slotListPanel.Children.Add(new TextBlock
            {
                Text = "No matching scratch slots.",
                FontSize = 12,
                Foreground = UtilitiesTheme.SecondaryText(this),
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (ScratchSlotInfo slot in filtered)
        {
            bool isSelected = string.Equals(slot.Id, _selectedSlotId, StringComparison.Ordinal);
            var cardStack = new StackPanel { Spacing = 3 };

            var topRow = new Grid { ColumnSpacing = 6 };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = slot.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = UtilitiesTheme.PrimaryText(this)
            };
            Grid.SetColumn(nameText, 0);
            topRow.Children.Add(nameText);

            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            if (slot.IsPinned)
            {
                badges.Children.Add(UtilitiesTheme.MakeIcon("\uE718", 11, UtilitiesTheme.AccentText(this)));
            }
            if (slot.HasUnsavedChanges)
            {
                badges.Children.Add(new TextBlock
                {
                    Text = "●",
                    FontSize = 11,
                    Foreground = UtilitiesTheme.WarningForeground(this),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            Grid.SetColumn(badges, 1);
            topRow.Children.Add(badges);
            cardStack.Children.Add(topRow);

            string tagPart = slot.Tags.Count > 0 ? $" · #{string.Join(" #", slot.Tags)}" : string.Empty;
            cardStack.Children.Add(new TextBlock
            {
                Text = $"{ScratchDiskService.FormatBytes(slot.ByteSize)}{tagPart}",
                FontSize = 11,
                Foreground = UtilitiesTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string capturedId = slot.Id;
            var btn = new Button
            {
                Content = cardStack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(9, 6, 9, 6),
                Background = isSelected ? UtilitiesTheme.SelectedSurface(this) : UtilitiesTheme.SubtleSurface(this),
                BorderBrush = isSelected ? UtilitiesTheme.AccentBrush(this) : UtilitiesTheme.CardBorder(this),
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) =>
            {
                _selectedSlotId = capturedId;
                RebuildSlotList();
                LoadSelectedSlotIntoEditor();
            };

            _slotListPanel.Children.Add(btn);
        }
    }

    private void LoadSelectedSlotIntoEditor()
    {
        ScratchSlotInfo? slot = _selectedSlotId is not null ? _scratchDisk.GetSlot(_selectedSlotId) : null;
        _suppressEditorUpdates = true;
        try
        {
            if (slot is null)
            {
                _slotNameBox.Text = string.Empty;
                _slotTagsBox.Text = string.Empty;
                _editorBox.Text = string.Empty;
                _editorBox.IsEnabled = false;
                _editorStatsText.Text = "Create a new scratch slot to begin.";
                UpdateBaselineBadge(hasUnsaved: false);
                return;
            }

            _editorBox.IsEnabled = true;
            _slotNameBox.Text = slot.Name;
            _slotTagsBox.Text = string.Join(", ", slot.Tags);
            _editorBox.Text = slot.CurrentText;
            UpdatePinButtonLabel(slot.IsPinned);
            UpdateBaselineBadge(slot.HasUnsavedChanges);
            UpdateEditorStats(slot);
            _errorBanner.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _suppressEditorUpdates = false;
        }
    }

    private void HandleEditorTextChanged()
    {
        if (_suppressEditorUpdates || _selectedSlotId is null)
        {
            return;
        }

        try
        {
            ScratchSlotInfo updated = _scratchDisk.UpdateWorkingText(_selectedSlotId, _editorBox.Text ?? string.Empty);
            _errorBanner.Visibility = Visibility.Collapsed;
            UpdateQuotaHeader();
            UpdateBaselineBadge(updated.HasUnsavedChanges);
            UpdateEditorStats(updated);
            RebuildSlotList();
        }
        catch (Exception ex)
        {
            _errorText.Text = ex.Message;
            _errorBanner.Visibility = Visibility.Visible;
        }
    }

    private void CommitSlotMetadata()
    {
        if (_suppressEditorUpdates || _selectedSlotId is null)
        {
            return;
        }

        try
        {
            List<string> tags = ScratchDiskService.ParseTags(_slotTagsBox.Text);
            _scratchDisk.RenameSlot(_selectedSlotId, _slotNameBox.Text, tags);
            RebuildSlotList();
        }
        catch (Exception ex)
        {
            _errorText.Text = ex.Message;
            _errorBanner.Visibility = Visibility.Visible;
        }
    }

    private void CreateNewSlot()
    {
        try
        {
            int nextIndex = _scratchDisk.GetSlots().Count + 1;
            ScratchSlotInfo created = _scratchDisk.CreateSlot(
                name: $"Scratch {nextIndex}",
                initialText: string.Empty,
                tags: ["scratch"]);

            _selectedSlotId = created.Id;
            RefreshAll();
            _onActivity?.Invoke($"Scratch: {created.Name}");
        }
        catch (Exception ex)
        {
            _errorText.Text = ex.Message;
            _errorBanner.Visibility = Visibility.Visible;
        }
    }

    private void SaveCurrentBaseline()
    {
        if (_selectedSlotId is null) return;
        try
        {
            ScratchSlotInfo updated = _scratchDisk.SaveBaseline(_selectedSlotId);
            UpdateQuotaHeader();
            UpdateBaselineBadge(updated.HasUnsavedChanges);
            UpdateEditorStats(updated);
            RebuildSlotList();
            _context.Workbench.ShowNotification("Baseline Saved", $"Saved baseline for '{updated.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _errorText.Text = ex.Message;
            _errorBanner.Visibility = Visibility.Visible;
        }
    }

    private void RevertCurrentSlot()
    {
        if (_selectedSlotId is null) return;
        ScratchSlotInfo updated = _scratchDisk.RevertToBaseline(_selectedSlotId);
        LoadSelectedSlotIntoEditor();
        UpdateQuotaHeader();
        RebuildSlotList();
        _context.Workbench.ShowNotification("Reverted", $"Reverted '{updated.Name}' to saved baseline.", NotificationLevel.Info);
    }

    private void TogglePinCurrentSlot()
    {
        if (_selectedSlotId is null) return;
        ScratchSlotInfo updated = _scratchDisk.TogglePin(_selectedSlotId);
        UpdatePinButtonLabel(updated.IsPinned);
        RebuildSlotList();
    }

    private void DuplicateCurrentSlot()
    {
        if (_selectedSlotId is null) return;
        try
        {
            ScratchSlotInfo copy = _scratchDisk.DuplicateSlot(_selectedSlotId);
            _selectedSlotId = copy.Id;
            RefreshAll();
        }
        catch (Exception ex)
        {
            _errorText.Text = ex.Message;
            _errorBanner.Visibility = Visibility.Visible;
        }
    }

    private void DeleteCurrentSlot()
    {
        if (_selectedSlotId is null) return;
        if (_scratchDisk.DeleteSlot(_selectedSlotId))
        {
            _selectedSlotId = null;
            RefreshAll();
        }
    }

    private void PurgeUnpinnedSlots()
    {
        ScratchPurgeResult result = _scratchDisk.PurgeUnpinned();
        RefreshAll();
        string msg = result.PurgedCount == 0
            ? "No unpinned slots to purge."
            : $"Purged {result.PurgedCount} unpinned slot(s), freed {ScratchDiskService.FormatBytes(result.FreedBytes)}.";
        _context.Workbench.ShowNotification("Scratch Disk Purge", msg, NotificationLevel.Info);
    }

    private async Task ExportCurrentSlotAsync()
    {
        if (_selectedSlotId is null) return;
        ScratchSlotInfo? slot = _scratchDisk.GetSlot(_selectedSlotId);
        if (slot is null) return;

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = MakeSafeFileName(slot.Name)
        };
        picker.FileTypeChoices.Add("Plain Text", [".txt"]);
        picker.FileTypeChoices.Add("JSON", [".json"]);

        if (_context.MainWindowHandle != IntPtr.Zero)
        {
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
        }

        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null || string.IsNullOrWhiteSpace(file.Path))
        {
            return;
        }

        _scratchDisk.ExportSlot(slot.Id, file.Path);
        _context.Workbench.ShowNotification("Exported Scratch Slot", $"Saved to '{Path.GetFileName(file.Path)}'.", NotificationLevel.Success);
    }

    private void UpdatePinButtonLabel(bool isPinned)
    {
        if (_pinButton.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock tb)
        {
            tb.Text = isPinned ? "Unpin" : "Pin";
        }
    }

    private void UpdateBaselineBadge(bool hasUnsaved)
    {
        if (hasUnsaved)
        {
            _baselineStatusText.Text = "• Unsaved vs Baseline";
            _baselineStatusText.Foreground = UtilitiesTheme.WarningForeground(this);
            _baselineStatusBadge.Background = UtilitiesTheme.WarningBackground(this);
            _baselineStatusBadge.BorderBrush = UtilitiesTheme.WarningForeground(this);
        }
        else
        {
            _baselineStatusText.Text = "Saved";
            _baselineStatusText.Foreground = UtilitiesTheme.SuccessForeground(this);
            _baselineStatusBadge.Background = UtilitiesTheme.SuccessBackground(this);
            _baselineStatusBadge.BorderBrush = UtilitiesTheme.SuccessForeground(this);
        }

        _revertButton.IsEnabled = hasUnsaved;
        _saveBaselineButton.IsEnabled = hasUnsaved;
    }

    private void UpdateEditorStats(ScratchSlotInfo slot)
    {
        int lines = string.IsNullOrEmpty(slot.CurrentText)
            ? 0
            : slot.CurrentText.Split('\n').Length;
        _editorStatsText.Text =
            $"Chars: {slot.CurrentText.Length:N0}  ·  Lines: {lines:N0}  ·  Disk Size: {ScratchDiskService.FormatBytes(slot.ByteSize)}  ·  Updated: {slot.UpdatedUtc.ToLocalTime():g}";
    }

    private static string MakeSafeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "scratch-slot" : cleaned;
    }

    private void ApplyTheme()
    {
        _diskPathText.Foreground = UtilitiesTheme.SecondaryText(this);
        _quotaSummaryText.Foreground = UtilitiesTheme.PrimaryText(this);
        _editorStatsText.Foreground = UtilitiesTheme.SecondaryText(this);
        _errorBanner.Background = UtilitiesTheme.ErrorBackground(this);
        _errorText.Foreground = UtilitiesTheme.ErrorForeground(this);

        UpdateQuotaHeader();
        ScratchSlotInfo? current = _selectedSlotId is not null ? _scratchDisk.GetSlot(_selectedSlotId) : null;
        UpdateBaselineBadge(current?.HasUnsavedChanges == true);
        RebuildSlotList();
    }
}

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
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.PublishingStudio.UI;

public sealed class DesignReferencesPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly DesignReferenceStore _store;
    private readonly Action _onRefsChanged;

    private string? _selectedId;
    private bool _suppressEditor;

    private readonly TextBox _searchBox;
    private readonly ComboBox _categoryFilter;
    private readonly ComboBox _tagFilter;
    private readonly CheckBox _favoritesOnlyCheck;
    private readonly StackPanel _listPanel;

    private readonly TextBox _titleBox;
    private readonly TextBox _urlBox;
    private readonly TextBox _categoryBox;
    private readonly TextBox _tagsBox;
    private readonly TextBox _notesBox;
    private readonly CheckBox _favoriteCheck;
    private Border? _listCard;
    private Border? _editorCard;
    private TextBlock? _detailsHeader;

    public DesignReferencesPanel(IExtensionContext context, DesignReferenceStore store, Action onRefsChanged)
    {
        _context = context;
        _store = store;
        _onRefsChanged = onRefsChanged;

        _selectedId = _store.Items.FirstOrDefault()?.Id;

        _searchBox = new TextBox { PlaceholderText = "Search title, URL, notes, tags...", Width = 220 };
        _categoryFilter = new ComboBox { Width = 150 };
        _tagFilter = new ComboBox { Width = 130 };
        _favoritesOnlyCheck = new CheckBox { Content = "Favorites", VerticalAlignment = VerticalAlignment.Center };
        _listPanel = new StackPanel { Spacing = 6 };

        _titleBox = new TextBox { PlaceholderText = "Reference title..." };
        _urlBox = new TextBox { PlaceholderText = "https://..." };
        _categoryBox = new TextBox { PlaceholderText = "Category..." };
        _tagsBox = new TextBox { PlaceholderText = "Comma-separated tags (e.g. winui, tokens)" };
        _notesBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "Notes, guidelines, key takeaways...",
            MinHeight = 140
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_notesBox, ScrollBarVisibility.Auto);
        _favoriteCheck = new CheckBox { Content = "Favorite" };

        WireEvents();
        BuildLayout();
        RefreshFacets();
        RenderList();
        LoadSelectedIntoEditor();

        Loaded += (_, _) =>
        {
            ApplyTheme();
            RefreshFacets();
            RenderList();
            LoadSelectedIntoEditor();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            RenderList();
        };
    }

    private void WireEvents()
    {
        _searchBox.TextChanged += (_, _) => RenderList();
        _categoryFilter.SelectionChanged += (_, _) => RenderList();
        _tagFilter.SelectionChanged += (_, _) => RenderList();
        _favoritesOnlyCheck.Checked += (_, _) => RenderList();
        _favoritesOnlyCheck.Unchecked += (_, _) => RenderList();
    }

    private void BuildLayout()
    {
        var root = new Grid { RowSpacing = 8, Padding = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        filters.Children.Add(_searchBox);

        Button findNextBtn = PublishingStudioTheme.MakeIconTextButton("\uE721", "Find Next");
        findNextBtn.Click += (_, _) =>
        {
            DesignReference? next = _store.FindNext(_searchBox.Text, _selectedId);
            if (next is not null)
            {
                _selectedId = next.Id;
                RenderList();
                LoadSelectedIntoEditor();
            }
        };
        filters.Children.Add(findNextBtn);
        filters.Children.Add(_categoryFilter);
        filters.Children.Add(_tagFilter);
        filters.Children.Add(_favoritesOnlyCheck);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button addBtn = PublishingStudioTheme.MakeIconTextButton("\uE710", "New Ref", accent: true);
        addBtn.Click += (_, _) =>
        {
            DesignReference added = _store.Add("New Reference", "https://", "", "General", Array.Empty<string>());
            _selectedId = added.Id;
            RefreshFacets();
            RenderList();
            LoadSelectedIntoEditor();
            _onRefsChanged();
        };

        Button saveBtn = PublishingStudioTheme.MakeIconTextButton("\uE74E", "Save");
        saveBtn.Click += async (_, _) => await SaveLibraryAsync(saveAs: false);

        Button saveAsBtn = PublishingStudioTheme.MakeIconTextButton("\uE792", "Save As");
        saveAsBtn.Click += async (_, _) => await SaveLibraryAsync(saveAs: true);

        Button importBtn = PublishingStudioTheme.MakeIconTextButton("\uE8B5", "Import");
        importBtn.Click += async (_, _) => await ImportLibraryAsync();

        actions.Children.Add(addBtn);
        actions.Children.Add(saveBtn);
        actions.Children.Add(saveAsBtn);
        actions.Children.Add(importBtn);

        Grid.SetColumn(actions, 1);
        toolbar.Children.Add(filters);
        toolbar.Children.Add(actions);
        root.Children.Add(toolbar);

        // Split: Cards list (left) | Detail Editor (right)
        var split = new Grid { ColumnSpacing = 10 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var listCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8)
        };
        _listCard = listCard;
        listCard.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _listPanel
        };
        split.Children.Add(listCard);

        var editorCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12)
        };
        _editorCard = editorCard;

        var editorStack = new StackPanel { Spacing = 8 };
        _detailsHeader = PublishingStudioTheme.MakeSectionHeader(this, "REFERENCE DETAILS");
        editorStack.Children.Add(_detailsHeader);
        editorStack.Children.Add(_titleBox);

        var urlRow = new Grid { ColumnSpacing = 6 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        urlRow.Children.Add(_urlBox);
        Button openLinkBtn = PublishingStudioTheme.MakeIconTextButton("\uE8A7", "Open Link", accent: true);
        openLinkBtn.Click += async (_, _) => await OpenSelectedUrlAsync();
        Grid.SetColumn(openLinkBtn, 1);
        urlRow.Children.Add(openLinkBtn);
        editorStack.Children.Add(urlRow);

        var metaRow = new Grid { ColumnSpacing = 8 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        metaRow.Children.Add(_categoryBox);
        Grid.SetColumn(_tagsBox, 1);
        metaRow.Children.Add(_tagsBox);
        editorStack.Children.Add(metaRow);

        editorStack.Children.Add(_favoriteCheck);
        editorStack.Children.Add(_notesBox);

        var editorButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button applyBtn = PublishingStudioTheme.MakeIconTextButton("\uE73E", "Save Changes", accent: true);
        applyBtn.Click += (_, _) => ApplyEditorChanges();

        Button deleteBtn = PublishingStudioTheme.MakeIconTextButton("\uE74D", "Delete");
        deleteBtn.Click += (_, _) =>
        {
            if (_selectedId is not null && _store.Remove(_selectedId))
            {
                _selectedId = _store.Items.FirstOrDefault()?.Id;
                RefreshFacets();
                RenderList();
                LoadSelectedIntoEditor();
                _onRefsChanged();
            }
        };

        editorButtons.Children.Add(applyBtn);
        editorButtons.Children.Add(deleteBtn);
        editorStack.Children.Add(editorButtons);

        editorCard.Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = editorStack
        };
        Grid.SetColumn(editorCard, 1);
        split.Children.Add(editorCard);

        Grid.SetRow(split, 1);
        root.Children.Add(split);
        Content = root;
    }

    private void ApplyTheme()
    {
        var cardBg = PublishingStudioTheme.CardBackground(this);
        var cardBorder = PublishingStudioTheme.CardBorder(this);
        if (_listCard is not null)
        {
            _listCard.Background = cardBg;
            _listCard.BorderBrush = cardBorder;
        }
        if (_editorCard is not null)
        {
            _editorCard.Background = cardBg;
            _editorCard.BorderBrush = cardBorder;
        }
        if (_detailsHeader is not null)
        {
            _detailsHeader.Foreground = PublishingStudioTheme.SecondaryText(this);
        }
    }

    private void RefreshFacets()
    {
        string? prevCat = _categoryFilter.SelectedItem as string;
        _categoryFilter.Items.Clear();
        _categoryFilter.Items.Add("All");
        foreach (string cat in _store.GetCategories()) _categoryFilter.Items.Add(cat);
        _categoryFilter.SelectedItem = prevCat is not null && _categoryFilter.Items.Contains(prevCat) ? prevCat : "All";

        string? prevTag = _tagFilter.SelectedItem as string;
        _tagFilter.Items.Clear();
        _tagFilter.Items.Add("All");
        foreach (string tag in _store.GetTags()) _tagFilter.Items.Add(tag);
        _tagFilter.SelectedItem = prevTag is not null && _tagFilter.Items.Contains(prevTag) ? prevTag : "All";
    }

    private void RenderList()
    {
        _listPanel.Children.Clear();
        string? cat = _categoryFilter.SelectedItem as string;
        string? tag = _tagFilter.SelectedItem as string;
        bool favOnly = _favoritesOnlyCheck.IsChecked == true;

        IReadOnlyList<DesignReference> filtered = _store.Search(_searchBox.Text, cat, tag, favOnly);
        if (filtered.Count == 0)
        {
            _listPanel.Children.Add(new TextBlock
            {
                Text = "No matching references.",
                Foreground = PublishingStudioTheme.SecondaryText(this),
                Margin = new Thickness(6)
            });
            return;
        }

        foreach (DesignReference item in filtered)
        {
            bool selected = string.Equals(item.Id, _selectedId, StringComparison.Ordinal);
            var card = new Border
            {
                Background = selected ? PublishingStudioTheme.SelectedRowBackground(this) : PublishingStudioTheme.SubtleSurface(this),
                BorderBrush = selected ? PublishingStudioTheme.AccentBrush(this) : PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };

            var stack = new StackPanel { Spacing = 4 };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            top.Children.Add(new TextBlock
            {
                Text = (item.IsFavorite ? "★ " : string.Empty) + item.Title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var catBadge = PublishingStudioTheme.MakeBadge(this, item.Category);
            Grid.SetColumn(catBadge, 1);
            top.Children.Add(catBadge);

            stack.Children.Add(top);
            stack.Children.Add(new TextBlock
            {
                Text = item.Url,
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.AccentText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(item.Notes))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Notes,
                    FontSize = 11.5,
                    Foreground = PublishingStudioTheme.SecondaryText(this),
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (item.Tags.Count > 0)
            {
                var tagsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                foreach (string t in item.Tags.Take(5))
                {
                    tagsRow.Children.Add(PublishingStudioTheme.MakeBadge(this, $"#{t}"));
                }
                stack.Children.Add(tagsRow);
            }

            var btn = new Button
            {
                Content = card,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                Background = null,
                BorderThickness = new Thickness(0)
            };
            card.Child = stack;
            string id = item.Id;
            btn.Click += (_, _) =>
            {
                _selectedId = id;
                RenderList();
                LoadSelectedIntoEditor();
            };
            _listPanel.Children.Add(btn);
        }
    }

    private void LoadSelectedIntoEditor()
    {
        DesignReference? item = _store.Items.FirstOrDefault(r => string.Equals(r.Id, _selectedId, StringComparison.Ordinal));
        _suppressEditor = true;
        try
        {
            bool enabled = item is not null;
            _titleBox.IsEnabled = enabled;
            _urlBox.IsEnabled = enabled;
            _categoryBox.IsEnabled = enabled;
            _tagsBox.IsEnabled = enabled;
            _notesBox.IsEnabled = enabled;
            _favoriteCheck.IsEnabled = enabled;

            if (item is null)
            {
                _titleBox.Text = string.Empty;
                _urlBox.Text = string.Empty;
                _categoryBox.Text = string.Empty;
                _tagsBox.Text = string.Empty;
                _notesBox.Text = string.Empty;
                _favoriteCheck.IsChecked = false;
            }
            else
            {
                _titleBox.Text = item.Title;
                _urlBox.Text = item.Url;
                _categoryBox.Text = item.Category;
                _tagsBox.Text = string.Join(", ", item.Tags);
                _notesBox.Text = item.Notes;
                _favoriteCheck.IsChecked = item.IsFavorite;
            }
        }
        finally
        {
            _suppressEditor = false;
        }
    }

    private void ApplyEditorChanges()
    {
        if (_suppressEditor || string.IsNullOrEmpty(_selectedId)) return;

        string[] tags = _tagsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (_store.Update(
                _selectedId,
                _titleBox.Text,
                _urlBox.Text,
                _notesBox.Text,
                _categoryBox.Text,
                tags,
                _favoriteCheck.IsChecked == true))
        {
            RefreshFacets();
            RenderList();
            _context.Workbench.ShowNotification("Reference Updated", $"Updated '{_titleBox.Text}'.", NotificationLevel.Info);
        }
    }

    private async Task OpenSelectedUrlAsync()
    {
        string rawUrl = _urlBox.Text.Trim();
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _context.Workbench.ShowNotification("Invalid URL", "Please enter a valid http:// or https:// URL.", NotificationLevel.Warning);
            return;
        }

        if (_context.Commands.HasCommand("utilitiesHub.openWebViewer"))
        {
            await _context.Commands.ExecuteCommandAsync("utilitiesHub.openWebViewer", rawUrl);
        }
        else
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

    private async Task SaveLibraryAsync(bool saveAs)
    {
        try
        {
            string? path = _store.CurrentFilePath;
            if (saveAs || string.IsNullOrEmpty(path))
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = "design-references"
                };
                picker.FileTypeChoices.Add("JSON Library", new List<string> { ".json" });
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

                StorageFile? file = await picker.PickSaveFileAsync();
                if (file is null) return;
                path = file.Path;
            }

            _store.SaveToFile(path);
            _context.Workbench.ShowNotification("Library Saved", $"Saved {_store.Items.Count} references to '{Path.GetFileName(path)}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task ImportLibraryAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".md");
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null) return;

            int count = file.FileType.Equals(".md", StringComparison.OrdinalIgnoreCase)
                ? _store.ImportFromMarkdown(File.ReadAllText(file.Path, Encoding.UTF8))
                : _store.ImportFromJsonFile(file.Path);

            RefreshFacets();
            RenderList();
            _onRefsChanged();
            _context.Workbench.ShowNotification("Import Complete", $"Imported {count} new references.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Import Failed", ex.Message, NotificationLevel.Error);
        }
    }
}

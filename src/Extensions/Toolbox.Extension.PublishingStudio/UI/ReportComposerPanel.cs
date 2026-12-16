using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Toolbox.Contracts;
using Toolbox.Extension.PublishingStudio.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace Toolbox.Extension.PublishingStudio.UI;

public sealed class ReportComposerPanel : UserControl
{
    private readonly IExtensionContext _context;
    private readonly ReportStore _reportStore;
    private readonly Action _onReportsChanged;

    private ReportDocument _doc;
    private int _selectedSectionIndex;
    private bool _suppressEditorEvents;

    private readonly TextBox _titleBox;
    private readonly TextBox _authorBox;
    private readonly Border _dirtyBadge;
    private readonly TextBlock _dirtyBadgeText;
    private readonly StackPanel _outlineList;
    private readonly TextBox _sectionHeadingBox;
    private readonly ComboBox _sectionLevelCombo;
    private readonly TextBox _sectionBodyBox;
    private readonly StackPanel _previewPanel;
    private readonly StackPanel _refsListPanel;
    private readonly TextBox _refIdBox;
    private readonly TextBox _refLabelBox;
    private readonly TextBox _refUrlBox;
    private readonly TextBox _refCitationBox;
    private readonly Button _openInMdStudioBtn;
    private Border? _outlineCard;
    private Border? _editorCard;
    private Border? _previewCard;
    private Border? _refsCard;
    private TextBlock? _refsHeader;

    public ReportComposerPanel(IExtensionContext context, ReportStore reportStore, Action onReportsChanged)
    {
        _context = context;
        _reportStore = reportStore;
        _onReportsChanged = onReportsChanged;

        _doc = ReportComposerService.CreateFromTemplate(ReportTemplateKind.DesignDoc);
        _selectedSectionIndex = 0;

        _titleBox = new TextBox { PlaceholderText = "Report title...", MinWidth = 220 };
        _authorBox = new TextBox { PlaceholderText = "Author...", Width = 150 };
        _dirtyBadgeText = new TextBlock { Text = "• Unsaved", FontSize = 11, FontWeight = FontWeights.SemiBold };
        _dirtyBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _dirtyBadgeText
        };

        _outlineList = new StackPanel { Spacing = 4 };
        _sectionHeadingBox = new TextBox { PlaceholderText = "Section heading..." };
        _sectionLevelCombo = new ComboBox { Width = 78 };
        for (int lvl = 1; lvl <= 6; lvl++)
        {
            _sectionLevelCombo.Items.Add($"H{lvl}");
        }
        _sectionLevelCombo.SelectedIndex = 1;

        _sectionBodyBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = PublishingStudioTheme.MonospaceFont,
            FontSize = 13,
            PlaceholderText = "Write section Markdown here... Use [ref:id] to cite a reference."
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_sectionBodyBox, ScrollBarVisibility.Auto);

        _previewPanel = new StackPanel { Spacing = 8 };
        _refsListPanel = new StackPanel { Spacing = 4 };
        _refIdBox = new TextBox { PlaceholderText = "id (e.g. fluent2)", Width = 110 };
        _refLabelBox = new TextBox { PlaceholderText = "Label", Width = 130 };
        _refUrlBox = new TextBox { PlaceholderText = "https://...", MinWidth = 140 };
        _refCitationBox = new TextBox { PlaceholderText = "Citation note", MinWidth = 140 };

        _openInMdStudioBtn = PublishingStudioTheme.MakeIconTextButton("\uE70F", "Open in Markdown Studio", tooltip: "Open exported .md in Markdown Studio");
        _openInMdStudioBtn.Click += async (_, _) => await OpenInMarkdownStudioAsync();

        var saveShortcut = new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control };
        saveShortcut.Invoked += (_, args) =>
        {
            args.Handled = true;
            SaveCurrentReport();
        };
        KeyboardAccelerators.Add(saveShortcut);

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

    public void LoadTemplate(ReportTemplateKind kind)
    {
        _doc = ReportComposerService.CreateFromTemplate(kind);
        _selectedSectionIndex = 0;
        RenderAll();
    }

    public void LoadReportFromPath(string filePath)
    {
        try
        {
            _doc = _reportStore.LoadReport(filePath);
            _selectedSectionIndex = 0;
            RenderAll();
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Load Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public void AddGeneratedSection(string heading, string markdownBody)
    {
        ReportComposerService.AddSection(_doc, heading, level: 2, body: markdownBody);
        _selectedSectionIndex = _doc.Sections.Count - 1;
        RenderAll();
    }

    private void WireEvents()
    {
        _titleBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents) return;
            _doc.Title = _titleBox.Text;
            _doc.UpdatedUtc = DateTime.UtcNow;
            UpdateDirtyBadge();
            RenderPreview();
        };

        _authorBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents) return;
            _doc.Author = _authorBox.Text;
            _doc.UpdatedUtc = DateTime.UtcNow;
            UpdateDirtyBadge();
            RenderPreview();
        };

        _sectionHeadingBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedSectionIndex < 0 || _selectedSectionIndex >= _doc.Sections.Count) return;
            _doc.Sections[_selectedSectionIndex].Heading = _sectionHeadingBox.Text;
            _doc.UpdatedUtc = DateTime.UtcNow;
            UpdateDirtyBadge();
            RenderOutline();
            RenderPreview();
        };

        _sectionLevelCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedSectionIndex < 0 || _selectedSectionIndex >= _doc.Sections.Count) return;
            _doc.Sections[_selectedSectionIndex].Level = _sectionLevelCombo.SelectedIndex + 1;
            _doc.UpdatedUtc = DateTime.UtcNow;
            UpdateDirtyBadge();
            RenderOutline();
            RenderPreview();
        };

        _sectionBodyBox.TextChanged += (_, _) =>
        {
            if (_suppressEditorEvents || _selectedSectionIndex < 0 || _selectedSectionIndex >= _doc.Sections.Count) return;
            _doc.Sections[_selectedSectionIndex].Body = _sectionBodyBox.Text;
            _doc.UpdatedUtc = DateTime.UtcNow;
            UpdateDirtyBadge();
            RenderPreview();
        };
    }

    private void BuildLayout()
    {
        var root = new Grid { RowSpacing = 8, Padding = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Top toolbar
        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        leftMeta.Children.Add(_titleBox);
        leftMeta.Children.Add(_authorBox);
        leftMeta.Children.Add(_dirtyBadge);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var templateCombo = new ComboBox { PlaceholderText = "New Template...", Width = 148 };
        templateCombo.Items.Add("Design Doc");
        templateCombo.Items.Add("ADR");
        templateCombo.Items.Add("Incident Postmortem");
        templateCombo.Items.Add("Blank Report");
        templateCombo.SelectionChanged += (_, _) =>
        {
            if (templateCombo.SelectedIndex < 0) return;
            ReportTemplateKind kind = templateCombo.SelectedIndex switch
            {
                0 => ReportTemplateKind.DesignDoc,
                1 => ReportTemplateKind.Adr,
                2 => ReportTemplateKind.IncidentPostmortem,
                _ => ReportTemplateKind.Blank
            };
            LoadTemplate(kind);
            templateCombo.SelectedIndex = -1;
        };

        Button saveBtn = PublishingStudioTheme.MakeIconTextButton("\uE74E", "Save", accent: true, tooltip: "Save report (Ctrl+S)");
        saveBtn.Click += (_, _) => SaveCurrentReport();

        Button exportMdBtn = PublishingStudioTheme.MakeIconTextButton("\uE8A5", "Export .md");
        exportMdBtn.Click += async (_, _) => await ExportMarkdownAsync();

        Button exportHtmlBtn = PublishingStudioTheme.MakeIconTextButton("\uE774", "Export .html");
        exportHtmlBtn.Click += async (_, _) => await ExportHtmlAsync();

        rightActions.Children.Add(templateCombo);
        rightActions.Children.Add(saveBtn);
        rightActions.Children.Add(exportMdBtn);
        rightActions.Children.Add(exportHtmlBtn);
        rightActions.Children.Add(_openInMdStudioBtn);

        Grid.SetColumn(rightActions, 1);
        toolbar.Children.Add(leftMeta);
        toolbar.Children.Add(rightActions);
        root.Children.Add(toolbar);

        // Main 3-column workspace: Outline | Editor | Preview
        var bodyGrid = new Grid { ColumnSpacing = 10 };
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: Outline
        var outlineCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8)
        };
        _outlineCard = outlineCard;
        var outlineGrid = new Grid { RowSpacing = 6 };
        outlineGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outlineGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var outlineToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button addSecBtn = PublishingStudioTheme.MakeIconButton("\uE710", "Add Section");
        addSecBtn.Click += (_, _) =>
        {
            ReportComposerService.AddSection(_doc, "New Section");
            _selectedSectionIndex = _doc.Sections.Count - 1;
            RenderAll();
        };
        Button upBtn = PublishingStudioTheme.MakeIconButton("\uE74A", "Move Up");
        upBtn.Click += (_, _) =>
        {
            if (ReportComposerService.MoveSectionUp(_doc, _selectedSectionIndex))
            {
                _selectedSectionIndex--;
                RenderAll();
            }
        };
        Button downBtn = PublishingStudioTheme.MakeIconButton("\uE74B", "Move Down");
        downBtn.Click += (_, _) =>
        {
            if (ReportComposerService.MoveSectionDown(_doc, _selectedSectionIndex))
            {
                _selectedSectionIndex++;
                RenderAll();
            }
        };
        Button mergeBtn = PublishingStudioTheme.MakeIconButton("\uE8AB", "Merge with Next Section");
        mergeBtn.Click += (_, _) =>
        {
            if (ReportComposerService.MergeWithNextSection(_doc, _selectedSectionIndex))
            {
                RenderAll();
            }
        };
        Button dupBtn = PublishingStudioTheme.MakeIconButton("\uE8C8", "Duplicate Section");
        dupBtn.Click += (_, _) =>
        {
            if (ReportComposerService.DuplicateSection(_doc, _selectedSectionIndex) is not null)
            {
                _selectedSectionIndex++;
                RenderAll();
            }
        };
        Button delBtn = PublishingStudioTheme.MakeIconButton("\uE74D", "Delete Section");
        delBtn.Click += (_, _) =>
        {
            if (ReportComposerService.RemoveSection(_doc, _selectedSectionIndex))
            {
                _selectedSectionIndex = Math.Clamp(_selectedSectionIndex, 0, Math.Max(0, _doc.Sections.Count - 1));
                RenderAll();
            }
        };

        outlineToolbar.Children.Add(addSecBtn);
        outlineToolbar.Children.Add(upBtn);
        outlineToolbar.Children.Add(downBtn);
        outlineToolbar.Children.Add(mergeBtn);
        outlineToolbar.Children.Add(dupBtn);
        outlineToolbar.Children.Add(delBtn);

        var outlineScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _outlineList
        };
        Grid.SetRow(outlineScroll, 1);
        outlineGrid.Children.Add(outlineToolbar);
        outlineGrid.Children.Add(outlineScroll);
        outlineCard.Child = outlineGrid;
        bodyGrid.Children.Add(outlineCard);

        // Center: Section Editor
        var editorCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10)
        };
        _editorCard = editorCard;
        var editorGrid = new Grid { RowSpacing = 8 };
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var secHeaderGrid = new Grid { ColumnSpacing = 8 };
        secHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        secHeaderGrid.Children.Add(_sectionHeadingBox);
        Grid.SetColumn(_sectionLevelCombo, 1);
        secHeaderGrid.Children.Add(_sectionLevelCombo);

        Grid.SetRow(_sectionBodyBox, 1);
        editorGrid.Children.Add(secHeaderGrid);
        editorGrid.Children.Add(_sectionBodyBox);
        editorCard.Child = editorGrid;
        Grid.SetColumn(editorCard, 1);
        bodyGrid.Children.Add(editorCard);

        // Right: Live Preview (TOC + Sections + Footnotes)
        var previewCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12)
        };
        _previewCard = previewCard;
        var previewScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _previewPanel
        };
        previewCard.Child = previewScroll;
        Grid.SetColumn(previewCard, 2);
        bodyGrid.Children.Add(previewCard);

        Grid.SetRow(bodyGrid, 1);
        root.Children.Add(bodyGrid);

        // Bottom: References Manager
        var refsCard = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8)
        };
        _refsCard = refsCard;
        var refsStack = new StackPanel { Spacing = 6 };
        _refsHeader = PublishingStudioTheme.MakeSectionHeader(this, "REFERENCES & CITATIONS ([ref:id])");
        refsStack.Children.Add(_refsHeader);

        var refInputRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button addRefBtn = PublishingStudioTheme.MakeIconTextButton("\uE710", "Add / Update Ref");
        addRefBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_refIdBox.Text)) return;
            ReportComposerService.AddOrUpdateReference(_doc, new ReportReference
            {
                Id = _refIdBox.Text.Trim(),
                Label = _refLabelBox.Text.Trim(),
                Url = _refUrlBox.Text.Trim(),
                CitationText = _refCitationBox.Text.Trim()
            });
            _refIdBox.Text = string.Empty;
            _refLabelBox.Text = string.Empty;
            _refUrlBox.Text = string.Empty;
            _refCitationBox.Text = string.Empty;
            RenderAll();
        };
        refInputRow.Children.Add(_refIdBox);
        refInputRow.Children.Add(_refLabelBox);
        refInputRow.Children.Add(_refUrlBox);
        refInputRow.Children.Add(_refCitationBox);
        refInputRow.Children.Add(addRefBtn);

        refsStack.Children.Add(refInputRow);
        refsStack.Children.Add(_refsListPanel);
        refsCard.Child = refsStack;
        Grid.SetRow(refsCard, 2);
        root.Children.Add(refsCard);

        Content = root;
    }

    private void ApplyTheme()
    {
        var cardBg = PublishingStudioTheme.CardBackground(this);
        var cardBorder = PublishingStudioTheme.CardBorder(this);
        foreach (Border? card in new[] { _outlineCard, _editorCard, _previewCard, _refsCard })
        {
            if (card is not null)
            {
                card.Background = cardBg;
                card.BorderBrush = cardBorder;
            }
        }
        if (_refsHeader is not null)
        {
            _refsHeader.Foreground = PublishingStudioTheme.SecondaryText(this);
        }
    }

    private void RenderAll()
    {
        _suppressEditorEvents = true;
        try
        {
            _titleBox.Text = _doc.Title;
            _authorBox.Text = _doc.Author;

            if (_doc.Sections.Count == 0)
            {
                _selectedSectionIndex = -1;
                _sectionHeadingBox.Text = string.Empty;
                _sectionBodyBox.Text = string.Empty;
                _sectionHeadingBox.IsEnabled = false;
                _sectionBodyBox.IsEnabled = false;
            }
            else
            {
                _selectedSectionIndex = Math.Clamp(_selectedSectionIndex, 0, _doc.Sections.Count - 1);
                ReportSection sec = _doc.Sections[_selectedSectionIndex];
                _sectionHeadingBox.IsEnabled = true;
                _sectionBodyBox.IsEnabled = true;
                _sectionHeadingBox.Text = sec.Heading;
                _sectionLevelCombo.SelectedIndex = Math.Clamp(sec.Level - 1, 0, 5);
                _sectionBodyBox.Text = sec.Body;
            }
        }
        finally
        {
            _suppressEditorEvents = false;
        }

        UpdateDirtyBadge();
        RenderOutline();
        RenderPreview();
        RenderReferences();
    }

    private void UpdateDirtyBadge()
    {
        bool dirty = ReportComposerService.IsDirty(_doc);
        if (dirty)
        {
            _dirtyBadgeText.Text = "• Modified";
            _dirtyBadgeText.Foreground = PublishingStudioTheme.WarningForeground(this);
            _dirtyBadge.Background = PublishingStudioTheme.WarningBackground(this);
        }
        else
        {
            _dirtyBadgeText.Text = "✓ Saved";
            _dirtyBadgeText.Foreground = PublishingStudioTheme.SuccessForeground(this);
            _dirtyBadge.Background = PublishingStudioTheme.SuccessBackground(this);
        }
    }

    private void RenderOutline()
    {
        _outlineList.Children.Clear();
        for (int i = 0; i < _doc.Sections.Count; i++)
        {
            int idx = i;
            ReportSection sec = _doc.Sections[i];
            bool selected = idx == _selectedSectionIndex;

            var row = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Background = selected ? PublishingStudioTheme.SelectedRowBackground(this) : PublishingStudioTheme.SubtleSurface(this),
                BorderBrush = selected ? PublishingStudioTheme.AccentBrush(this) : PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                Content = new TextBlock
                {
                    Text = $"{new string('#', Math.Clamp(sec.Level, 1, 6))} {sec.Heading}",
                    FontSize = 12,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            row.Click += (_, _) =>
            {
                _selectedSectionIndex = idx;
                RenderAll();
            };
            _outlineList.Children.Add(row);
        }
    }

    private void RenderPreview()
    {
        _previewPanel.Children.Clear();

        _previewPanel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(_doc.Title) ? "Untitled Report" : _doc.Title,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(_doc.Author))
        {
            _previewPanel.Children.Add(new TextBlock
            {
                Text = $"By {_doc.Author}",
                FontSize = 12,
                Foreground = PublishingStudioTheme.SecondaryText(this)
            });
        }

        IReadOnlyList<TocEntry> toc = ReportComposerService.BuildTableOfContents(_doc);
        if (toc.Count > 0)
        {
            var tocBox = new Border
            {
                Background = PublishingStudioTheme.SubtleSurface(this),
                BorderBrush = PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8)
            };
            var tocStack = new StackPanel { Spacing = 2 };
            tocStack.Children.Add(new TextBlock
            {
                Text = "Table of Contents",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            });
            foreach (TocEntry entry in toc)
            {
                tocStack.Children.Add(new TextBlock
                {
                    Text = $"• {entry.Heading}",
                    FontSize = 11.5,
                    Margin = new Thickness(Math.Max(0, entry.Level - 2) * 10, 0, 0, 0),
                    Foreground = PublishingStudioTheme.AccentText(this)
                });
            }
            tocBox.Child = tocStack;
            _previewPanel.Children.Add(tocBox);
        }

        var orderedFootnotes = new List<(int Number, ReportReference Reference)>();
        foreach (ReportSection sec in _doc.Sections)
        {
            _previewPanel.Children.Add(new TextBlock
            {
                Text = sec.Heading,
                FontSize = Math.Max(13, 19 - sec.Level),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            string resolved = ReportComposerService.ResolveCitationsForMarkdown(sec.Body, _doc.References, orderedFootnotes);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                _previewPanel.Children.Add(new TextBlock
                {
                    Text = resolved,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = PublishingStudioTheme.PrimaryText(this)
                });
            }
        }

        if (orderedFootnotes.Count > 0)
        {
            var fnStack = new StackPanel
            {
                Spacing = 2,
                Margin = new Thickness(0, 8, 0, 0)
            };
            fnStack.Children.Add(new TextBlock
            {
                Text = "References",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            });
            foreach ((int num, ReportReference r) in orderedFootnotes)
            {
                fnStack.Children.Add(new TextBlock
                {
                    Text = $"[{num}] {r.Label} {(string.IsNullOrWhiteSpace(r.CitationText) ? "" : "— " + r.CitationText)} {(string.IsNullOrWhiteSpace(r.Url) ? "" : $"({r.Url})")}",
                    FontSize = 11.5,
                    Foreground = PublishingStudioTheme.SecondaryText(this),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            _previewPanel.Children.Add(fnStack);
        }
    }

    private void RenderReferences()
    {
        _refsListPanel.Children.Clear();
        if (_doc.References.Count == 0)
        {
            _refsListPanel.Children.Add(new TextBlock
            {
                Text = "No references added. Add one above and cite with [ref:id].",
                FontSize = 11.5,
                Foreground = PublishingStudioTheme.SecondaryText(this)
            });
            return;
        }

        var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (ReportReference r in _doc.References)
        {
            string id = r.Id;
            var pill = new Border
            {
                Background = PublishingStudioTheme.SubtleSurface(this),
                BorderBrush = PublishingStudioTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3, 6, 3)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = $"[ref:{r.Id}] {r.Label}",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            var insertBtn = PublishingStudioTheme.MakeIconButton("\uE8AC", "Insert citation into active section", 22);
            insertBtn.Click += (_, _) =>
            {
                if (_selectedSectionIndex >= 0 && _selectedSectionIndex < _doc.Sections.Count)
                {
                    _sectionBodyBox.Text = string.IsNullOrEmpty(_sectionBodyBox.Text)
                        ? $"[ref:{id}]"
                        : $"{_sectionBodyBox.Text} [ref:{id}]";
                }
            };
            var delBtn = PublishingStudioTheme.MakeIconButton("\uE711", "Remove reference", 22);
            delBtn.Click += (_, _) =>
            {
                ReportComposerService.RemoveReference(_doc, id);
                RenderAll();
            };
            row.Children.Add(insertBtn);
            row.Children.Add(delBtn);
            pill.Child = row;
            wrap.Children.Add(pill);
        }
        _refsListPanel.Children.Add(wrap);
    }

    private void SaveCurrentReport()
    {
        try
        {
            _reportStore.SaveReport(_doc);
            UpdateDirtyBadge();
            _onReportsChanged();
            _context.Workbench.ShowNotification("Report Saved", $"Saved '{_doc.Title}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task<string?> ExportMarkdownAsync()
    {
        try
        {
            string md = ReportComposerService.ExportMarkdown(_doc);
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_doc.Title)
            };
            picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return null;

            string? baseline = string.Equals(_doc.LastExportedMarkdownPath, file.Path, StringComparison.OrdinalIgnoreCase)
                ? _doc.LastExportedMarkdownHash
                : null;

            string hash = ReportComposerService.SafeExportToFile(file.Path, md, baseline, allowOverwriteCollision: true);
            _doc.LastExportedMarkdownPath = file.Path;
            _doc.LastExportedMarkdownHash = hash;

            _context.Workbench.ShowNotification("Exported Markdown", $"Exported to '{file.Name}'.", NotificationLevel.Success);
            return file.Path;
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
            return null;
        }
    }

    private async Task ExportHtmlAsync()
    {
        try
        {
            string html = ReportComposerService.ExportHtml(_doc);
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = SanitizeFileName(_doc.Title)
            };
            picker.FileTypeChoices.Add("HTML Document", new List<string> { ".html" });
            InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;

            string? baseline = string.Equals(_doc.LastExportedHtmlPath, file.Path, StringComparison.OrdinalIgnoreCase)
                ? _doc.LastExportedHtmlHash
                : null;

            string hash = ReportComposerService.SafeExportToFile(file.Path, html, baseline, allowOverwriteCollision: true);
            _doc.LastExportedHtmlPath = file.Path;
            _doc.LastExportedHtmlHash = hash;

            _context.Workbench.ShowNotification("Exported HTML", $"Exported to '{file.Name}'.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Workbench.ShowNotification("Export Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task OpenInMarkdownStudioAsync()
    {
        string? mdPath = _doc.LastExportedMarkdownPath;
        if (string.IsNullOrEmpty(mdPath) || !File.Exists(mdPath))
        {
            mdPath = Path.Combine(
                Path.GetTempPath(),
                $"{SanitizeFileName(_doc.Title)}_{_doc.Id}.md");
            string md = ReportComposerService.ExportMarkdown(_doc);
            string hash = ReportComposerService.SafeExportToFile(mdPath, md, null, allowOverwriteCollision: true);
            _doc.LastExportedMarkdownPath = mdPath;
            _doc.LastExportedMarkdownHash = hash;
        }

        if (_context.Commands.HasCommand("markdownStudio.openFile"))
        {
            await _context.Commands.ExecuteCommandAsync("markdownStudio.openFile", mdPath);
        }
        else
        {
            _context.Workbench.ShowNotification(
                "Markdown Studio Unavailable",
                $"Exported to '{mdPath}', but 'markdownStudio.openFile' is not registered.",
                NotificationLevel.Warning);
        }
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = string.Concat((name ?? "report").Select(c => invalid.Contains(c) ? '_' : c)).Trim();
        return string.IsNullOrEmpty(cleaned) ? "report" : cleaned;
    }
}

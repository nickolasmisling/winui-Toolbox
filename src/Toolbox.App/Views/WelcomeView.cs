using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.App.Services;
using Toolbox.Contracts;

namespace Toolbox.App.Views;

internal sealed class WelcomeView : UserControl
{
    private readonly Func<IReadOnlyList<ExtensionDescriptor>> _getExtensions;
    private readonly Func<IReadOnlyList<ActivityBarContribution>> _getActivities;
    private readonly WorkspaceProfileService _profileService;
    private readonly Func<FluentPalette> _getPalette;
    private readonly string _primaryExtensionsFolder;
    private readonly Action<ActivityBarContribution, bool> _launchActivity;
    private readonly Action _openCommandPalette;
    private readonly Action _openExtensionsManager;
    private readonly Action _openSettingsStudio;
    private readonly Action _openKeybindings;
    private readonly Action _openCreateExtensionWizard;
    private readonly Action _openInstallPackage;
    private readonly Action _openProfileSwitcher;
    private readonly Action _openExtensionsFolder;
    private readonly Action _reloadExtensionsLive;

    private readonly StackPanel _rootStack;
    private readonly ContentPresenter _heroSlot;
    private readonly TextBox _filterBox;
    private readonly StackPanel _categoryStrip;
    private readonly TextBlock _extensionsTitle;
    private readonly TextBlock _extensionCountHint;
    private readonly StackPanel _cardsContainer;
    private readonly ContentPresenter _bottomSlot;
    private string _selectedCategory = "All";

    public WelcomeView(
        Func<IReadOnlyList<ExtensionDescriptor>> getExtensions,
        Func<IReadOnlyList<ActivityBarContribution>> getActivities,
        WorkspaceProfileService profileService,
        Func<FluentPalette> getPalette,
        string primaryExtensionsFolder,
        Action<ActivityBarContribution, bool> launchActivity,
        Action openCommandPalette,
        Action openExtensionsManager,
        Action openSettingsStudio,
        Action openKeybindings,
        Action openCreateExtensionWizard,
        Action openInstallPackage,
        Action openProfileSwitcher,
        Action openExtensionsFolder,
        Action reloadExtensionsLive)
    {
        _getExtensions = getExtensions;
        _getActivities = getActivities;
        _profileService = profileService;
        _getPalette = getPalette;
        _primaryExtensionsFolder = primaryExtensionsFolder;
        _launchActivity = launchActivity;
        _openCommandPalette = openCommandPalette;
        _openExtensionsManager = openExtensionsManager;
        _openSettingsStudio = openSettingsStudio;
        _openKeybindings = openKeybindings;
        _openCreateExtensionWizard = openCreateExtensionWizard;
        _openInstallPackage = openInstallPackage;
        _openProfileSwitcher = openProfileSwitcher;
        _openExtensionsFolder = openExtensionsFolder;
        _reloadExtensionsLive = reloadExtensionsLive;

        _heroSlot = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Stretch };

        _extensionsTitle = new TextBlock
        {
            Text = "Installed Extensions",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold
        };

        _extensionCountHint = new TextBlock
        {
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 1)
        };

        _filterBox = new TextBox
        {
            PlaceholderText = "Filter extensions...",
            Width = 260,
            FontSize = 12.5
        };
        _filterBox.TextChanged += (_, _) => RebuildCardsOnly();

        _categoryStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _cardsContainer = new StackPanel { Spacing = 12 };
        _bottomSlot = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Stretch };

        // Build persistent Extensions section once so controls are never re-parented
        var extSection = new StackPanel { Spacing = 10 };
        var extHeaderRow = new Grid { ColumnSpacing = 12 };
        extHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        extHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(_extensionsTitle);
        headerLeft.Children.Add(_extensionCountHint);
        Grid.SetColumn(headerLeft, 0);
        extHeaderRow.Children.Add(headerLeft);

        Grid.SetColumn(_filterBox, 1);
        extHeaderRow.Children.Add(_filterBox);

        extSection.Children.Add(extHeaderRow);
        extSection.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _categoryStrip
        });
        extSection.Children.Add(_cardsContainer);

        _rootStack = new StackPanel
        {
            Spacing = 22,
            Padding = new Thickness(32, 26, 32, 36),
            MaxWidth = 1080,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _rootStack.Children.Add(_heroSlot);
        _rootStack.Children.Add(extSection);
        _rootStack.Children.Add(_bottomSlot);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rootStack
        };

        ActualThemeChanged += (_, _) => Rebuild();
        Loaded += (_, _) => Rebuild();
    }

    public void Refresh() => Rebuild();

    private void Rebuild()
    {
        var palette = _getPalette();
        var extensions = _getExtensions();
        var loadedExtensions = extensions.Where(e => e.Status == ExtensionLoadStatus.Loaded).ToList();

        _heroSlot.Content = BuildHeroSection(palette, loadedExtensions.Count, extensions.Count);
        _extensionsTitle.Foreground = palette.TextPrimary;
        _extensionCountHint.Foreground = palette.TextMuted;

        var bottomGrid = new Grid { ColumnSpacing = 18 };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var shortcutsCard = BuildShortcutsCard(palette);
        Grid.SetColumn(shortcutsCard, 0);
        bottomGrid.Children.Add(shortcutsCard);

        var guideCard = BuildExtensionGuideCard(palette);
        Grid.SetColumn(guideCard, 1);
        bottomGrid.Children.Add(guideCard);

        _bottomSlot.Content = bottomGrid;

        RebuildCardsOnly();
    }

    private FrameworkElement BuildHeroSection(FluentPalette palette, int loadedCount, int totalCount)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(26, 22, 26, 22)
        };

        var outer = new StackPanel { Spacing = 14 };

        var headerRow = new Grid { ColumnSpacing = 16 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconHost = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(12),
            Background = palette.AccentSubtleBackground,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = "\uEC7A",
                FontSize = 26,
                Foreground = palette.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconHost, 0);
        headerRow.Children.Add(iconHost);

        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleLine.Children.Add(new TextBlock
        {
            Text = "WinUI Toolbox",
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });
        titleLine.Children.Add(CreatePill(
            loadedCount == 0
                ? "Blank Workbench"
                : $"{loadedCount} extension{(loadedCount == 1 ? "" : "s")} loaded",
            loadedCount > 0 ? palette.SuccessBackground : palette.AccentSubtleBackground,
            loadedCount > 0 ? palette.SuccessForeground : palette.AccentBrush));
        titleLine.Children.Add(CreatePill(
            palette.DisplayName,
            palette.SubtlePillBackground,
            palette.TextSecondary));
        titleLine.Children.Add(CreatePill(
            $"Profile: {_profileService.ActiveProfile.Name}",
            palette.AccentSubtleBackground,
            palette.AccentBrush));
        titleCol.Children.Add(titleLine);

        titleCol.Children.Add(new TextBlock
        {
            Text = totalCount == 0
                ? "A blank, VS Code-style extensible desktop workbench. Scaffold, install .tbx packages, or drop plugins into extensions/ to build your toolkit."
                : "Your extensible Fluent Windows developer workbench — live hot-reloadable extensions, portable .tbx packages, workspace profiles, and split panes.",
            FontSize = 13.5,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(titleCol, 1);
        headerRow.Children.Add(titleCol);
        outer.Children.Add(headerRow);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };

        var cmdBtn = new Button { Content = CreateIconLabel("\uE721", "Command Palette"), Padding = new Thickness(11, 6, 11, 6) };
        cmdBtn.Click += (_, _) => _openCommandPalette();
        actionsRow.Children.Add(cmdBtn);

        var createExtBtn = new Button { Content = CreateIconLabel("\uE710", "New Extension"), Padding = new Thickness(11, 6, 11, 6) };
        createExtBtn.Click += (_, _) => _openCreateExtensionWizard();
        actionsRow.Children.Add(createExtBtn);

        var installBtn = new Button { Content = CreateIconLabel("\uE896", "Install .tbx"), Padding = new Thickness(11, 6, 11, 6) };
        installBtn.Click += (_, _) => _openInstallPackage();
        actionsRow.Children.Add(installBtn);

        var profileBtn = new Button { Content = CreateIconLabel("\uE77B", "Switch Profile"), Padding = new Thickness(11, 6, 11, 6) };
        profileBtn.Click += (_, _) => _openProfileSwitcher();
        actionsRow.Children.Add(profileBtn);

        var settingsBtn = new Button { Content = CreateIconLabel("\uE713", "Settings"), Padding = new Thickness(11, 6, 11, 6) };
        settingsBtn.Click += (_, _) => _openSettingsStudio();
        actionsRow.Children.Add(settingsBtn);

        var keybindingsBtn = new Button { Content = CreateIconLabel("\uE765", "Shortcuts"), Padding = new Thickness(11, 6, 11, 6) };
        keybindingsBtn.Click += (_, _) => _openKeybindings();
        actionsRow.Children.Add(keybindingsBtn);

        var reloadBtn = new Button { Content = CreateIconLabel("\uE72C", "Reload Live"), Padding = new Thickness(11, 6, 11, 6) };
        reloadBtn.Click += (_, _) => _reloadExtensionsLive();
        actionsRow.Children.Add(reloadBtn);

        outer.Children.Add(actionsRow);
        card.Child = outer;
        return card;
    }

    private void RebuildCardsOnly()
    {
        var palette = _getPalette();
        _cardsContainer.Children.Clear();
        RebuildCategoryStrip(palette);

        var loadedExtensions = _getExtensions()
            .Where(e => e.Status == ExtensionLoadStatus.Loaded)
            .ToList();
        var activities = _profileService.GetOrderedActivities(_getActivities());
        var filter = _filterBox.Text?.Trim() ?? string.Empty;

        if (activities.Count == 0 && loadedExtensions.Count == 0)
        {
            _extensionCountHint.Text = "(none discovered)";
            var emptyCard = new Border
            {
                Background = palette.CardAltBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(24, 20, 24, 20)
            };

            var emptyStack = new StackPanel { Spacing = 8 };
            emptyStack.Children.Add(new TextBlock
            {
                Text = "Your toolbox is currently blank",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.TextPrimary
            });
            emptyStack.Children.Add(new TextBlock
            {
                Text = "Click 'New Extension' to scaffold a plugin, 'Install .tbx' to import a portable package, or drop a compiled extension folder into extensions/ and click Reload Live.",
                FontSize = 13,
                Foreground = palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });
            emptyCard.Child = emptyStack;
            _cardsContainer.Children.Add(emptyCard);
            return;
        }

        var cards = new List<FrameworkElement>();
        if (activities.Count > 0)
        {
            foreach (var activity in activities)
            {
                var matchingExt = loadedExtensions.FirstOrDefault(e =>
                    string.Equals(e.Manifest.Id, activity.ExtensionId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Manifest.Id, activity.Id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Manifest.Name, activity.Title, StringComparison.OrdinalIgnoreCase) ||
                    activity.Id.Contains(e.Manifest.Id, StringComparison.OrdinalIgnoreCase));

                if (!MatchesCategory(activity.ExtensionId ?? activity.Id, matchingExt, _selectedCategory))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(filter) && !MatchesFilter(activity, matchingExt, filter))
                {
                    continue;
                }

                cards.Add(BuildActivityLaunchCard(palette, activity, matchingExt));
            }
        }
        else
        {
            foreach (var ext in loadedExtensions)
            {
                if (!string.IsNullOrEmpty(filter) &&
                    !ext.Manifest.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !ext.Manifest.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !ext.Manifest.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                cards.Add(BuildExtensionOnlyCard(palette, ext));
            }
        }

        _extensionCountHint.Text = string.IsNullOrEmpty(filter)
            ? $"({loadedExtensions.Count} active)"
            : $"({cards.Count} of {loadedExtensions.Count} matching)";

        if (cards.Count == 0)
        {
            _cardsContainer.Children.Add(new TextBlock
            {
                Text = $"No extensions match \"{filter}\".",
                FontSize = 13,
                Foreground = palette.TextMuted,
                Margin = new Thickness(4, 10, 4, 10)
            });
            return;
        }

        var cardsGrid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rowCount = (cards.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
        {
            cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < cards.Count; i++)
        {
            Grid.SetRow(cards[i], i / 2);
            Grid.SetColumn(cards[i], i % 2);
            cardsGrid.Children.Add(cards[i]);
        }

        _cardsContainer.Children.Add(cardsGrid);
    }

    private void RebuildCategoryStrip(FluentPalette palette)
    {
        _categoryStrip.Children.Clear();
        string[] categories = ["All", "Files & Code", "Data & Schemas", "API & Network", "Docs & Diagrams", "Windows & Ops"];
        foreach (var cat in categories)
        {
            var isActive = string.Equals(_selectedCategory, cat, StringComparison.Ordinal);
            var btn = new Button
            {
                Content = cat,
                Padding = new Thickness(11, 4, 11, 4),
                FontSize = 12,
                CornerRadius = new CornerRadius(14),
                Background = isActive ? palette.AccentSubtleBackground : palette.SubtlePillBackground,
                Foreground = isActive ? palette.AccentBrush : palette.TextSecondary,
                BorderBrush = isActive ? palette.AccentBrush : palette.CardBorder,
                BorderThickness = new Thickness(1)
            };
            var captured = cat;
            btn.Click += (_, _) =>
            {
                _selectedCategory = captured;
                RebuildCardsOnly();
            };
            _categoryStrip.Children.Add(btn);
        }
    }

    private static bool MatchesCategory(string? id, ExtensionDescriptor? ext, string selectedCategory)
    {
        if (string.Equals(selectedCategory, "All", StringComparison.Ordinal))
        {
            return true;
        }

        var extId = ext?.Manifest.Id ?? id ?? string.Empty;
        return selectedCategory switch
        {
            "Files & Code" => extId is "toolbox.file-explorer" or "toolbox.git-workbench" or "toolbox.code-workbench" or "toolbox.dev-tools" or "toolbox.snippet-vault" or "toolbox.power-rename" or "toolbox.hex-compression",
            "Data & Schemas" => extId is "toolbox.json-schema-builder" or "toolbox.sqlite-studio" or "toolbox.data-studio" or "toolbox.utilities-hub" or "toolbox.crypto-qr-studio",
            "API & Network" => extId is "toolbox.api-client" or "toolbox.network-studio" or "toolbox.ai-mcp-studio" or "toolbox.realtime-api",
            "Docs & Diagrams" => extId is "toolbox.markdown-studio" or "toolbox.diagram-studio" or "toolbox.document-studio" or "toolbox.publishing-studio",
            "Windows & Ops" => extId is "toolbox.terminal-runner" or "toolbox.log-inspector" or "toolbox.windows-system" or "toolbox.hosts-services",
            _ => true
        };
    }

    private static bool MatchesFilter(ActivityBarContribution activity, ExtensionDescriptor? ext, string filter)
    {
        if (activity.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            activity.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ext is not null)
        {
            if (ext.Manifest.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Manifest.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Manifest.Description.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ext.Manifest.Categories.Any(c => c.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private FrameworkElement BuildActivityLaunchCard(
        FluentPalette palette,
        ActivityBarContribution activity,
        ExtensionDescriptor? descriptor)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14)
        };

        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var topRow = new Grid { ColumnSpacing = 10 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = palette.AccentSubtleBackground,
            Child = new FontIcon
            {
                FontFamily = ThemeHelper.IconFont,
                Glyph = string.IsNullOrWhiteSpace(activity.IconGlyph) ? "\uE74C" : activity.IconGlyph,
                FontSize = 17,
                Foreground = palette.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(badge, 0);
        topRow.Children.Add(badge);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        nameStack.Children.Add(new TextBlock
        {
            Text = activity.Title,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (descriptor is not null)
        {
            nameStack.Children.Add(new TextBlock
            {
                Text = $"{descriptor.Manifest.Id}  •  v{descriptor.Manifest.Version}",
                FontSize = 11,
                FontFamily = ThemeHelper.MonospaceFont,
                Foreground = palette.TextMuted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(nameStack, 1);
        topRow.Children.Add(nameStack);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var launchBtn = new Button { Content = "Open", Padding = new Thickness(12, 4, 12, 4) };
        launchBtn.Click += (_, _) => _launchActivity(activity, false);
        btns.Children.Add(launchBtn);

        if (activity.CreateDefaultMainView is not null)
        {
            var splitBtn = new Button
            {
                Padding = new Thickness(7, 4, 7, 4),
                Content = new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = "\uE8A1", FontSize = 12 }
            };
            ToolTipService.SetToolTip(splitBtn, "Open in Right Split Pane");
            splitBtn.Click += (_, _) => _launchActivity(activity, true);
            btns.Children.Add(splitBtn);
        }

        Grid.SetColumn(btns, 2);
        topRow.Children.Add(btns);

        Grid.SetRow(topRow, 0);
        root.Children.Add(topRow);

        var descText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(descriptor?.Manifest.Description)
                ? descriptor!.Manifest.Description
                : $"Open {activity.Title} in the sidebar and workbench.",
            FontSize = 12.5,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(descText, 1);
        root.Children.Add(descText);

        if (descriptor is not null && descriptor.ContributedCommandIds.Count > 0)
        {
            var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            metaRow.Children.Add(CreatePill(
                $"{descriptor.ContributedCommandIds.Count} cmd{(descriptor.ContributedCommandIds.Count == 1 ? "" : "s")}",
                palette.SubtlePillBackground,
                palette.TextSecondary));
            foreach (var cat in descriptor.Manifest.Categories.Take(2))
            {
                metaRow.Children.Add(CreatePill(cat, palette.SubtlePillBackground, palette.TextMuted));
            }
            Grid.SetRow(metaRow, 2);
            root.Children.Add(metaRow);
        }

        card.Child = root;
        return card;
    }

    private FrameworkElement BuildExtensionOnlyCard(FluentPalette palette, ExtensionDescriptor ext)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14)
        };

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Text = $"{ext.Manifest.Name} (v{ext.Manifest.Version})",
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });
        stack.Children.Add(new TextBlock
        {
            Text = ext.Manifest.Description,
            FontSize = 12.5,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });
        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildShortcutsCard(FluentPalette palette)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16)
        };

        var stack = new StackPanel { Spacing = 9 };
        stack.Children.Add(new TextBlock
        {
            Text = "Keyboard Shortcuts",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });

        var shortcuts = new (string Keys, string Label)[]
        {
            ("Ctrl+Shift+P", "Command Palette (Recent + Fuzzy)"),
            ("Ctrl+P", "Quick Switch Open Tabs & Commands"),
            ("Ctrl+\\", "Toggle Side-by-Side Split Pane"),
            ("Ctrl+K Z", "Toggle Zen / Focus Mode (Esc exits)"),
            ("Ctrl+K S", "Keyboard Shortcuts & Commands"),
            ("Ctrl+,", "Open Settings & Theme Studio"),
            ("Ctrl+B", "Toggle Sidebar"),
            ("Ctrl+J", "Toggle Output & Activity Panel"),
            ("Ctrl+Shift+X", "Open Extensions Manager"),
            ("Ctrl+W", "Close Active Tab")
        };

        foreach (var (keys, label) in shortcuts)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelBlock = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = palette.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(labelBlock, 0);
            row.Children.Add(labelBlock);

            var keyPill = new Border
            {
                Background = palette.SubtlePillBackground,
                BorderBrush = palette.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = keys,
                    FontSize = 11,
                    FontFamily = ThemeHelper.MonospaceFont,
                    Foreground = palette.TextPrimary
                }
            };
            Grid.SetColumn(keyPill, 1);
            row.Children.Add(keyPill);

            stack.Children.Add(row);
        }

        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildExtensionGuideCard(FluentPalette palette)
    {
        var card = new Border
        {
            Background = palette.CardBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16)
        };

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = "Build, Package (.tbx) & Hot-Load Extensions",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary
        });

        stack.Children.Add(new TextBlock
        {
            Text = "Use the built-in Scaffold Wizard to generate & compile a pure-C# WinUI 3 plugin, or share plugins as portable .tbx packages and hot-install them with zero restart.",
            FontSize = 12.5,
            Foreground = palette.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });

        var snippet = """
            {
              "id": "my.cool-tool",
              "name": "My Tool",
              "version": "1.0.0",
              "entryAssembly": "MyTool.dll",
              "entryType": "MyTool.MyToolExtension",
              "iconGlyph": "\uE90F"
            }
            """;

        stack.Children.Add(new Border
        {
            Background = palette.CodeBackground,
            BorderBrush = palette.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock
            {
                Text = snippet,
                FontFamily = ThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = palette.TextPrimary,
                IsTextSelectionEnabled = true
            }
        });

        var ctaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var wizardBtn = new Button { Content = CreateIconLabel("\uE710", "Extension Wizard") };
        wizardBtn.Click += (_, _) => _openCreateExtensionWizard();
        ctaRow.Children.Add(wizardBtn);

        var installBtn = new Button { Content = CreateIconLabel("\uE896", "Install .tbx") };
        installBtn.Click += (_, _) => _openInstallPackage();
        ctaRow.Children.Add(installBtn);

        var folderBtn = new Button { Content = CreateIconLabel("\uE8B7", "Extensions Folder") };
        folderBtn.Click += (_, _) => _openExtensionsFolder();
        ctaRow.Children.Add(folderBtn);

        stack.Children.Add(ctaRow);

        stack.Children.Add(new TextBlock
        {
            Text = $"Active deploy path: {_primaryExtensionsFolder}",
            FontSize = 11.5,
            FontFamily = ThemeHelper.MonospaceFont,
            Foreground = palette.TextMuted,
            TextWrapping = TextWrapping.Wrap
        });

        card.Child = stack;
        return card;
    }

    private static StackPanel CreateIconLabel(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = glyph, FontSize = 13 });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private static Border CreatePill(string text, Microsoft.UI.Xaml.Media.Brush bg, Microsoft.UI.Xaml.Media.Brush fg) =>
        new()
        {
            Background = bg,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = fg
            }
        };
}

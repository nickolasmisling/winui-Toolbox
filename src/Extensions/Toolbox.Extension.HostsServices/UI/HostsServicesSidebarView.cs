using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.HostsServices.Core;

namespace Toolbox.Extension.HostsServices.UI;

/// <summary>
/// Sidebar view for Hosts &amp; Services: mode launchers, quick hosts stats,
/// and Hosts Profiles (built-in + user drafts persisted in ISettingsStore).
/// </summary>
internal sealed class HostsServicesSidebarView : UserControl
{
    public const string CustomProfilesSettingsKey = "hosts.customProfiles";

    private readonly IExtensionContext _context;
    private readonly Action<HostsServicesMode> _onOpenMode;
    private readonly Action<HostsProfile> _onApplyProfile;
    private readonly Func<string?> _getCurrentHostsRaw;

    private readonly StackPanel _rootPanel;
    private readonly TextBlock _statsText;
    private readonly StackPanel _profilesPanel;

    private int _activeRules;
    private int _disabledRules;
    private int _issueCount;

    public HostsServicesSidebarView(
        IExtensionContext context,
        Action<HostsServicesMode> onOpenMode,
        Action<HostsProfile> onApplyProfile,
        Func<string?> getCurrentHostsRaw)
    {
        _context = context;
        _onOpenMode = onOpenMode;
        _onApplyProfile = onApplyProfile;
        _getCurrentHostsRaw = getCurrentHostsRaw;

        _rootPanel = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(12)
        };

        _statsText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };

        _profilesPanel = new StackPanel
        {
            Spacing = 6
        };

        Content = new ScrollViewer
        {
            Content = _rootPanel
        };

        Loaded += (_, _) => RenderAll();
        ActualThemeChanged += (_, _) => RenderAll();

        RefreshHostsStats();
        RenderAll();
    }

    public void UpdateStats(int activeRules, int disabledRules, int issueCount)
    {
        _activeRules = activeRules;
        _disabledRules = disabledRules;
        _issueCount = issueCount;
        UpdateStatsLabel();
    }

    private void RefreshHostsStats()
    {
        try
        {
            HostsParseResult parsed = HostsFileService.LoadFromFile();
            _activeRules = parsed.ActiveRuleCount;
            _disabledRules = parsed.DisabledRuleCount;
            _issueCount = parsed.Issues.Count;
        }
        catch
        {
            _activeRules = 0;
            _disabledRules = 0;
            _issueCount = 0;
        }
    }

    private void UpdateStatsLabel()
    {
        _statsText.Text = $"{_activeRules} active rules · {_disabledRules} disabled · {_issueCount} notices";
        _statsText.Foreground = HostsServicesTheme.SecondaryText(this);
    }

    private void RenderAll()
    {
        _rootPanel.Children.Clear();

        // Title
        _rootPanel.Children.Add(new TextBlock
        {
            Text = "HOSTS & SERVICES",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = HostsServicesTheme.SecondaryText(this)
        });

        // Mode launchers
        _rootPanel.Children.Add(HostsServicesTheme.CreateSectionHeader(this, "WORKSPACES"));
        var launchers = new StackPanel { Spacing = 6 };
        launchers.Children.Add(CreateLauncherButton("\uE977", "Hosts File Editor", "Inspect, toggle & validate hosts rules", () => _onOpenMode(HostsServicesMode.HostsEditor)));
        launchers.Children.Add(CreateLauncherButton("\uE950", "Windows Services", "Live sc.exe services & status filter", () => _onOpenMode(HostsServicesMode.WindowsServices)));
        launchers.Children.Add(CreateLauncherButton("\uE823", "Scheduled Tasks", "Task Scheduler jobs & next run times", () => _onOpenMode(HostsServicesMode.ScheduledTasks)));
        _rootPanel.Children.Add(launchers);

        // Quick Stats card
        _rootPanel.Children.Add(HostsServicesTheme.CreateSectionHeader(this, "HOSTS SUMMARY"));
        UpdateStatsLabel();
        var statsStack = new StackPanel { Spacing = 4 };
        statsStack.Children.Add(new TextBlock
        {
            Text = @"System32\drivers\etc\hosts",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            FontFamily = HostsServicesTheme.MonospaceFont,
            Foreground = HostsServicesTheme.PrimaryText(this)
        });
        statsStack.Children.Add(_statsText);
        _rootPanel.Children.Add(HostsServicesTheme.CreateCard(this, statsStack, new Thickness(10)));

        // Hosts Profiles
        _rootPanel.Children.Add(HostsServicesTheme.CreateSectionHeader(this, "HOSTS PROFILES"));
        var saveDraftBtn = HostsServicesTheme.CreateIconButton("\uE74E", "Save Current as Draft", "Save current hosts editor content as a custom profile draft");
        saveDraftBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        saveDraftBtn.HorizontalContentAlignment = HorizontalAlignment.Left;
        saveDraftBtn.Click += (_, _) => SaveCurrentAsDraft();
        _rootPanel.Children.Add(saveDraftBtn);

        RenderProfiles();
        _rootPanel.Children.Add(_profilesPanel);
    }

    private void RenderProfiles()
    {
        _profilesPanel.Children.Clear();

        foreach (HostsProfile profile in HostsFileService.BuiltInProfiles)
        {
            _profilesPanel.Children.Add(CreateProfileCard(profile));
        }

        List<HostsProfile> drafts = LoadCustomProfiles();
        foreach (HostsProfile draft in drafts)
        {
            _profilesPanel.Children.Add(CreateProfileCard(draft));
        }
    }

    private Border CreateProfileCard(HostsProfile profile)
    {
        var stack = new StackPanel { Spacing = 6 };
        var headerRow = new Grid();
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = profile.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = HostsServicesTheme.PrimaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        headerRow.Children.Add(titleText);

        Border pill = HostsServicesTheme.CreatePill(
            profile.IsBuiltIn ? HostsServicesTheme.NeutralPillBackground(this) : HostsServicesTheme.SuccessBackground(this),
            profile.IsBuiltIn ? HostsServicesTheme.SecondaryText(this) : HostsServicesTheme.SuccessForeground(this),
            profile.IsBuiltIn ? "Built-in" : "Draft");
        Grid.SetColumn(pill, 1);
        headerRow.Children.Add(pill);
        stack.Children.Add(headerRow);

        if (!string.IsNullOrWhiteSpace(profile.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = profile.Description,
                FontSize = 11.5,
                Foreground = HostsServicesTheme.SecondaryText(this),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var applyBtn = HostsServicesTheme.CreateIconButton("\uE8FB", "Load in Editor", "Load this profile into the Hosts File Editor (preview before saving)");
        applyBtn.Click += (_, _) => _onApplyProfile(profile);
        btnRow.Children.Add(applyBtn);

        if (!profile.IsBuiltIn)
        {
            var deleteBtn = HostsServicesTheme.CreateIconButton("\uE74D", "Delete", "Remove this saved profile draft");
            deleteBtn.Click += (_, _) => DeleteCustomProfile(profile.Id);
            btnRow.Children.Add(deleteBtn);
        }

        stack.Children.Add(btnRow);
        return HostsServicesTheme.CreateCard(this, stack, new Thickness(10));
    }

    private Button CreateLauncherButton(string glyph, string title, string subtitle, Action onClick)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FontIcon
        {
            FontFamily = HostsServicesTheme.SymbolFont,
            Glyph = glyph,
            FontSize = 16,
            Foreground = HostsServicesTheme.AccentBrush(this),
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = HostsServicesTheme.PrimaryText(this)
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = HostsServicesTheme.SecondaryText(this),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);
        row.Children.Add(textStack);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 8, 10, 8)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private List<HostsProfile> LoadCustomProfiles()
    {
        try
        {
            string? json = _context.Settings.Get<string>(_context.ExtensionId, CustomProfilesSettingsKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(json))
            {
                return JsonSerializer.Deserialize<List<HostsProfile>>(json) ?? [];
            }
        }
        catch
        {
            // Ignore malformed saved profiles.
        }

        return [];
    }

    private void SaveCustomProfileList(List<HostsProfile> drafts)
    {
        string json = JsonSerializer.Serialize(drafts);
        _context.Settings.Set(_context.ExtensionId, CustomProfilesSettingsKey, json);
        RenderProfiles();
    }

    private void SaveCurrentAsDraft()
    {
        string? raw = _getCurrentHostsRaw();
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = HostsFileService.LoadFromFile().RawText;
        }

        List<HostsProfile> drafts = LoadCustomProfiles();
        int nextNum = drafts.Count + 1;
        drafts.Add(new HostsProfile
        {
            Id = $"draft-{Guid.NewGuid():N}",
            Name = $"User Draft {nextNum}",
            Description = $"Saved {DateTime.Now:yyyy-MM-dd HH:mm}",
            IsBuiltIn = false,
            Content = raw
        });
        SaveCustomProfileList(drafts);
        _context.Workbench.ShowNotification("Profile Draft Saved", $"Saved 'User Draft {nextNum}' to extension settings.", NotificationLevel.Success);
    }

    private void DeleteCustomProfile(string id)
    {
        List<HostsProfile> drafts = LoadCustomProfiles();
        drafts.RemoveAll(p => string.Equals(p.Id, id, StringComparison.Ordinal));
        SaveCustomProfileList(drafts);
    }
}

using Toolbox.Contracts;

namespace Toolbox.App.Services;

public sealed record WorkspaceProfile(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> IncludedExtensionIds)
{
    public bool IncludesAll => IncludedExtensionIds.Count == 0;

    public bool IncludesExtension(string? extensionId)
    {
        if (IncludesAll)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(extensionId))
        {
            return true;
        }

        return IncludedExtensionIds.Any(id => string.Equals(id, extensionId, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Manages Workspace Profile presets, Activity Bar extension pinning, and custom ordering,
/// persisted cleanly in <see cref="ISettingsStore"/> without disabling commands.
/// </summary>
public sealed class WorkspaceProfileService
{
    public const string AllToolsProfileId = "all";
    public const string FullStackProfileId = "fullstack";
    public const string DataBackendProfileId = "data-backend";
    public const string WindowsOpsProfileId = "windows-ops";
    public const string ArchitectureNotesProfileId = "docs-architecture";

    public const string ActiveProfileSettingKey = "activeWorkspaceProfile";
    public const string UnpinnedExtensionsSettingKey = "unpinnedActivityExtensions";
    public const string ActivityBarOrderSettingKey = "activityBarCustomOrder";

    public static IReadOnlyList<WorkspaceProfile> BuiltInProfiles { get; } =
    [
        new WorkspaceProfile(
            AllToolsProfileId,
            "All Tools",
            "Shows every loaded extension in the Activity Bar.",
            Array.Empty<string>()),

        new WorkspaceProfile(
            FullStackProfileId,
            "Full-Stack Dev",
            "File Explorer, Git Workbench, Terminal & System, Code Workbench, API Studio, Realtime & GraphQL, DevTools, PowerRename, and Markdown.",
            [
                "toolbox.file-explorer",
                "toolbox.git-workbench",
                "toolbox.terminal-runner",
                "toolbox.code-workbench",
                "toolbox.api-client",
                "toolbox.realtime-api",
                "toolbox.dev-tools",
                "toolbox.power-rename",
                "toolbox.markdown-studio"
            ]),

        new WorkspaceProfile(
            DataBackendProfileId,
            "Data & Backend",
            "SQLite Studio, Data Studio, JSON Schema Builder, Log Inspector, Network & Mock, Realtime & GraphQL, Crypto & QR, Hex Lab, and AI / MCP.",
            [
                "toolbox.sqlite-studio",
                "toolbox.data-studio",
                "toolbox.json-schema-builder",
                "toolbox.log-inspector",
                "toolbox.network-studio",
                "toolbox.realtime-api",
                "toolbox.crypto-qr-studio",
                "toolbox.hex-compression",
                "toolbox.ai-mcp-studio"
            ]),

        new WorkspaceProfile(
            WindowsOpsProfileId,
            "Windows & Ops",
            "Windows System Suite, Hosts & Services, Terminal & System, PowerRename, Network & Mock, Log Inspector, Utilities Hub, and File Explorer.",
            [
                "toolbox.windows-system",
                "toolbox.hosts-services",
                "toolbox.terminal-runner",
                "toolbox.power-rename",
                "toolbox.network-studio",
                "toolbox.log-inspector",
                "toolbox.utilities-hub",
                "toolbox.file-explorer"
            ]),

        new WorkspaceProfile(
            ArchitectureNotesProfileId,
            "Docs & Architecture",
            "Diagram Studio, Markdown & Notes, Document Studio, Publishing Studio, Snippets & Pipeline, and File Explorer.",
            [
                "toolbox.diagram-studio",
                "toolbox.markdown-studio",
                "toolbox.document-studio",
                "toolbox.publishing-studio",
                "toolbox.snippet-vault",
                "toolbox.file-explorer"
            ])
    ];

    private readonly ISettingsStore _settings;
    private string _activeProfileId;
    private HashSet<string> _unpinnedIds;
    private List<string> _customOrder;

    public WorkspaceProfileService(ISettingsStore settings)
    {
        _settings = settings;

        var savedProfile = _settings.Get(ExtensionManager.HostSettingsId, ActiveProfileSettingKey, AllToolsProfileId);
        _activeProfileId = BuiltInProfiles.Any(p => string.Equals(p.Id, savedProfile, StringComparison.OrdinalIgnoreCase))
            ? savedProfile!
            : AllToolsProfileId;

        var savedUnpinned = _settings.Get<List<string>>(ExtensionManager.HostSettingsId, UnpinnedExtensionsSettingKey);
        _unpinnedIds = savedUnpinned is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(savedUnpinned, StringComparer.OrdinalIgnoreCase);

        var savedOrder = _settings.Get<List<string>>(ExtensionManager.HostSettingsId, ActivityBarOrderSettingKey);
        _customOrder = savedOrder is null ? new List<string>() : new List<string>(savedOrder);
    }

    public event Action? ProfileOrLayoutChanged;

    public string ActiveProfileId => _activeProfileId;

    public WorkspaceProfile ActiveProfile =>
        BuiltInProfiles.FirstOrDefault(p => string.Equals(p.Id, _activeProfileId, StringComparison.OrdinalIgnoreCase))
        ?? BuiltInProfiles[0];

    public IReadOnlyList<string> CustomOrder => _customOrder;

    public void SetActiveProfile(string profileId)
    {
        var match = BuiltInProfiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return;
        }

        _activeProfileId = match.Id;
        _settings.Set(ExtensionManager.HostSettingsId, ActiveProfileSettingKey, _activeProfileId);
        ProfileOrLayoutChanged?.Invoke();
    }

    public bool IsPinned(string? extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            return true;
        }

        return !_unpinnedIds.Contains(extensionId);
    }

    public void SetPinned(string extensionId, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            return;
        }

        if (pinned)
        {
            _unpinnedIds.Remove(extensionId);
        }
        else
        {
            _unpinnedIds.Add(extensionId);
        }

        _settings.Set(
            ExtensionManager.HostSettingsId,
            UnpinnedExtensionsSettingKey,
            _unpinnedIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList());
        ProfileOrLayoutChanged?.Invoke();
    }

    public bool MoveExtensionOrder(string extensionId, int delta, IReadOnlyList<ActivityBarContribution> currentActivities)
    {
        if (string.IsNullOrWhiteSpace(extensionId) || delta == 0 || currentActivities.Count < 2)
        {
            return false;
        }

        var orderedIds = GetOrderedActivities(currentActivities)
            .Select(ResolveKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var index = orderedIds.FindIndex(id => string.Equals(id, extensionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        var newIndex = Math.Clamp(index + delta, 0, orderedIds.Count - 1);
        if (newIndex == index)
        {
            return false;
        }

        var item = orderedIds[index];
        orderedIds.RemoveAt(index);
        orderedIds.Insert(newIndex, item);

        _customOrder = orderedIds;
        _settings.Set(ExtensionManager.HostSettingsId, ActivityBarOrderSettingKey, _customOrder);
        ProfileOrLayoutChanged?.Invoke();
        return true;
    }

    public void ResetOrderAndPins()
    {
        _unpinnedIds.Clear();
        _customOrder.Clear();
        _activeProfileId = AllToolsProfileId;

        _settings.Set(ExtensionManager.HostSettingsId, ActiveProfileSettingKey, _activeProfileId);
        _settings.Set(ExtensionManager.HostSettingsId, UnpinnedExtensionsSettingKey, new List<string>());
        _settings.Set(ExtensionManager.HostSettingsId, ActivityBarOrderSettingKey, new List<string>());
        ProfileOrLayoutChanged?.Invoke();
    }

    public IReadOnlyList<ActivityBarContribution> GetOrderedActivities(IReadOnlyList<ActivityBarContribution> allActivities)
    {
        var orderRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _customOrder.Count; i++)
        {
            orderRank[_customOrder[i]] = i;
        }

        return allActivities
            .OrderBy(a =>
            {
                var key = ResolveKey(a);
                return orderRank.TryGetValue(key, out var idx) ? idx : int.MaxValue;
            })
            .ThenBy(a => a.Order)
            .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ActivityBarContribution> GetVisibleOrderedActivities(IReadOnlyList<ActivityBarContribution> allActivities)
    {
        var profile = ActiveProfile;
        return GetOrderedActivities(allActivities)
            .Where(a =>
            {
                var key = ResolveKey(a);
                return profile.IncludesExtension(key) && IsPinned(key);
            })
            .ToList();
    }

    public string FormatProfileLabel(int totalLoadedCount)
    {
        var profile = ActiveProfile;
        return profile.IncludesAll
            ? $"{profile.Name} ({totalLoadedCount})"
            : profile.Name;
    }

    public static string ResolveKey(ActivityBarContribution contribution) =>
        !string.IsNullOrWhiteSpace(contribution.ExtensionId) ? contribution.ExtensionId! : contribution.Id;
}

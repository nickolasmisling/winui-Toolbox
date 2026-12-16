using Toolbox.Contracts;

namespace Toolbox.App.Services;

/// <summary>
/// Dynamic VS Code-style file and folder context action registry (<c>contributes.menus</c>).
/// </summary>
public sealed class FileActionRegistry : IFileActionRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, FileActionContribution> _actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly IExtensionLogger? _logger;

    public FileActionRegistry(IExtensionLogger? logger = null)
    {
        _logger = logger;
    }

    public event Action? ActionsChanged;

    public void RegisterFileAction(FileActionContribution action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(action.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(action.CommandId);

        lock (_sync)
        {
            _actions[action.Id] = action;
        }

        _logger?.Info("FileActions",
            $"Registered file action '{action.Id}' ('{action.Title}' -> '{action.CommandId}', ext: [{string.Join(", ", action.Extensions)}]).");
        ActionsChanged?.Invoke();
    }

    public void UnregisterByExtension(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            return;
        }

        var removed = 0;
        lock (_sync)
        {
            var keysToRemove = _actions
                .Where(kvp => string.Equals(kvp.Value.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase))
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in keysToRemove)
            {
                _actions.Remove(key);
                removed++;
            }
        }

        if (removed > 0)
        {
            _logger?.Info("FileActions", $"Unregistered {removed} file action(s) for extension '{extensionId}'.");
            ActionsChanged?.Invoke();
        }
    }

    public IReadOnlyList<FileActionContribution> GetActionsForPath(string path, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Array.Empty<FileActionContribution>();
        }

        lock (_sync)
        {
            return _actions.Values
                .Where(a => !a.SupportsMultiSelect && MatchesPath(a.Extensions, path, isDirectory))
                .OrderByDescending(a => a.Priority)
                .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public IReadOnlyList<FileActionContribution> GetMultiSelectActions(IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count < 2)
        {
            return Array.Empty<FileActionContribution>();
        }

        var entries = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => (Path: p, IsDir: Directory.Exists(p)))
            .ToList();

        if (entries.Count < 2)
        {
            return Array.Empty<FileActionContribution>();
        }

        lock (_sync)
        {
            return _actions.Values
                .Where(a => a.SupportsMultiSelect && entries.All(e => MatchesPath(a.Extensions, e.Path, e.IsDir)))
                .OrderByDescending(a => a.Priority)
                .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public IReadOnlyList<FileActionContribution> GetAllActions()
    {
        lock (_sync)
        {
            return _actions.Values
                .OrderByDescending(a => a.Priority)
                .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public static bool MatchesPath(IReadOnlyList<string>? selectors, string path, bool isDirectory)
    {
        if (selectors is null || selectors.Count == 0)
        {
            return false;
        }

        var fileName = Path.GetFileName(path);

        foreach (var rawSelector in selectors)
        {
            if (string.IsNullOrWhiteSpace(rawSelector))
            {
                continue;
            }

            var selector = rawSelector.Trim();

            if (selector.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (isDirectory)
            {
                if (selector.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
                    selector.Equals("directory", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                continue;
            }

            // File matching
            if (selector == "*" || selector == "*.*")
            {
                return true;
            }

            var normalizedExt = selector.StartsWith('.') ? selector : "." + selector;

            // Supports both single-dot (.json) and multi-dot (.schema.json) suffixes
            if (fileName.EndsWith(normalizedExt, StringComparison.OrdinalIgnoreCase) &&
                fileName.Length > normalizedExt.Length)
            {
                return true;
            }

            var singleExt = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(singleExt) &&
                singleExt.Equals(normalizedExt, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

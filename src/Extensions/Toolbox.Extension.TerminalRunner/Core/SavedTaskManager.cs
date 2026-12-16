using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.TerminalRunner.Core;

/// <summary>
/// Pure-C# helper for combining built-in <see cref="SavedTaskPresets"/> with user-defined
/// saved tasks, validating new definitions, and supporting lookup by ID.
/// </summary>
public static class SavedTaskManager
{
    public const string PresetIdPrefix = "preset.";

    public static bool IsBuiltInPreset(SavedTaskDefinition task) =>
        task is not null &&
        task.Id.StartsWith(PresetIdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Combines built-in presets with validated user-defined tasks (deduplicated by ID).
    /// </summary>
    public static IReadOnlyList<SavedTaskDefinition> MergeWithPresets(IEnumerable<SavedTaskDefinition>? userTasks)
    {
        var merged = new List<SavedTaskDefinition>(SavedTaskPresets.All.Count + 8);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (SavedTaskDefinition preset in SavedTaskPresets.All)
        {
            merged.Add(preset.Clone());
            seenIds.Add(preset.Id);
        }

        if (userTasks is not null)
        {
            foreach (SavedTaskDefinition task in userTasks)
            {
                if (task is null || string.IsNullOrWhiteSpace(task.Name) || string.IsNullOrWhiteSpace(task.Command))
                {
                    continue;
                }

                string id = string.IsNullOrWhiteSpace(task.Id)
                    ? CreateUserTaskId(task.Name)
                    : task.Id.Trim();

                if (!seenIds.Add(id))
                {
                    continue;
                }

                merged.Add(new SavedTaskDefinition
                {
                    Id = id,
                    Name = task.Name.Trim(),
                    Command = task.Command.Trim(),
                    Shell = task.Shell,
                    WorkingDirectory = task.WorkingDirectory?.Trim() ?? string.Empty,
                    Category = string.IsNullOrWhiteSpace(task.Category) ? "Custom" : task.Category.Trim(),
                    Description = task.Description?.Trim() ?? string.Empty
                });
            }
        }

        return merged;
    }

    /// <summary>
    /// Creates a new validated user task definition, returning an error message if invalid.
    /// </summary>
    public static bool TryCreateUserTask(
        string? name,
        string? command,
        ShellKind shell,
        string? workingDirectory,
        string? category,
        string? description,
        out SavedTaskDefinition? task,
        out string? validationError)
    {
        task = null;
        validationError = null;

        if (string.IsNullOrWhiteSpace(name))
        {
            validationError = "Task name is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            validationError = "Task command is required.";
            return false;
        }

        task = new SavedTaskDefinition
        {
            Id = CreateUserTaskId(name),
            Name = name.Trim(),
            Command = command.Trim(),
            Shell = shell,
            WorkingDirectory = workingDirectory?.Trim() ?? string.Empty,
            Category = string.IsNullOrWhiteSpace(category) ? "Custom" : category.Trim(),
            Description = description?.Trim() ?? string.Empty
        };

        return true;
    }

    public static SavedTaskDefinition? FindById(IEnumerable<SavedTaskDefinition> tasks, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return tasks.FirstOrDefault(t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static string CreateUserTaskId(string name)
    {
        string slug = new string(name
            .Trim()
            .ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray())
            .Trim('-');

        if (string.IsNullOrEmpty(slug))
        {
            slug = "task";
        }

        if (slug.Length > 28)
        {
            slug = slug[..28].TrimEnd('-');
        }

        string suffix = Guid.NewGuid().ToString("N")[..6];
        return $"user.{slug}.{suffix}";
    }
}

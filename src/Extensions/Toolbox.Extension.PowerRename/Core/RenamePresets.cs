using System;
using System.Collections.Generic;

namespace Toolbox.Extension.PowerRename.Core;

public sealed record RenamePreset(
    string Id,
    string Name,
    string Description,
    string Badge,
    Func<RenameRuleOptions> CreateOptions);

/// <summary>Built-in quick rename presets for PowerRename.</summary>
public static class RenamePresets
{
    public static IReadOnlyList<RenamePreset> All { get; } = new RenamePreset[]
    {
        new(
            "spaces-to-hyphens",
            "Strip Spaces → Hyphens",
            "Replace spaces in file names with single hyphens.",
            "REPLACE",
            () => new RenameRuleOptions
            {
                SearchPattern = " ",
                ReplacePattern = "-",
                UseRegex = false,
                MatchAllOccurrences = true,
                Scope = RenameScope.NameOnly
            }),
        new(
            "sequential-counter",
            "Sequential Counter (img_001)",
            "Rename matched items to img_001, img_002, …",
            "COUNTER",
            () => new RenameRuleOptions
            {
                SearchPattern = "^.*$",
                ReplacePattern = "img_${counter:3}",
                UseRegex = true,
                Scope = RenameScope.NameOnly,
                EnumerateItems = true,
                EnumerateStart = 1,
                EnumerateStep = 1,
                EnumeratePadding = 3
            }),
        new(
            "lowercase-ext",
            "Lowercase Extensions",
            "Normalize file extensions (.JPG → .jpg, .PNG → .png).",
            "EXT",
            () => new RenameRuleOptions
            {
                SearchPattern = string.Empty,
                ReplacePattern = string.Empty,
                Scope = RenameScope.ExtensionOnly,
                CaseTransform = CaseTransform.Lower
            }),
        new(
            "regex-date-prefix",
            "Regex Date Prefix (YYYY-MM-DD)",
            "Reformat leading DD-MM-YYYY or MM_DD_YYYY to YYYY-MM-DD.",
            "REGEX",
            () => new RenameRuleOptions
            {
                SearchPattern = @"^(\d{2})[-_](\d{2})[-_](\d{4})(.*)$",
                ReplacePattern = "$3-$2-$1$4",
                UseRegex = true,
                Scope = RenameScope.NameOnly
            }),
        new(
            "remove-tags-brackets",
            "Remove [tags] & Brackets",
            "Strip [tag] or (note) segments and tidy extra spaces.",
            "CLEAN",
            () => new RenameRuleOptions
            {
                SearchPattern = @"\s*[\[\(][^\]\)]*[\]\)]\s*",
                ReplacePattern = " ",
                UseRegex = true,
                MatchAllOccurrences = true,
                Scope = RenameScope.NameOnly
            }),
        new(
            "snake-case",
            "snake_case Filenames",
            "Convert camelCase, spaces, and hyphens into snake_case.",
            "CASE",
            () => new RenameRuleOptions
            {
                SearchPattern = string.Empty,
                ReplacePattern = string.Empty,
                Scope = RenameScope.NameOnly,
                CaseTransform = CaseTransform.SnakeCase
            })
    };
}

using System;
using System.Collections.Generic;

namespace Toolbox.Extension.PowerRename.Core;

/// <summary>Which part of a file name a rename rule operates on.</summary>
public enum RenameScope
{
    /// <summary>File name without the extension (folders: the whole name).</summary>
    NameOnly = 0,

    /// <summary>Extension only, without the leading dot (folders and extension-less files are skipped).</summary>
    ExtensionOnly = 1,

    /// <summary>The complete file name including the extension.</summary>
    NameAndExtension = 2
}

/// <summary>Case transformation applied after search/replace.</summary>
public enum CaseTransform
{
    None = 0,
    Lower = 1,
    Upper = 2,
    TitleCase = 3,
    CamelCase = 4,
    SnakeCase = 5,
    KebabCase = 6
}

/// <summary>
/// Declarative batch-rename rule. Semantics:
/// <list type="bullet">
/// <item>A non-empty <see cref="SearchPattern"/> restricts renaming to items whose scoped text matches; an empty one applies the rule to every item.</item>
/// <item><c>${counter}</c> / <c>${counter:N}</c> in <see cref="ReplacePattern"/> expands to the running counter (optionally padded to N digits) and implies enumeration.</item>
/// <item>When <see cref="EnumerateItems"/> is on and the replace pattern has no <c>${counter}</c> token (or the search is empty) the counter is appended to the name stem as <c>_NNN</c>.</item>
/// </list>
/// </summary>
public sealed class RenameRuleOptions
{
    public string SearchPattern { get; set; } = string.Empty;
    public string ReplacePattern { get; set; } = string.Empty;
    public bool UseRegex { get; set; }
    public bool CaseSensitive { get; set; }
    public bool MatchAllOccurrences { get; set; } = true;
    public RenameScope Scope { get; set; } = RenameScope.NameOnly;
    public CaseTransform CaseTransform { get; set; } = CaseTransform.None;

    public bool EnumerateItems { get; set; }
    public long EnumerateStart { get; set; } = 1;
    public long EnumerateStep { get; set; } = 1;
    public int EnumeratePadding { get; set; }

    public bool IncludeFiles { get; set; } = true;
    public bool IncludeFolders { get; set; }
    public bool IncludeSubfolders { get; set; }

    /// <summary>Glob filter for scanned items; several globs may be separated by ';' or ','. Default "*".</summary>
    public string FileFilter { get; set; } = "*";

    /// <summary>Maximum recursion depth (1 = only the chosen folder's children) when <see cref="IncludeSubfolders"/> is on.</summary>
    public int MaxDepth { get; set; } = 8;

    public RenameRuleOptions Clone() => (RenameRuleOptions)MemberwiseClone();
}

/// <summary>A scanned file-system entry that can be renamed.</summary>
public sealed record RenameItem(string FullPath, string Name, bool IsDirectory);

/// <summary>One row of the live preview table.</summary>
public sealed class RenamePreviewRow
{
    public string OriginalFullPath { get; set; } = string.Empty;
    public string OriginalName { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
    public string NewFullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public bool WillChange { get; set; }
    public bool HasConflict { get; set; }
    public string? ConflictReason { get; set; }
    public bool IsSelected { get; set; } = true;
}

/// <summary>Outcome of a preview computation.</summary>
public sealed class RenamePreviewResult
{
    public List<RenamePreviewRow> Rows { get; } = new();

    /// <summary>Non-null when the search pattern is an invalid or timed-out regex.</summary>
    public string? PatternError { get; set; }

    public bool Truncated { get; set; }

    public int TotalCount => Rows.Count;
    public int ChangedCount { get; set; }
    public int ConflictCount { get; set; }
}

/// <summary>A single applied rename (full paths before and after the batch).</summary>
public readonly record struct RenameOperation(string OldPath, string NewPath);

/// <summary>Everything required to undo one applied batch.</summary>
public sealed class RenameBatchRecord
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Folder { get; set; } = string.Empty;
    public List<RenameOperation> Operations { get; set; } = new();
}

/// <summary>Result of <see cref="PowerRenameEngine.Apply"/> / <see cref="PowerRenameEngine.UndoLastBatch"/>.</summary>
public sealed class RenameApplyResult
{
    public bool Success { get; set; }
    public int RenamedCount { get; set; }
    public string? Error { get; set; }
    public bool RolledBack { get; set; }
    public RenameBatchRecord? Record { get; set; }

    public static RenameApplyResult Fail(string error, bool rolledBack = false) =>
        new() { Success = false, Error = error, RolledBack = rolledBack };
}

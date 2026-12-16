using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.PowerRename.Core;

/// <summary>
/// Pure-C# batch rename engine: directory scanning with glob/depth filters,
/// plain &amp; ReDoS-safe regex matching with capture groups, ${counter} enumeration,
/// case transforms, Windows collision/invalid-char detection, two-phase apply with rollback,
/// and full multi-batch Undo.
/// </summary>
public sealed class PowerRenameEngine
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private static readonly Regex CounterTokenRegex = new(
        @"\$\{counter(?::(\d+))?\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private readonly Stack<RenameBatchRecord> _undoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public RenameBatchRecord? PeekUndo() => _undoStack.Count > 0 ? _undoStack.Peek() : null;

    public static (IReadOnlyList<RenameItem> Items, bool Truncated) ScanDirectory(
        string rootFolder,
        RenameRuleOptions options,
        int maxItems = 5000)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
        {
            return (Array.Empty<RenameItem>(), false);
        }

        List<Regex> globs = CompileGlobs(options.FileFilter);
        var items = new List<RenameItem>();
        bool truncated = false;
        int maxDepth = options.IncludeSubfolders ? Math.Max(1, options.MaxDepth) : 1;

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootFolder, 1));

        while (queue.Count > 0 && !truncated)
        {
            (string dir, int depth) = queue.Dequeue();

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(dir);
                Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            if (options.IncludeFiles)
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(dir);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                }
                catch
                {
                    files = Array.Empty<string>();
                }

                foreach (string filePath in files)
                {
                    string name = Path.GetFileName(filePath);
                    if (!MatchesAnyGlob(name, globs))
                    {
                        continue;
                    }

                    items.Add(new RenameItem(filePath, name, IsDirectory: false));
                    if (items.Count >= maxItems)
                    {
                        truncated = true;
                        break;
                    }
                }
            }

            if (truncated)
            {
                break;
            }

            foreach (string subDir in subDirs)
            {
                string name = Path.GetFileName(subDir);
                if (options.IncludeFolders && MatchesAnyGlob(name, globs))
                {
                    items.Add(new RenameItem(subDir, name, IsDirectory: true));
                    if (items.Count >= maxItems)
                    {
                        truncated = true;
                        break;
                    }
                }

                if (depth < maxDepth)
                {
                    try
                    {
                        var attrs = File.GetAttributes(subDir);
                        if ((attrs & FileAttributes.ReparsePoint) == 0)
                        {
                            queue.Enqueue((subDir, depth + 1));
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible subdirectories.
                    }
                }
            }
        }

        return (items, truncated);
    }

    public static RenamePreviewResult ComputePreview(
        IReadOnlyList<RenameItem> items,
        RenameRuleOptions options,
        Func<string, bool>? pathExistsOnDisk = null)
    {
        var result = new RenamePreviewResult();
        Regex? searchRegex = null;

        if (options.UseRegex && !string.IsNullOrEmpty(options.SearchPattern))
        {
            try
            {
                RegexOptions rxOpts = RegexOptions.CultureInvariant;
                if (!options.CaseSensitive)
                {
                    rxOpts |= RegexOptions.IgnoreCase;
                }

                searchRegex = new Regex(options.SearchPattern, rxOpts, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                result.PatternError = $"Invalid regex: {ex.Message}";
                return result;
            }
        }

        long counter = options.EnumerateStart;
        bool hasCounterToken = CounterTokenRegex.IsMatch(options.ReplacePattern ?? string.Empty);

        foreach (RenameItem item in items)
        {
            string newName;
            try
            {
                newName = ComputeNewName(item, options, searchRegex, hasCounterToken, ref counter);
            }
            catch (RegexMatchTimeoutException)
            {
                result.PatternError = "Regex timed out (exceeded 2s limit).";
                return result;
            }

            bool willChange = !string.Equals(newName, item.Name, StringComparison.Ordinal);

            result.Rows.Add(new RenamePreviewRow
            {
                OriginalFullPath = item.FullPath,
                OriginalName = item.Name,
                NewName = newName,
                IsDirectory = item.IsDirectory,
                WillChange = willChange,
                IsSelected = true
            });
        }

        RecomputeConflicts(result, pathExistsOnDisk);
        return result;
    }

    public static void RecomputeConflicts(
        RenamePreviewResult preview,
        Func<string, bool>? pathExistsOnDisk = null)
    {
        pathExistsOnDisk ??= static p => File.Exists(p) || Directory.Exists(p);

        // Check sibling collisions in the original folder, even after a selection change.
        foreach (RenamePreviewRow row in preview.Rows)
        {
            row.NewFullPath = Path.Join(Path.GetDirectoryName(row.OriginalFullPath), row.NewName);
            row.HasConflict = false;
            row.ConflictReason = null;
        }

        // Active rows participating in the rename
        var activeRows = preview.Rows.Where(r => r.IsSelected && r.WillChange).ToList();

        // Set of original paths that will actually vacate their current path
        var vacatingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RenamePreviewRow row in activeRows)
        {
            vacatingPaths.Add(row.OriginalFullPath);
        }

        // Count target path occurrences among active rows (case-insensitive for Windows)
        var targetCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (RenamePreviewRow row in activeRows)
        {
            targetCounts[row.NewFullPath] = targetCounts.TryGetValue(row.NewFullPath, out int c) ? c + 1 : 1;
        }

        // Also include unselected/unchanged rows as occupied paths in the same set
        var stationaryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RenamePreviewRow row in preview.Rows)
        {
            if (!row.IsSelected || !row.WillChange)
            {
                stationaryPaths.Add(row.OriginalFullPath);
            }
        }

        int changedCount = 0;
        int conflictCount = 0;

        foreach (RenamePreviewRow row in preview.Rows)
        {
            if (!row.WillChange)
            {
                continue;
            }

            if (row.IsSelected)
            {
                changedCount++;
            }

            string? invalidReason = ValidateFileName(row.NewName);
            if (invalidReason is not null)
            {
                row.HasConflict = true;
                row.ConflictReason = invalidReason;
                if (row.IsSelected) conflictCount++;
                continue;
            }

            if (row.IsSelected && targetCounts.TryGetValue(row.NewFullPath, out int count) && count > 1)
            {
                row.HasConflict = true;
                row.ConflictReason = "Duplicate target name in batch";
                conflictCount++;
                continue;
            }

            bool samePathDifferentCase = string.Equals(
                row.OriginalFullPath,
                row.NewFullPath,
                StringComparison.OrdinalIgnoreCase);

            if (!samePathDifferentCase)
            {
                bool hitsStationary = stationaryPaths.Contains(row.NewFullPath);
                bool hitsDiskOutsideBatch = !vacatingPaths.Contains(row.NewFullPath) && pathExistsOnDisk(row.NewFullPath);
                if (hitsStationary || hitsDiskOutsideBatch)
                {
                    row.HasConflict = true;
                    row.ConflictReason = "Target already exists on disk";
                    if (row.IsSelected) conflictCount++;
                }
            }
        }

        // Resolve final paths top-down for previews, CSV export and undo records.
        // A renamed grandparent may have unchanged directories below it.
        if (activeRows.Any(row => row.IsDirectory))
        {
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in preview.Rows.OrderBy(r => r.OriginalFullPath.Length))
            {
                var parent = Path.GetDirectoryName(row.OriginalFullPath);
                while (!string.IsNullOrEmpty(parent))
                {
                    if (destinations.TryGetValue(parent, out var destination))
                    {
                        row.NewFullPath = destination + row.NewFullPath[parent.Length..];
                        break;
                    }
                    parent = Path.GetDirectoryName(parent);
                }

                if (row.IsDirectory && row.IsSelected && row.WillChange && !row.HasConflict)
                {
                    destinations[row.OriginalFullPath] = row.NewFullPath;
                }
            }
        }

        preview.ChangedCount = changedCount;
        preview.ConflictCount = conflictCount;
    }

    public RenameApplyResult Apply(IReadOnlyList<RenamePreviewRow> rows, string folder)
    {
        var candidates = rows.Where(r => r.IsSelected && r.WillChange).ToList();
        if (candidates.Count == 0)
        {
            return RenameApplyResult.Fail("No selected items have pending changes.");
        }

        if (candidates.Any(r => r.HasConflict))
        {
            return RenameApplyResult.Fail("Resolve all conflicts before applying.");
        }

        var operations = candidates
            .Select(r => new RenameOperation(r.OriginalFullPath, r.NewFullPath))
            .ToList();

        RenameApplyResult execResult = ExecuteTwoPhaseRename(operations);
        if (!execResult.Success)
        {
            return execResult;
        }

        var record = new RenameBatchRecord
        {
            TimestampUtc = DateTime.UtcNow,
            Folder = folder,
            Operations = operations
        };
        _undoStack.Push(record);
        execResult.Record = record;
        return execResult;
    }

    public RenameApplyResult UndoLastBatch()
    {
        if (_undoStack.Count == 0)
        {
            return RenameApplyResult.Fail("Nothing to undo.");
        }

        RenameBatchRecord record = _undoStack.Pop();
        var reverseOps = record.Operations
            .AsEnumerable()
            .Reverse()
            .Select(op => new RenameOperation(op.NewPath, op.OldPath))
            .ToList();

        RenameApplyResult execResult = ExecuteTwoPhaseRename(reverseOps);
        if (!execResult.Success)
        {
            if (execResult.RolledBack)
            {
                _undoStack.Push(record);
            }
            return execResult;
        }

        execResult.Record = record;
        return execResult;
    }

    public static string ExportPreviewCsv(IReadOnlyList<RenamePreviewRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Selected,Type,OriginalName,NewName,Status,ConflictReason,OriginalFullPath,NewFullPath");
        foreach (RenamePreviewRow row in rows)
        {
            string status = row.HasConflict ? "Conflict" : (row.WillChange ? "Changed" : "Unchanged");
            sb.Append(row.IsSelected ? "true" : "false").Append(',');
            sb.Append(row.IsDirectory ? "Folder" : "File").Append(',');
            sb.Append(CsvEscape(row.OriginalName)).Append(',');
            sb.Append(CsvEscape(row.NewName)).Append(',');
            sb.Append(status).Append(',');
            sb.Append(CsvEscape(row.ConflictReason ?? string.Empty)).Append(',');
            sb.Append(CsvEscape(row.OriginalFullPath)).Append(',');
            sb.Append(CsvEscape(row.NewFullPath)).AppendLine();
        }

        return sb.ToString();
    }

    private static string ComputeNewName(
        RenameItem item,
        RenameRuleOptions options,
        Regex? searchRegex,
        bool hasCounterToken,
        ref long counter)
    {
        (string prefix, string target, string suffix) = SplitByScope(item, options.Scope);

        // ExtensionOnly on a folder or extension-less file: nothing to transform.
        if (options.Scope == RenameScope.ExtensionOnly && string.IsNullOrEmpty(target))
        {
            return item.Name;
        }

        string search = options.SearchPattern ?? string.Empty;
        string replace = options.ReplacePattern ?? string.Empty;

        bool matched;
        string transformed = target;

        if (string.IsNullOrEmpty(search))
        {
            matched = true;
            if (!string.IsNullOrEmpty(replace))
            {
                transformed = ExpandCounterTokens(replace, counter, options.EnumeratePadding);
            }
        }
        else if (options.UseRegex && searchRegex is not null)
        {
            if (options.MatchAllOccurrences && !string.Equals(search, ".*", StringComparison.Ordinal))
            {
                matched = searchRegex.IsMatch(target);
                if (matched)
                {
                    string expandedReplace = ExpandCounterTokens(replace, counter, options.EnumeratePadding);
                    transformed = searchRegex.Replace(target, expandedReplace);
                }
            }
            else
            {
                Match m = searchRegex.Match(target);
                matched = m.Success;
                if (matched)
                {
                    string expandedReplace = ExpandCounterTokens(replace, counter, options.EnumeratePadding);
                    transformed = searchRegex.Replace(target, expandedReplace, 1);
                }
            }
        }
        else
        {
            StringComparison cmp = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int idx = target.IndexOf(search, cmp);
            matched = idx >= 0;
            if (matched)
            {
                string expandedReplace = ExpandCounterTokens(replace, counter, options.EnumeratePadding);
                transformed = options.MatchAllOccurrences
                    ? ReplaceAllPlain(target, search, expandedReplace, cmp)
                    : string.Concat(target.AsSpan(0, idx), expandedReplace, target.AsSpan(idx + search.Length));
            }
        }

        if (!matched)
        {
            return item.Name;
        }

        if (options.CaseTransform != CaseTransform.None)
        {
            transformed = CaseConverter.Apply(transformed, options.CaseTransform);
        }

        bool usedCounter = hasCounterToken && (!string.IsNullOrEmpty(search) || !string.IsNullOrEmpty(replace));
        if (options.EnumerateItems && !usedCounter)
        {
            string formattedCounter = FormatCounter(counter, options.EnumeratePadding > 0 ? options.EnumeratePadding : 1);
            if (options.Scope == RenameScope.NameAndExtension && !item.IsDirectory)
            {
                string stem = Path.GetFileNameWithoutExtension(transformed);
                string ext = Path.GetExtension(transformed);
                transformed = $"{stem}_{formattedCounter}{ext}";
            }
            else
            {
                transformed = $"{transformed}_{formattedCounter}";
            }
            usedCounter = true;
        }

        if (usedCounter || hasCounterToken)
        {
            counter += options.EnumerateStep;
        }

        return string.Concat(prefix, transformed, suffix);
    }

    private static (string Prefix, string Target, string Suffix) SplitByScope(RenameItem item, RenameScope scope)
    {
        if (item.IsDirectory || scope == RenameScope.NameAndExtension)
        {
            return (string.Empty, item.Name, string.Empty);
        }

        string extWithDot = Path.GetExtension(item.Name);
        if (scope == RenameScope.NameOnly)
        {
            string stem = Path.GetFileNameWithoutExtension(item.Name);
            return (string.Empty, stem, extWithDot);
        }

        // ExtensionOnly
        if (string.IsNullOrEmpty(extWithDot) || extWithDot.Length <= 1)
        {
            return (item.Name, string.Empty, string.Empty);
        }

        string stemWithDot = item.Name.Substring(0, item.Name.Length - extWithDot.Length + 1);
        string extNoDot = extWithDot.Substring(1);
        return (stemWithDot, extNoDot, string.Empty);
    }

    private static string ExpandCounterTokens(string replacePattern, long counter, int defaultPadding)
    {
        if (string.IsNullOrEmpty(replacePattern) || !replacePattern.Contains("${counter", StringComparison.Ordinal))
        {
            return replacePattern;
        }

        return CounterTokenRegex.Replace(replacePattern, match =>
        {
            int pad = defaultPadding;
            if (match.Groups[1].Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitPad))
            {
                pad = explicitPad;
            }

            return FormatCounter(counter, pad);
        });
    }

    private static string FormatCounter(long value, int padding)
    {
        int width = Math.Clamp(padding, 1, 16);
        return value.ToString($"D{width}", CultureInfo.InvariantCulture);
    }

    private static string ReplaceAllPlain(string source, string search, string replacement, StringComparison comparison)
    {
        var sb = new StringBuilder(source.Length);
        int pos = 0;
        while (pos < source.Length)
        {
            int idx = source.IndexOf(search, pos, comparison);
            if (idx < 0)
            {
                sb.Append(source, pos, source.Length - pos);
                break;
            }

            sb.Append(source, pos, idx - pos);
            sb.Append(replacement);
            pos = idx + search.Length;
        }

        return sb.ToString();
    }

    private static string? ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Resulting name is empty";
        }

        if (name.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            return "Contains invalid Windows filename character";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return "Name cannot end with a space or period";
        }

        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        if (ReservedDeviceNames.Contains(stem))
        {
            return $"Reserved Windows device name '{stem}'";
        }

        return null;
    }

    private static RenameApplyResult ExecuteTwoPhaseRename(IReadOnlyList<RenameOperation> operations)
    {
        // Finish all sibling swaps before moving their parent. Recording both phases
        // means rollback restores the parent path before touching any of its children.
        var moves = new Stack<(string From, string To, bool IsDir)>(operations.Count * 2);

        void Move(string from, string to, bool isDir)
        {
            MoveEntry(from, to, isDir);
            moves.Push((from, to, isDir));
        }

        try
        {
            var groups = operations
                .GroupBy(op => Path.GetDirectoryName(op.OldPath) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Key.Length);
            foreach (var group in groups)
            {
                var staged = new List<(string Temp, string Target, bool IsDir)>();
                foreach (var op in group)
                {
                    bool isDir = Directory.Exists(op.OldPath);
                    if (!isDir && !File.Exists(op.OldPath))
                    {
                        throw new FileNotFoundException($"Source item no longer exists: '{op.OldPath}'", op.OldPath);
                    }

                    string temp = Path.Combine(group.Key, $".__pr_tmp_{Guid.NewGuid():N}");
                    // The recorded destination includes any ancestor renames still to come.
                    string target = Path.Combine(group.Key, Path.GetFileName(op.NewPath));
                    Move(op.OldPath, temp, isDir);
                    staged.Add((temp, target, isDir));
                }

                foreach (var (temp, target, isDir) in staged)
                {
                    Move(temp, target, isDir);
                }
            }

            return new RenameApplyResult { Success = true, RenamedCount = operations.Count };
        }
        catch (Exception ex)
        {
            bool rollbackOk = true;
            while (moves.TryPop(out var move))
            {
                try
                {
                    MoveEntry(move.To, move.From, move.IsDir);
                }
                catch
                {
                    rollbackOk = false;
                }
            }

            string error = rollbackOk ? ex.Message : $"{ex.Message} Rollback was incomplete. Check the affected folders.";
            return RenameApplyResult.Fail(error, rolledBack: rollbackOk);
        }
    }

    private static void MoveEntry(string source, string destination, bool isDir)
    {
        if (isDir)
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    private static List<Regex> CompileGlobs(string? filter)
    {
        var result = new List<Regex>();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return result;
        }

        string[] parts = filter.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            if (part == "*" || part == "*.*")
            {
                result.Clear();
                return result;
            }

            string pattern = "^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            result.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout));
        }

        return result;
    }

    private static bool MatchesAnyGlob(string name, List<Regex> globs)
    {
        if (globs.Count == 0)
        {
            return true;
        }

        foreach (Regex g in globs)
        {
            if (g.IsMatch(name))
            {
                return true;
            }
        }

        return false;
    }

    private static string CsvEscape(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}

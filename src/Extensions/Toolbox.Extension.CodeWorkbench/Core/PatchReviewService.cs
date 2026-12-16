using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Guarded patch parser, conflict detector, atomic applier, and in-memory undo manager.
/// Supports both standard unified diffs (<c>--- a/...</c>, <c>+++ b/...</c>, <c>@@ ... @@</c>)
/// and whole-file replacement specs (<c>=== FILE: ... ===</c> ... <c>=== END FILE ===</c>),
/// while strictly preserving CRLF/LF line endings and checking baseline SHA-256 hashes before writing.
/// </summary>
public sealed class PatchReviewService
{
    private static readonly Regex HunkHeaderRegex = new(
        @"^@@\s+-(?<oldStart>\d+)(?:,(?<oldCount>\d+))?\s+\+(?<newStart>\d+)(?:,(?<newCount>\d+))?\s+@@",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WholeFileHeaderRegex = new(
        @"^===\s*FILE:\s*(?<path>.+?)\s*===$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WholeFileEndRegex = new(
        @"^===\s*END\s+FILE\s*===$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Stack<UndoBatch> _undoStack = new();

    public int UndoDepth => _undoStack.Count;

    public bool CanUndo => _undoStack.Count > 0;

    public static string ComputeSha256(string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string NormalizeLineEndings(string content, bool useCrLf)
    {
        string normalizedLf = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        return useCrLf ? normalizedLf.Replace("\n", "\r\n", StringComparison.Ordinal) : normalizedLf;
    }

    /// <summary>
    /// Creates a guarded <see cref="PatchEntry"/> for a whole-file replacement against disk state.
    /// </summary>
    public PatchEntry CreateWholeFileEntry(
        string targetPath,
        string proposedContent,
        string? expectedBaselineContent = null)
    {
        string fullPath = Path.GetFullPath(targetPath);
        bool exists = File.Exists(fullPath);
        string diskContent = exists ? File.ReadAllText(fullPath, Encoding.UTF8) : string.Empty;
        bool usesCrLf = exists
            ? diskContent.Contains("\r\n", StringComparison.Ordinal)
            : (proposedContent ?? string.Empty).Contains("\r\n", StringComparison.Ordinal);

        string alignedProposed = NormalizeLineEndings(proposedContent ?? string.Empty, usesCrLf);
        bool hasConflict = false;
        string? conflictReason = null;

        if (expectedBaselineContent is not null)
        {
            string expectedHash = ComputeSha256(expectedBaselineContent);
            string diskHash = ComputeSha256(diskContent);
            if (!string.Equals(expectedHash, diskHash, StringComparison.Ordinal))
            {
                hasConflict = true;
                conflictReason = "Current disk file does not match expected baseline content.";
            }
        }

        (int added, int removed, string diffPreview) = BuildUnifiedPreview(fullPath, diskContent, alignedProposed);

        return new PatchEntry
        {
            TargetPath = fullPath,
            OriginalContent = diskContent,
            ProposedContent = alignedProposed,
            UsesCrLf = usesCrLf,
            AddedLines = added,
            RemovedLines = removed,
            IsSelected = !hasConflict,
            HasConflict = hasConflict,
            ConflictReason = conflictReason,
            BaselineSha256 = exists ? ComputeSha256(diskContent) : null,
            IsNewFile = !exists,
            DiffPreview = diffPreview
        };
    }

    /// <summary>
    /// Parses either a standard unified diff or whole-file replacement spec against <paramref name="rootDirectory"/>.
    /// </summary>
    public PatchParseResult ParsePatch(string patchText, string? rootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(patchText))
        {
            return new PatchParseResult(false, Array.Empty<PatchEntry>(), Array.Empty<string>(), "Patch text is empty.");
        }

        string baseDir = string.IsNullOrWhiteSpace(rootDirectory)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(rootDirectory);

        string normalized = patchText.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        if (lines.Any(l => WholeFileHeaderRegex.IsMatch(l.Trim())))
        {
            return ParseWholeFileSpec(lines, baseDir);
        }

        return ParseUnifiedDiff(lines, baseDir);
    }

    /// <summary>
    /// Re-verifies baseline hashes on disk for all entries without writing anything.
    /// </summary>
    public int RefreshConflicts(IEnumerable<PatchEntry> entries)
    {
        int conflicts = 0;
        foreach (PatchEntry entry in entries)
        {
            if (ValidateEntryAgainstDisk(entry))
            {
                continue;
            }
            conflicts++;
        }
        return conflicts;
    }

    /// <summary>
    /// Atomically applies all selected <see cref="PatchEntry"/> items after verifying explicit confirmation
    /// and re-checking baseline SHA-256 hashes on disk. Pushes a snapshot onto the in-memory undo stack.
    /// </summary>
    public PatchApplyResult ApplySelected(IEnumerable<PatchEntry> entries, bool confirmed)
    {
        if (!confirmed)
        {
            return new PatchApplyResult(
                Success: false,
                AppliedCount: 0,
                ConflictCount: 0,
                AppliedPaths: Array.Empty<string>(),
                Errors: new[] { "Explicit confirmation is required before applying patches." },
                UndoBatchId: null);
        }

        List<PatchEntry> selected = entries.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return new PatchApplyResult(
                Success: false,
                AppliedCount: 0,
                ConflictCount: 0,
                AppliedPaths: Array.Empty<string>(),
                Errors: new[] { "No patch files are selected." },
                UndoBatchId: null);
        }

        var errors = new List<string>();
        int conflictCount = 0;

        // Pre-flight guard: verify every selected entry BEFORE writing any file.
        foreach (PatchEntry entry in selected)
        {
            if (entry.HasConflict)
            {
                conflictCount++;
                errors.Add($"Conflict in '{entry.TargetPath}': {entry.ConflictReason ?? "Patch conflict detected."}");
                continue;
            }

            if (!ValidateEntryAgainstDisk(entry))
            {
                conflictCount++;
                errors.Add($"Conflict in '{entry.TargetPath}': {entry.ConflictReason}");
            }
        }

        if (conflictCount > 0)
        {
            return new PatchApplyResult(
                Success: false,
                AppliedCount: 0,
                ConflictCount: conflictCount,
                AppliedPaths: Array.Empty<string>(),
                Errors: errors,
                UndoBatchId: null);
        }

        var snapshots = new List<FileUndoSnapshot>(selected.Count);
        var appliedPaths = new List<string>(selected.Count);

        try
        {
            // Snapshot exact original bytes first
            foreach (PatchEntry entry in selected)
            {
                string fullPath = Path.GetFullPath(entry.TargetPath);
                bool existed = File.Exists(fullPath);
                byte[]? originalBytes = existed ? File.ReadAllBytes(fullPath) : null;
                snapshots.Add(new FileUndoSnapshot(fullPath, existed, originalBytes));
            }

            // Apply each selected entry atomically preserving exact CRLF/LF endings
            foreach (PatchEntry entry in selected)
            {
                string fullPath = Path.GetFullPath(entry.TargetPath);
                string? dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string contentToWrite = NormalizeLineEndings(entry.ProposedContent, entry.UsesCrLf);
                string tempPath = fullPath + ".patchtmp." + Guid.NewGuid().ToString("N")[..8];
                File.WriteAllText(tempPath, contentToWrite, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, fullPath, overwrite: true);

                // Update baseline hash to the newly written file so state reflects disk
                entry.OriginalContent = contentToWrite;
                entry.BaselineSha256 = ComputeSha256(contentToWrite);
                entry.IsNewFile = false;
                appliedPaths.Add(fullPath);
            }

            var batch = new UndoBatch("undo-" + Guid.NewGuid().ToString("N")[..10], DateTimeOffset.UtcNow, snapshots);
            _undoStack.Push(batch);

            return new PatchApplyResult(
                Success: true,
                AppliedCount: appliedPaths.Count,
                ConflictCount: 0,
                AppliedPaths: appliedPaths,
                Errors: Array.Empty<string>(),
                UndoBatchId: batch.Id);
        }
        catch (Exception ex)
        {
            // Roll back any partially written files in this batch
            RestoreSnapshots(snapshots, out _);
            errors.Add($"Atomic apply failed and rolled back: {ex.Message}");
            return new PatchApplyResult(
                Success: false,
                AppliedCount: 0,
                ConflictCount: 0,
                AppliedPaths: Array.Empty<string>(),
                Errors: errors,
                UndoBatchId: null);
        }
    }

    /// <summary>
    /// Restores the exact previous disk state from the most recent applied patch batch.
    /// </summary>
    public PatchUndoResult UndoLastApply()
    {
        if (_undoStack.Count == 0)
        {
            return new PatchUndoResult(false, 0, Array.Empty<string>(), new[] { "No applied patch batches available to undo." });
        }

        UndoBatch batch = _undoStack.Pop();
        List<string> restored = RestoreSnapshots(batch.Snapshots, out List<string> errors);
        return new PatchUndoResult(
            Success: errors.Count == 0,
            RestoredCount: restored.Count,
            RestoredPaths: restored,
            Errors: errors);
    }

    /// <summary>
    /// Generates a safe demo target file in a temp sandbox directory and returns a ready-to-review unified diff.
    /// </summary>
    public (string SandboxDir, string SamplePatchText) CreateSafeDemoPatch(string? sandboxDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(sandboxDirectory)
            ? Path.Combine(Path.GetTempPath(), "WinUIToolbox-PatchDemo")
            : sandboxDirectory;

        Directory.CreateDirectory(dir);
        string targetFile = Path.Combine(dir, "service-settings.json");

        string baseline =
            "{\r\n" +
            "  \"service\": \"code-workbench\",\r\n" +
            "  \"retryCount\": 2,\r\n" +
            "  \"timeoutSeconds\": 15,\r\n" +
            "  \"enableCache\": false\r\n" +
            "}\r\n";

        File.WriteAllText(targetFile, baseline, new UTF8Encoding(false));

        string patch =
            "--- a/service-settings.json\n" +
            "+++ b/service-settings.json\n" +
            "@@ -1,6 +1,7 @@\n" +
            " {\n" +
            "   \"service\": \"code-workbench\",\n" +
            "-  \"retryCount\": 2,\n" +
            "-  \"timeoutSeconds\": 15,\n" +
            "-  \"enableCache\": false\n" +
            "+  \"retryCount\": 4,\n" +
            "+  \"timeoutSeconds\": 30,\n" +
            "+  \"enableCache\": true,\n" +
            "+  \"diagnosticsMode\": \"strict\"\n" +
            " }\n";

        return (dir, patch);
    }

    private PatchParseResult ParseWholeFileSpec(string[] lines, string baseDir)
    {
        var entries = new List<PatchEntry>();
        var warnings = new List<string>();

        int i = 0;
        while (i < lines.Length)
        {
            Match header = WholeFileHeaderRegex.Match(lines[i].Trim());
            if (!header.Success)
            {
                i++;
                continue;
            }

            string rawPath = header.Groups["path"].Value.Trim();
            i++;
            var body = new List<string>();
            bool foundEnd = false;

            while (i < lines.Length)
            {
                if (WholeFileEndRegex.IsMatch(lines[i].Trim()))
                {
                    foundEnd = true;
                    i++;
                    break;
                }
                body.Add(lines[i]);
                i++;
            }

            if (!foundEnd)
            {
                warnings.Add($"Whole-file block for '{rawPath}' reached EOF without '=== END FILE ==='.");
            }

            string resolved = ResolveTargetPath(rawPath, baseDir);
            string proposed = string.Join("\n", body);
            if (body.Count > 0)
            {
                proposed += "\n";
            }
            entries.Add(CreateWholeFileEntry(resolved, proposed));
        }

        if (entries.Count == 0)
        {
            return new PatchParseResult(false, entries, warnings, "No valid whole-file replacement blocks found.");
        }

        return new PatchParseResult(true, entries, warnings);
    }

    private PatchParseResult ParseUnifiedDiff(string[] lines, string baseDir)
    {
        var entries = new List<PatchEntry>();
        var warnings = new List<string>();

        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];

            if (!line.StartsWith("--- ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            string oldHeader = ExtractDiffPath(line[4..]);
            i++;
            if (i >= lines.Length || !lines[i].StartsWith("+++ ", StringComparison.Ordinal))
            {
                warnings.Add($"Skipping incomplete diff header after '--- {oldHeader}'.");
                continue;
            }

            string newHeader = ExtractDiffPath(lines[i][4..]);
            i++;

            bool isNewFile = string.Equals(oldHeader, "/dev/null", StringComparison.OrdinalIgnoreCase);
            string chosenRelative = isNewFile ? newHeader : (string.Equals(newHeader, "/dev/null", StringComparison.OrdinalIgnoreCase) ? oldHeader : newHeader);
            string targetPath = ResolveTargetPath(chosenRelative, baseDir);

            var hunks = new List<DiffHunk>();
            var previewBuilder = new StringBuilder();
            previewBuilder.AppendLine($"--- {oldHeader}");
            previewBuilder.AppendLine($"+++ {newHeader}");

            while (i < lines.Length &&
                   !lines[i].StartsWith("--- ", StringComparison.Ordinal) &&
                   !lines[i].StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Match hunkMatch = HunkHeaderRegex.Match(lines[i]);
                if (!hunkMatch.Success)
                {
                    i++;
                    continue;
                }

                int oldStart = int.Parse(hunkMatch.Groups["oldStart"].Value);
                int oldCount = hunkMatch.Groups["oldCount"].Success ? int.Parse(hunkMatch.Groups["oldCount"].Value) : 1;
                int newStart = int.Parse(hunkMatch.Groups["newStart"].Value);
                int newCount = hunkMatch.Groups["newCount"].Success ? int.Parse(hunkMatch.Groups["newCount"].Value) : 1;

                previewBuilder.AppendLine(lines[i]);
                i++;

                var hunkLines = new List<string>();
                int consumedOld = 0;
                int consumedNew = 0;
                bool noTrailingNewline = false;

                while (i < lines.Length &&
                       !lines[i].StartsWith("@@ ", StringComparison.Ordinal) &&
                       !lines[i].StartsWith("--- ", StringComparison.Ordinal) &&
                       !lines[i].StartsWith("diff --git ", StringComparison.Ordinal))
                {
                    string hLine = lines[i];
                    if (hLine.StartsWith("\\ No newline at end of file", StringComparison.Ordinal))
                    {
                        noTrailingNewline = true;
                        previewBuilder.AppendLine(hLine);
                        i++;
                        continue;
                    }

                    if (hLine.Length == 0)
                    {
                        // Trailing blank line at end of unified diff input
                        if (consumedOld >= oldCount && consumedNew >= newCount)
                        {
                            i++;
                            break;
                        }
                        hunkLines.Add(" ");
                        previewBuilder.AppendLine(" ");
                        consumedOld++;
                        consumedNew++;
                        i++;
                        continue;
                    }

                    char prefix = hLine[0];
                    if (prefix == ' ')
                    {
                        hunkLines.Add(hLine);
                        previewBuilder.AppendLine(hLine);
                        consumedOld++;
                        consumedNew++;
                        i++;
                    }
                    else if (prefix == '-')
                    {
                        hunkLines.Add(hLine);
                        previewBuilder.AppendLine(hLine);
                        consumedOld++;
                        i++;
                    }
                    else if (prefix == '+')
                    {
                        hunkLines.Add(hLine);
                        previewBuilder.AppendLine(hLine);
                        consumedNew++;
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                hunks.Add(new DiffHunk(oldStart, oldCount, newStart, newCount, hunkLines, noTrailingNewline));
            }

            if (hunks.Count == 0)
            {
                warnings.Add($"Diff section for '{chosenRelative}' contained no hunks.");
                continue;
            }

            PatchEntry entry = BuildUnifiedPatchEntry(targetPath, isNewFile, hunks, previewBuilder.ToString().TrimEnd());
            entries.Add(entry);
        }

        if (entries.Count == 0)
        {
            return new PatchParseResult(false, entries, warnings, "No unified diff file sections ('---' / '+++' / '@@') found.");
        }

        return new PatchParseResult(true, entries, warnings);
    }

    private static PatchEntry BuildUnifiedPatchEntry(
        string targetPath,
        bool declaredNewFile,
        List<DiffHunk> hunks,
        string diffPreview)
    {
        bool exists = File.Exists(targetPath);
        string diskContent = exists ? File.ReadAllText(targetPath, Encoding.UTF8) : string.Empty;
        bool usesCrLf = exists ? diskContent.Contains("\r\n", StringComparison.Ordinal) : true;
        bool hadTrailingNewline = exists && (diskContent.EndsWith('\n') || diskContent.EndsWith('\r'));

        int added = 0;
        int removed = 0;
        foreach (DiffHunk h in hunks)
        {
            foreach (string l in h.Lines)
            {
                if (l.StartsWith('+')) added++;
                else if (l.StartsWith('-')) removed++;
            }
        }

        if (!exists && !declaredNewFile)
        {
            return new PatchEntry
            {
                TargetPath = targetPath,
                OriginalContent = string.Empty,
                ProposedContent = string.Empty,
                UsesCrLf = usesCrLf,
                AddedLines = added,
                RemovedLines = removed,
                IsSelected = false,
                HasConflict = true,
                ConflictReason = $"Target file does not exist on disk: '{targetPath}'.",
                BaselineSha256 = null,
                IsNewFile = false,
                DiffPreview = diffPreview
            };
        }

        if (exists && declaredNewFile)
        {
            return new PatchEntry
            {
                TargetPath = targetPath,
                OriginalContent = diskContent,
                ProposedContent = diskContent,
                UsesCrLf = usesCrLf,
                AddedLines = added,
                RemovedLines = removed,
                IsSelected = false,
                HasConflict = true,
                ConflictReason = "Patch creates a new file, but target already exists on disk.",
                BaselineSha256 = ComputeSha256(diskContent),
                IsNewFile = true,
                DiffPreview = diffPreview
            };
        }

        List<string> sourceLines = SplitContentLines(diskContent);
        var resultLines = new List<string>(sourceLines);
        int lineOffset = 0;
        bool hasConflict = false;
        string? conflictReason = null;
        bool suppressTrailingNewline = false;

        foreach (DiffHunk hunk in hunks)
        {
            if (hunk.NoTrailingNewline)
            {
                suppressTrailingNewline = true;
            }

            List<string> expectedOld = hunk.Lines
                .Where(l => l.StartsWith(' ') || l.StartsWith('-'))
                .Select(l => l[1..])
                .ToList();

            List<string> replacementNew = hunk.Lines
                .Where(l => l.StartsWith(' ') || l.StartsWith('+'))
                .Select(l => l[1..])
                .ToList();

            int expectedIndex = hunk.OldStart == 0 ? 0 : Math.Max(0, hunk.OldStart - 1 + lineOffset);
            int matchedIndex = FindBestHunkIndex(resultLines, expectedOld, expectedIndex);

            if (matchedIndex < 0)
            {
                hasConflict = true;
                conflictReason = $"Hunk @@ -{hunk.OldStart},{hunk.OldCount} +{hunk.NewStart},{hunk.NewCount} @@ does not match current file lines.";
                break;
            }

            resultLines.RemoveRange(matchedIndex, expectedOld.Count);
            resultLines.InsertRange(matchedIndex, replacementNew);
            lineOffset += replacementNew.Count - expectedOld.Count;
        }

        string lineSep = usesCrLf ? "\r\n" : "\n";
        string proposed = string.Join(lineSep, resultLines);
        if (resultLines.Count > 0 && !suppressTrailingNewline && (hadTrailingNewline || declaredNewFile))
        {
            proposed += lineSep;
        }

        return new PatchEntry
        {
            TargetPath = targetPath,
            OriginalContent = diskContent,
            ProposedContent = hasConflict ? diskContent : proposed,
            UsesCrLf = usesCrLf,
            AddedLines = added,
            RemovedLines = removed,
            IsSelected = !hasConflict,
            HasConflict = hasConflict,
            ConflictReason = conflictReason,
            BaselineSha256 = exists ? ComputeSha256(diskContent) : null,
            IsNewFile = declaredNewFile && !exists,
            DiffPreview = diffPreview
        };
    }

    private static bool ValidateEntryAgainstDisk(PatchEntry entry)
    {
        string fullPath = Path.GetFullPath(entry.TargetPath);
        bool exists = File.Exists(fullPath);

        if (entry.IsNewFile)
        {
            if (exists)
            {
                entry.HasConflict = true;
                entry.ConflictReason = "Target file was created on disk since patch review.";
                return false;
            }
            return true;
        }

        if (!exists)
        {
            entry.HasConflict = true;
            entry.ConflictReason = "Target file no longer exists on disk.";
            return false;
        }

        string currentDisk = File.ReadAllText(fullPath, Encoding.UTF8);
        string currentHash = ComputeSha256(currentDisk);
        if (!string.Equals(currentHash, entry.BaselineSha256, StringComparison.Ordinal))
        {
            entry.HasConflict = true;
            entry.ConflictReason = "File modified on disk since review (baseline SHA-256 mismatch).";
            return false;
        }

        return true;
    }

    private static List<string> RestoreSnapshots(IReadOnlyList<FileUndoSnapshot> snapshots, out List<string> errors)
    {
        var restored = new List<string>();
        errors = new List<string>();

        for (int i = snapshots.Count - 1; i >= 0; i--)
        {
            FileUndoSnapshot snap = snapshots[i];
            try
            {
                if (!snap.ExistedBefore)
                {
                    if (File.Exists(snap.TargetPath))
                    {
                        File.Delete(snap.TargetPath);
                    }
                    restored.Add(snap.TargetPath);
                }
                else if (snap.OriginalBytes is not null)
                {
                    string? dir = Path.GetDirectoryName(snap.TargetPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string tempPath = snap.TargetPath + ".undotmp." + Guid.NewGuid().ToString("N")[..8];
                    File.WriteAllBytes(tempPath, snap.OriginalBytes);
                    File.Move(tempPath, snap.TargetPath, overwrite: true);
                    restored.Add(snap.TargetPath);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to restore '{snap.TargetPath}': {ex.Message}");
            }
        }

        return restored;
    }

    private static int FindBestHunkIndex(List<string> lines, List<string> expectedOld, int preferredIndex)
    {
        if (expectedOld.Count == 0)
        {
            return Math.Clamp(preferredIndex, 0, lines.Count);
        }

        if (MatchesAt(lines, expectedOld, preferredIndex))
        {
            return preferredIndex;
        }

        // Small fuzz window (±5 lines) for shifted context
        for (int delta = 1; delta <= 5; delta++)
        {
            if (MatchesAt(lines, expectedOld, preferredIndex - delta))
            {
                return preferredIndex - delta;
            }
            if (MatchesAt(lines, expectedOld, preferredIndex + delta))
            {
                return preferredIndex + delta;
            }
        }

        return -1;
    }

    private static bool MatchesAt(List<string> lines, List<string> expected, int index)
    {
        if (index < 0 || index + expected.Count > lines.Count)
        {
            return false;
        }

        for (int j = 0; j < expected.Count; j++)
        {
            if (!string.Equals(lines[index + j], expected[j], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static List<string> SplitContentLines(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return new List<string>();
        }

        string lf = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (lf.EndsWith('\n'))
        {
            lf = lf[..^1];
        }
        return lf.Split('\n').ToList();
    }

    private static string ExtractDiffPath(string rawHeader)
    {
        string trimmed = rawHeader.Trim();
        int tabIdx = trimmed.IndexOf('\t');
        if (tabIdx > 0)
        {
            trimmed = trimmed[..tabIdx].Trim();
        }

        if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
        {
            trimmed = trimmed[1..^1];
        }

        if (trimmed.StartsWith("a/", StringComparison.Ordinal) || trimmed.StartsWith("b/", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        return trimmed;
    }

    private static string ResolveTargetPath(string rawPath, string baseDir)
    {
        string cleaned = rawPath.Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(cleaned)
            ? Path.GetFullPath(cleaned)
            : Path.GetFullPath(Path.Combine(baseDir, cleaned));
    }

    private static (int Added, int Removed, string Preview) BuildUnifiedPreview(
        string targetPath,
        string originalContent,
        string proposedContent)
    {
        List<string> oldLines = SplitContentLines(originalContent);
        List<string> newLines = SplitContentLines(proposedContent);

        int prefix = 0;
        int minLen = Math.Min(oldLines.Count, newLines.Count);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int oldEnd = oldLines.Count - 1;
        int newEnd = newLines.Count - 1;
        while (oldEnd >= prefix && newEnd >= prefix && string.Equals(oldLines[oldEnd], newLines[newEnd], StringComparison.Ordinal))
        {
            oldEnd--;
            newEnd--;
        }

        int removed = Math.Max(0, oldEnd - prefix + 1);
        int added = Math.Max(0, newEnd - prefix + 1);

        var sb = new StringBuilder();
        string displayName = Path.GetFileName(targetPath);
        sb.AppendLine($"--- a/{displayName}");
        sb.AppendLine($"+++ b/{displayName}");

        if (added == 0 && removed == 0)
        {
            sb.AppendLine("@@ No textual changes @@");
            return (0, 0, sb.ToString().TrimEnd());
        }

        int ctxStart = Math.Max(0, prefix - 2);
        int ctxOldEnd = Math.Min(oldLines.Count - 1, oldEnd + 2);
        int ctxNewEnd = Math.Min(newLines.Count - 1, newEnd + 2);

        sb.AppendLine($"@@ -{ctxStart + 1},{ctxOldEnd - ctxStart + 1} +{ctxStart + 1},{ctxNewEnd - ctxStart + 1} @@");
        for (int i = ctxStart; i < prefix; i++)
        {
            sb.AppendLine(" " + oldLines[i]);
        }
        for (int i = prefix; i <= oldEnd; i++)
        {
            sb.AppendLine("-" + oldLines[i]);
        }
        for (int i = prefix; i <= newEnd; i++)
        {
            sb.AppendLine("+" + newLines[i]);
        }
        for (int i = oldEnd + 1; i <= ctxOldEnd; i++)
        {
            sb.AppendLine(" " + oldLines[i]);
        }

        return (added, removed, sb.ToString().TrimEnd());
    }

    private sealed record DiffHunk(
        int OldStart,
        int OldCount,
        int NewStart,
        int NewCount,
        List<string> Lines,
        bool NoTrailingNewline);

    private sealed record FileUndoSnapshot(
        string TargetPath,
        bool ExistedBefore,
        byte[]? OriginalBytes);

    private sealed record UndoBatch(
        string Id,
        DateTimeOffset AppliedUtc,
        List<FileUndoSnapshot> Snapshots);
}

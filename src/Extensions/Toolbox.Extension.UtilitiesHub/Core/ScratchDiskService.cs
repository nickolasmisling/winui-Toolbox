using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.UtilitiesHub.Core;

public sealed class ScratchSlotInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public List<string> Tags { get; set; } = new();

    public long ByteSize { get; set; }

    public string SavedBaseline { get; set; } = string.Empty;

    public string CurrentText { get; set; } = string.Empty;

    public bool HasUnsavedChanges => !string.Equals(CurrentText, SavedBaseline, StringComparison.Ordinal);

    public bool IsPinned { get; set; }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public ScratchSlotInfo Clone() => new()
    {
        Id = Id,
        Name = Name,
        Tags = new List<string>(Tags),
        ByteSize = ByteSize,
        SavedBaseline = SavedBaseline,
        CurrentText = CurrentText,
        IsPinned = IsPinned,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc
    };
}

public sealed record ScratchQuotaStatus(
    long UsedBytes,
    long QuotaBytes,
    int SlotCount,
    int PinnedCount,
    int UnsavedCount,
    double UsageRatio)
{
    public string UsageSummary =>
        $"{ScratchDiskService.FormatBytes(UsedBytes)} / {ScratchDiskService.FormatBytes(QuotaBytes)}";
}

public sealed record ScratchPurgeResult(
    int PurgedCount,
    long FreedBytes,
    int RemainingCount);

/// <summary>
/// Persisted multi-slot Scratch Disk manager backed by UTF-8 files under
/// <c>%LocalAppData%\WinUIToolbox\scratch-disk\</c> (or a custom directory for tests).
/// Tracks working text vs saved baselines, disk quota usage, pin protection, and export.
/// </summary>
public sealed class ScratchDiskService
{
    public const long DefaultQuotaBytes = 10L * 1024 * 1024; // 10 MiB

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly string _rootDirectory;
    private readonly string _slotsDirectory;
    private readonly string _indexFilePath;
    private readonly long _quotaBytes;
    private readonly List<ScratchSlotInfo> _slots = new();

    public event Action? DiskChanged;

    public string RootDirectory => _rootDirectory;

    public long QuotaBytes => _quotaBytes;

    public ScratchDiskService(string? rootDirectory = null, long quotaBytes = DefaultQuotaBytes)
    {
        _rootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? GetDefaultRootDirectory()
            : rootDirectory;
        _slotsDirectory = Path.Combine(_rootDirectory, "slots");
        _indexFilePath = Path.Combine(_rootDirectory, "index.json");
        _quotaBytes = Math.Max(4096L, quotaBytes);

        InitializeAndLoad();
    }

    public static string GetDefaultRootDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "WinUIToolbox", "scratch-disk");
    }

    public IReadOnlyList<ScratchSlotInfo> GetSlots()
    {
        lock (_gate)
        {
            return _slots
                .OrderByDescending(s => s.IsPinned)
                .ThenByDescending(s => s.UpdatedUtc)
                .Select(s => s.Clone())
                .ToList();
        }
    }

    public IReadOnlyList<ScratchSlotInfo> SearchSlots(string? query)
    {
        string q = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q))
        {
            return GetSlots();
        }

        lock (_gate)
        {
            return _slots
                .Where(s =>
                    s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    s.CurrentText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    s.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(s => s.IsPinned)
                .ThenByDescending(s => s.UpdatedUtc)
                .Select(s => s.Clone())
                .ToList();
        }
    }

    public ScratchSlotInfo? GetSlot(string id)
    {
        lock (_gate)
        {
            return _slots.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal))?.Clone();
        }
    }

    public ScratchQuotaStatus GetQuotaStatus()
    {
        lock (_gate)
        {
            long used = _slots.Sum(s => s.ByteSize);
            int pinned = _slots.Count(s => s.IsPinned);
            int unsaved = _slots.Count(s => s.HasUnsavedChanges);
            double ratio = _quotaBytes > 0 ? Math.Clamp((double)used / _quotaBytes, 0.0, 1.0) : 0.0;
            return new ScratchQuotaStatus(used, _quotaBytes, _slots.Count, pinned, unsaved, ratio);
        }
    }

    public ScratchSlotInfo CreateSlot(
        string name,
        string initialText = "",
        IEnumerable<string>? tags = null,
        bool isPinned = false)
    {
        string cleanName = string.IsNullOrWhiteSpace(name) ? "Untitled Scratch" : name.Trim();
        string text = initialText ?? string.Empty;
        long newBytes = ComputeSlotBytes(text, text);

        ScratchSlotInfo created;
        lock (_gate)
        {
            EnsureQuotaAllows(0L, newBytes);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            created = new ScratchSlotInfo
            {
                Id = GenerateSlotId(),
                Name = cleanName,
                Tags = NormalizeTags(tags),
                SavedBaseline = text,
                CurrentText = text,
                ByteSize = newBytes,
                IsPinned = isPinned,
                CreatedUtc = now,
                UpdatedUtc = now
            };

            _slots.Add(created);
            PersistSlotFiles(created);
            PersistIndex();
            created = created.Clone();
        }

        DiskChanged?.Invoke();
        return created;
    }

    public ScratchSlotInfo UpdateWorkingText(string id, string currentText)
    {
        string text = currentText ?? string.Empty;
        ScratchSlotInfo updated;
        lock (_gate)
        {
            ScratchSlotInfo slot = FindRequiredSlot(id);
            long newBytes = ComputeSlotBytes(text, slot.SavedBaseline);
            EnsureQuotaAllows(slot.ByteSize, newBytes);

            slot.CurrentText = text;
            slot.ByteSize = newBytes;
            slot.UpdatedUtc = DateTimeOffset.UtcNow;

            WriteAtomicText(GetCurrentFilePath(slot.Id), slot.CurrentText);
            PersistIndex();
            updated = slot.Clone();
        }

        DiskChanged?.Invoke();
        return updated;
    }

    public ScratchSlotInfo SaveBaseline(string id)
    {
        ScratchSlotInfo updated;
        lock (_gate)
        {
            ScratchSlotInfo slot = FindRequiredSlot(id);
            long newBytes = ComputeSlotBytes(slot.CurrentText, slot.CurrentText);
            EnsureQuotaAllows(slot.ByteSize, newBytes);

            slot.SavedBaseline = slot.CurrentText;
            slot.ByteSize = newBytes;
            slot.UpdatedUtc = DateTimeOffset.UtcNow;

            PersistSlotFiles(slot);
            PersistIndex();
            updated = slot.Clone();
        }

        DiskChanged?.Invoke();
        return updated;
    }

    public ScratchSlotInfo RevertToBaseline(string id)
    {
        ScratchSlotInfo updated;
        lock (_gate)
        {
            ScratchSlotInfo slot = FindRequiredSlot(id);
            slot.CurrentText = slot.SavedBaseline;
            slot.ByteSize = ComputeSlotBytes(slot.CurrentText, slot.SavedBaseline);
            slot.UpdatedUtc = DateTimeOffset.UtcNow;

            WriteAtomicText(GetCurrentFilePath(slot.Id), slot.CurrentText);
            PersistIndex();
            updated = slot.Clone();
        }

        DiskChanged?.Invoke();
        return updated;
    }

    public ScratchSlotInfo RenameSlot(string id, string newName, IEnumerable<string>? tags = null)
    {
        string cleanName = string.IsNullOrWhiteSpace(newName) ? "Untitled Scratch" : newName.Trim();
        ScratchSlotInfo updated;
        lock (_gate)
        {
            ScratchSlotInfo slot = FindRequiredSlot(id);
            slot.Name = cleanName;
            if (tags is not null)
            {
                slot.Tags = NormalizeTags(tags);
            }
            slot.UpdatedUtc = DateTimeOffset.UtcNow;
            PersistIndex();
            updated = slot.Clone();
        }

        DiskChanged?.Invoke();
        return updated;
    }

    public ScratchSlotInfo TogglePin(string id)
    {
        ScratchSlotInfo updated;
        lock (_gate)
        {
            ScratchSlotInfo slot = FindRequiredSlot(id);
            slot.IsPinned = !slot.IsPinned;
            slot.UpdatedUtc = DateTimeOffset.UtcNow;
            PersistIndex();
            updated = slot.Clone();
        }

        DiskChanged?.Invoke();
        return updated;
    }

    public ScratchSlotInfo DuplicateSlot(string id)
    {
        ScratchSlotInfo copy;
        lock (_gate)
        {
            ScratchSlotInfo source = FindRequiredSlot(id);
            long newBytes = ComputeSlotBytes(source.CurrentText, source.SavedBaseline);
            EnsureQuotaAllows(0L, newBytes);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            copy = new ScratchSlotInfo
            {
                Id = GenerateSlotId(),
                Name = $"{source.Name} (Copy)",
                Tags = new List<string>(source.Tags),
                CurrentText = source.CurrentText,
                SavedBaseline = source.SavedBaseline,
                ByteSize = newBytes,
                IsPinned = false,
                CreatedUtc = now,
                UpdatedUtc = now
            };

            _slots.Add(copy);
            PersistSlotFiles(copy);
            PersistIndex();
            copy = copy.Clone();
        }

        DiskChanged?.Invoke();
        return copy;
    }

    public bool DeleteSlot(string id)
    {
        bool removed;
        lock (_gate)
        {
            int index = _slots.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            ScratchSlotInfo target = _slots[index];
            _slots.RemoveAt(index);
            DeleteSlotFiles(target.Id);
            PersistIndex();
            removed = true;
        }

        if (removed)
        {
            DiskChanged?.Invoke();
        }

        return removed;
    }

    public ScratchPurgeResult PurgeUnpinned()
    {
        int purgedCount = 0;
        long freedBytes = 0;
        int remainingCount;

        lock (_gate)
        {
            var toRemove = _slots.Where(s => !s.IsPinned).ToList();
            foreach (ScratchSlotInfo slot in toRemove)
            {
                _slots.Remove(slot);
                DeleteSlotFiles(slot.Id);
                purgedCount++;
                freedBytes += slot.ByteSize;
            }

            if (purgedCount > 0)
            {
                PersistIndex();
            }

            remainingCount = _slots.Count;
        }

        if (purgedCount > 0)
        {
            DiskChanged?.Invoke();
        }

        return new ScratchPurgeResult(purgedCount, freedBytes, remainingCount);
    }

    public void ExportSlot(string id, string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("Destination path cannot be empty.", nameof(destinationPath));
        }

        ScratchSlotInfo slot;
        lock (_gate)
        {
            slot = FindRequiredSlot(id).Clone();
        }

        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (destinationPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            string json = JsonSerializer.Serialize(new
            {
                slot.Id,
                slot.Name,
                slot.Tags,
                slot.IsPinned,
                slot.HasUnsavedChanges,
                slot.ByteSize,
                slot.CreatedUtc,
                slot.UpdatedUtc,
                slot.CurrentText,
                slot.SavedBaseline
            }, JsonOptions);
            WriteAtomicText(destinationPath, json);
        }
        else
        {
            WriteAtomicText(destinationPath, slot.CurrentText);
        }
    }

    public static List<string> ParseTags(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return new List<string>();
        }

        return NormalizeTags(csv.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024L)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024.0)
        {
            return $"{kb.ToString("0.#", CultureInfo.InvariantCulture)} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024.0)
        {
            return $"{mb.ToString("0.##", CultureInfo.InvariantCulture)} MB";
        }

        double gb = mb / 1024.0;
        return $"{gb.ToString("0.##", CultureInfo.InvariantCulture)} GB";
    }

    private void InitializeAndLoad()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_rootDirectory);
            Directory.CreateDirectory(_slotsDirectory);
            _slots.Clear();

            if (File.Exists(_indexFilePath))
            {
                try
                {
                    string json = File.ReadAllText(_indexFilePath, Utf8NoBom);
                    List<SlotIndexRecord>? records = JsonSerializer.Deserialize<List<SlotIndexRecord>>(json, JsonOptions);
                    if (records is not null)
                    {
                        foreach (SlotIndexRecord rec in records)
                        {
                            if (string.IsNullOrWhiteSpace(rec.Id))
                            {
                                continue;
                            }

                            string safeId = SanitizeId(rec.Id);
                            string currentPath = GetCurrentFilePath(safeId);
                            string baselinePath = GetBaselineFilePath(safeId);

                            string currentText = File.Exists(currentPath) ? File.ReadAllText(currentPath, Utf8NoBom) : string.Empty;
                            string baselineText = File.Exists(baselinePath) ? File.ReadAllText(baselinePath, Utf8NoBom) : currentText;

                            _slots.Add(new ScratchSlotInfo
                            {
                                Id = safeId,
                                Name = string.IsNullOrWhiteSpace(rec.Name) ? "Untitled Scratch" : rec.Name,
                                Tags = NormalizeTags(rec.Tags),
                                CurrentText = currentText,
                                SavedBaseline = baselineText,
                                ByteSize = ComputeSlotBytes(currentText, baselineText),
                                IsPinned = rec.IsPinned,
                                CreatedUtc = rec.CreatedUtc == default ? DateTimeOffset.UtcNow : rec.CreatedUtc,
                                UpdatedUtc = rec.UpdatedUtc == default ? DateTimeOffset.UtcNow : rec.UpdatedUtc
                            });
                        }
                    }
                }
                catch
                {
                    // Corrupted index is recovered cleanly by creating a starter slot below if empty.
                }
            }

            if (_slots.Count == 0)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string starterContent =
                    """
                    # Scratch Disk — Starter Slot

                    Use Scratch Disk for fast, persisted temporary notes, SQL queries, JSON payloads,
                    command outputs, or meeting checklists without cluttering your project repository.

                    Tips:
                    - Edits auto-persist to disk immediately, while tracking 'Unsaved vs Baseline'.
                    - Click 'Save Baseline' to lock in a checkpoint, or 'Revert' to roll back.
                    - Pin important slots so 'Purge Unpinned' cleans everything else safely.
                    """;

                var starter = new ScratchSlotInfo
                {
                    Id = "starter-slot",
                    Name = "Starter Scratchpad",
                    Tags = ["notes", "starter"],
                    CurrentText = starterContent,
                    SavedBaseline = starterContent,
                    ByteSize = ComputeSlotBytes(starterContent, starterContent),
                    IsPinned = true,
                    CreatedUtc = now,
                    UpdatedUtc = now
                };

                _slots.Add(starter);
                PersistSlotFiles(starter);
                PersistIndex();
            }
        }
    }

    private ScratchSlotInfo FindRequiredSlot(string id)
    {
        ScratchSlotInfo? found = _slots.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (found is null)
        {
            throw new KeyNotFoundException($"Scratch slot '{id}' was not found.");
        }

        return found;
    }

    private void EnsureQuotaAllows(long replacingBytes, long incomingBytes)
    {
        long currentTotal = _slots.Sum(s => s.ByteSize);
        long projected = currentTotal - replacingBytes + incomingBytes;
        if (projected > _quotaBytes)
        {
            throw new InvalidOperationException(
                $"Scratch Disk quota exceeded ({FormatBytes(projected)} > {FormatBytes(_quotaBytes)}). Purge unpinned slots or delete older entries first.");
        }
    }

    private static long ComputeSlotBytes(string currentText, string baselineText)
    {
        long currentBytes = Utf8NoBom.GetByteCount(currentText ?? string.Empty);
        long baselineBytes = string.Equals(currentText, baselineText, StringComparison.Ordinal)
            ? 0L
            : Utf8NoBom.GetByteCount(baselineText ?? string.Empty);
        return currentBytes + baselineBytes;
    }

    private void PersistSlotFiles(ScratchSlotInfo slot)
    {
        Directory.CreateDirectory(_slotsDirectory);
        WriteAtomicText(GetCurrentFilePath(slot.Id), slot.CurrentText);
        WriteAtomicText(GetBaselineFilePath(slot.Id), slot.SavedBaseline);
    }

    private void DeleteSlotFiles(string id)
    {
        TryDeleteFile(GetCurrentFilePath(id));
        TryDeleteFile(GetBaselineFilePath(id));
    }

    private void PersistIndex()
    {
        Directory.CreateDirectory(_rootDirectory);
        var records = _slots.Select(s => new SlotIndexRecord
        {
            Id = s.Id,
            Name = s.Name,
            Tags = new List<string>(s.Tags),
            IsPinned = s.IsPinned,
            CreatedUtc = s.CreatedUtc,
            UpdatedUtc = s.UpdatedUtc
        }).ToList();

        string json = JsonSerializer.Serialize(records, JsonOptions);
        WriteAtomicText(_indexFilePath, json);
    }

    private string GetCurrentFilePath(string id) => Path.Combine(_slotsDirectory, $"{SanitizeId(id)}.txt");

    private string GetBaselineFilePath(string id) => Path.Combine(_slotsDirectory, $"{SanitizeId(id)}.baseline.txt");

    private static string GenerateSlotId() => $"slot-{Guid.NewGuid():N}"[..17];

    private static string SanitizeId(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (char ch in id)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : GenerateSlotId();
    }

    private static List<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return new List<string>();
        }

        return tags
            .Select(t => t.Trim().TrimStart('#'))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    private static void WriteAtomicText(string path, string content)
    {
        string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class SlotIndexRecord
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new();
        public bool IsPinned { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public DateTimeOffset UpdatedUtc { get; set; }
    }
}

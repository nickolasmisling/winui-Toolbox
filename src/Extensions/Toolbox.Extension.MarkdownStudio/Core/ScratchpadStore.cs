using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.MarkdownStudio.Core;

/// <summary>
/// Persisted metadata entry for a local scratchpad note.
/// </summary>
public sealed class ScratchpadNoteMetadata
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = "Untitled Note";

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("createdUtc")]
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("updatedUtc")]
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("isPinned")]
    public bool IsPinned { get; set; }

    [JsonPropertyName("isDailyScratchpad")]
    public bool IsDailyScratchpad { get; set; }

    [JsonPropertyName("dailyDate")]
    public string? DailyDate { get; set; }

    public ScratchpadNoteMetadata Clone() => new()
    {
        Id = Id,
        Title = Title,
        FileName = FileName,
        Tags = new List<string>(Tags),
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
        IsPinned = IsPinned,
        IsDailyScratchpad = IsDailyScratchpad,
        DailyDate = DailyDate
    };
}

/// <summary>
/// Manages persistent local developer notes and daily scratchpads stored as JSON metadata + <c>.md</c> files
/// under <c>%LocalAppData%\WinUIToolbox\notes\</c> (or a custom directory for tests).
/// </summary>
public sealed class ScratchpadStore
{
    public const string WelcomeNoteId = "welcome-guide";

    private const string IndexFileName = "notes-index.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _notesDirectory;
    private readonly string _indexFilePath;
    private List<ScratchpadNoteMetadata> _notes = new();

    public ScratchpadStore(string? baseDirectory = null)
    {
        _notesDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? GetDefaultNotesDirectory()
            : baseDirectory;
        _indexFilePath = Path.Combine(_notesDirectory, IndexFileName);

        InitializeAndSeedIfNeeded();
    }

    public string NotesDirectory => _notesDirectory;

    public static string GetDefaultNotesDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = AppContext.BaseDirectory;
        }
        return Path.Combine(localAppData, "WinUIToolbox", "notes");
    }

    public IReadOnlyList<ScratchpadNoteMetadata> GetAllNotes()
    {
        lock (_gate)
        {
            return SortNotes(_notes).Select(n => n.Clone()).ToArray();
        }
    }

    public ScratchpadNoteMetadata? GetNote(string noteId)
    {
        if (string.IsNullOrWhiteSpace(noteId))
        {
            return null;
        }

        lock (_gate)
        {
            return _notes.FirstOrDefault(n => string.Equals(n.Id, noteId, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    public string GetNoteFilePath(ScratchpadNoteMetadata note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return Path.Combine(_notesDirectory, note.FileName);
    }

    public string LoadContent(string noteId)
    {
        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return string.Empty;
            }

            string path = Path.Combine(_notesDirectory, note.FileName);
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            return File.ReadAllText(path, Encoding.UTF8);
        }
    }

    public ScratchpadNoteMetadata CreateNote(
        string title,
        string initialContent = "",
        IEnumerable<string>? tags = null,
        bool isPinned = false)
    {
        lock (_gate)
        {
            EnsureDirectoryExists();

            string cleanTitle = string.IsNullOrWhiteSpace(title) ? "Untitled Note" : title.Trim();
            string id = $"note-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            string fileName = BuildUniqueFileName(cleanTitle, id);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            var metadata = new ScratchpadNoteMetadata
            {
                Id = id,
                Title = cleanTitle,
                FileName = fileName,
                Tags = NormalizeTags(tags),
                CreatedUtc = now,
                UpdatedUtc = now,
                IsPinned = isPinned
            };

            string contentToWrite = string.IsNullOrEmpty(initialContent)
                ? $"# {cleanTitle}\n\n- [ ] Capture your first idea\n"
                : initialContent;

            File.WriteAllText(Path.Combine(_notesDirectory, fileName), contentToWrite, Encoding.UTF8);
            _notes.Add(metadata);
            SaveIndexUnsafe();
            return metadata.Clone();
        }
    }

    public ScratchpadNoteMetadata GetOrCreateTodayScratchpad(DateOnly? date = null)
    {
        DateOnly targetDate = date ?? DateOnly.FromDateTime(DateTime.Now);
        string dateKey = targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        lock (_gate)
        {
            ScratchpadNoteMetadata? existing = _notes.FirstOrDefault(n =>
                string.Equals(n.DailyDate, dateKey, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n.Id, $"daily-{dateKey}", StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                return existing.Clone();
            }

            EnsureDirectoryExists();
            string id = $"daily-{dateKey}";
            string fileName = $"{dateKey}-scratchpad.md";
            string title = $"Scratchpad {dateKey}";
            DateTimeOffset now = DateTimeOffset.UtcNow;

            var metadata = new ScratchpadNoteMetadata
            {
                Id = id,
                Title = title,
                FileName = fileName,
                Tags = ["daily", "scratchpad"],
                CreatedUtc = now,
                UpdatedUtc = now,
                IsPinned = false,
                IsDailyScratchpad = true,
                DailyDate = dateKey
            };

            string template = BuildDailyScratchpadTemplate(targetDate);
            File.WriteAllText(Path.Combine(_notesDirectory, fileName), template, Encoding.UTF8);
            _notes.Add(metadata);
            SaveIndexUnsafe();
            return metadata.Clone();
        }
    }

    public ScratchpadNoteMetadata? SaveContent(string noteId, string content)
    {
        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return null;
            }

            EnsureDirectoryExists();
            string path = Path.Combine(_notesDirectory, note.FileName);
            File.WriteAllText(path, content ?? string.Empty, Encoding.UTF8);
            note.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveIndexUnsafe();
            return note.Clone();
        }
    }

    public ScratchpadNoteMetadata? RenameNote(string noteId, string newTitle)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            return GetNote(noteId);
        }

        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return null;
            }

            note.Title = newTitle.Trim();
            note.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveIndexUnsafe();
            return note.Clone();
        }
    }

    public ScratchpadNoteMetadata? UpdateTags(string noteId, IEnumerable<string> tags)
    {
        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return null;
            }

            note.Tags = NormalizeTags(tags);
            note.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveIndexUnsafe();
            return note.Clone();
        }
    }

    public ScratchpadNoteMetadata? TogglePin(string noteId)
    {
        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return null;
            }

            note.IsPinned = !note.IsPinned;
            note.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveIndexUnsafe();
            return note.Clone();
        }
    }

    public bool DeleteNote(string noteId)
    {
        lock (_gate)
        {
            ScratchpadNoteMetadata? note = FindNoteUnsafe(noteId);
            if (note is null)
            {
                return false;
            }

            _notes.Remove(note);
            string path = Path.Combine(_notesDirectory, note.FileName);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore transient file lock; metadata removal still succeeds.
            }

            SaveIndexUnsafe();
            return true;
        }
    }

    public IReadOnlyList<ScratchpadNoteMetadata> Search(string? query)
    {
        lock (_gate)
        {
            IEnumerable<ScratchpadNoteMetadata> ordered = SortNotes(_notes);
            if (string.IsNullOrWhiteSpace(query))
            {
                return ordered.Select(n => n.Clone()).ToArray();
            }

            string q = query.Trim();
            var matches = new List<ScratchpadNoteMetadata>();

            foreach (ScratchpadNoteMetadata note in ordered)
            {
                bool titleMatch = note.Title.Contains(q, StringComparison.OrdinalIgnoreCase);
                bool tagMatch = note.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase));
                bool dateMatch = note.DailyDate is not null && note.DailyDate.Contains(q, StringComparison.OrdinalIgnoreCase);

                if (titleMatch || tagMatch || dateMatch)
                {
                    matches.Add(note.Clone());
                    continue;
                }

                // Also match inside note markdown content for quick full-text recall.
                string path = Path.Combine(_notesDirectory, note.FileName);
                try
                {
                    if (File.Exists(path))
                    {
                        string body = File.ReadAllText(path, Encoding.UTF8);
                        if (body.Contains(q, StringComparison.OrdinalIgnoreCase))
                        {
                            matches.Add(note.Clone());
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable file during search.
                }
            }

            return matches;
        }
    }

    private void InitializeAndSeedIfNeeded()
    {
        lock (_gate)
        {
            EnsureDirectoryExists();

            if (File.Exists(_indexFilePath))
            {
                try
                {
                    string json = File.ReadAllText(_indexFilePath, Encoding.UTF8);
                    List<ScratchpadNoteMetadata>? loaded = JsonSerializer.Deserialize<List<ScratchpadNoteMetadata>>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        _notes = loaded.Where(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.FileName)).ToList();
                    }
                }
                catch
                {
                    _notes = new List<ScratchpadNoteMetadata>();
                }
            }

            // Reconcile any unindexed .md files dropped manually into the notes folder.
            var indexedFiles = new HashSet<string>(_notes.Select(n => n.FileName), StringComparer.OrdinalIgnoreCase);
            foreach (string mdPath in Directory.EnumerateFiles(_notesDirectory, "*.md"))
            {
                string fileName = Path.GetFileName(mdPath);
                if (indexedFiles.Contains(fileName))
                {
                    continue;
                }

                var info = new FileInfo(mdPath);
                string stem = Path.GetFileNameWithoutExtension(fileName);
                _notes.Add(new ScratchpadNoteMetadata
                {
                    Id = $"imported-{stem.ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..4]}",
                    Title = stem.Replace('-', ' ').Replace('_', ' '),
                    FileName = fileName,
                    Tags = ["imported"],
                    CreatedUtc = info.CreationTimeUtc,
                    UpdatedUtc = info.LastWriteTimeUtc
                });
            }

            // Seed built-in Welcome & Scratchpad Guide when store is brand new.
            if (_notes.Count == 0)
            {
                SeedWelcomeNoteUnsafe();
            }
            else
            {
                SaveIndexUnsafe();
            }
        }
    }

    private void SeedWelcomeNoteUnsafe()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        const string fileName = "welcome-guide.md";
        var welcome = new ScratchpadNoteMetadata
        {
            Id = WelcomeNoteId,
            Title = "Welcome & Scratchpad Guide",
            FileName = fileName,
            Tags = ["guide", "starter"],
            CreatedUtc = now,
            UpdatedUtc = now,
            IsPinned = true
        };

        File.WriteAllText(Path.Combine(_notesDirectory, fileName), BuildWelcomeGuideContent(), Encoding.UTF8);
        _notes.Add(welcome);
        SaveIndexUnsafe();
    }

    private ScratchpadNoteMetadata? FindNoteUnsafe(string noteId)
    {
        return _notes.FirstOrDefault(n => string.Equals(n.Id, noteId, StringComparison.OrdinalIgnoreCase));
    }

    private void EnsureDirectoryExists()
    {
        Directory.CreateDirectory(_notesDirectory);
    }

    private void SaveIndexUnsafe()
    {
        EnsureDirectoryExists();
        string json = JsonSerializer.Serialize(_notes, JsonOptions);
        string tempPath = _indexFilePath + ".tmp";
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, _indexFilePath, overwrite: true);
    }

    private static IEnumerable<ScratchpadNoteMetadata> SortNotes(IEnumerable<ScratchpadNoteMetadata> notes)
    {
        return notes
            .OrderByDescending(n => n.IsPinned)
            .ThenByDescending(n => n.UpdatedUtc);
    }

    private string BuildUniqueFileName(string title, string fallbackId)
    {
        var sb = new StringBuilder();
        foreach (char c in title.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (c is ' ' or '-' or '_')
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }
            }
        }

        string slug = sb.ToString().Trim('-');
        if (slug.Length > 40)
        {
            slug = slug[..40].TrimEnd('-');
        }

        if (string.IsNullOrEmpty(slug))
        {
            slug = fallbackId;
        }

        string candidate = $"{slug}.md";
        int suffix = 2;
        while (File.Exists(Path.Combine(_notesDirectory, candidate)) ||
               _notes.Any(n => string.Equals(n.FileName, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{slug}-{suffix}.md";
            suffix++;
        }

        return candidate;
    }

    private static List<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return new List<string>();
        }

        return tags
            .SelectMany(t => (t ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
            .Select(t => t.Trim().TrimStart('#').ToLowerInvariant())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    public static string BuildWelcomeGuideContent() => """
        # Welcome & Scratchpad Guide

        Welcome to **Markdown & Scratchpad Studio** — a fast, zero-WebView2 native WinUI 3 editor with *live rich preview*, ~~clutter-free~~ crisp typography, `inline code`, persistent notes, and one-click HTML5 export.

        > **Pro Tip:** Click any heading in the left **Document Outline (TOC)** to jump straight to that section, or toggle **Split / Editor / Preview** modes in the top toolbar.

        ## Interactive Checklist

        Click any checkbox in the preview pane to toggle `[ ]` and `[x]` in the Markdown source **live**:

        - [x] Native WinUI 3 rich preview with Dark & Light Fluent themes
        - [x] Persistent local scratchpads stored in `%LocalAppData%\WinUIToolbox\notes\`
        - [ ] Try clicking **Generate JSON Schema** on the JSON card below
        - [ ] Create **Today's Scratchpad** from the sidebar or Command Palette
        - [ ] Export a standalone dark/light adaptive `.html` report

        ## Quick Reference Table

        | Feature | Shortcut / Action | Notes |
        | :--- | :---: | ---: |
        | Save Note / File | `Ctrl+S` | Auto-saves scratchpads |
        | Bold / Italic | `Ctrl+B` / `Ctrl+I` | Or toolbar **B** / *I* |
        | JSON Schema Handoff | **Generate JSON Schema** | Works on any `json` block |
        | HTML Export | **Export .html** | Adaptive dark/light CSS |

        ## JSON-to-Schema Handoff

        Drop any API payload or config snippet inside a ```` ```json ```` block and click **Generate JSON Schema** right on the code card to open it in **JSON Schema Builder**:

        ```json
        {
          "service": "winui-toolbox",
          "version": "3.0.0",
          "telemetryEnabled": false,
          "releaseDate": "2026-11-29",
          "maintainer": {
            "name": "WinUI Toolbox Team",
            "email": "dev@winuitoolbox.local"
          },
          "extensions": [
            { "id": "toolbox.markdown-studio", "order": 80, "enabled": true },
            { "id": "toolbox.json-schema", "order": 20, "enabled": true }
          ]
        }
        ```

        ### Developer Snippets

        Other fenced languages render with a clean language badge and instant **Copy** button:

        ```csharp
        var doc = MarkdownParser.Parse("# Hello WinUI 3\n- [x] Ship fast!");
        var stats = MarkdownStatsCalculator.Calculate("# Hello WinUI 3\n- [x] Ship fast!", doc);
        Console.WriteLine($"{stats.WordCount} words · {stats.TaskProgressDisplay}");
        ```

        ---

        Explore more in the [WinUI 3 Documentation](https://learn.microsoft.com/windows/apps/winui/winui3/) or open any local `.md` file from **File Explorer** via *"Open in Markdown Studio"*.
        """;

    private static string BuildDailyScratchpadTemplate(DateOnly date)
    {
        string iso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string pretty = date.ToString("dddd, MMM dd, yyyy", CultureInfo.InvariantCulture);
        return $$"""
            # Daily Scratchpad — {{iso}}

            *{{pretty}}*

            ## Focus Checklist

            - [ ] Review priorities & PRs
            - [ ] Capture debugging notes & snippets
            - [ ] Wrap up end-of-day summary

            ## Notes & Decisions

            > Jot down quick thoughts, meeting takeaways, or command outputs here. Changes auto-save automatically.

            ## Quick Payload / Snippet

            ```json
            {
              "date": "{{iso}}",
              "status": "in-progress",
              "items": []
            }
            ```
            """;
    }
}

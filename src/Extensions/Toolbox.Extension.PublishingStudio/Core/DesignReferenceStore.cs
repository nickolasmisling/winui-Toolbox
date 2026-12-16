using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.PublishingStudio.Core;

public sealed partial class DesignReferenceStore
{
    public const int MaxLibraryBytes = 1024 * 1024; // 1 MiB

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^\s\)]+)\)", RegexOptions.Compiled)]
    private static partial Regex MarkdownLinkRegex();

    public List<DesignReference> Items { get; private set; }
    public string? CurrentFilePath { get; private set; }

    public DesignReferenceStore(bool seedDefaults = true)
    {
        Items = seedDefaults ? CreateStarterReferences() : new List<DesignReference>();
    }

    public static string GetDefaultLibraryPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinUIToolbox",
            "publishing-studio-refs.json");

    public DesignReference Add(
        string title,
        string url,
        string notes = "",
        string category = "General",
        IEnumerable<string>? tags = null,
        bool isFavorite = false)
    {
        var now = DateTime.UtcNow;
        var item = new DesignReference
        {
            Title = title?.Trim() ?? string.Empty,
            Url = url?.Trim() ?? string.Empty,
            Notes = notes ?? string.Empty,
            Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
            Tags = NormalizeTags(tags),
            CreatedUtc = now,
            UpdatedUtc = now,
            IsFavorite = isFavorite
        };
        Items.Add(item);
        return item;
    }

    public bool Update(
        string id,
        string title,
        string url,
        string notes,
        string category,
        IEnumerable<string>? tags,
        bool isFavorite)
    {
        DesignReference? item = Items.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (item is null) return false;

        item.Title = title?.Trim() ?? string.Empty;
        item.Url = url?.Trim() ?? string.Empty;
        item.Notes = notes ?? string.Empty;
        item.Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
        item.Tags = NormalizeTags(tags);
        item.IsFavorite = isFavorite;
        item.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public bool Remove(string id)
    {
        int removed = Items.RemoveAll(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        return removed > 0;
    }

    public bool ToggleFavorite(string id)
    {
        DesignReference? item = Items.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (item is null) return false;
        item.IsFavorite = !item.IsFavorite;
        item.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public IReadOnlyList<DesignReference> Search(
        string? query = null,
        string? category = null,
        string? tag = null,
        bool favoritesOnly = false)
    {
        IEnumerable<DesignReference> q = Items;

        if (favoritesOnly)
        {
            q = q.Where(r => r.IsFavorite);
        }

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
        {
            q = q.Where(r => string.Equals(r.Category, category.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(tag) && !string.Equals(tag, "All", StringComparison.OrdinalIgnoreCase))
        {
            string t = tag.Trim();
            q = q.Where(r => r.Tags.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim();
            q = q.Where(r => MatchesQuery(r, term));
        }

        return q.ToList();
    }

    public DesignReference? FindNext(string query, string? currentSelectedId, IReadOnlyList<DesignReference>? scope = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        IReadOnlyList<DesignReference> list = scope ?? Items;
        var matches = list.Where(r => MatchesQuery(r, query.Trim())).ToList();
        if (matches.Count == 0) return null;

        if (string.IsNullOrEmpty(currentSelectedId))
        {
            return matches[0];
        }

        int currentIdx = matches.FindIndex(r => string.Equals(r.Id, currentSelectedId, StringComparison.Ordinal));
        return matches[(currentIdx + 1) % matches.Count];
    }

    private static bool MatchesQuery(DesignReference r, string term)
    {
        return r.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
               || r.Url.Contains(term, StringComparison.OrdinalIgnoreCase)
               || r.Notes.Contains(term, StringComparison.OrdinalIgnoreCase)
               || r.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
               || r.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<string> GetCategories() =>
        Items.Select(r => r.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<string> GetTags() =>
        Items.SelectMany(r => r.Tags)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void SaveToFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Library path cannot be empty.", nameof(path));
        }

        string fullPath = Path.GetFullPath(path);
        var lib = new DesignReferenceLibrary
        {
            Version = 1,
            UpdatedUtc = DateTime.UtcNow,
            References = Items
        };

        string json = JsonSerializer.Serialize(lib, JsonOptions);
        int bytes = Encoding.UTF8.GetByteCount(json);
        if (bytes > MaxLibraryBytes)
        {
            throw new InvalidOperationException(
                $"Design Reference Library size ({bytes:N0} bytes) exceeds the 1 MiB ({MaxLibraryBytes:N0} bytes) limit.");
        }

        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = Path.Combine(dir ?? ".", $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, fullPath, overwrite: true);
        CurrentFilePath = fullPath;
    }

    public void LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Library path cannot be empty.", nameof(path));
        }

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Design Reference Library file not found: {fullPath}", fullPath);
        }

        var info = new FileInfo(fullPath);
        if (info.Length > MaxLibraryBytes)
        {
            throw new InvalidOperationException(
                $"Library file '{Path.GetFileName(fullPath)}' ({info.Length:N0} bytes) exceeds the 1 MiB limit.");
        }

        string json = File.ReadAllText(fullPath, Encoding.UTF8);
        DesignReferenceLibrary lib = JsonSerializer.Deserialize<DesignReferenceLibrary>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid Design Reference Library JSON.");

        Items = lib.References ?? new List<DesignReference>();
        CurrentFilePath = fullPath;
    }

    public int ImportFromJsonFile(string path)
    {
        string fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists) throw new FileNotFoundException($"File not found: {fullPath}", fullPath);
        if (info.Length > MaxLibraryBytes)
        {
            throw new InvalidOperationException($"Import file ({info.Length:N0} bytes) exceeds the 1 MiB limit.");
        }

        string json = File.ReadAllText(fullPath, Encoding.UTF8);
        DesignReferenceLibrary? lib = JsonSerializer.Deserialize<DesignReferenceLibrary>(json, JsonOptions);
        if (lib?.References is null) return 0;

        int added = 0;
        var existingUrls = new HashSet<string>(Items.Select(i => i.Url), StringComparer.OrdinalIgnoreCase);
        var existingIds = new HashSet<string>(Items.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);

        foreach (DesignReference incoming in lib.References)
        {
            if (existingIds.Contains(incoming.Id) || (!string.IsNullOrWhiteSpace(incoming.Url) && existingUrls.Contains(incoming.Url)))
            {
                continue;
            }
            Items.Add(incoming);
            existingIds.Add(incoming.Id);
            if (!string.IsNullOrWhiteSpace(incoming.Url)) existingUrls.Add(incoming.Url);
            added++;
        }
        return added;
    }

    public int ImportFromMarkdown(string markdown, string defaultCategory = "Imported")
    {
        if (string.IsNullOrWhiteSpace(markdown)) return 0;

        int added = 0;
        var existingUrls = new HashSet<string>(Items.Select(i => i.Url), StringComparer.OrdinalIgnoreCase);

        foreach (string line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            Match m = MarkdownLinkRegex().Match(line);
            if (!m.Success) continue;

            string title = m.Groups[1].Value.Trim();
            string url = m.Groups[2].Value.Trim();
            if (existingUrls.Contains(url)) continue;

            string remainder = line[(m.Index + m.Length)..].Trim().TrimStart('-', '—', ':').Trim();
            Add(title, url, remainder, defaultCategory, ["imported"]);
            existingUrls.Add(url);
            added++;
        }

        return added;
    }

    private static List<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null) return new List<string>();
        return tags
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<DesignReference> CreateStarterReferences()
    {
        DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return
        [
            new DesignReference
            {
                Id = "fluent2",
                Title = "Fluent 2 Design System",
                Url = "https://fluent2.microsoft.design/",
                Notes = "Microsoft's cross-platform design tokens, typography ramp, elevation, and WinUI 3 component guidance.",
                Tags = ["winui", "design-system", "tokens"],
                Category = "Design Systems",
                CreatedUtc = now,
                UpdatedUtc = now,
                IsFavorite = true
            },
            new DesignReference
            {
                Id = "winui3-gallery",
                Title = "WinUI 3 Gallery",
                Url = "https://learn.microsoft.com/en-us/windows/apps/design/",
                Notes = "Official Windows App SDK controls, layout patterns, Mica/Acrylic materials, and accessibility guidelines.",
                Tags = ["winui", "windows", "controls"],
                Category = "Design Systems",
                CreatedUtc = now,
                UpdatedUtc = now,
                IsFavorite = true
            },
            new DesignReference
            {
                Id = "material3",
                Title = "Material 3 Design",
                Url = "https://m3.material.io/",
                Notes = "Color roles, dynamic theming, adaptive layouts, and component state layers.",
                Tags = ["design-system", "color", "adaptive"],
                Category = "Design Systems",
                CreatedUtc = now,
                UpdatedUtc = now
            },
            new DesignReference
            {
                Id = "refactoring-ui",
                Title = "Refactoring UI Notes",
                Url = "https://www.refactoringui.com/",
                Notes = "Practical visual hierarchy: de-emphasize labels, use spacing scales, and avoid pure-black/pure-white extremes.",
                Tags = ["typography", "hierarchy", "ui"],
                Category = "Visual Craft",
                CreatedUtc = now,
                UpdatedUtc = now
            },
            new DesignReference
            {
                Id = "nielsen-heuristics",
                Title = "Nielsen's 10 Usability Heuristics",
                Url = "https://www.nngroup.com/articles/ten-usability-heuristics/",
                Notes = "Visibility of system status, user control & freedom, error prevention, and recognition rather than recall.",
                Tags = ["ux", "usability", "heuristics"],
                Category = "UX & Accessibility",
                CreatedUtc = now,
                UpdatedUtc = now
            },
            new DesignReference
            {
                Id = "wcag-22",
                Title = "WCAG 2.2 Quick Reference",
                Url = "https://www.w3.org/WAI/WCAG22/quickref/",
                Notes = "Contrast ratios (4.5:1 normal, 3:1 large), focus appearance, keyboard navigation, and target size.",
                Tags = ["accessibility", "contrast", "a11y"],
                Category = "UX & Accessibility",
                CreatedUtc = now,
                UpdatedUtc = now,
                IsFavorite = true
            },
            new DesignReference
            {
                Id = "c4-model",
                Title = "C4 Model for Software Architecture",
                Url = "https://c4model.com/",
                Notes = "Context, Containers, Components, and Code diagrams for clear technical design docs.",
                Tags = ["architecture", "diagrams", "docs"],
                Category = "Architecture & Docs",
                CreatedUtc = now,
                UpdatedUtc = now
            },
            new DesignReference
            {
                Id = "mermaid-docs",
                Title = "Mermaid Documentation",
                Url = "https://mermaid.js.org/intro/",
                Notes = "Text-based flowcharts, sequence diagrams, ERDs, and state machines embedded in Markdown.",
                Tags = ["diagrams", "markdown", "docs"],
                Category = "Architecture & Docs",
                CreatedUtc = now,
                UpdatedUtc = now
            }
        ];
    }
}

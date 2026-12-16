using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Toolbox.Extension.PublishingStudio.Core;

public static partial class ReportComposerService
{
    public const int MaxDocumentBytes = 1024 * 1024; // 1 MiB

    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        WriteIndented = false
    };

    [GeneratedRegex(@"\[ref:([a-zA-Z0-9_\-]+)\]", RegexOptions.Compiled)]
    private static partial Regex CitationRegex();

    [GeneratedRegex(@"[^a-z0-9\-]+", RegexOptions.Compiled)]
    private static partial Regex AnchorSanitizeRegex();

    public static string ComputeContentHash(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var payload = new
        {
            doc.Title,
            doc.Author,
            Sections = doc.Sections.Select(s => new { s.Id, s.Heading, s.Level, s.Body }),
            References = doc.References.Select(r => new { r.Id, r.Label, r.Url, r.CitationText })
        };
        string json = JsonSerializer.Serialize(payload, CanonicalJsonOptions);
        return ComputeSha256Hex(json);
    }

    public static string ComputeSha256Hex(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool IsDirty(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrEmpty(doc.SavedBaselineHash))
        {
            return true;
        }
        return !string.Equals(ComputeContentHash(doc), doc.SavedBaselineHash, StringComparison.Ordinal);
    }

    public static void ValidateSizeLimit(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string serialized = JsonSerializer.Serialize(doc);
        int byteCount = Encoding.UTF8.GetByteCount(serialized);
        if (byteCount > MaxDocumentBytes)
        {
            throw new InvalidOperationException(
                $"Report size ({byteCount:N0} bytes) exceeds the maximum allowed limit of {MaxDocumentBytes:N0} bytes (~1 MiB).");
        }
    }

    public static void ValidateTextSizeLimit(string content)
    {
        int byteCount = Encoding.UTF8.GetByteCount(content ?? string.Empty);
        if (byteCount > MaxDocumentBytes)
        {
            throw new InvalidOperationException(
                $"Export size ({byteCount:N0} bytes) exceeds the maximum allowed limit of {MaxDocumentBytes:N0} bytes (~1 MiB).");
        }
    }

    public static ReportSection AddSection(ReportDocument doc, string heading, int level = 2, string body = "")
    {
        ArgumentNullException.ThrowIfNull(doc);
        var section = new ReportSection
        {
            Heading = string.IsNullOrWhiteSpace(heading) ? "New Section" : heading.Trim(),
            Level = Math.Clamp(level, 1, 6),
            Body = body ?? string.Empty
        };
        doc.Sections.Add(section);
        doc.UpdatedUtc = DateTime.UtcNow;
        return section;
    }

    public static bool RemoveSection(ReportDocument doc, int index)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index < 0 || index >= doc.Sections.Count) return false;
        doc.Sections.RemoveAt(index);
        doc.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static bool RenameSection(ReportDocument doc, int index, string newHeading)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index < 0 || index >= doc.Sections.Count || string.IsNullOrWhiteSpace(newHeading)) return false;
        doc.Sections[index].Heading = newHeading.Trim();
        doc.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static bool MoveSectionUp(ReportDocument doc, int index)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index <= 0 || index >= doc.Sections.Count) return false;
        (doc.Sections[index - 1], doc.Sections[index]) = (doc.Sections[index], doc.Sections[index - 1]);
        doc.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static bool MoveSectionDown(ReportDocument doc, int index)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index < 0 || index >= doc.Sections.Count - 1) return false;
        (doc.Sections[index], doc.Sections[index + 1]) = (doc.Sections[index + 1], doc.Sections[index]);
        doc.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    /// <summary>
    /// Merges the section at <paramref name="index"/> with the next adjacent section (index + 1).
    /// </summary>
    public static bool MergeWithNextSection(ReportDocument doc, int index)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index < 0 || index >= doc.Sections.Count - 1) return false;

        ReportSection first = doc.Sections[index];
        ReportSection second = doc.Sections[index + 1];

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(first.Body))
        {
            sb.Append(first.Body.TrimEnd());
        }
        if (!string.IsNullOrWhiteSpace(second.Heading) || !string.IsNullOrWhiteSpace(second.Body))
        {
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            if (!string.IsNullOrWhiteSpace(second.Heading))
            {
                int subLevel = Math.Clamp(Math.Max(first.Level + 1, second.Level), 2, 6);
                sb.Append(new string('#', subLevel)).Append(' ').AppendLine(second.Heading);
            }
            if (!string.IsNullOrWhiteSpace(second.Body))
            {
                if (!string.IsNullOrWhiteSpace(second.Heading)) sb.AppendLine();
                sb.Append(second.Body.TrimEnd());
            }
        }

        first.Body = sb.ToString();
        doc.Sections.RemoveAt(index + 1);
        doc.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static ReportSection? DuplicateSection(ReportDocument doc, int index)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (index < 0 || index >= doc.Sections.Count) return null;

        ReportSection src = doc.Sections[index];
        var copy = new ReportSection
        {
            Heading = $"{src.Heading} (Copy)",
            Level = src.Level,
            Body = src.Body,
            IsCollapsed = src.IsCollapsed
        };
        doc.Sections.Insert(index + 1, copy);
        doc.UpdatedUtc = DateTime.UtcNow;
        return copy;
    }

    public static void AddOrUpdateReference(ReportDocument doc, ReportReference reference)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(reference);
        if (string.IsNullOrWhiteSpace(reference.Id))
        {
            throw new ArgumentException("Reference ID cannot be empty.", nameof(reference));
        }

        int existingIndex = doc.References.FindIndex(r => string.Equals(r.Id, reference.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            doc.References[existingIndex] = reference;
        }
        else
        {
            doc.References.Add(reference);
        }
        doc.UpdatedUtc = DateTime.UtcNow;
    }

    public static bool RemoveReference(ReportDocument doc, string id)
    {
        ArgumentNullException.ThrowIfNull(doc);
        int removed = doc.References.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) doc.UpdatedUtc = DateTime.UtcNow;
        return removed > 0;
    }

    public static IReadOnlyList<TocEntry> BuildTableOfContents(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var entries = new List<TocEntry>(doc.Sections.Count);
        var usedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < doc.Sections.Count; i++)
        {
            ReportSection s = doc.Sections[i];
            string baseSlug = ToAnchorSlug(s.Heading);
            string slug = baseSlug;
            int suffix = 2;
            while (!usedAnchors.Add(slug))
            {
                slug = $"{baseSlug}-{suffix++}";
            }
            entries.Add(new TocEntry(i, Math.Clamp(s.Level, 1, 6), s.Heading, slug));
        }
        return entries;
    }

    public static string ToAnchorSlug(string heading)
    {
        if (string.IsNullOrWhiteSpace(heading)) return "section";
        string lower = heading.Trim().ToLowerInvariant().Replace(' ', '-');
        string slug = AnchorSanitizeRegex().Replace(lower, string.Empty).Trim('-');
        return string.IsNullOrEmpty(slug) ? "section" : slug;
    }

    /// <summary>
    /// Resolves <c>[ref:id]</c> citations in <paramref name="body"/> to numbered footnotes <c>[^1]</c>, <c>[^2]</c>, ...
    /// </summary>
    public static string ResolveCitationsForMarkdown(
        string body,
        IReadOnlyList<ReportReference> references,
        List<(int Number, ReportReference Reference)> orderedFootnotes)
    {
        if (string.IsNullOrEmpty(body)) return string.Empty;

        return CitationRegex().Replace(body, match =>
        {
            string refId = match.Groups[1].Value;
            ReportReference? found = references.FirstOrDefault(r => string.Equals(r.Id, refId, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                return match.Value;
            }

            int existingIdx = orderedFootnotes.FindIndex(f => string.Equals(f.Reference.Id, found.Id, StringComparison.OrdinalIgnoreCase));
            int number;
            if (existingIdx >= 0)
            {
                number = orderedFootnotes[existingIdx].Number;
            }
            else
            {
                number = orderedFootnotes.Count + 1;
                orderedFootnotes.Add((number, found));
            }
            return $"[^{number}]";
        });
    }

    public static string ExportMarkdown(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(doc.Title);
        if (!string.IsNullOrWhiteSpace(doc.Author))
        {
            sb.Append("*Author:* ").AppendLine(doc.Author);
        }
        sb.AppendLine();

        IReadOnlyList<TocEntry> toc = BuildTableOfContents(doc);
        if (toc.Count > 0)
        {
            sb.AppendLine("## Table of Contents");
            foreach (TocEntry entry in toc)
            {
                string indent = new string(' ', Math.Max(0, entry.Level - 2) * 2);
                sb.Append(indent).Append("- [").Append(entry.Heading).Append("](#").Append(entry.AnchorId).AppendLine(")");
            }
            sb.AppendLine();
        }

        var orderedFootnotes = new List<(int Number, ReportReference Reference)>();
        foreach (ReportSection section in doc.Sections)
        {
            string hashes = new string('#', Math.Clamp(section.Level, 1, 6));
            sb.Append(hashes).Append(' ').AppendLine(section.Heading);
            sb.AppendLine();
            string resolvedBody = ResolveCitationsForMarkdown(section.Body, doc.References, orderedFootnotes);
            if (!string.IsNullOrWhiteSpace(resolvedBody))
            {
                sb.AppendLine(resolvedBody.TrimEnd());
                sb.AppendLine();
            }
        }

        if (orderedFootnotes.Count > 0)
        {
            sb.AppendLine("---");
            sb.AppendLine("## References");
            sb.AppendLine();
            foreach ((int number, ReportReference r) in orderedFootnotes)
            {
                sb.Append("[^").Append(number).Append("]: ");
                if (!string.IsNullOrWhiteSpace(r.Label)) sb.Append(r.Label);
                if (!string.IsNullOrWhiteSpace(r.CitationText)) sb.Append(" — ").Append(r.CitationText);
                if (!string.IsNullOrWhiteSpace(r.Url)) sb.Append(" (").Append(r.Url).Append(')');
                sb.AppendLine();
            }
        }

        string md = sb.ToString();
        ValidateTextSizeLimit(md);
        return md;
    }

    /// <summary>
    /// Exports a standalone HTML5 document with light/dark adaptive CSS.
    /// Uses <see cref="XElement"/> / <see cref="XText"/> for XML/HTML-safe escaping.
    /// </summary>
    public static string ExportHtml(ReportDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        IReadOnlyList<TocEntry> toc = BuildTableOfContents(doc);
        var orderedFootnotes = new List<(int Number, ReportReference Reference)>();

        var head = new XElement("head",
            new XElement("meta", new XAttribute("charset", "utf-8")),
            new XElement("meta", new XAttribute("name", "viewport"), new XAttribute("content", "width=device-width, initial-scale=1")),
            new XElement("title", doc.Title),
            new XElement("style", new XText(@"
:root {
  color-scheme: light dark;
  --bg: #ffffff;
  --fg: #1f2328;
  --muted: #656d76;
  --border: #d0d7de;
  --surface: #f6f8fa;
  --accent: #0969da;
}
@media (prefers-color-scheme: dark) {
  :root {
    --bg: #0d1117;
    --fg: #e6edf3;
    --muted: #8b949e;
    --border: #30363d;
    --surface: #161b22;
    --accent: #58a6ff;
  }
}
body {
  background: var(--bg);
  color: var(--fg);
  font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
  line-height: 1.65;
  max-width: 860px;
  margin: 0 auto;
  padding: 2rem 1.5rem 4rem;
}
h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin-top: 1.6em; }
.meta { color: var(--muted); font-size: 0.92rem; margin-bottom: 1.5rem; }
.toc { background: var(--surface); border: 1px solid var(--border); border-radius: 8px; padding: 1rem 1.25rem; margin: 1.5rem 0; }
.toc ul { margin: 0.4rem 0 0; padding-left: 1.25rem; }
a { color: var(--accent); text-decoration: none; }
a:hover { text-decoration: underline; }
pre { background: var(--surface); border: 1px solid var(--border); border-radius: 6px; padding: 0.85rem; overflow-x: auto; }
code { font-family: 'Cascadia Code', Consolas, monospace; font-size: 0.9em; }
sup.fn a { font-weight: 600; }
.footnotes { border-top: 1px solid var(--border); margin-top: 2.5rem; padding-top: 1rem; font-size: 0.92rem; color: var(--muted); }
")));

        var bodyChildren = new List<object>
        {
            new XElement("h1", doc.Title)
        };

        if (!string.IsNullOrWhiteSpace(doc.Author))
        {
            bodyChildren.Add(new XElement("div", new XAttribute("class", "meta"), $"Author: {doc.Author} · Updated {doc.UpdatedUtc:yyyy-MM-dd HH:mm} UTC"));
        }

        if (toc.Count > 0)
        {
            var tocList = new XElement("ul",
                toc.Select(entry => new XElement("li",
                    new XElement("a", new XAttribute("href", $"#{entry.AnchorId}"), entry.Heading))));
            bodyChildren.Add(new XElement("nav", new XAttribute("class", "toc"),
                new XElement("strong", "Table of Contents"),
                tocList));
        }

        for (int i = 0; i < doc.Sections.Count; i++)
        {
            ReportSection section = doc.Sections[i];
            string anchor = toc[i].AnchorId;
            int level = Math.Clamp(section.Level, 1, 6);
            bodyChildren.Add(new XElement($"h{level}", new XAttribute("id", anchor), section.Heading));
            bodyChildren.AddRange(RenderMarkdownBlockElements(section.Body, doc.References, orderedFootnotes));
        }

        if (orderedFootnotes.Count > 0)
        {
            var ol = new XElement("ol",
                orderedFootnotes.Select(fn =>
                {
                    var li = new XElement("li", new XAttribute("id", $"fn-{fn.Number}"));
                    string label = !string.IsNullOrWhiteSpace(fn.Reference.Label) ? fn.Reference.Label : fn.Reference.Id;
                    if (!string.IsNullOrWhiteSpace(fn.Reference.Url))
                    {
                        li.Add(new XElement("a", new XAttribute("href", fn.Reference.Url), label));
                    }
                    else
                    {
                        li.Add(new XText(label));
                    }
                    if (!string.IsNullOrWhiteSpace(fn.Reference.CitationText))
                    {
                        li.Add(new XText($" — {fn.Reference.CitationText}"));
                    }
                    return li;
                }));
            bodyChildren.Add(new XElement("section", new XAttribute("class", "footnotes"),
                new XElement("h2", "References"),
                ol));
        }

        var html = new XElement("html", new XAttribute("lang", "en"), head, new XElement("body", bodyChildren));
        string output = "<!DOCTYPE html>\n" + html.ToString(SaveOptions.None);
        ValidateTextSizeLimit(output);
        return output;
    }

    private static IEnumerable<XElement> RenderMarkdownBlockElements(
        string body,
        IReadOnlyList<ReportReference> references,
        List<(int Number, ReportReference Reference)> orderedFootnotes)
    {
        if (string.IsNullOrWhiteSpace(body)) yield break;

        string[] lines = body.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        bool inCodeFence = false;
        var codeLines = new List<string>();

        foreach (string line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeFence)
                {
                    if (paragraph.Count > 0)
                    {
                        yield return BuildParagraphElement(string.Join(" ", paragraph), references, orderedFootnotes);
                        paragraph.Clear();
                    }
                    inCodeFence = true;
                    codeLines.Clear();
                }
                else
                {
                    yield return new XElement("pre", new XElement("code", string.Join("\n", codeLines)));
                    inCodeFence = false;
                    codeLines.Clear();
                }
                continue;
            }

            if (inCodeFence)
            {
                codeLines.Add(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                if (paragraph.Count > 0)
                {
                    yield return BuildParagraphElement(string.Join(" ", paragraph), references, orderedFootnotes);
                    paragraph.Clear();
                }
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (paragraph.Count > 0)
                {
                    yield return BuildParagraphElement(string.Join(" ", paragraph), references, orderedFootnotes);
                    paragraph.Clear();
                }
                yield return new XElement("h3", line[4..].Trim());
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (paragraph.Count > 0)
                {
                    yield return BuildParagraphElement(string.Join(" ", paragraph), references, orderedFootnotes);
                    paragraph.Clear();
                }
                yield return new XElement("h2", line[3..].Trim());
                continue;
            }

            paragraph.Add(line.TrimEnd());
        }

        if (inCodeFence && codeLines.Count > 0)
        {
            yield return new XElement("pre", new XElement("code", string.Join("\n", codeLines)));
        }
        else if (paragraph.Count > 0)
        {
            yield return BuildParagraphElement(string.Join(" ", paragraph), references, orderedFootnotes);
        }
    }

    private static XElement BuildParagraphElement(
        string text,
        IReadOnlyList<ReportReference> references,
        List<(int Number, ReportReference Reference)> orderedFootnotes)
    {
        var p = new XElement("p");
        int lastIdx = 0;
        foreach (Match match in CitationRegex().Matches(text))
        {
            if (match.Index > lastIdx)
            {
                p.Add(new XText(text[lastIdx..match.Index]));
            }

            string refId = match.Groups[1].Value;
            ReportReference? found = references.FirstOrDefault(r => string.Equals(r.Id, refId, StringComparison.OrdinalIgnoreCase));
            if (found is null)
            {
                p.Add(new XText(match.Value));
            }
            else
            {
                int existingIdx = orderedFootnotes.FindIndex(f => string.Equals(f.Reference.Id, found.Id, StringComparison.OrdinalIgnoreCase));
                int number;
                if (existingIdx >= 0)
                {
                    number = orderedFootnotes[existingIdx].Number;
                }
                else
                {
                    number = orderedFootnotes.Count + 1;
                    orderedFootnotes.Add((number, found));
                }

                p.Add(new XElement("sup", new XAttribute("class", "fn"),
                    new XElement("a", new XAttribute("href", $"#fn-{number}"), $"[{number}]")));
            }

            lastIdx = match.Index + match.Length;
        }

        if (lastIdx < text.Length)
        {
            p.Add(new XText(text[lastIdx..]));
        }

        return p;
    }

    /// <summary>
    /// Safely exports content to <paramref name="outputPath"/> using temp-file + atomic replace,
    /// detecting output path collisions and refusing to silently overwrite externally modified files.
    /// Returns the SHA-256 hash of the written content.
    /// </summary>
    public static string SafeExportToFile(
        string outputPath,
        string content,
        string? expectedBaselineHash,
        bool allowOverwriteCollision = false)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output path cannot be empty.", nameof(outputPath));
        }

        ValidateTextSizeLimit(content);

        string fullPath = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(fullPath))
        {
            string diskContent = File.ReadAllText(fullPath, Encoding.UTF8);
            string diskHash = ComputeSha256Hex(diskContent);

            if (!string.IsNullOrEmpty(expectedBaselineHash))
            {
                if (!string.Equals(diskHash, expectedBaselineHash, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"External modification detected on '{Path.GetFileName(fullPath)}'. Refusing to silently overwrite.");
                }
            }
            else if (!allowOverwriteCollision)
            {
                throw new InvalidOperationException(
                    $"Output path collision: '{Path.GetFileName(fullPath)}' already exists.");
            }
        }

        string tempPath = Path.Combine(
            dir ?? ".",
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, fullPath, overwrite: true);

        return ComputeSha256Hex(content);
    }

    public static ReportDocument CreateFromTemplate(ReportTemplateKind kind, string? title = null, string? author = null)
    {
        var doc = new ReportDocument
        {
            Author = author ?? string.Empty,
            UpdatedUtc = DateTime.UtcNow
        };

        switch (kind)
        {
            case ReportTemplateKind.DesignDoc:
                doc.Title = string.IsNullOrWhiteSpace(title) ? "System Design Document" : title.Trim();
                doc.Sections.AddRange([
                    new ReportSection { Heading = "Context", Level = 2, Body = "Describe the problem statement, background, and current system constraints." },
                    new ReportSection { Heading = "Goals", Level = 2, Body = "- Goal 1\n- Goal 2" },
                    new ReportSection { Heading = "Non-Goals", Level = 2, Body = "- Explicitly out of scope item" },
                    new ReportSection { Heading = "Design", Level = 2, Body = "Detail the proposed architecture, data models, and API contracts." },
                    new ReportSection { Heading = "Alternatives", Level = 2, Body = "Compare rejected approaches and trade-offs." },
                    new ReportSection { Heading = "Risks", Level = 2, Body = "List failure modes, security/privacy considerations, and mitigations." },
                    new ReportSection { Heading = "Rollout", Level = 2, Body = "Phased deployment plan, feature flags, and rollback criteria." }
                ]);
                break;

            case ReportTemplateKind.Adr:
                doc.Title = string.IsNullOrWhiteSpace(title) ? "ADR-001: Architecture Decision Record" : title.Trim();
                doc.Sections.AddRange([
                    new ReportSection { Heading = "Status", Level = 2, Body = "Proposed" },
                    new ReportSection { Heading = "Context", Level = 2, Body = "What is the issue motivating this decision or change?" },
                    new ReportSection { Heading = "Decision", Level = 2, Body = "What is the change that we're proposing and/or doing?" },
                    new ReportSection { Heading = "Consequences", Level = 2, Body = "What becomes easier or more difficult because of this change?" },
                    new ReportSection { Heading = "Alternatives Considered", Level = 2, Body = "Other options evaluated and why they were not chosen." }
                ]);
                break;

            case ReportTemplateKind.IncidentPostmortem:
                doc.Title = string.IsNullOrWhiteSpace(title) ? "Incident Postmortem" : title.Trim();
                doc.Sections.AddRange([
                    new ReportSection { Heading = "Summary & Impact", Level = 2, Body = "Severity, duration, affected users/services, and customer impact." },
                    new ReportSection { Heading = "Timeline", Level = 2, Body = "- HH:MM UTC — Detection\n- HH:MM UTC — Mitigation\n- HH:MM UTC — Resolution" },
                    new ReportSection { Heading = "Root Cause", Level = 2, Body = "Underlying technical and process factors." },
                    new ReportSection { Heading = "Action Items", Level = 2, Body = "- [ ] Preventive action (Owner, Due Date)" },
                    new ReportSection { Heading = "Lessons Learned", Level = 2, Body = "What went well, what went poorly, and where we got lucky." }
                ]);
                break;

            default:
                doc.Title = string.IsNullOrWhiteSpace(title) ? "Untitled Report" : title.Trim();
                doc.Sections.Add(new ReportSection { Heading = "Overview", Level = 2, Body = string.Empty });
                break;
        }

        doc.SavedBaselineHash = string.Empty;
        return doc;
    }
}

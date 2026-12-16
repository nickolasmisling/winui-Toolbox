using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.SnippetVault.Core;

/// <summary>
/// Auto-classifies clipboard text into semantic developer content kinds
/// (<see cref="ClipboardContentKind"/>) and maintains a deduplicated,
/// pin-preserving ring buffer of recent clipboard entries.
/// </summary>
public sealed class ClipboardContentDetector
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly Regex UuidRegex = new(
        @"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex HexColorRegex = new(
        @"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex Base64SegmentRegex = new(
        @"^[A-Za-z0-9\-_+/]+=*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex SqlLeadingCommentRegex = new(
        @"^(?:\s*(?:--[^\r\n]*(?:\r?\n|$)|/\*[\s\S]*?\*/))+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex SqlStatementRegex = new(
        @"^(?:SELECT\b[\s\S]*\bFROM\b|WITH\b[\s\S]*\bAS\s*\(|INSERT\s+INTO\b|UPDATE\b[\s\S]*\bSET\b|DELETE\s+FROM\b|CREATE\s+(?:OR\s+REPLACE\s+)?(?:TABLE|VIEW|INDEX|UNIQUE\s+INDEX|PROCEDURE|FUNCTION|TRIGGER|DATABASE)\b|ALTER\s+(?:TABLE|VIEW|INDEX|DATABASE)\b|DROP\s+(?:TABLE|VIEW|INDEX|DATABASE)\b|MERGE\s+INTO\b|TRUNCATE\s+TABLE\b|EXPLAIN\s+(?:QUERY\s+PLAN\s+)?SELECT\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    private readonly List<ClipboardEntry> _entries = new();

    public ClipboardContentDetector(int maxCapacity = 100)
    {
        if (maxCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "MaxCapacity must be at least 1.");
        }

        MaxCapacity = maxCapacity;
    }

    public int MaxCapacity { get; }

    public int Count => _entries.Count;

    public IReadOnlyList<ClipboardEntry> Entries => _entries;

    /// <summary>
    /// Classifies raw text into the most specific semantic <see cref="ClipboardContentKind"/>.
    /// </summary>
    public static ClipboardContentKind Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ClipboardContentKind.PlainText;
        }

        string trimmed = text.Trim();
        bool isSingleLine = trimmed.IndexOfAny(['\r', '\n']) < 0;

        if (isSingleLine)
        {
            if (IsUuid(trimmed))
            {
                return ClipboardContentKind.Uuid;
            }

            if (IsHexColor(trimmed))
            {
                return ClipboardContentKind.HexColor;
            }

            if (IsJwt(trimmed))
            {
                return ClipboardContentKind.Jwt;
            }

            if (IsUrl(trimmed))
            {
                return ClipboardContentKind.Url;
            }
        }

        if (IsJson(trimmed))
        {
            return ClipboardContentKind.Json;
        }

        if (IsSql(trimmed))
        {
            return ClipboardContentKind.Sql;
        }

        if (IsBase64(trimmed))
        {
            return ClipboardContentKind.Base64;
        }

        if (!isSingleLine || text.IndexOfAny(['\r', '\n']) >= 0)
        {
            return ClipboardContentKind.Multiline;
        }

        return ClipboardContentKind.PlainText;
    }

    public static string GetBadgeLabel(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Json => "JSON",
        ClipboardContentKind.Jwt => "JWT",
        ClipboardContentKind.Url => "URL",
        ClipboardContentKind.Uuid => "UUID",
        ClipboardContentKind.HexColor => "HEX",
        ClipboardContentKind.Sql => "SQL",
        ClipboardContentKind.Base64 => "Base64",
        ClipboardContentKind.Multiline => "MULTI",
        _ => "TEXT"
    };

    public static string GetDisplayName(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Json => "JSON",
        ClipboardContentKind.Jwt => "JWT Token",
        ClipboardContentKind.Url => "URL",
        ClipboardContentKind.Uuid => "UUID / GUID",
        ClipboardContentKind.HexColor => "Hex Color",
        ClipboardContentKind.Sql => "SQL Query",
        ClipboardContentKind.Base64 => "Base64",
        ClipboardContentKind.Multiline => "Multiline Text",
        _ => "Plain Text"
    };

    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines++;
            }
            else if (text[i] == '\r')
            {
                lines++;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
            }
        }
        return lines;
    }

    /// <summary>
    /// Adds text to the history ring buffer, deduplicating exact matches (promoting existing
    /// entries while preserving their pinned status) and evicting only the oldest unpinned items
    /// when exceeding <see cref="MaxCapacity"/>.
    /// </summary>
    public ClipboardEntry? Add(string? text, DateTimeOffset? capturedUtc = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        DateTimeOffset timestamp = capturedUtc ?? DateTimeOffset.UtcNow;

        int existingIndex = _entries.FindIndex(e => string.Equals(e.Text, text, StringComparison.Ordinal));
        if (existingIndex >= 0)
        {
            ClipboardEntry existing = _entries[existingIndex];
            existing.CapturedUtc = timestamp;
            existing.DetectedKind = Detect(text);
            existing.CharCount = text.Length;
            existing.LineCount = CountLines(text);
            _entries.RemoveAt(existingIndex);
            _entries.Insert(0, existing);
            return existing;
        }

        var entry = new ClipboardEntry
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Text = text,
            DetectedKind = Detect(text),
            CapturedUtc = timestamp,
            IsPinned = false,
            CharCount = text.Length,
            LineCount = CountLines(text)
        };

        _entries.Insert(0, entry);
        TrimToCapacity();
        return entry;
    }

    /// <summary>
    /// Replaces buffer contents with persisted or seeded entries while maintaining ring-buffer invariants.
    /// </summary>
    public void LoadEntries(IEnumerable<ClipboardEntry> entries)
    {
        _entries.Clear();
        if (entries is null)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ClipboardEntry item in entries)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Text) || !seen.Add(item.Text))
            {
                continue;
            }

            ClipboardEntry clone = item.Clone();
            clone.DetectedKind = Detect(clone.Text);
            clone.CharCount = clone.Text.Length;
            clone.LineCount = CountLines(clone.Text);
            if (string.IsNullOrWhiteSpace(clone.Id))
            {
                clone.Id = Guid.NewGuid().ToString("N")[..12];
            }

            _entries.Add(clone);
        }

        TrimToCapacity();
    }

    public bool TogglePin(string id)
    {
        ClipboardEntry? entry = _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return false;
        }

        entry.IsPinned = !entry.IsPinned;
        return entry.IsPinned;
    }

    public bool SetPinned(string id, bool pinned)
    {
        ClipboardEntry? entry = _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return false;
        }

        entry.IsPinned = pinned;
        return true;
    }

    public bool Remove(string id)
    {
        int removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        return removed > 0;
    }

    /// <summary>
    /// Removes all unpinned entries while keeping every pinned entry intact.
    /// </summary>
    public int ClearUnpinned()
    {
        return _entries.RemoveAll(e => !e.IsPinned);
    }

    public void ClearAll()
    {
        _entries.Clear();
    }

    /// <summary>
    /// Returns filtered entries ordered with pinned entries first, then newest first.
    /// </summary>
    public IReadOnlyList<ClipboardEntry> Query(
        string? searchQuery = null,
        ClipboardContentKind? kindFilter = null,
        bool pinnedOnly = false)
    {
        IEnumerable<ClipboardEntry> seq = _entries;

        if (pinnedOnly)
        {
            seq = seq.Where(e => e.IsPinned);
        }

        if (kindFilter.HasValue)
        {
            ClipboardContentKind target = kindFilter.Value;
            seq = seq.Where(e => e.DetectedKind == target);
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string q = searchQuery.Trim();
            seq = seq.Where(e =>
                e.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                GetBadgeLabel(e.DetectedKind).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                GetDisplayName(e.DetectedKind).Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return seq
            .OrderByDescending(e => e.IsPinned)
            .ThenByDescending(e => e.CapturedUtc)
            .ToList();
    }

    /// <summary>
    /// Creates realistic starter clipboard samples demonstrating every smart badge &amp; action.
    /// </summary>
    public static IReadOnlyList<ClipboardEntry> CreateDemoEntries()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var samples = new (string Text, bool Pinned, int MinutesAgo)[]
        {
            (
                "{\n  \"service\": \"checkout-api\",\n  \"orderId\": \"ord_01J9M48KP\",\n  \"currency\": \"USD\",\n  \"totalCents\": 14950,\n  \"items\": [\n    { \"sku\": \"TBX-PRO\", \"qty\": 1 }\n  ]\n}",
                true,
                1
            ),
            (
                "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJ1c2VyXzQyIiwibmFtZSI6IkFkYSBMb3ZlbGFjZSIsInJvbGUiOiJhZG1pbiIsImlhdCI6MTc2NDM5NjAwMCwiZXhwIjoxODAwMDAwMDAwfQ.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c",
                false,
                3
            ),
            (
                "https://api.github.com/repos/microsoft/WindowsAppSDK/releases?per_page=5",
                false,
                5
            ),
            (
                "SELECT o.id, o.customer_id, o.total_cents\nFROM orders o\nWHERE o.status = 'paid'\nORDER BY o.created_at DESC\nLIMIT 25;",
                false,
                8
            ),
            (
                "550e8400-e29b-41d4-a716-446655440000",
                false,
                11
            ),
            (
                "#0078D4",
                false,
                14
            ),
            (
                "eyJlbmdpbmUiOiJXaW5VSV9Ub29sYm94IiwicGlwZWxpbmUiOnRydWUsInN0ZXBzIjoxOX0=",
                false,
                17
            )
        };

        var list = new List<ClipboardEntry>(samples.Length);
        foreach ((string text, bool pinned, int minsAgo) in samples)
        {
            list.Add(new ClipboardEntry
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Text = text,
                DetectedKind = Detect(text),
                CapturedUtc = now.AddMinutes(-minsAgo),
                IsPinned = pinned,
                CharCount = text.Length,
                LineCount = CountLines(text)
            });
        }
        return list;
    }

    private void TrimToCapacity()
    {
        if (_entries.Count <= MaxCapacity)
        {
            return;
        }

        // Remove oldest unpinned entries from the tail first so pinned entries are never evicted.
        for (int i = _entries.Count - 1; i >= 0 && _entries.Count > MaxCapacity; i--)
        {
            if (!_entries[i].IsPinned)
            {
                _entries.RemoveAt(i);
            }
        }
    }

    private static bool IsUuid(string trimmed)
    {
        try
        {
            return UuidRegex.IsMatch(trimmed);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool IsHexColor(string trimmed)
    {
        try
        {
            return HexColorRegex.IsMatch(trimmed);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool IsJwt(string trimmed)
    {
        if (trimmed.Length < 20 || trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length != 3 ||
            parts[0].Length < 4 ||
            parts[1].Length < 4 ||
            parts[2].Length < 4)
        {
            return false;
        }

        try
        {
            if (!Base64SegmentRegex.IsMatch(parts[0]) ||
                !Base64SegmentRegex.IsMatch(parts[1]) ||
                !Base64SegmentRegex.IsMatch(parts[2]))
            {
                return false;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        return TryDecodeBase64UrlJsonObject(parts[0]) && TryDecodeBase64UrlJsonObject(parts[1]);
    }

    private static bool TryDecodeBase64UrlJsonObject(string segment)
    {
        try
        {
            string normalized = segment.Replace('-', '+').Replace('_', '/');
            int mod = normalized.Length % 4;
            if (mod == 1)
            {
                return false;
            }

            if (mod > 0)
            {
                normalized = normalized.PadRight(normalized.Length + (4 - mod), '=');
            }

            byte[] bytes = Convert.FromBase64String(normalized);
            using JsonDocument doc = JsonDocument.Parse(bytes);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUrl(string trimmed)
    {
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        string scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "ws" or "wss" or "ftp" or "ftps"))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(uri.Host);
    }

    private static bool IsJson(string trimmed)
    {
        bool looksStructured =
            (trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']'));
        if (!looksStructured)
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(trimmed);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSql(string trimmed)
    {
        try
        {
            string withoutLeadingComments = SqlLeadingCommentRegex.Replace(trimmed, string.Empty).TrimStart();
            return SqlStatementRegex.IsMatch(withoutLeadingComments);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool IsBase64(string trimmed)
    {
        // Strip line breaks for PEM/MIME-wrapped base64 payloads, but reject spaces inside words.
        if (trimmed.IndexOf(' ') >= 0 || trimmed.IndexOf('\t') >= 0)
        {
            return false;
        }

        string compact = trimmed.Replace("\r", string.Empty, StringComparison.Ordinal)
                                .Replace("\n", string.Empty, StringComparison.Ordinal);

        if (compact.Length < 12)
        {
            return false;
        }

        bool hasPadding = compact.EndsWith('=');
        bool hasBase64Symbols = compact.IndexOfAny(['+', '/', '-', '_']) >= 0;

        if (!hasPadding && compact.Length < 16)
        {
            return false;
        }

        try
        {
            if (!Base64SegmentRegex.IsMatch(compact))
            {
                return false;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }

        // Normalize Base64Url if needed and pad.
        string normalized = compact.Replace('-', '+').Replace('_', '/');
        if (normalized.IndexOf('=') >= 0)
        {
            // '=' may only appear at the end (1 or 2 chars).
            int firstEq = normalized.IndexOf('=');
            if (firstEq < normalized.Length - 2 || normalized[firstEq..].Any(c => c != '='))
            {
                return false;
            }
        }

        int mod = normalized.Length % 4;
        if (mod == 1)
        {
            return false;
        }

        if (mod > 0)
        {
            if (hasPadding)
            {
                return false;
            }

            normalized = normalized.PadRight(normalized.Length + (4 - mod), '=');
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            return false;
        }

        if (decoded.Length < 6)
        {
            return false;
        }

        // If it carries explicit '=' padding or '+'/'/' symbols, it's strongly Base64.
        if (hasPadding || compact.Contains('+') || compact.Contains('/'))
        {
            return true;
        }

        // Without '=' or '+'/'/', avoid classifying plain CamelCase identifiers as Base64:
        // require valid printable UTF-8 decoded text AND mixed character classes.
        bool hasUpper = compact.Any(char.IsUpper);
        bool hasLower = compact.Any(char.IsLower);
        bool hasDigit = compact.Any(char.IsDigit);
        if (!(hasUpper && hasLower && (hasDigit || hasBase64Symbols)))
        {
            return false;
        }

        return IsPrintableUtf8(decoded);
    }

    private static bool IsPrintableUtf8(byte[] bytes)
    {
        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            string decoded = utf8Strict.GetString(bytes);
            int printableCount = 0;
            foreach (char ch in decoded)
            {
                if (ch is '\r' or '\n' or '\t' || (!char.IsControl(ch) && ch != '\uFFFD'))
                {
                    printableCount++;
                }
                else
                {
                    return false;
                }
            }
            return printableCount > 0;
        }
        catch
        {
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.DevTools.Core;

/// <summary>
/// Classification of a row in a side-by-side line diff.
/// </summary>
public enum DiffLineKind
{
    Unchanged,
    Added,
    Removed,
    Modified
}

/// <summary>
/// Options controlling how <see cref="TextDiffEngine"/> compares two inputs.
/// </summary>
public sealed record DiffOptions
{
    public bool IgnoreWhitespace { get; init; }
    public bool IgnoreCase { get; init; }
    public bool CanonicalJson { get; init; }
}

/// <summary>
/// A single side-by-side diff row containing left and right line numbers and text.
/// </summary>
public sealed record DiffRow(
    int? LeftLineNumber,
    string LeftText,
    int? RightLineNumber,
    string RightText,
    DiffLineKind Kind);

/// <summary>
/// Structured result returned by <see cref="TextDiffEngine.ComputeDiff"/>.
/// </summary>
public sealed record DiffResult
{
    public required int AddedCount { get; init; }
    public required int RemovedCount { get; init; }
    public required int ModifiedCount { get; init; }
    public required int UnchangedCount { get; init; }
    public required IReadOnlyList<DiffRow> Rows { get; init; }
    public bool UsedCanonicalJson { get; init; }
    public string? Warning { get; init; }

    public int TotalRows => Rows.Count;
    public bool HasDifferences => AddedCount > 0 || RemovedCount > 0 || ModifiedCount > 0;
}

/// <summary>
/// Pure-C# line-by-line diff engine using Myers' shortest-edit-script algorithm
/// with optional whitespace/case insensitivity and Canonical JSON normalization.
/// </summary>
public static class TextDiffEngine
{
    private const int MaxMyersEditDistance = 3000;

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Pretty-prints a JSON document with all object keys sorted alphabetically (ordinal).
    /// Throws <see cref="JsonException"/> if the input is not valid JSON.
    /// </summary>
    public static string CanonicalizeJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        using JsonDocument doc = JsonDocument.Parse(json, ParseOptions);
        using var stream = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, CanonicalWriterOptions))
        {
            WriteCanonicalElement(writer, doc.RootElement);
        }

        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// Attempts to canonicalize JSON text without throwing.
    /// </summary>
    public static bool TryCanonicalizeJson(string json, out string canonicalJson, out string? error)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            canonicalJson = string.Empty;
            error = "Input is empty.";
            return false;
        }

        try
        {
            canonicalJson = CanonicalizeJson(json);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            canonicalJson = json;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Computes a side-by-side line diff between <paramref name="leftText"/> and <paramref name="rightText"/>.
    /// </summary>
    public static DiffResult ComputeDiff(string? leftText, string? rightText, DiffOptions? options = null)
    {
        options ??= new DiffOptions();
        string effectiveLeft = leftText ?? string.Empty;
        string effectiveRight = rightText ?? string.Empty;
        bool usedCanonical = false;
        string? warning = null;

        if (options.CanonicalJson)
        {
            bool leftEmpty = string.IsNullOrWhiteSpace(effectiveLeft);
            bool rightEmpty = string.IsNullOrWhiteSpace(effectiveRight);

            string? leftErr = null;
            bool leftOk = leftEmpty || TryCanonicalizeJson(effectiveLeft, out effectiveLeft, out leftErr);
            string? leftError = leftEmpty ? null : (leftOk ? null : $"Left JSON invalid: {leftErr}");

            string? rightErr = null;
            bool rightOk = rightEmpty || TryCanonicalizeJson(effectiveRight, out effectiveRight, out rightErr);
            string? rightError = rightEmpty ? null : (rightOk ? null : $"Right JSON invalid: {rightErr}");

            if (leftOk && rightOk)
            {
                usedCanonical = !leftEmpty || !rightEmpty;
                if (leftEmpty)
                {
                    effectiveLeft = string.Empty;
                }

                if (rightEmpty)
                {
                    effectiveRight = string.Empty;
                }
            }
            else
            {
                // Keep original text for whichever side failed, canonicalize whichever succeeded.
                var warnings = new List<string>(2);
                if (leftError is not null)
                {
                    warnings.Add(leftError);
                }
                if (rightError is not null)
                {
                    warnings.Add(rightError);
                }
                warning = string.Join(" | ", warnings);
                usedCanonical = false;
            }
        }

        string[] leftLines = SplitLines(effectiveLeft);
        string[] rightLines = SplitLines(effectiveRight);

        string[] leftKeys = BuildComparisonKeys(leftLines, options);
        string[] rightKeys = BuildComparisonKeys(rightLines, options);

        List<EditOp> script = ComputeEditScript(leftKeys, rightKeys);
        List<DiffRow> rows = BuildSideBySideRows(leftLines, rightLines, script);

        int added = 0;
        int removed = 0;
        int modified = 0;
        int unchanged = 0;

        foreach (DiffRow row in rows)
        {
            switch (row.Kind)
            {
                case DiffLineKind.Added:
                    added++;
                    break;
                case DiffLineKind.Removed:
                    removed++;
                    break;
                case DiffLineKind.Modified:
                    modified++;
                    break;
                default:
                    unchanged++;
                    break;
            }
        }

        return new DiffResult
        {
            AddedCount = added,
            RemovedCount = removed,
            ModifiedCount = modified,
            UnchangedCount = unchanged,
            Rows = rows,
            UsedCanonicalJson = usedCanonical,
            Warning = warning
        };
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonicalElement(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }
                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;

            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
                break;

            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;

            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            case JsonValueKind.Null:
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length == 0)
        {
            return Array.Empty<string>();
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                                .Replace("\r", "\n", StringComparison.Ordinal);
        return normalized.Split('\n');
    }

    private static string[] BuildComparisonKeys(string[] lines, DiffOptions options)
    {
        if (!options.IgnoreWhitespace && !options.IgnoreCase)
        {
            return lines;
        }

        string[] keys = new string[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            string key = lines[i];
            if (options.IgnoreWhitespace)
            {
                key = NormalizeWhitespace(key);
            }

            if (options.IgnoreCase)
            {
                key = key.ToLowerInvariant();
            }

            keys[i] = key;
        }

        return keys;
    }

    private static string NormalizeWhitespace(string line)
    {
        ReadOnlySpan<char> span = line.AsSpan().Trim();
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(span.Length);
        bool previousWasSpace = false;
        foreach (char ch in span)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                previousWasSpace = false;
            }
        }

        return sb.ToString();
    }

    private enum EditKind
    {
        Equal,
        Delete,
        Insert
    }

    private readonly record struct EditOp(EditKind Kind, int LeftIndex, int RightIndex);

    private static List<EditOp> ComputeEditScript(string[] left, string[] right)
    {
        int n = left.Length;
        int m = right.Length;

        // Trim common prefix & suffix to accelerate real-world diffs dramatically.
        int prefix = 0;
        while (prefix < n && prefix < m && string.Equals(left[prefix], right[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < (n - prefix) &&
               suffix < (m - prefix) &&
               string.Equals(left[n - 1 - suffix], right[m - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var result = new List<EditOp>(Math.Max(n, m));
        for (int i = 0; i < prefix; i++)
        {
            result.Add(new EditOp(EditKind.Equal, i, i));
        }

        int midN = n - prefix - suffix;
        int midM = m - prefix - suffix;

        if (midN == 0)
        {
            for (int j = 0; j < midM; j++)
            {
                result.Add(new EditOp(EditKind.Insert, -1, prefix + j));
            }
        }
        else if (midM == 0)
        {
            for (int i = 0; i < midN; i++)
            {
                result.Add(new EditOp(EditKind.Delete, prefix + i, -1));
            }
        }
        else
        {
            List<EditOp> middleOps = RunMyers(left, right, prefix, midN, prefix, midM);
            result.AddRange(middleOps);
        }

        for (int s = 0; s < suffix; s++)
        {
            int li = n - suffix + s;
            int ri = m - suffix + s;
            result.Add(new EditOp(EditKind.Equal, li, ri));
        }

        return result;
    }

    private static List<EditOp> RunMyers(
        string[] left,
        string[] right,
        int leftOffset,
        int n,
        int rightOffset,
        int m)
    {
        int maxD = Math.Min(n + m, MaxMyersEditDistance);
        int vSize = (2 * maxD) + 1;
        int offset = maxD;
        int[] v = new int[vSize];
        var trace = new List<int[]>(Math.Min(maxD + 1, 256));

        int foundD = -1;

        for (int d = 0; d <= maxD; d++)
        {
            // Snapshot only the active [-d..d] range for backtracking.
            int[] snapshot = new int[(2 * d) + 1];
            Array.Copy(v, offset - d, snapshot, 0, snapshot.Length);
            trace.Add(snapshot);

            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                {
                    x = v[offset + k + 1];
                }
                else
                {
                    x = v[offset + k - 1] + 1;
                }

                int y = x - k;
                while (x < n &&
                       y < m &&
                       string.Equals(left[leftOffset + x], right[rightOffset + y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;

                if (x >= n && y >= m)
                {
                    foundD = d;
                    break;
                }
            }

            if (foundD >= 0)
            {
                break;
            }
        }

        if (foundD < 0)
        {
            // Safety fallback for extremely large, highly divergent files:
            // emit all deletes then all inserts (which BuildSideBySideRows pairs cleanly).
            var fallback = new List<EditOp>(n + m);
            for (int i = 0; i < n; i++)
            {
                fallback.Add(new EditOp(EditKind.Delete, leftOffset + i, -1));
            }
            for (int j = 0; j < m; j++)
            {
                fallback.Add(new EditOp(EditKind.Insert, -1, rightOffset + j));
            }
            return fallback;
        }

        // Backtrack Myers trace from (n, m) down to (0, 0).
        var reversed = new List<EditOp>(n + m);
        int curX = n;
        int curY = m;

        for (int d = foundD; d > 0; d--)
        {
            int[] prevV = trace[d];
            int prevOffset = d;
            int k = curX - curY;

            int prevK;
            if (k == -d || (k != d && prevV[prevOffset + k - 1] < prevV[prevOffset + k + 1]))
            {
                prevK = k + 1;
            }
            else
            {
                prevK = k - 1;
            }

            int prevX = prevV[prevOffset + prevK];
            int prevY = prevX - prevK;

            while (curX > prevX && curY > prevY)
            {
                curX--;
                curY--;
                reversed.Add(new EditOp(EditKind.Equal, leftOffset + curX, rightOffset + curY));
            }

            if (curX == prevX)
            {
                curY--;
                reversed.Add(new EditOp(EditKind.Insert, -1, rightOffset + curY));
            }
            else
            {
                curX--;
                reversed.Add(new EditOp(EditKind.Delete, leftOffset + curX, -1));
            }
        }

        while (curX > 0 && curY > 0)
        {
            curX--;
            curY--;
            reversed.Add(new EditOp(EditKind.Equal, leftOffset + curX, rightOffset + curY));
        }

        reversed.Reverse();
        return reversed;
    }

    private static List<DiffRow> BuildSideBySideRows(
        string[] leftLines,
        string[] rightLines,
        List<EditOp> script)
    {
        var rows = new List<DiffRow>(script.Count);
        var pendingDeletes = new List<int>();
        var pendingInserts = new List<int>();

        void FlushPending()
        {
            int pairCount = Math.Min(pendingDeletes.Count, pendingInserts.Count);
            for (int i = 0; i < pairCount; i++)
            {
                int li = pendingDeletes[i];
                int ri = pendingInserts[i];
                rows.Add(new DiffRow(
                    LeftLineNumber: li + 1,
                    LeftText: leftLines[li],
                    RightLineNumber: ri + 1,
                    RightText: rightLines[ri],
                    Kind: DiffLineKind.Modified));
            }

            for (int i = pairCount; i < pendingDeletes.Count; i++)
            {
                int li = pendingDeletes[i];
                rows.Add(new DiffRow(
                    LeftLineNumber: li + 1,
                    LeftText: leftLines[li],
                    RightLineNumber: null,
                    RightText: string.Empty,
                    Kind: DiffLineKind.Removed));
            }

            for (int i = pairCount; i < pendingInserts.Count; i++)
            {
                int ri = pendingInserts[i];
                rows.Add(new DiffRow(
                    LeftLineNumber: null,
                    LeftText: string.Empty,
                    RightLineNumber: ri + 1,
                    RightText: rightLines[ri],
                    Kind: DiffLineKind.Added));
            }

            pendingDeletes.Clear();
            pendingInserts.Clear();
        }

        foreach (EditOp op in script)
        {
            switch (op.Kind)
            {
                case EditKind.Equal:
                    FlushPending();
                    rows.Add(new DiffRow(
                        LeftLineNumber: op.LeftIndex + 1,
                        LeftText: leftLines[op.LeftIndex],
                        RightLineNumber: op.RightIndex + 1,
                        RightText: rightLines[op.RightIndex],
                        Kind: DiffLineKind.Unchanged));
                    break;

                case EditKind.Delete:
                    pendingDeletes.Add(op.LeftIndex);
                    break;

                case EditKind.Insert:
                    pendingInserts.Add(op.RightIndex);
                    break;
            }
        }

        FlushPending();
        return rows;
    }
}

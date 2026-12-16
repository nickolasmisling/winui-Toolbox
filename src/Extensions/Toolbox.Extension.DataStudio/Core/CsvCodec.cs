using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Extension.DataStudio.Core;

/// <summary>
/// Pure-.NET 8 RFC-4180 CSV ↔ <see cref="JsonNode"/> converter.
/// Flattens nested objects via dot-notation when emitting CSV, and infers
/// numbers/booleans/nulls cleanly when parsing CSV into a JSON array of objects.
/// </summary>
public static class CsvCodec
{
    public readonly record struct RawCsvCell(string Value, bool WasQuoted);

    public static List<List<RawCsvCell>> ParseRawRows(string input, char delimiter = ',', int? maxRows = null)
    {
        var rows = new List<List<RawCsvCell>>();
        if (string.IsNullOrEmpty(input))
        {
            return rows;
        }

        string text = input.TrimStart('\uFEFF');
        var currentRow = new List<RawCsvCell>();
        var cell = new StringBuilder();
        bool inQuotes = false;
        bool wasQuoted = false;
        bool atCellStart = true;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(c);
                }
            }
            else
            {
                if (atCellStart && c == '"')
                {
                    inQuotes = true;
                    wasQuoted = true;
                    atCellStart = false;
                }
                else if (c == delimiter)
                {
                    currentRow.Add(new RawCsvCell(cell.ToString(), wasQuoted));
                    cell.Clear();
                    wasQuoted = false;
                    atCellStart = true;
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    currentRow.Add(new RawCsvCell(cell.ToString(), wasQuoted));
                    cell.Clear();
                    wasQuoted = false;
                    atCellStart = true;

                    if (currentRow.Count > 1 || currentRow[0].Value.Length > 0 || currentRow[0].WasQuoted)
                    {
                        rows.Add(currentRow);
                        if (maxRows.HasValue && rows.Count >= maxRows.Value)
                        {
                            return rows;
                        }
                    }

                    currentRow = new List<RawCsvCell>();
                }
                else
                {
                    cell.Append(c);
                    atCellStart = false;
                }
            }
        }

        if (cell.Length > 0 || wasQuoted || currentRow.Count > 0)
        {
            currentRow.Add(new RawCsvCell(cell.ToString(), wasQuoted));
            if (currentRow.Count > 1 || currentRow[0].Value.Length > 0 || currentRow[0].WasQuoted)
            {
                rows.Add(currentRow);
            }
        }

        return rows;
    }

    public static JsonArray Parse(string input, char delimiter = ',')
    {
        List<List<RawCsvCell>> rows = ParseRawRows(input, delimiter);
        var result = new JsonArray();
        if (rows.Count == 0)
        {
            return result;
        }

        // Build unique normalized column headers from row 0
        var headers = new List<string>(rows[0].Count);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        for (int c = 0; c < rows[0].Count; c++)
        {
            string baseName = rows[0][c].Value.Trim();
            if (baseName.Length == 0)
            {
                baseName = $"column_{c + 1}";
            }

            string candidate = baseName;
            int suffix = 2;
            while (!usedNames.Add(candidate))
            {
                candidate = $"{baseName}_{suffix++}";
            }
            headers.Add(candidate);
        }

        for (int r = 1; r < rows.Count; r++)
        {
            List<RawCsvCell> row = rows[r];
            var obj = new JsonObject();
            int colCount = Math.Max(headers.Count, row.Count);
            for (int c = 0; c < colCount; c++)
            {
                string colName = c < headers.Count ? headers[c] : $"column_{c + 1}";
                if (c < row.Count)
                {
                    obj[colName] = InferCellNode(row[c]);
                }
                else
                {
                    obj[colName] = null;
                }
            }

            result.Add(obj);
        }

        return result;
    }

    private static JsonNode? InferCellNode(RawCsvCell cell)
    {
        if (cell.WasQuoted)
        {
            return JsonValue.Create(cell.Value);
        }

        string trimmed = cell.Value.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(true);
        }

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(false);
        }

        if (!HasLeadingZeroInteger(trimmed) &&
            long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longVal))
        {
            return JsonValue.Create(longVal);
        }

        if (!HasLeadingZeroInteger(trimmed) &&
            double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double dblVal) &&
            !double.IsNaN(dblVal) && !double.IsInfinity(dblVal))
        {
            return JsonValue.Create(dblVal);
        }

        return JsonValue.Create(trimmed);
    }

    private static bool HasLeadingZeroInteger(string s)
    {
        int start = s.Length > 0 && (s[0] == '-' || s[0] == '+') ? 1 : 0;
        return s.Length > start + 1 && s[start] == '0' && char.IsDigit(s[start + 1]);
    }

    // ==================== EMITTER ====================

    public static string Emit(JsonNode? node, char delimiter = ',')
    {
        if (node is null)
        {
            return string.Empty;
        }

        var flattenedRows = new List<Dictionary<string, string>>();
        var columnOrder = new List<string>();
        var columnSet = new HashSet<string>(StringComparer.Ordinal);

        JsonArray? targetArray = ExtractTabularArray(node);
        if (targetArray is not null)
        {
            foreach (JsonNode? item in targetArray)
            {
                var rowDict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (item is JsonObject objItem)
                {
                    FlattenObject(objItem, prefix: string.Empty, rowDict, columnOrder, columnSet);
                }
                else
                {
                    RegisterColumn("value", columnOrder, columnSet);
                    rowDict["value"] = FormatLeafValue(item);
                }
                flattenedRows.Add(rowDict);
            }
        }
        else if (node is JsonObject rootObj)
        {
            var rowDict = new Dictionary<string, string>(StringComparer.Ordinal);
            FlattenObject(rootObj, prefix: string.Empty, rowDict, columnOrder, columnSet);
            flattenedRows.Add(rowDict);
        }
        else
        {
            columnOrder.Add("value");
            flattenedRows.Add(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value"] = FormatLeafValue(node)
            });
        }

        if (columnOrder.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(delimiter, columnOrder.Select(c => EscapeCell(c, delimiter))));

        foreach (Dictionary<string, string> row in flattenedRows)
        {
            for (int i = 0; i < columnOrder.Count; i++)
            {
                if (i > 0) sb.Append(delimiter);
                row.TryGetValue(columnOrder[i], out string? val);
                sb.Append(EscapeCell(val ?? string.Empty, delimiter));
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    public static string EscapeCell(string value, char delimiter = ',')
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsQuotes = value.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0 ||
                           char.IsWhiteSpace(value[0]) ||
                           char.IsWhiteSpace(value[^1]);
        if (!needsQuotes)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static JsonArray? ExtractTabularArray(JsonNode node)
    {
        if (node is JsonArray arr)
        {
            return arr;
        }

        // Unwrap single-key wrapper around an array of objects (e.g., { "orders": [ ... ] })
        if (node is JsonObject obj && obj.Count == 1)
        {
            JsonNode? onlyVal = obj.First().Value;
            if (onlyVal is JsonArray childArr && childArr.Count > 0 && childArr.All(x => x is JsonObject))
            {
                return childArr;
            }

            // Also handle XML root wrapper like { "catalog": { "@version": "1.0", "product": [ ... ] } }
            if (onlyVal is JsonObject nestedObj)
            {
                JsonArray? largest = nestedObj
                    .Select(kv => kv.Value as JsonArray)
                    .Where(a => a is not null && a.Count > 0 && a.All(x => x is JsonObject))
                    .OrderByDescending(a => a!.Count)
                    .FirstOrDefault();
                if (largest is not null)
                {
                    return largest;
                }
            }
        }

        return null;
    }

    internal static void FlattenObject(
        JsonObject obj,
        string prefix,
        Dictionary<string, string> target,
        List<string> columnOrder,
        HashSet<string> columnSet)
    {
        foreach (KeyValuePair<string, JsonNode?> kv in obj)
        {
            string colName = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
            if (kv.Value is JsonObject nestedObj && nestedObj.Count > 0)
            {
                FlattenObject(nestedObj, colName, target, columnOrder, columnSet);
            }
            else
            {
                RegisterColumn(colName, columnOrder, columnSet);
                target[colName] = FormatLeafValue(kv.Value);
            }
        }
    }

    private static void RegisterColumn(string colName, List<string> columnOrder, HashSet<string> columnSet)
    {
        if (columnSet.Add(colName))
        {
            columnOrder.Add(colName);
        }
    }

    internal static string FormatLeafValue(JsonNode? node)
    {
        if (node is null)
        {
            return string.Empty;
        }

        if (node is JsonValue val)
        {
            using var doc = JsonDocument.Parse(val.ToJsonString());
            JsonElement el = doc.RootElement;
            return el.ValueKind switch
            {
                JsonValueKind.Null => string.Empty,
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.String => el.GetString() ?? string.Empty,
                _ => el.GetRawText()
            };
        }

        return node.ToJsonString();
    }
}

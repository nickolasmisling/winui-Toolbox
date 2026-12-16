using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Extension.DataStudio.Core;

public sealed record ColumnProfile(
    string Name,
    int TotalRows,
    int NonNullCount,
    int NullCount,
    int DistinctCount,
    string InferredType,
    string? MinValue,
    string? MaxValue);

public sealed record TabularRow(
    int RowIndex,
    IReadOnlyDictionary<string, JsonNode?> Values,
    IReadOnlyDictionary<string, string> DisplayValues);

public sealed class TabularDataset
{
    public string SourcePath { get; init; } = "$";
    public string SuggestedTableName { get; init; } = "records";
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TabularRow> Rows { get; init; } = Array.Empty<TabularRow>();
    public IReadOnlyList<ColumnProfile> Profiles { get; init; } = Array.Empty<ColumnProfile>();
    public string? Notice { get; init; }
}

/// <summary>
/// Projects JSON arrays/objects (or parsed YAML/XML/TOML/CSV ASTs) into a flat tabular dataset,
/// computes per-column profiling stats (non-null, distinct, inferred type, min/max),
/// supports live row filtering, and exports filtered rows to SQL INSERT, Markdown Table, CSV, or JSON.
/// </summary>
public static class TabularDataService
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static TabularDataset ExtractTable(JsonNode? root, string? tableNameHint = null)
    {
        if (root is null)
        {
            return new TabularDataset
            {
                SuggestedTableName = SanitizeSqlIdentifier(tableNameHint, "records"),
                Notice = "No structured data loaded."
            };
        }

        (JsonArray? array, string sourcePath, string? detectedName, string? notice) = LocateBestTabularArray(root);
        string tableName = SanitizeSqlIdentifier(detectedName ?? tableNameHint, "records");

        var columnOrder = new List<string>();
        var columnSet = new HashSet<string>(StringComparer.Ordinal);
        var rawRows = new List<Dictionary<string, JsonNode?>>();

        if (array is not null)
        {
            foreach (JsonNode? item in array)
            {
                var dict = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                if (item is JsonObject objItem)
                {
                    FlattenToNodeDictionary(objItem, string.Empty, dict, columnOrder, columnSet);
                }
                else
                {
                    if (columnSet.Add("value")) columnOrder.Add("value");
                    dict["value"] = item;
                }
                rawRows.Add(dict);
            }
        }
        else if (root is JsonObject rootObj)
        {
            var dict = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            FlattenToNodeDictionary(rootObj, string.Empty, dict, columnOrder, columnSet);
            rawRows.Add(dict);
            notice ??= "Root is a single object — projected as 1 flattened row.";
        }
        else
        {
            columnOrder.Add("value");
            rawRows.Add(new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["value"] = root });
            notice ??= "Root is a scalar value — projected as 1 row.";
        }

        var rows = new List<TabularRow>(rawRows.Count);
        for (int i = 0; i < rawRows.Count; i++)
        {
            Dictionary<string, JsonNode?> nodeMap = rawRows[i];
            var displayMap = new Dictionary<string, string>(columnOrder.Count, StringComparer.Ordinal);
            foreach (string col in columnOrder)
            {
                nodeMap.TryGetValue(col, out JsonNode? cellNode);
                displayMap[col] = FormatDisplayCell(cellNode);
            }
            rows.Add(new TabularRow(i + 1, nodeMap, displayMap));
        }

        IReadOnlyList<ColumnProfile> profiles = ComputeProfiles(columnOrder, rows);

        return new TabularDataset
        {
            SourcePath = sourcePath,
            SuggestedTableName = tableName,
            Columns = columnOrder,
            Rows = rows,
            Profiles = profiles,
            Notice = notice
        };
    }

    public static TabularDataset FilterRows(TabularDataset dataset, string? filterText)
    {
        string query = (filterText ?? string.Empty).Trim();
        if (query.Length == 0)
        {
            return dataset;
        }

        // Support optional "column:value" targeted filtering as well as global substring filtering
        string? targetCol = null;
        string term = query;
        int colonIdx = query.IndexOf(':');
        if (colonIdx > 0 && colonIdx < query.Length - 1)
        {
            string candidateCol = query[..colonIdx].Trim();
            string? matchedCol = dataset.Columns.FirstOrDefault(c =>
                c.Equals(candidateCol, StringComparison.OrdinalIgnoreCase));
            if (matchedCol is not null)
            {
                targetCol = matchedCol;
                term = query[(colonIdx + 1)..].Trim();
            }
        }

        var filtered = new List<TabularRow>();
        foreach (TabularRow row in dataset.Rows)
        {
            bool match;
            if (targetCol is not null)
            {
                match = row.DisplayValues.TryGetValue(targetCol, out string? cellText) &&
                        cellText.Contains(term, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                match = row.DisplayValues.Values.Any(v => v.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            if (match)
            {
                filtered.Add(row);
            }
        }

        return new TabularDataset
        {
            SourcePath = dataset.SourcePath,
            SuggestedTableName = dataset.SuggestedTableName,
            Columns = dataset.Columns,
            Rows = filtered,
            Profiles = ComputeProfiles(dataset.Columns, filtered),
            Notice = dataset.Notice
        };
    }

    public static string ExportSqlInsert(TabularDataset dataset, string? tableName = null, bool includeCreateTable = true)
    {
        if (dataset.Columns.Count == 0)
        {
            return "-- No columns available to export.";
        }

        string safeTable = SanitizeSqlIdentifier(tableName, dataset.SuggestedTableName);
        var colNames = dataset.Columns.Select(c => SanitizeSqlIdentifier(c, "col")).ToList();

        // Deduplicate sanitized SQL column names if dots/special chars collide
        var usedCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < colNames.Count; i++)
        {
            string baseName = colNames[i];
            string unique = baseName;
            int suffix = 2;
            while (!usedCols.Add(unique))
            {
                unique = $"{baseName}_{suffix++}";
            }
            colNames[i] = unique;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"-- Generated by Data Studio ({dataset.Rows.Count} rows, {dataset.Columns.Count} columns)");

        if (includeCreateTable)
        {
            sb.AppendLine($"CREATE TABLE IF NOT EXISTS {safeTable} (");
            for (int i = 0; i < dataset.Columns.Count; i++)
            {
                string inferred = i < dataset.Profiles.Count ? dataset.Profiles[i].InferredType : "string";
                string sqlType = inferred switch
                {
                    "integer" => "INTEGER",
                    "number" => "REAL",
                    "boolean" => "BOOLEAN",
                    _ => "TEXT"
                };
                string comma = i < dataset.Columns.Count - 1 ? "," : string.Empty;
                sb.AppendLine($"  {colNames[i]} {sqlType}{comma}");
            }
            sb.AppendLine(");");
            sb.AppendLine();
        }

        if (dataset.Rows.Count == 0)
        {
            sb.AppendLine("-- No matching rows to insert.");
            return sb.ToString().TrimEnd();
        }

        string colList = string.Join(", ", colNames);
        foreach (TabularRow row in dataset.Rows)
        {
            sb.Append($"INSERT INTO {safeTable} ({colList}) VALUES (");
            for (int i = 0; i < dataset.Columns.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                row.Values.TryGetValue(dataset.Columns[i], out JsonNode? node);
                sb.Append(FormatSqlLiteral(node));
            }
            sb.AppendLine(");");
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    public static string ExportMarkdownTable(TabularDataset dataset)
    {
        if (dataset.Columns.Count == 0)
        {
            return "_No tabular data available._";
        }

        var sb = new StringBuilder();
        sb.Append("| ");
        sb.Append(string.Join(" | ", dataset.Columns.Select(EscapeMarkdownCell)));
        sb.AppendLine(" |");

        sb.Append("| ");
        for (int i = 0; i < dataset.Columns.Count; i++)
        {
            if (i > 0) sb.Append(" | ");
            string type = i < dataset.Profiles.Count ? dataset.Profiles[i].InferredType : "string";
            sb.Append(type is "integer" or "number" ? "---:" : "---");
        }
        sb.AppendLine(" |");

        foreach (TabularRow row in dataset.Rows)
        {
            sb.Append("| ");
            for (int i = 0; i < dataset.Columns.Count; i++)
            {
                if (i > 0) sb.Append(" | ");
                row.DisplayValues.TryGetValue(dataset.Columns[i], out string? val);
                sb.Append(EscapeMarkdownCell(val ?? string.Empty));
            }
            sb.AppendLine(" |");
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    public static string ExportCsv(TabularDataset dataset)
    {
        if (dataset.Columns.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", dataset.Columns.Select(c => CsvCodec.EscapeCell(c))));

        foreach (TabularRow row in dataset.Rows)
        {
            for (int i = 0; i < dataset.Columns.Count; i++)
            {
                if (i > 0) sb.Append(',');
                row.DisplayValues.TryGetValue(dataset.Columns[i], out string? val);
                sb.Append(CsvCodec.EscapeCell(val ?? string.Empty));
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    public static string ExportJson(TabularDataset dataset)
    {
        var arr = new JsonArray();
        foreach (TabularRow row in dataset.Rows)
        {
            var obj = new JsonObject();
            foreach (string col in dataset.Columns)
            {
                row.Values.TryGetValue(col, out JsonNode? val);
                obj[col] = val?.DeepClone();
            }
            arr.Add(obj);
        }

        return arr.ToJsonString(PrettyJsonOptions);
    }

    // ==================== HELPERS ====================

    private static (JsonArray? Array, string SourcePath, string? Name, string? Notice) LocateBestTabularArray(JsonNode root)
    {
        if (root is JsonArray rootArr)
        {
            return (rootArr, "$", null, null);
        }

        if (root is not JsonObject rootObj)
        {
            return (null, "$", null, null);
        }

        // BFS up to depth 3 for the best JsonArray of JsonObjects (e.g. $.orders, $.catalog.product, $.spec.template.spec.containers)
        JsonArray? bestArr = null;
        string bestPath = "$";
        string? bestKey = null;
        int bestScore = -1;

        var queue = new Queue<(JsonObject Obj, string Path, int Depth)>();
        queue.Enqueue((rootObj, "$", 0));

        while (queue.Count > 0)
        {
            var (obj, path, depth) = queue.Dequeue();
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                string childPath = JsonPathEvaluator.FormatChildPropertyPath(path, kv.Key);
                if (kv.Value is JsonArray arr && arr.Count > 0 && arr.All(x => x is JsonObject))
                {
                    int score = arr.Count * 10 - depth;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestArr = arr;
                        bestPath = childPath;
                        bestKey = kv.Key;
                    }
                }
                else if (kv.Value is JsonObject nested && depth < 4)
                {
                    queue.Enqueue((nested, childPath, depth + 1));
                }
            }
        }

        if (bestArr is not null)
        {
            return (bestArr, bestPath, bestKey, $"Auto-projected table from array at {bestPath}");
        }

        return (null, "$", null, null);
    }

    private static void FlattenToNodeDictionary(
        JsonObject obj,
        string prefix,
        Dictionary<string, JsonNode?> target,
        List<string> columnOrder,
        HashSet<string> columnSet)
    {
        foreach (KeyValuePair<string, JsonNode?> kv in obj)
        {
            string colName = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
            if (kv.Value is JsonObject nestedObj && nestedObj.Count > 0)
            {
                FlattenToNodeDictionary(nestedObj, colName, target, columnOrder, columnSet);
            }
            else
            {
                if (columnSet.Add(colName))
                {
                    columnOrder.Add(colName);
                }
                target[colName] = kv.Value;
            }
        }
    }

    private static IReadOnlyList<ColumnProfile> ComputeProfiles(IReadOnlyList<string> columns, IReadOnlyList<TabularRow> rows)
    {
        var profiles = new List<ColumnProfile>(columns.Count);
        int totalRows = rows.Count;

        foreach (string col in columns)
        {
            int nonNull = 0;
            var distinct = new HashSet<string>(StringComparer.Ordinal);
            bool sawInt = false;
            bool sawFloat = false;
            bool sawBool = false;
            bool sawString = false;
            bool sawComplex = false;

            double? minNum = null;
            double? maxNum = null;
            string? minStr = null;
            string? maxStr = null;

            foreach (TabularRow row in rows)
            {
                row.Values.TryGetValue(col, out JsonNode? node);
                if (node is null)
                {
                    continue;
                }

                if (node is JsonValue jv)
                {
                    using var doc = JsonDocument.Parse(jv.ToJsonString());
                    JsonElement el = doc.RootElement;
                    if (el.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    nonNull++;
                    string display = FormatDisplayCell(node);
                    distinct.Add(display);

                    switch (el.ValueKind)
                    {
                        case JsonValueKind.Number:
                            if (el.TryGetInt64(out long lv))
                            {
                                sawInt = true;
                                double dv = lv;
                                minNum = minNum.HasValue ? Math.Min(minNum.Value, dv) : dv;
                                maxNum = maxNum.HasValue ? Math.Max(maxNum.Value, dv) : dv;
                            }
                            else if (el.TryGetDouble(out double dv))
                            {
                                sawFloat = true;
                                minNum = minNum.HasValue ? Math.Min(minNum.Value, dv) : dv;
                                maxNum = maxNum.HasValue ? Math.Max(maxNum.Value, dv) : dv;
                            }
                            break;

                        case JsonValueKind.True or JsonValueKind.False:
                            sawBool = true;
                            break;

                        case JsonValueKind.String:
                            sawString = true;
                            string s = el.GetString() ?? string.Empty;
                            if (minStr is null || string.Compare(s, minStr, StringComparison.OrdinalIgnoreCase) < 0) minStr = s;
                            if (maxStr is null || string.Compare(s, maxStr, StringComparison.OrdinalIgnoreCase) > 0) maxStr = s;
                            break;
                    }
                }
                else
                {
                    nonNull++;
                    sawComplex = true;
                    distinct.Add(FormatDisplayCell(node));
                }
            }

            string inferredType = InferColumnType(nonNull, sawInt, sawFloat, sawBool, sawString, sawComplex);
            string? minDisplay = null;
            string? maxDisplay = null;

            if (inferredType == "integer" && minNum.HasValue && maxNum.HasValue)
            {
                minDisplay = ((long)minNum.Value).ToString(CultureInfo.InvariantCulture);
                maxDisplay = ((long)maxNum.Value).ToString(CultureInfo.InvariantCulture);
            }
            else if (inferredType == "number" && minNum.HasValue && maxNum.HasValue)
            {
                minDisplay = minNum.Value.ToString("0.####", CultureInfo.InvariantCulture);
                maxDisplay = maxNum.Value.ToString("0.####", CultureInfo.InvariantCulture);
            }
            else if (inferredType == "string")
            {
                minDisplay = Truncate(minStr, 18);
                maxDisplay = Truncate(maxStr, 18);
            }

            profiles.Add(new ColumnProfile(
                Name: col,
                TotalRows: totalRows,
                NonNullCount: nonNull,
                NullCount: totalRows - nonNull,
                DistinctCount: distinct.Count,
                InferredType: inferredType,
                MinValue: minDisplay,
                MaxValue: maxDisplay));
        }

        return profiles;
    }

    private static string InferColumnType(int nonNull, bool sawInt, bool sawFloat, bool sawBool, bool sawString, bool sawComplex)
    {
        if (nonNull == 0) return "null";
        int categories = 0;
        if (sawInt || sawFloat) categories++;
        if (sawBool) categories++;
        if (sawString) categories++;
        if (sawComplex) categories++;

        if (categories > 1) return "mixed";
        if (sawInt && !sawFloat) return "integer";
        if (sawFloat || sawInt) return "number";
        if (sawBool) return "boolean";
        if (sawString) return "string";
        return "json";
    }

    private static string FormatDisplayCell(JsonNode? node)
    {
        if (node is null) return string.Empty;
        return CsvCodec.FormatLeafValue(node);
    }

    private static string FormatSqlLiteral(JsonNode? node)
    {
        if (node is null)
        {
            return "NULL";
        }

        if (node is JsonValue jv)
        {
            using var doc = JsonDocument.Parse(jv.ToJsonString());
            JsonElement el = doc.RootElement;
            return el.ValueKind switch
            {
                JsonValueKind.Null => "NULL",
                JsonValueKind.True => "TRUE",
                JsonValueKind.False => "FALSE",
                JsonValueKind.Number => el.GetRawText(),
                JsonValueKind.String => "'" + (el.GetString() ?? string.Empty).Replace("'", "''") + "'",
                _ => "'" + el.GetRawText().Replace("'", "''") + "'"
            };
        }

        return "'" + node.ToJsonString().Replace("'", "''") + "'";
    }

    private static string EscapeMarkdownCell(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("|", "\\|")
            .Replace("\r\n", "<br>")
            .Replace("\n", "<br>")
            .Replace("\r", "<br>");
    }

    public static string SanitizeSqlIdentifier(string? candidate, string fallback)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return fallback;
        }

        var sb = new StringBuilder(candidate.Length);
        foreach (char c in candidate.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_')
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (c is '.' or '-' or ' ' or '@')
            {
                if (sb.Length > 0 && sb[^1] != '_')
                {
                    sb.Append('_');
                }
            }
        }

        string cleaned = sb.ToString().Trim('_');
        if (cleaned.Length == 0) return fallback;
        if (char.IsDigit(cleaned[0])) cleaned = "t_" + cleaned;
        return cleaned;
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (value is null || value.Length <= maxLen) return value;
        return value[..(maxLen - 1)] + "…";
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Toolbox.Extension.SqliteStudio.Core;

public sealed class ParsedCsvTable
{
    public IReadOnlyList<string> Headers { get; init; } = Array.Empty<string>();

    public IReadOnlyList<IReadOnlyList<string?>> Rows { get; init; } = Array.Empty<IReadOnlyList<string?>>();

    public IReadOnlyList<SqliteColumnInfo> InferredColumns { get; init; } = Array.Empty<SqliteColumnInfo>();
}

/// <summary>
/// RFC-4180 compliant CSV parser with automatic SQLite column type inference (<c>INTEGER</c>, <c>REAL</c>, <c>TEXT</c>)
/// and identifier sanitization. Zero external dependencies.
/// </summary>
public static class CsvParser
{
    public static ParsedCsvTable Parse(string csvText)
    {
        if (string.IsNullOrEmpty(csvText))
        {
            return new ParsedCsvTable();
        }

        // Strip UTF-8 BOM if present.
        if (csvText[0] == '\uFEFF')
        {
            csvText = csvText[1..];
        }

        List<List<string?>> rawRecords = ParseRecords(csvText);
        if (rawRecords.Count == 0)
        {
            return new ParsedCsvTable();
        }

        List<string?> rawHeader = rawRecords[0];
        int columnCount = rawHeader.Count;
        for (int i = 1; i < rawRecords.Count; i++)
        {
            if (rawRecords[i].Count > columnCount)
            {
                columnCount = rawRecords[i].Count;
            }
        }

        if (columnCount == 0)
        {
            return new ParsedCsvTable();
        }

        List<string> headers = BuildUniqueColumnNames(rawHeader, columnCount);
        var dataRows = new List<IReadOnlyList<string?>>(Math.Max(0, rawRecords.Count - 1));

        for (int r = 1; r < rawRecords.Count; r++)
        {
            List<string?> record = rawRecords[r];
            // Skip completely blank lines (e.g. trailing newline).
            if (record.Count == 1 && string.IsNullOrEmpty(record[0]))
            {
                continue;
            }

            var normalized = new string?[columnCount];
            for (int c = 0; c < columnCount; c++)
            {
                string? cell = c < record.Count ? record[c] : null;
                normalized[c] = string.IsNullOrEmpty(cell) ? null : cell;
            }
            dataRows.Add(normalized);
        }

        var inferredColumns = new List<SqliteColumnInfo>(columnCount);
        for (int c = 0; c < columnCount; c++)
        {
            string inferredType = InferColumnType(dataRows, c);
            inferredColumns.Add(new SqliteColumnInfo
            {
                Cid = c,
                Name = headers[c],
                DataType = inferredType,
                NotNull = false,
                IsPrimaryKey = false
            });
        }

        return new ParsedCsvTable
        {
            Headers = headers,
            Rows = dataRows,
            InferredColumns = inferredColumns
        };
    }

    public static string InferColumnType(IReadOnlyList<IReadOnlyList<string?>> rows, int columnIndex)
    {
        bool sawNonNull = false;
        bool allInteger = true;
        bool allReal = true;

        for (int r = 0; r < rows.Count; r++)
        {
            string? raw = columnIndex < rows[r].Count ? rows[r][columnIndex] : null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            sawNonNull = true;
            string trimmed = raw.Trim();

            if (allInteger)
            {
                if (!IsIntegerToken(trimmed))
                {
                    allInteger = false;
                }
            }

            if (allReal)
            {
                if (!IsRealToken(trimmed))
                {
                    allReal = false;
                }
            }

            if (!allInteger && !allReal)
            {
                return "TEXT";
            }
        }

        if (!sawNonNull)
        {
            return "TEXT";
        }

        if (allInteger)
        {
            return "INTEGER";
        }

        return allReal ? "REAL" : "TEXT";
    }

    public static object? ConvertCellForSqlite(string? rawValue, string sqliteType)
    {
        if (string.IsNullOrEmpty(rawValue))
        {
            return DBNull.Value;
        }

        string trimmed = rawValue.Trim();
        if (trimmed.Length == 0)
        {
            return DBNull.Value;
        }

        if (string.Equals(sqliteType, "INTEGER", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
        {
            return l;
        }

        if (string.Equals(sqliteType, "REAL", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
            double.IsFinite(d))
        {
            return d;
        }

        return rawValue;
    }

    public static string SanitizeIdentifier(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
            }
            else if (ch == ' ' || ch == '-' || ch == '.' || ch == '/')
            {
                if (sb.Length > 0 && sb[^1] != '_')
                {
                    sb.Append('_');
                }
            }
        }

        string result = sb.ToString().Trim('_');
        if (result.Length == 0)
        {
            return fallback;
        }

        if (char.IsDigit(result[0]))
        {
            result = "t_" + result;
        }

        return result;
    }

    private static List<string> BuildUniqueColumnNames(List<string?> rawHeader, int columnCount)
    {
        var result = new List<string>(columnCount);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < columnCount; i++)
        {
            string? raw = i < rawHeader.Count ? rawHeader[i] : null;
            string baseName = SanitizeIdentifier(raw, $"col_{i + 1}");
            string candidate = baseName;
            int suffix = 2;
            while (!used.Add(candidate))
            {
                candidate = $"{baseName}_{suffix}";
                suffix++;
            }
            result.Add(candidate);
        }

        return result;
    }

    private static bool IsIntegerToken(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        // Preserve leading-zero codes (e.g., "00123", "07") as TEXT rather than losing zeros as INTEGER.
        string unsigned = token[0] is '+' or '-' ? token[1..] : token;
        if (unsigned.Length > 1 && unsigned[0] == '0')
        {
            return false;
        }

        return long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsRealToken(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        string unsigned = token[0] is '+' or '-' ? token[1..] : token;
        if (unsigned.Length > 1 && unsigned[0] == '0' && unsigned[1] != '.')
        {
            return false;
        }

        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
               double.IsFinite(value);
    }

    private static List<List<string?>> ParseRecords(string text)
    {
        var records = new List<List<string?>>();
        var currentRow = new List<string?>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldStartedQuoted = false;
        int i = 0;
        int len = text.Length;

        while (i < len)
        {
            char c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < len && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }

                    inQuotes = false;
                    i++;
                    continue;
                }

                field.Append(c);
                i++;
                continue;
            }

            if (c == '"' && field.Length == 0 && !fieldStartedQuoted)
            {
                inQuotes = true;
                fieldStartedQuoted = true;
                i++;
                continue;
            }

            if (c == ',')
            {
                currentRow.Add(field.ToString());
                field.Clear();
                fieldStartedQuoted = false;
                i++;
                continue;
            }

            if (c == '\r' || c == '\n')
            {
                currentRow.Add(field.ToString());
                field.Clear();
                fieldStartedQuoted = false;
                records.Add(currentRow);
                currentRow = new List<string?>();

                if (c == '\r' && i + 1 < len && text[i + 1] == '\n')
                {
                    i += 2;
                }
                else
                {
                    i++;
                }
                continue;
            }

            field.Append(c);
            i++;
        }

        if (field.Length > 0 || fieldStartedQuoted || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            records.Add(currentRow);
        }

        return records;
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Extension.DataStudio.Core;

/// <summary>
/// Pure-.NET 8 TOML v1.0 parser and emitter operating directly on <see cref="JsonNode"/>.
/// Supports top-level keys, dotted keys, <c>[section]</c> &amp; <c>[a.b]</c> tables,
/// <c>[[array_of_tables]]</c>, inline arrays &amp; tables, strings, numbers, and booleans.
/// </summary>
public static class TomlCodec
{
    public static JsonNode Parse(string input)
    {
        var root = new JsonObject();
        if (string.IsNullOrWhiteSpace(input))
        {
            return root;
        }

        string normalized = input.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');
        JsonObject currentTable = root;

        for (int i = 0; i < rawLines.Length; i++)
        {
            string line = StripComment(rawLines[i]).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            // Array of tables: [[a.b]]
            if (line.StartsWith("[[", StringComparison.Ordinal))
            {
                if (!line.EndsWith("]]", StringComparison.Ordinal) || line.Length <= 4)
                {
                    throw new FormatException($"TOML syntax error on line {i + 1}: invalid array-of-tables header '{line}'.");
                }

                string pathText = line[2..^2].Trim();
                List<string> segments = ParseKeyPath(pathText, i + 1);
                currentTable = NavigateOrCreateArrayTable(root, segments);
                continue;
            }

            // Standard table: [a.b]
            if (line.StartsWith('[') && line.EndsWith(']') && !line.Contains('='))
            {
                string pathText = line[1..^1].Trim();
                List<string> segments = ParseKeyPath(pathText, i + 1);
                currentTable = NavigateOrCreateTable(root, segments);
                continue;
            }

            // Key = Value (potentially multiline array, multiline string, or inline table)
            int eqIdx = FindUnquotedChar(line, '=');
            if (eqIdx <= 0)
            {
                throw new FormatException($"TOML syntax error on line {i + 1}: expected 'key = value' near '{line}'.");
            }

            string keyText = line[..eqIdx].Trim();
            string valText = line[(eqIdx + 1)..].Trim();

            // Gather continuation lines for multiline strings or multiline arrays/inline tables
            valText = CollectMultilineValue(valText, rawLines, ref i);

            List<string> keySegments = ParseKeyPath(keyText, i + 1);
            JsonNode? parsedValue = ParseValue(valText, i + 1);
            AssignDottedKey(currentTable, keySegments, parsedValue);
        }

        return root;
    }

    private static string CollectMultilineValue(string initialVal, string[] rawLines, ref int lineIdx)
    {
        // Multiline basic string """..."""
        if (initialVal.StartsWith("\"\"\"", StringComparison.Ordinal))
        {
            var sb = new StringBuilder(initialVal);
            while (CountTripleQuotes(sb.ToString(), "\"\"\"") < 2 && lineIdx + 1 < rawLines.Length)
            {
                lineIdx++;
                sb.Append('\n').Append(rawLines[lineIdx]);
            }
            return StripTrailingCommentAfterTripleQuote(sb.ToString(), "\"\"\"");
        }

        // Multiline literal string '''...'''
        if (initialVal.StartsWith("'''", StringComparison.Ordinal))
        {
            var sb = new StringBuilder(initialVal);
            while (CountTripleQuotes(sb.ToString(), "'''") < 2 && lineIdx + 1 < rawLines.Length)
            {
                lineIdx++;
                sb.Append('\n').Append(rawLines[lineIdx]);
            }
            return StripTrailingCommentAfterTripleQuote(sb.ToString(), "'''");
        }

        // Multiline arrays [...] or inline tables {...}
        if (initialVal.StartsWith('[') || initialVal.StartsWith('{'))
        {
            var sb = new StringBuilder(initialVal);
            while (!AreBracketsBalanced(sb.ToString()) && lineIdx + 1 < rawLines.Length)
            {
                lineIdx++;
                string nextLine = StripComment(rawLines[lineIdx]).Trim();
                if (nextLine.Length > 0)
                {
                    sb.Append(' ').Append(nextLine);
                }
            }
            return sb.ToString();
        }

        return initialVal;
    }

    private static int CountTripleQuotes(string s, string delim)
    {
        int count = 0;
        int idx = 0;
        while ((idx = s.IndexOf(delim, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += 3;
        }
        return count;
    }

    private static string StripTrailingCommentAfterTripleQuote(string text, string delim)
    {
        int closeIdx = text.IndexOf(delim, 3, StringComparison.Ordinal);
        if (closeIdx >= 0)
        {
            return text[..(closeIdx + 3)];
        }
        return text;
    }

    private static bool AreBracketsBalanced(string text)
    {
        bool inSingle = false;
        bool inDouble = false;
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && inDouble && i + 1 < text.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}') depth--;
            }
        }
        return !inSingle && !inDouble && depth <= 0;
    }

    private static List<string> ParseKeyPath(string keyText, int lineNumber)
    {
        var segments = new List<string>();
        int i = 0;
        while (i < keyText.Length)
        {
            while (i < keyText.Length && char.IsWhiteSpace(keyText[i])) i++;
            if (i >= keyText.Length) break;

            if (keyText[i] == '"' || keyText[i] == '\'')
            {
                char quote = keyText[i++];
                var sb = new StringBuilder();
                bool closed = false;
                while (i < keyText.Length)
                {
                    char c = keyText[i++];
                    if (c == '\\' && quote == '"' && i < keyText.Length)
                    {
                        sb.Append(UnescapeChar(keyText[i++]));
                    }
                    else if (c == quote)
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                if (!closed)
                {
                    throw new FormatException($"TOML syntax error on line {lineNumber}: unterminated quoted key.");
                }
                segments.Add(sb.ToString());
            }
            else
            {
                int start = i;
                while (i < keyText.Length && keyText[i] != '.')
                {
                    i++;
                }
                string seg = keyText[start..i].Trim();
                if (seg.Length > 0)
                {
                    segments.Add(seg);
                }
            }

            while (i < keyText.Length && char.IsWhiteSpace(keyText[i])) i++;
            if (i < keyText.Length && keyText[i] == '.')
            {
                i++;
            }
        }

        if (segments.Count == 0)
        {
            throw new FormatException($"TOML syntax error on line {lineNumber}: empty key.");
        }

        return segments;
    }

    private static JsonObject NavigateOrCreateTable(JsonObject root, List<string> segments)
    {
        JsonObject current = root;
        foreach (string seg in segments)
        {
            if (current.TryGetPropertyValue(seg, out JsonNode? existing))
            {
                if (existing is JsonObject existingObj)
                {
                    current = existingObj;
                }
                else if (existing is JsonArray existingArr && existingArr.Count > 0 && existingArr[^1] is JsonObject lastObj)
                {
                    current = lastObj;
                }
                else
                {
                    var created = new JsonObject();
                    current[seg] = created;
                    current = created;
                }
            }
            else
            {
                var created = new JsonObject();
                current[seg] = created;
                current = created;
            }
        }

        return current;
    }

    private static JsonObject NavigateOrCreateArrayTable(JsonObject root, List<string> segments)
    {
        JsonObject current = root;
        for (int i = 0; i < segments.Count - 1; i++)
        {
            string seg = segments[i];
            if (current.TryGetPropertyValue(seg, out JsonNode? existing))
            {
                if (existing is JsonObject existingObj)
                {
                    current = existingObj;
                }
                else if (existing is JsonArray existingArr && existingArr.Count > 0 && existingArr[^1] is JsonObject lastObj)
                {
                    current = lastObj;
                }
                else
                {
                    var created = new JsonObject();
                    current[seg] = created;
                    current = created;
                }
            }
            else
            {
                var created = new JsonObject();
                current[seg] = created;
                current = created;
            }
        }

        string leaf = segments[^1];
        if (!current.TryGetPropertyValue(leaf, out JsonNode? leafNode) || leafNode is not JsonArray arr)
        {
            arr = new JsonArray();
            current[leaf] = arr;
        }

        var entry = new JsonObject();
        arr.Add(entry);
        return entry;
    }

    private static void AssignDottedKey(JsonObject table, List<string> segments, JsonNode? value)
    {
        JsonObject current = table;
        for (int i = 0; i < segments.Count - 1; i++)
        {
            string seg = segments[i];
            if (!current.TryGetPropertyValue(seg, out JsonNode? existing) || existing is not JsonObject child)
            {
                child = new JsonObject();
                current[seg] = child;
            }
            current = child;
        }

        current[segments[^1]] = value;
    }

    private static JsonNode? ParseValue(string raw, int lineNumber)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            throw new FormatException($"TOML syntax error on line {lineNumber}: missing value.");
        }

        // Multiline basic string
        if (trimmed.StartsWith("\"\"\"", StringComparison.Ordinal) && trimmed.EndsWith("\"\"\"", StringComparison.Ordinal) && trimmed.Length >= 6)
        {
            string inner = trimmed[3..^3];
            if (inner.StartsWith('\n')) inner = inner[1..];
            return JsonValue.Create(UnescapeBasicString(inner));
        }

        // Multiline literal string
        if (trimmed.StartsWith("'''", StringComparison.Ordinal) && trimmed.EndsWith("'''", StringComparison.Ordinal) && trimmed.Length >= 6)
        {
            string inner = trimmed[3..^3];
            if (inner.StartsWith('\n')) inner = inner[1..];
            return JsonValue.Create(inner);
        }

        // Basic string
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return JsonValue.Create(UnescapeBasicString(trimmed[1..^1]));
        }

        // Literal string
        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            return JsonValue.Create(trimmed[1..^1]);
        }

        // Inline array
        if (trimmed[0] == '[')
        {
            if (trimmed[^1] != ']')
            {
                throw new FormatException($"TOML syntax error on line {lineNumber}: unterminated array.");
            }

            var arr = new JsonArray();
            string inner = trimmed[1..^1].Trim();
            if (inner.Length == 0)
            {
                return arr;
            }

            foreach (string part in SplitTopLevel(inner, ','))
            {
                string item = part.Trim();
                if (item.Length == 0)
                {
                    continue; // trailing comma is valid in TOML arrays
                }

                arr.Add(ParseValue(item, lineNumber));
            }
            return arr;
        }

        // Inline table
        if (trimmed[0] == '{')
        {
            if (trimmed[^1] != '}')
            {
                throw new FormatException($"TOML syntax error on line {lineNumber}: unterminated inline table.");
            }

            var obj = new JsonObject();
            string inner = trimmed[1..^1].Trim();
            if (inner.Length == 0)
            {
                return obj;
            }

            foreach (string part in SplitTopLevel(inner, ','))
            {
                string pair = part.Trim();
                if (pair.Length == 0)
                {
                    continue;
                }

                int eq = FindUnquotedChar(pair, '=');
                if (eq <= 0)
                {
                    throw new FormatException($"TOML syntax error on line {lineNumber}: invalid inline table entry '{pair}'.");
                }

                List<string> kSegs = ParseKeyPath(pair[..eq].Trim(), lineNumber);
                JsonNode? vNode = ParseValue(pair[(eq + 1)..].Trim(), lineNumber);
                AssignDottedKey(obj, kSegs, vNode);
            }
            return obj;
        }

        // Booleans
        if (trimmed == "true") return JsonValue.Create(true);
        if (trimmed == "false") return JsonValue.Create(false);

        // Numbers (strip underscore digit separators)
        string numClean = trimmed.Replace("_", string.Empty);

        if (numClean.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(numClean[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hexVal))
        {
            return JsonValue.Create(hexVal);
        }

        if (numClean.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return JsonValue.Create(Convert.ToInt64(numClean[2..], 2));
            }
            catch
            {
                // fall through
            }
        }

        if (numClean.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return JsonValue.Create(Convert.ToInt64(numClean[2..], 8));
            }
            catch
            {
                // fall through
            }
        }

        if (long.TryParse(numClean, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long intVal))
        {
            return JsonValue.Create(intVal);
        }

        if (double.TryParse(numClean, NumberStyles.Float, CultureInfo.InvariantCulture, out double floatVal) &&
            !double.IsNaN(floatVal) && !double.IsInfinity(floatVal))
        {
            return JsonValue.Create(floatVal);
        }

        // ISO-8601 date/time or fallback string
        return JsonValue.Create(trimmed);
    }

    private static string UnescapeBasicString(string inner)
    {
        var sb = new StringBuilder(inner.Length);
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < inner.Length)
            {
                char next = inner[++i];
                if (next == 'u' && i + 4 < inner.Length)
                {
                    string hex = inner.Substring(i + 1, 4);
                    if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                    {
                        sb.Append((char)cp);
                        i += 4;
                        continue;
                    }
                }
                sb.Append(UnescapeChar(next));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static char UnescapeChar(char esc) => esc switch
    {
        'b' => '\b',
        't' => '\t',
        'n' => '\n',
        'f' => '\f',
        'r' => '\r',
        '"' => '"',
        '\\' => '\\',
        _ => esc
    };

    private static string StripComment(string line)
    {
        bool inSingle = false;
        bool inDouble = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && inDouble && i + 1 < line.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '#' && !inSingle && !inDouble) return line[..i];
        }
        return line;
    }

    private static int FindUnquotedChar(string text, char target)
    {
        bool inSingle = false;
        bool inDouble = false;
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && inDouble && i + 1 < text.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}') depth--;
                else if (c == target && depth == 0) return i;
            }
        }
        return -1;
    }

    private static List<string> SplitTopLevel(string input, char separator)
    {
        var result = new List<string>();
        bool inSingle = false;
        bool inDouble = false;
        int depth = 0;
        int start = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\\' && inDouble && i + 1 < input.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (c == '[' || c == '{') depth++;
                else if (c == ']' || c == '}') depth--;
                else if (c == separator && depth == 0)
                {
                    result.Add(input[start..i]);
                    start = i + 1;
                }
            }
        }
        result.Add(input[start..]);
        return result;
    }

    // ==================== EMITTER ====================

    public static string Emit(JsonNode? node, bool minify = false)
    {
        JsonObject rootObj;
        if (node is JsonObject obj)
        {
            rootObj = obj;
        }
        else if (node is JsonArray arr)
        {
            rootObj = new JsonObject { ["items"] = arr.DeepClone() };
        }
        else if (node is not null)
        {
            rootObj = new JsonObject { ["value"] = node.DeepClone() };
        }
        else
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        EmitTableBody(rootObj, Array.Empty<string>(), sb, minify);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void EmitTableBody(JsonObject table, string[] pathPrefix, StringBuilder sb, bool minify)
    {
        var scalarEntries = new List<KeyValuePair<string, JsonNode?>>();
        var subTables = new List<KeyValuePair<string, JsonObject>>();
        var arrayTables = new List<KeyValuePair<string, JsonArray>>();

        foreach (KeyValuePair<string, JsonNode?> kv in table)
        {
            if (kv.Value is JsonObject childObj)
            {
                subTables.Add(new KeyValuePair<string, JsonObject>(kv.Key, childObj));
            }
            else if (kv.Value is JsonArray childArr && IsArrayOfObjects(childArr))
            {
                arrayTables.Add(new KeyValuePair<string, JsonArray>(kv.Key, childArr));
            }
            else
            {
                scalarEntries.Add(kv);
            }
        }

        // 1. Emit direct key = value pairs first (required by TOML spec)
        foreach (KeyValuePair<string, JsonNode?> kv in scalarEntries)
        {
            string formattedKey = FormatTomlKey(kv.Key);
            if (kv.Value is null)
            {
                if (!minify)
                {
                    sb.Append("# ").Append(formattedKey).AppendLine(" = null");
                }
                continue;
            }

            sb.Append(formattedKey).Append(minify ? "=" : " = ").AppendLine(FormatInlineValue(kv.Value));
        }

        // 2. Emit standard [section] sub-tables
        foreach (KeyValuePair<string, JsonObject> sub in subTables)
        {
            string[] childPath = [.. pathPrefix, sub.Key];
            bool hasDirectContent = sub.Value.Count == 0 ||
                                    sub.Value.Any(kv => kv.Value is not JsonObject && !(kv.Value is JsonArray a && IsArrayOfObjects(a)));

            if (hasDirectContent)
            {
                if (sb.Length > 0 && !minify)
                {
                    sb.AppendLine();
                }
                sb.Append('[').Append(FormatKeyPath(childPath)).AppendLine("]");
            }

            EmitTableBody(sub.Value, childPath, sb, minify);
        }

        // 3. Emit [[array_of_tables]] entries
        foreach (KeyValuePair<string, JsonArray> arrTbl in arrayTables)
        {
            string[] childPath = [.. pathPrefix, arrTbl.Key];
            foreach (JsonNode? item in arrTbl.Value)
            {
                if (item is not JsonObject itemObj)
                {
                    continue;
                }

                if (sb.Length > 0 && !minify)
                {
                    sb.AppendLine();
                }
                sb.Append("[[").Append(FormatKeyPath(childPath)).AppendLine("]]");
                EmitTableBody(itemObj, childPath, sb, minify);
            }
        }
    }

    private static bool IsArrayOfObjects(JsonArray arr)
    {
        return arr.Count > 0 && arr.All(item => item is JsonObject);
    }

    private static string FormatInlineValue(JsonNode? node)
    {
        return node switch
        {
            null => "\"\"",
            JsonValue val => FormatScalar(val),
            JsonArray arr => "[" + string.Join(", ", arr.Where(x => x is not null).Select(FormatInlineValue)) + "]",
            JsonObject obj => "{ " + string.Join(", ", obj
                .Where(kv => kv.Value is not null)
                .Select(kv => $"{FormatTomlKey(kv.Key)} = {FormatInlineValue(kv.Value)}")) + " }",
            _ => "\"\""
        };
    }

    private static string FormatScalar(JsonValue val)
    {
        using var doc = JsonDocument.Parse(val.ToJsonString());
        JsonElement el = doc.RootElement;
        return el.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.String => EscapeTomlString(el.GetString() ?? string.Empty),
            _ => "\"\""
        };
    }

    private static string FormatKeyPath(string[] segments)
    {
        return string.Join(".", segments.Select(FormatTomlKey));
    }

    private static string FormatTomlKey(string key)
    {
        if (key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-'))
        {
            return key;
        }
        return EscapeTomlString(key);
    }

    private static string EscapeTomlString(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\b': sb.Append("\\b"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\f': sb.Append("\\f"); break;
                case '\r': sb.Append("\\r"); break;
                default:
                    if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Extension.DataStudio.Core;

/// <summary>
/// Pure-.NET 8 YAML parser and emitter operating directly on <see cref="JsonNode"/>.
/// Supports nested mappings, sequences, inline flow collections ([...], {...}),
/// block scalars (|, &gt;), quoted/unquoted strings, numbers, booleans, null, and comments.
/// </summary>
public static class YamlCodec
{
    private readonly record struct YamlLine(int LineNumber, int Indent, string Content, string RawLine);

    public static JsonNode? Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        string normalized = input.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');

        var lines = new List<YamlLine>(rawLines.Length);
        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i];
            int indent = CountLeadingSpaces(raw);
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed == "---" || trimmed == "...")
            {
                continue;
            }

            string withoutComment = StripInlineComment(raw[indent..]).TrimEnd();
            if (withoutComment.Length == 0)
            {
                continue;
            }

            lines.Add(new YamlLine(i + 1, indent, withoutComment, raw));
        }

        if (lines.Count == 0)
        {
            return null;
        }

        int index = 0;
        return ParseNode(lines, ref index, lines[0].Indent);
    }

    private static JsonNode? ParseNode(List<YamlLine> lines, ref int index, int minIndent)
    {
        if (index >= lines.Count)
        {
            return null;
        }

        YamlLine current = lines[index];
        if (current.Indent < minIndent)
        {
            return null;
        }

        if (IsSequenceItem(current.Content))
        {
            return ParseSequence(lines, ref index, current.Indent);
        }

        if (current.Content.StartsWith('{') || current.Content.StartsWith('['))
        {
            string combined = CollectBalancedFlow(lines, ref index);
            return ParseFlowValue(combined);
        }

        if (TrySplitMappingLine(current.Content, out _, out _))
        {
            return ParseMapping(lines, ref index, current.Indent);
        }

        index++;
        return ParseScalar(current.Content);
    }

    private static JsonArray ParseSequence(List<YamlLine> lines, ref int index, int seqIndent)
    {
        var array = new JsonArray();

        while (index < lines.Count)
        {
            YamlLine line = lines[index];
            if (line.Indent < seqIndent)
            {
                break;
            }

            if (line.Indent > seqIndent || !IsSequenceItem(line.Content))
            {
                break;
            }

            string afterDash = line.Content.Length > 1 ? line.Content[1..] : string.Empty;
            int extraSpaces = CountLeadingSpaces(afterDash);
            string itemContent = afterDash.Trim();
            int itemIndent = line.Indent + 1 + Math.Max(1, extraSpaces);
            index++;

            if (itemContent.Length == 0)
            {
                if (index < lines.Count && lines[index].Indent > seqIndent)
                {
                    array.Add(ParseNode(lines, ref index, lines[index].Indent));
                }
                else
                {
                    array.Add(null);
                }
                continue;
            }

            // Nested inline sequence: "- - value"
            if (IsSequenceItem(itemContent))
            {
                var synthetic = new List<YamlLine> { new(line.LineNumber, itemIndent, itemContent, line.RawLine) };
                while (index < lines.Count && lines[index].Indent >= itemIndent)
                {
                    synthetic.Add(lines[index]);
                    index++;
                }

                int subIndex = 0;
                array.Add(ParseSequence(synthetic, ref subIndex, itemIndent));
                continue;
            }

            // Mapping item starting on the same line as "-": "- key: value"
            if (TrySplitMappingLine(itemContent, out string key, out string valPart))
            {
                var obj = new JsonObject();
                AssignMappingEntry(obj, key, valPart, itemIndent, lines, ref index, line.LineNumber);

                // Parse any subsequent sibling properties aligned at itemIndent (or deeper than seqIndent)
                while (index < lines.Count && lines[index].Indent >= itemIndent)
                {
                    YamlLine sib = lines[index];
                    if (sib.Indent != itemIndent)
                    {
                        break;
                    }

                    if (!TrySplitMappingLine(sib.Content, out string sibKey, out string sibVal))
                    {
                        break;
                    }

                    index++;
                    AssignMappingEntry(obj, sibKey, sibVal, itemIndent, lines, ref index, sib.LineNumber);
                }

                array.Add(obj);
                continue;
            }

            // Flow collection inside sequence item
            if (itemContent.StartsWith('{') || itemContent.StartsWith('['))
            {
                string flow = CollectBalancedFlowStartingWith(itemContent, lines, ref index);
                array.Add(ParseFlowValue(flow));
                continue;
            }

            // Block scalar on sequence line ("- |")
            if (IsBlockScalarHeader(itemContent, out bool folded, out char chomp))
            {
                string blockText = ReadBlockScalar(lines, ref index, seqIndent, folded, chomp);
                array.Add(JsonValue.Create(blockText));
                continue;
            }

            array.Add(ParseScalar(itemContent));
        }

        return array;
    }

    private static JsonObject ParseMapping(List<YamlLine> lines, ref int index, int mapIndent)
    {
        var obj = new JsonObject();

        while (index < lines.Count)
        {
            YamlLine line = lines[index];
            if (line.Indent < mapIndent)
            {
                break;
            }

            if (line.Indent > mapIndent)
            {
                // Unexpected extra indentation; stop this mapping cleanly.
                break;
            }

            if (IsSequenceItem(line.Content))
            {
                break;
            }

            if (!TrySplitMappingLine(line.Content, out string key, out string valPart))
            {
                throw new FormatException($"YAML syntax error on line {line.LineNumber}: expected 'key: value' near '{line.Content}'.");
            }

            index++;
            AssignMappingEntry(obj, key, valPart, mapIndent, lines, ref index, line.LineNumber);
        }

        return obj;
    }

    private static void AssignMappingEntry(
        JsonObject target,
        string rawKey,
        string valPart,
        int ownerIndent,
        List<YamlLine> lines,
        ref int index,
        int lineNumber)
    {
        string key = UnquoteKey(rawKey);

        if (valPart.Length == 0)
        {
            if (index < lines.Count)
            {
                YamlLine next = lines[index];
                if (next.Indent > ownerIndent)
                {
                    target[key] = ParseNode(lines, ref index, next.Indent);
                    return;
                }

                // Standard YAML allows sequence dashes at the same indent as the parent mapping key:
                // items:
                // - a
                // - b
                if (next.Indent == ownerIndent && IsSequenceItem(next.Content))
                {
                    target[key] = ParseSequence(lines, ref index, next.Indent);
                    return;
                }
            }

            target[key] = null;
            return;
        }

        if (IsBlockScalarHeader(valPart, out bool folded, out char chomp))
        {
            string blockText = ReadBlockScalar(lines, ref index, ownerIndent, folded, chomp);
            target[key] = JsonValue.Create(blockText);
            return;
        }

        if (valPart.StartsWith('{') || valPart.StartsWith('['))
        {
            string flow = CollectBalancedFlowStartingWith(valPart, lines, ref index);
            target[key] = ParseFlowValue(flow);
            return;
        }

        target[key] = ParseScalar(valPart);
        _ = lineNumber;
    }

    private static bool IsSequenceItem(string content)
    {
        return content == "-" || (content.Length >= 2 && content[0] == '-' && char.IsWhiteSpace(content[1]));
    }

    private static bool IsBlockScalarHeader(string value, out bool folded, out char chomp)
    {
        folded = false;
        chomp = ' ';
        string t = value.Trim();
        if (t.Length == 0 || (t[0] != '|' && t[0] != '>'))
        {
            return false;
        }

        folded = t[0] == '>';
        for (int i = 1; i < t.Length; i++)
        {
            char c = t[i];
            if (c == '-' || c == '+')
            {
                chomp = c;
            }
            else if (!char.IsDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string ReadBlockScalar(List<YamlLine> lines, ref int index, int parentIndent, bool folded, char chomp)
    {
        var collected = new List<(int Indent, string Text)>();
        int? blockIndent = null;

        while (index < lines.Count)
        {
            YamlLine line = lines[index];
            if (line.Indent <= parentIndent)
            {
                break;
            }

            blockIndent ??= line.Indent;
            string slice = line.RawLine.Length >= blockIndent.Value
                ? line.RawLine[blockIndent.Value..]
                : line.RawLine.TrimStart();
            collected.Add((line.Indent, slice));
            index++;
        }

        if (collected.Count == 0)
        {
            return string.Empty;
        }

        string joined = folded
            ? string.Join(" ", collected.Select(c => c.Text.Trim()))
            : string.Join("\n", collected.Select(c => c.Text));

        return chomp == '+' ? joined + "\n" : joined;
    }

    private static bool TrySplitMappingLine(string content, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;

        bool inSingle = false;
        bool inDouble = false;
        int braceDepth = 0;
        int bracketDepth = 0;

        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];
            if (c == '\\' && inDouble && i + 1 < content.Length)
            {
                i++;
                continue;
            }

            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (!inSingle && !inDouble)
            {
                if (c == '{') braceDepth++;
                else if (c == '}') braceDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']') bracketDepth--;
                else if (c == ':' && braceDepth == 0 && bracketDepth == 0)
                {
                    bool atEnd = i == content.Length - 1;
                    bool followedBySpace = !atEnd && char.IsWhiteSpace(content[i + 1]);
                    if (atEnd || followedBySpace)
                    {
                        key = content[..i].Trim();
                        value = atEnd ? string.Empty : content[(i + 1)..].Trim();
                        return key.Length > 0;
                    }
                }
            }
        }

        return false;
    }

    private static string CollectBalancedFlow(List<YamlLine> lines, ref int index)
    {
        string first = lines[index].Content;
        index++;
        return CollectBalancedFlowStartingWith(first, lines, ref index);
    }

    private static string CollectBalancedFlowStartingWith(string initial, List<YamlLine> lines, ref int index)
    {
        var sb = new StringBuilder(initial);
        while (!IsBalancedFlow(sb.ToString()) && index < lines.Count)
        {
            sb.Append(' ');
            sb.Append(lines[index].Content);
            index++;
        }

        return sb.ToString();
    }

    private static bool IsBalancedFlow(string text)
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

    private static JsonNode? ParseFlowValue(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed[0] == '[')
        {
            if (trimmed[^1] != ']')
            {
                throw new FormatException($"Unterminated YAML inline array: {trimmed}");
            }

            string inner = trimmed[1..^1].Trim();
            var arr = new JsonArray();
            if (inner.Length == 0)
            {
                return arr;
            }

            foreach (string part in SplitTopLevel(inner, ','))
            {
                string item = part.Trim();
                if (item.Length == 0)
                {
                    continue;
                }

                arr.Add(item[0] is '[' or '{' ? ParseFlowValue(item) : ParseScalar(item));
            }

            return arr;
        }

        if (trimmed[0] == '{')
        {
            if (trimmed[^1] != '}')
            {
                throw new FormatException($"Unterminated YAML inline object: {trimmed}");
            }

            string inner = trimmed[1..^1].Trim();
            var obj = new JsonObject();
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

                int colon = FindTopLevelChar(pair, ':');
                if (colon <= 0)
                {
                    throw new FormatException($"Invalid YAML inline object entry: '{pair}'.");
                }

                string key = UnquoteKey(pair[..colon].Trim());
                string valStr = pair[(colon + 1)..].Trim();
                obj[key] = valStr.Length == 0
                    ? null
                    : (valStr[0] is '[' or '{' ? ParseFlowValue(valStr) : ParseScalar(valStr));
            }

            return obj;
        }

        return ParseScalar(trimmed);
    }

    private static List<string> SplitTopLevel(string input, char separator)
    {
        var parts = new List<string>();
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
                    parts.Add(input[start..i]);
                    start = i + 1;
                }
            }
        }

        parts.Add(input[start..]);
        return parts;
    }

    private static int FindTopLevelChar(string input, char target)
    {
        bool inSingle = false;
        bool inDouble = false;
        int depth = 0;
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
                else if (c == target && depth == 0) return i;
            }
        }

        return -1;
    }

    private static JsonNode? ParseScalar(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return JsonValue.Create(UnescapeDoubleQuoted(trimmed[1..^1]));
        }

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            return JsonValue.Create(trimmed[1..^1].Replace("''", "'"));
        }

        if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase) || trimmed == "~")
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

        // Integer (avoid parsing leading-zero strings like "007" as integers)
        if (!HasLeadingZeroInteger(trimmed) &&
            long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longVal))
        {
            return JsonValue.Create(longVal);
        }

        // Floating-point number (must not be a version string like 1.2.3)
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

    private static string UnquoteKey(string rawKey)
    {
        string trimmed = rawKey.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return UnescapeDoubleQuoted(trimmed[1..^1]);
        }

        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            return trimmed[1..^1].Replace("''", "'");
        }

        return trimmed;
    }

    private static string UnescapeDoubleQuoted(string inner)
    {
        var sb = new StringBuilder(inner.Length);
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < inner.Length)
            {
                char next = inner[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case '0': sb.Append('\0'); break;
                    case 'u' when i + 4 < inner.Length:
                        string hex = inner.Substring(i + 1, 4);
                        if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int codePoint))
                        {
                            sb.Append((char)codePoint);
                            i += 4;
                        }
                        else
                        {
                            sb.Append("\\u");
                        }
                        break;
                    default:
                        sb.Append(next);
                        break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static string StripInlineComment(string line)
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

            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (c == '#' && !inSingle && !inDouble)
            {
                if (i == 0 || char.IsWhiteSpace(line[i - 1]))
                {
                    return line[..i];
                }
            }
        }

        return line;
    }

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        while (count < line.Length)
        {
            if (line[count] == ' ') count++;
            else if (line[count] == '\t') count += 2;
            else break;
        }
        return count;
    }

    // ==================== EMITTER ====================

    public static string Emit(JsonNode? node, bool minify = false)
    {
        if (node is null)
        {
            return "null";
        }

        if (minify)
        {
            return EmitFlow(node);
        }

        var sb = new StringBuilder();
        EmitBlock(node, sb, indent: 0, isFirstAfterDash: false);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static string EmitFlow(JsonNode? node)
    {
        return node switch
        {
            null => "null",
            JsonObject obj => "{" + string.Join(", ", obj.Select(kv => $"{FormatKey(kv.Key)}: {EmitFlow(kv.Value)}")) + "}",
            JsonArray arr => "[" + string.Join(", ", arr.Select(EmitFlow)) + "]",
            JsonValue val => FormatScalar(val),
            _ => "null"
        };
    }

    private static void EmitBlock(JsonNode? node, StringBuilder sb, int indent, bool isFirstAfterDash)
    {
        string pad = new(' ', indent);
        switch (node)
        {
            case null:
                sb.AppendLine("null");
                break;

            case JsonValue val:
                sb.AppendLine(FormatScalar(val));
                break;

            case JsonObject obj:
                if (obj.Count == 0)
                {
                    sb.AppendLine("{}");
                    return;
                }

                bool first = true;
                foreach (KeyValuePair<string, JsonNode?> kv in obj)
                {
                    if (!(first && isFirstAfterDash))
                    {
                        sb.Append(pad);
                    }
                    first = false;

                    string formattedKey = FormatKey(kv.Key);
                    JsonNode? val = kv.Value;

                    if (val is null)
                    {
                        sb.Append(formattedKey).AppendLine(": null");
                    }
                    else if (val is JsonValue scalarVal)
                    {
                        sb.Append(formattedKey).Append(": ").AppendLine(FormatScalar(scalarVal));
                    }
                    else if (val is JsonObject childObj && childObj.Count == 0)
                    {
                        sb.Append(formattedKey).AppendLine(": {}");
                    }
                    else if (val is JsonArray childArr && childArr.Count == 0)
                    {
                        sb.Append(formattedKey).AppendLine(": []");
                    }
                    else
                    {
                        sb.Append(formattedKey).AppendLine(":");
                        EmitBlock(val, sb, indent + 2, isFirstAfterDash: false);
                    }
                }
                break;

            case JsonArray arr:
                if (arr.Count == 0)
                {
                    sb.AppendLine("[]");
                    return;
                }

                bool firstItem = true;
                foreach (JsonNode? item in arr)
                {
                    if (!(firstItem && isFirstAfterDash))
                    {
                        sb.Append(pad);
                    }
                    firstItem = false;

                    if (item is null)
                    {
                        sb.AppendLine("- null");
                    }
                    else if (item is JsonValue scalarItem)
                    {
                        sb.Append("- ").AppendLine(FormatScalar(scalarItem));
                    }
                    else if (item is JsonObject objItem && objItem.Count > 0)
                    {
                        sb.Append("- ");
                        EmitBlock(objItem, sb, indent + 2, isFirstAfterDash: true);
                    }
                    else if (item is JsonObject)
                    {
                        sb.AppendLine("- {}");
                    }
                    else if (item is JsonArray nestedArr && nestedArr.Count == 0)
                    {
                        sb.AppendLine("- []");
                    }
                    else
                    {
                        sb.AppendLine("-");
                        EmitBlock(item, sb, indent + 2, isFirstAfterDash: false);
                    }
                }
                break;
        }
    }

    private static string FormatKey(string key)
    {
        if (NeedsQuoting(key, isKey: true))
        {
            return EscapeDoubleQuoted(key);
        }
        return key;
    }

    private static string FormatScalar(JsonValue val)
    {
        using var doc = JsonDocument.Parse(val.ToJsonString());
        JsonElement el = doc.RootElement;
        return el.ValueKind switch
        {
            JsonValueKind.Null => "null",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.String => FormatString(el.GetString() ?? string.Empty),
            _ => el.GetRawText()
        };
    }

    private static string FormatString(string s)
    {
        if (NeedsQuoting(s, isKey: false))
        {
            return EscapeDoubleQuoted(s);
        }
        return s;
    }

    private static bool NeedsQuoting(string s, bool isKey)
    {
        if (s.Length == 0)
        {
            return true;
        }

        if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]))
        {
            return true;
        }

        if (s.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            s == "~" || s == "-")
        {
            return true;
        }

        if (!isKey && (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
                       double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            return true;
        }

        if (s.StartsWith("- ", StringComparison.Ordinal) ||
            s.StartsWith("? ", StringComparison.Ordinal) ||
            s.StartsWith(": ", StringComparison.Ordinal) ||
            s.Contains(": ", StringComparison.Ordinal) ||
            s.Contains(" #", StringComparison.Ordinal) ||
            s.EndsWith(':'))
        {
            return true;
        }

        char first = s[0];
        if (first is '[' or ']' or '{' or '}' or ',' or '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`' or '#')
        {
            return true;
        }

        foreach (char c in s)
        {
            if (c < 0x20 || c is '\n' or '\r' or '\t' or '"' or '[' or ']' or '{' or '}' or ',')
            {
                return true;
            }

            if (isKey && c == ':')
            {
                return true;
            }
        }

        return false;
    }

    private static string EscapeDoubleQuoted(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append($"\\u{(int)c:x4}");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}

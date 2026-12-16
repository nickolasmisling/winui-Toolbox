using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DataStudio.Core;

public sealed record JsonPathMatch(
    string Path,
    JsonNode? Value,
    string ValueKind,
    string ValuePreview);

public sealed class JsonPathResult
{
    public bool Success { get; init; }
    public string Query { get; init; } = string.Empty;
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<JsonPathMatch> Matches { get; init; } = Array.Empty<JsonPathMatch>();
    public string FormattedMatchesJson { get; init; } = "[]";
    public int MatchCount => Matches.Count;
}

public sealed record JsonTreeEntry(
    string Path,
    string KeyLabel,
    string TypeLabel,
    string ValuePreview,
    int Depth,
    bool HasChildren,
    int ChildCount);

/// <summary>
/// Full-featured pure-.NET 8 JSONPath query engine supporting:
/// <c>$</c>, <c>.prop</c>, <c>['prop']</c>, <c>[index]</c>, <c>[-1]</c>, <c>[*]</c>,
/// <c>[start:end(:step)]</c> slicing, recursive descent <c>$..prop</c>,
/// and filter predicates <c>[?(@.price &lt; 20)]</c>, <c>==</c>, <c>!=</c>, <c>&lt;=</c>,
/// <c>&gt;=</c>, <c>&amp;&amp;</c>, <c>||</c>, <c>!</c>, <c>=~</c>, <c>contains</c>, and existence checks <c>[?(@.tag)]</c>.
/// </summary>
public static class JsonPathEvaluator
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly record struct NodeWithPath(string Path, JsonNode? Node);

    public static JsonPathResult Evaluate(JsonNode? root, string? query)
    {
        string trimmed = (query ?? string.Empty).Trim();
        if (root is null)
        {
            return new JsonPathResult
            {
                Success = false,
                Query = trimmed,
                ErrorMessage = "No valid data loaded to query."
            };
        }

        if (string.IsNullOrEmpty(trimmed))
        {
            trimmed = "$";
        }

        try
        {
            List<PathSegment> segments = ParsePath(trimmed);
            List<NodeWithPath> current = [new NodeWithPath("$", root)];

            foreach (PathSegment seg in segments)
            {
                current = ApplySegment(current, seg, root);
                if (current.Count == 0)
                {
                    break;
                }
            }

            var matches = new List<JsonPathMatch>(current.Count);
            var outArray = new JsonArray();
            foreach (NodeWithPath item in current)
            {
                outArray.Add(item.Node?.DeepClone());
                matches.Add(new JsonPathMatch(
                    Path: item.Path,
                    Value: item.Node,
                    ValueKind: GetValueKindLabel(item.Node),
                    ValuePreview: GetValuePreview(item.Node)));
            }

            return new JsonPathResult
            {
                Success = true,
                Query = trimmed,
                Matches = matches,
                FormattedMatchesJson = outArray.ToJsonString(PrettyOptions)
            };
        }
        catch (Exception ex)
        {
            return new JsonPathResult
            {
                Success = false,
                Query = trimmed,
                ErrorMessage = ex.Message,
                Matches = Array.Empty<JsonPathMatch>(),
                FormattedMatchesJson = "[]"
            };
        }
    }

    public static string FormatChildPropertyPath(string parentPath, string propertyName)
    {
        if (IsSimpleIdentifier(propertyName))
        {
            return $"{parentPath}.{propertyName}";
        }

        string escaped = propertyName.Replace("\\", "\\\\").Replace("'", "\\'");
        return $"{parentPath}['{escaped}']";
    }

    public static string FormatArrayIndexPath(string parentPath, int index)
    {
        return $"{parentPath}[{index}]";
    }

    public static IReadOnlyList<JsonTreeEntry> BuildTreeEntries(
        JsonNode? root,
        IReadOnlySet<string>? collapsedPaths = null,
        int maxEntries = 1500)
    {
        var entries = new List<JsonTreeEntry>();
        if (root is null)
        {
            return entries;
        }

        BuildTreeRecursive(root, "$", "$", depth: 0, collapsedPaths, entries, maxEntries);
        return entries;
    }

    private static void BuildTreeRecursive(
        JsonNode? node,
        string path,
        string keyLabel,
        int depth,
        IReadOnlySet<string>? collapsedPaths,
        List<JsonTreeEntry> entries,
        int maxEntries)
    {
        if (entries.Count >= maxEntries)
        {
            return;
        }

        if (node is JsonObject obj)
        {
            bool hasChildren = obj.Count > 0;
            entries.Add(new JsonTreeEntry(
                Path: path,
                KeyLabel: keyLabel,
                TypeLabel: "object",
                ValuePreview: $"{{ {obj.Count} {(obj.Count == 1 ? "key" : "keys")} }}",
                Depth: depth,
                HasChildren: hasChildren,
                ChildCount: obj.Count));

            if (hasChildren && (collapsedPaths is null || !collapsedPaths.Contains(path)))
            {
                foreach (KeyValuePair<string, JsonNode?> kv in obj)
                {
                    if (entries.Count >= maxEntries) break;
                    string childPath = FormatChildPropertyPath(path, kv.Key);
                    BuildTreeRecursive(kv.Value, childPath, kv.Key, depth + 1, collapsedPaths, entries, maxEntries);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            bool hasChildren = arr.Count > 0;
            entries.Add(new JsonTreeEntry(
                Path: path,
                KeyLabel: keyLabel,
                TypeLabel: "array",
                ValuePreview: $"[ {arr.Count} {(arr.Count == 1 ? "item" : "items")} ]",
                Depth: depth,
                HasChildren: hasChildren,
                ChildCount: arr.Count));

            if (hasChildren && (collapsedPaths is null || !collapsedPaths.Contains(path)))
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (entries.Count >= maxEntries) break;
                    string childPath = FormatArrayIndexPath(path, i);
                    BuildTreeRecursive(arr[i], childPath, $"[{i}]", depth + 1, collapsedPaths, entries, maxEntries);
                }
            }
        }
        else
        {
            entries.Add(new JsonTreeEntry(
                Path: path,
                KeyLabel: keyLabel,
                TypeLabel: GetValueKindLabel(node),
                ValuePreview: GetValuePreview(node, maxLen: 90),
                Depth: depth,
                HasChildren: false,
                ChildCount: 0));
        }
    }

    private static bool IsSimpleIdentifier(string prop)
    {
        if (string.IsNullOrEmpty(prop)) return false;
        char first = prop[0];
        if (!(char.IsLetter(first) || first == '_' || first == '@' || first == '$')) return false;
        for (int i = 1; i < prop.Length; i++)
        {
            char c = prop[i];
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-')) return false;
        }
        return true;
    }

    public static string GetValueKindLabel(JsonNode? node)
    {
        if (node is null) return "null";
        if (node is JsonObject) return "object";
        if (node is JsonArray) return "array";
        if (node is JsonValue val)
        {
            using var doc = JsonDocument.Parse(val.ToJsonString());
            return doc.RootElement.ValueKind switch
            {
                JsonValueKind.String => "string",
                JsonValueKind.Number => "number",
                JsonValueKind.True or JsonValueKind.False => "boolean",
                JsonValueKind.Null => "null",
                _ => "value"
            };
        }
        return "value";
    }

    public static string GetValuePreview(JsonNode? node, int maxLen = 72)
    {
        if (node is null) return "null";
        if (node is JsonObject obj) return $"{{ {obj.Count} keys }}";
        if (node is JsonArray arr) return $"[ {arr.Count} items ]";

        string raw = node.ToJsonString(new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return raw.Length <= maxLen ? raw : raw[..(maxLen - 1)] + "…";
    }

    // ==================== PATH AST & PARSER ====================

    private abstract record PathSegment;
    private sealed record PropertySegment(string Name, bool Recursive) : PathSegment;
    private sealed record WildcardSegment(bool Recursive) : PathSegment;
    private sealed record IndexSegment(int Index, bool Recursive) : PathSegment;
    private sealed record UnionKeysSegment(IReadOnlyList<string> Keys, bool Recursive) : PathSegment;
    private sealed record UnionIndicesSegment(IReadOnlyList<int> Indices, bool Recursive) : PathSegment;
    private sealed record SliceSegment(int? Start, int? End, int? Step, bool Recursive) : PathSegment;
    private sealed record FilterSegment(string Expression, bool Recursive) : PathSegment;

    private static List<PathSegment> ParsePath(string query)
    {
        int pos = 0;
        if (query[pos] == '$')
        {
            pos++;
        }
        else if (query[pos] == '@')
        {
            pos++;
        }
        else
        {
            throw new FormatException("JSONPath must start with '$' (e.g. '$.items[*].name').");
        }

        var segments = new List<PathSegment>();
        while (pos < query.Length)
        {
            while (pos < query.Length && char.IsWhiteSpace(query[pos])) pos++;
            if (pos >= query.Length) break;

            bool recursive = false;
            if (query[pos] == '.')
            {
                if (pos + 1 < query.Length && query[pos + 1] == '.')
                {
                    recursive = true;
                    pos += 2;
                }
                else
                {
                    pos++;
                }

                if (pos >= query.Length)
                {
                    throw new FormatException("Unexpected trailing '.' in JSONPath.");
                }

                if (query[pos] == '*')
                {
                    pos++;
                    segments.Add(new WildcardSegment(recursive));
                    continue;
                }

                if (query[pos] == '[')
                {
                    segments.Add(ParseBracketSegment(query, ref pos, recursive));
                    continue;
                }

                string prop = ReadDotIdentifier(query, ref pos);
                if (prop.Length == 0)
                {
                    throw new FormatException($"Expected property name at position {pos} in '{query}'.");
                }
                segments.Add(new PropertySegment(prop, recursive));
                continue;
            }

            if (query[pos] == '[')
            {
                segments.Add(ParseBracketSegment(query, ref pos, recursive: false));
                continue;
            }

            throw new FormatException($"Unexpected character '{query[pos]}' at position {pos} in JSONPath.");
        }

        return segments;
    }

    private static string ReadDotIdentifier(string query, ref int pos)
    {
        int start = pos;
        while (pos < query.Length)
        {
            char c = query[pos];
            if (c == '.' || c == '[' || c == ']' || char.IsWhiteSpace(c))
            {
                break;
            }
            pos++;
        }
        return query[start..pos];
    }

    private static PathSegment ParseBracketSegment(string query, ref int pos, bool recursive)
    {
        pos++; // skip '['
        int depth = 1;
        bool inSingle = false;
        bool inDouble = false;
        int start = pos;

        while (pos < query.Length && depth > 0)
        {
            char c = query[pos];
            if (c == '\\' && (inSingle || inDouble) && pos + 1 < query.Length)
            {
                pos += 2;
                continue;
            }

            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (c == '[') depth++;
                else if (c == ']') depth--;
            }

            if (depth > 0) pos++;
        }

        if (depth != 0)
        {
            throw new FormatException("Unterminated '[' in JSONPath.");
        }

        string inner = query[start..pos].Trim();
        pos++; // skip ']'

        if (inner.Length == 0)
        {
            throw new FormatException("Empty bracket selector '[]' in JSONPath.");
        }

        if (inner == "*")
        {
            return new WildcardSegment(recursive);
        }

        // Filter predicate: ?(...)
        if (inner.StartsWith('?'))
        {
            string expr = inner[1..].Trim();
            if (expr.StartsWith('(') && expr.EndsWith(')') && IsOuterParenthesized(expr))
            {
                expr = expr[1..^1].Trim();
            }
            if (expr.Length == 0)
            {
                throw new FormatException("Empty filter predicate '[?()]'.");
            }
            return new FilterSegment(expr, recursive);
        }

        // Quoted property name(s): ['a'] or ['a', 'b']
        if (inner[0] == '\'' || inner[0] == '"')
        {
            List<string> parts = SplitCommaOutsideQuotes(inner);
            var keys = new List<string>(parts.Count);
            foreach (string part in parts)
            {
                keys.Add(UnquoteString(part.Trim()));
            }
            return keys.Count == 1
                ? new PropertySegment(keys[0], recursive)
                : new UnionKeysSegment(keys, recursive);
        }

        // Slice: [start:end] or [start:end:step]
        if (inner.Contains(':'))
        {
            string[] sliceParts = inner.Split(':');
            if (sliceParts.Length < 2 || sliceParts.Length > 3)
            {
                throw new FormatException($"Invalid array slice '[{inner}]'.");
            }

            int? sliceStart = ParseOptionalInt(sliceParts[0], inner);
            int? sliceEnd = ParseOptionalInt(sliceParts[1], inner);
            int? sliceStep = sliceParts.Length == 3 ? ParseOptionalInt(sliceParts[2], inner) : null;
            if (sliceStep == 0)
            {
                throw new FormatException("Array slice step cannot be 0.");
            }
            return new SliceSegment(sliceStart, sliceEnd, sliceStep, recursive);
        }

        // Comma-separated indices: [0, 2, -1]
        if (inner.Contains(','))
        {
            string[] idxParts = inner.Split(',');
            var indices = new List<int>(idxParts.Length);
            foreach (string p in idxParts)
            {
                if (!int.TryParse(p.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int idx))
                {
                    throw new FormatException($"Invalid array index '{p.Trim()}' in '[{inner}]'.");
                }
                indices.Add(idx);
            }
            return new UnionIndicesSegment(indices, recursive);
        }

        // Single index: [0] or [-1]
        if (int.TryParse(inner, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int singleIndex))
        {
            return new IndexSegment(singleIndex, recursive);
        }

        throw new FormatException($"Unrecognized bracket expression '[{inner}]'.");
    }

    private static int? ParseOptionalInt(string raw, string fullSlice)
    {
        string t = raw.Trim();
        if (t.Length == 0) return null;
        if (int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v)) return v;
        throw new FormatException($"Invalid slice bound '{t}' in '[{fullSlice}]'.");
    }

    private static bool IsOuterParenthesized(string expr)
    {
        if (expr.Length < 2 || expr[0] != '(' || expr[^1] != ')') return false;
        int depth = 0;
        bool inSingle = false;
        bool inDouble = false;
        for (int i = 0; i < expr.Length; i++)
        {
            char c = expr[i];
            if (c == '\\' && (inSingle || inDouble) && i + 1 < expr.Length) { i++; continue; }
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (c == '(') depth++;
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0 && i < expr.Length - 1) return false;
                }
            }
        }
        return depth == 0;
    }

    // ==================== SEGMENT APPLICATION ====================

    private static List<NodeWithPath> ApplySegment(List<NodeWithPath> inputs, PathSegment segment, JsonNode root)
    {
        var results = new List<NodeWithPath>();
        bool recursive = segment switch
        {
            PropertySegment s => s.Recursive,
            WildcardSegment s => s.Recursive,
            IndexSegment s => s.Recursive,
            UnionKeysSegment s => s.Recursive,
            UnionIndicesSegment s => s.Recursive,
            SliceSegment s => s.Recursive,
            FilterSegment s => s.Recursive,
            _ => false
        };

        IEnumerable<NodeWithPath> targets = recursive ? ExpandDescendants(inputs) : inputs;

        foreach (NodeWithPath target in targets)
        {
            switch (segment)
            {
                case PropertySegment prop:
                    if (target.Node is JsonObject obj && obj.TryGetPropertyValue(prop.Name, out JsonNode? propVal))
                    {
                        results.Add(new NodeWithPath(FormatChildPropertyPath(target.Path, prop.Name), propVal));
                    }
                    break;

                case UnionKeysSegment unionKeys:
                    if (target.Node is JsonObject uObj)
                    {
                        foreach (string key in unionKeys.Keys)
                        {
                            if (uObj.TryGetPropertyValue(key, out JsonNode? val))
                            {
                                results.Add(new NodeWithPath(FormatChildPropertyPath(target.Path, key), val));
                            }
                        }
                    }
                    break;

                case WildcardSegment:
                    if (target.Node is JsonObject wObj)
                    {
                        foreach (KeyValuePair<string, JsonNode?> kv in wObj)
                        {
                            results.Add(new NodeWithPath(FormatChildPropertyPath(target.Path, kv.Key), kv.Value));
                        }
                    }
                    else if (target.Node is JsonArray wArr)
                    {
                        for (int i = 0; i < wArr.Count; i++)
                        {
                            results.Add(new NodeWithPath(FormatArrayIndexPath(target.Path, i), wArr[i]));
                        }
                    }
                    break;

                case IndexSegment idxSeg:
                    if (target.Node is JsonArray iArr)
                    {
                        int actual = idxSeg.Index < 0 ? iArr.Count + idxSeg.Index : idxSeg.Index;
                        if (actual >= 0 && actual < iArr.Count)
                        {
                            results.Add(new NodeWithPath(FormatArrayIndexPath(target.Path, actual), iArr[actual]));
                        }
                    }
                    break;

                case UnionIndicesSegment uIdxSeg:
                    if (target.Node is JsonArray uiArr)
                    {
                        foreach (int rawIdx in uIdxSeg.Indices)
                        {
                            int actual = rawIdx < 0 ? uiArr.Count + rawIdx : rawIdx;
                            if (actual >= 0 && actual < uiArr.Count)
                            {
                                results.Add(new NodeWithPath(FormatArrayIndexPath(target.Path, actual), uiArr[actual]));
                            }
                        }
                    }
                    break;

                case SliceSegment slice:
                    if (target.Node is JsonArray sArr)
                    {
                        ApplySlice(sArr, target.Path, slice, results);
                    }
                    break;

                case FilterSegment filter:
                    var filterEval = new FilterExpressionEvaluator(filter.Expression, root);
                    if (target.Node is JsonArray fArr)
                    {
                        for (int i = 0; i < fArr.Count; i++)
                        {
                            if (filterEval.Evaluate(fArr[i]))
                            {
                                results.Add(new NodeWithPath(FormatArrayIndexPath(target.Path, i), fArr[i]));
                            }
                        }
                    }
                    else if (target.Node is JsonObject fObj)
                    {
                        foreach (KeyValuePair<string, JsonNode?> kv in fObj)
                        {
                            if (filterEval.Evaluate(kv.Value))
                            {
                                results.Add(new NodeWithPath(FormatChildPropertyPath(target.Path, kv.Key), kv.Value));
                            }
                        }
                    }
                    break;
            }
        }

        return results;
    }

    private static List<NodeWithPath> ExpandDescendants(List<NodeWithPath> inputs)
    {
        var all = new List<NodeWithPath>();
        foreach (NodeWithPath item in inputs)
        {
            CollectSubtree(item, all);
        }
        return all;
    }

    private static void CollectSubtree(NodeWithPath current, List<NodeWithPath> all)
    {
        all.Add(current);
        if (current.Node is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                CollectSubtree(new NodeWithPath(FormatChildPropertyPath(current.Path, kv.Key), kv.Value), all);
            }
        }
        else if (current.Node is JsonArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                CollectSubtree(new NodeWithPath(FormatArrayIndexPath(current.Path, i), arr[i]), all);
            }
        }
    }

    private static void ApplySlice(JsonArray arr, string basePath, SliceSegment slice, List<NodeWithPath> results)
    {
        int len = arr.Count;
        int step = slice.Step ?? 1;

        if (step > 0)
        {
            int start = slice.Start ?? 0;
            int end = slice.End ?? len;
            if (start < 0) start += len;
            if (end < 0) end += len;
            start = Math.Clamp(start, 0, len);
            end = Math.Clamp(end, 0, len);

            for (int i = start; i < end; i += step)
            {
                results.Add(new NodeWithPath(FormatArrayIndexPath(basePath, i), arr[i]));
            }
        }
        else
        {
            int start = slice.Start ?? (len - 1);
            int end = slice.End ?? (-len - 1);
            if (start < 0) start += len;
            if (end < 0) end += len;
            start = Math.Min(start, len - 1);
            end = Math.Max(end, -1);

            for (int i = start; i > end; i += step)
            {
                if (i >= 0 && i < len)
                {
                    results.Add(new NodeWithPath(FormatArrayIndexPath(basePath, i), arr[i]));
                }
            }
        }
    }

    // ==================== FILTER PREDICATE ENGINE ====================

    private sealed class FilterExpressionEvaluator
    {
        private readonly string _expr;
        private readonly JsonNode _root;
        private int _pos;

        public FilterExpressionEvaluator(string expression, JsonNode root)
        {
            _expr = expression;
            _root = root;
        }

        public bool Evaluate(JsonNode? current)
        {
            _pos = 0;
            bool result = ParseOr(current);
            SkipWhitespace();
            if (_pos < _expr.Length)
            {
                throw new FormatException($"Unexpected token '{_expr[_pos..]}' in filter predicate.");
            }
            return result;
        }

        private bool ParseOr(JsonNode? current)
        {
            bool left = ParseAnd(current);
            while (true)
            {
                SkipWhitespace();
                if (MatchLiteral("||"))
                {
                    bool right = ParseAnd(current);
                    left = left || right;
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private bool ParseAnd(JsonNode? current)
        {
            bool left = ParseUnary(current);
            while (true)
            {
                SkipWhitespace();
                if (MatchLiteral("&&"))
                {
                    bool right = ParseUnary(current);
                    left = left && right;
                }
                else
                {
                    break;
                }
            }
            return left;
        }

        private bool ParseUnary(JsonNode? current)
        {
            SkipWhitespace();
            if (PeekChar() == '!' && !PeekLiteral("!="))
            {
                _pos++;
                return !ParseUnary(current);
            }

            if (PeekChar() == '(')
            {
                _pos++;
                bool inner = ParseOr(current);
                SkipWhitespace();
                if (PeekChar() != ')')
                {
                    throw new FormatException("Expected ')' in filter predicate.");
                }
                _pos++;
                return inner;
            }

            OperandValue left = ParseOperand(current);
            SkipWhitespace();

            string? op = TryReadOperator();
            if (op is null)
            {
                return IsTruthy(left);
            }

            OperandValue right = ParseOperand(current);
            return Compare(left, op, right);
        }

        private readonly record struct OperandValue(bool Exists, JsonNode? Node);

        private OperandValue ParseOperand(JsonNode? current)
        {
            SkipWhitespace();
            if (_pos >= _expr.Length)
            {
                throw new FormatException("Unexpected end of filter predicate.");
            }

            char c = _expr[_pos];

            // Relative '@' or root '$' path
            if (c == '@' || c == '$')
            {
                bool isRoot = c == '$';
                _pos++;
                string subPath = ReadFilterSubPath();
                JsonNode? startNode = isRoot ? _root : current;
                return ResolveRelativePath(startNode, subPath);
            }

            // String literal
            if (c == '\'' || c == '"')
            {
                string s = ReadQuotedLiteral();
                return new OperandValue(true, JsonValue.Create(s));
            }

            // Number literal
            if (char.IsDigit(c) || (c == '-' && _pos + 1 < _expr.Length && char.IsDigit(_expr[_pos + 1])))
            {
                int start = _pos;
                if (_expr[_pos] == '-') _pos++;
                while (_pos < _expr.Length && (char.IsDigit(_expr[_pos]) || _expr[_pos] == '.'))
                {
                    _pos++;
                }
                string numStr = _expr[start.._pos];
                if (long.TryParse(numStr, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
                {
                    return new OperandValue(true, JsonValue.Create(l));
                }
                if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                {
                    return new OperandValue(true, JsonValue.Create(d));
                }
                throw new FormatException($"Invalid number '{numStr}' in filter predicate.");
            }

            // Keywords: true, false, null
            if (MatchWord("true")) return new OperandValue(true, JsonValue.Create(true));
            if (MatchWord("false")) return new OperandValue(true, JsonValue.Create(false));
            if (MatchWord("null")) return new OperandValue(true, null);

            throw new FormatException($"Unexpected token near '{_expr[_pos..]}' in filter predicate.");
        }

        private string ReadFilterSubPath()
        {
            int start = _pos;
            int bracketDepth = 0;
            bool inSingle = false;
            bool inDouble = false;

            while (_pos < _expr.Length)
            {
                char c = _expr[_pos];
                if (c == '\\' && (inSingle || inDouble) && _pos + 1 < _expr.Length)
                {
                    _pos += 2;
                    continue;
                }

                if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (c == '"' && !inSingle) inDouble = !inDouble;
                else if (!inSingle && !inDouble)
                {
                    if (c == '[') bracketDepth++;
                    else if (c == ']')
                    {
                        if (bracketDepth == 0) break;
                        bracketDepth--;
                    }
                    else if (bracketDepth == 0)
                    {
                        if (char.IsWhiteSpace(c) || c is ')' or '=' or '!' or '<' or '>' or '&' or '|')
                        {
                            break;
                        }
                    }
                }
                _pos++;
            }

            return _expr[start.._pos];
        }

        private OperandValue ResolveRelativePath(JsonNode? baseNode, string subPath)
        {
            if (baseNode is null)
            {
                return new OperandValue(false, null);
            }

            if (string.IsNullOrEmpty(subPath))
            {
                return new OperandValue(true, baseNode);
            }

            // Support convenient .length pseudo-property on arrays & strings
            bool wantsLength = false;
            string effectivePath = subPath;
            if (effectivePath.EndsWith(".length", StringComparison.Ordinal))
            {
                wantsLength = true;
                effectivePath = effectivePath[..^".length".Length];
            }

            JsonPathResult evaluated = JsonPathEvaluator.Evaluate(baseNode, "$" + effectivePath);
            if (!evaluated.Success || evaluated.Matches.Count == 0)
            {
                // Fallback: maybe the object actually has a real property named "length"
                if (wantsLength)
                {
                    JsonPathResult direct = JsonPathEvaluator.Evaluate(baseNode, "$" + subPath);
                    if (direct.Success && direct.Matches.Count > 0)
                    {
                        return new OperandValue(true, direct.Matches[0].Value);
                    }
                }
                return new OperandValue(false, null);
            }

            JsonNode? node = evaluated.Matches[0].Value;
            if (wantsLength)
            {
                if (node is JsonObject obj && obj.TryGetPropertyValue("length", out JsonNode? propLen))
                {
                    return new OperandValue(true, propLen);
                }
                if (node is JsonArray arr)
                {
                    return new OperandValue(true, JsonValue.Create(arr.Count));
                }
                if (node is JsonValue v && TryGetString(v, out string? s))
                {
                    return new OperandValue(true, JsonValue.Create(s?.Length ?? 0));
                }
                return new OperandValue(false, null);
            }

            return new OperandValue(true, node);
        }

        private string? TryReadOperator()
        {
            string[] ops = ["==", "!=", "<=", ">=", "=~", "<", ">"];
            foreach (string op in ops)
            {
                if (MatchLiteral(op))
                {
                    return op;
                }
            }

            if (MatchWord("contains"))
            {
                return "contains";
            }

            return null;
        }

        private static bool IsTruthy(OperandValue val)
        {
            if (!val.Exists || val.Node is null) return false;
            if (val.Node is JsonObject || val.Node is JsonArray) return true;
            if (val.Node is JsonValue jv)
            {
                using var doc = JsonDocument.Parse(jv.ToJsonString());
                JsonElement el = doc.RootElement;
                return el.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => false,
                    JsonValueKind.String => !string.IsNullOrEmpty(el.GetString()),
                    JsonValueKind.Number => true,
                    _ => true
                };
            }
            return true;
        }

        private static bool Compare(OperandValue left, string op, OperandValue right)
        {
            if (op == "contains")
            {
                if (!left.Exists || !right.Exists) return false;
                if (left.Node is JsonArray arr)
                {
                    return arr.Any(item => AreEqual(new OperandValue(true, item), right));
                }
                if (TryGetString(left.Node, out string? ls) && TryGetString(right.Node, out string? rs))
                {
                    return ls is not null && rs is not null && ls.Contains(rs, StringComparison.OrdinalIgnoreCase);
                }
                return false;
            }

            if (op == "=~")
            {
                if (!left.Exists || !right.Exists) return false;
                if (TryGetString(left.Node, out string? target) && TryGetString(right.Node, out string? pattern) &&
                    target is not null && pattern is not null)
                {
                    return Regex.IsMatch(target, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250));
                }
                return false;
            }

            if (op == "==") return AreEqual(left, right);
            if (op == "!=") return !AreEqual(left, right);

            if (!left.Exists || !right.Exists) return false;

            if (TryGetDouble(left.Node, out double ld) && TryGetDouble(right.Node, out double rd))
            {
                return op switch
                {
                    "<" => ld < rd,
                    "<=" => ld <= rd,
                    ">" => ld > rd,
                    ">=" => ld >= rd,
                    _ => false
                };
            }

            if (TryGetString(left.Node, out string? lStr) && TryGetString(right.Node, out string? rStr))
            {
                int cmp = string.Compare(lStr, rStr, StringComparison.Ordinal);
                return op switch
                {
                    "<" => cmp < 0,
                    "<=" => cmp <= 0,
                    ">" => cmp > 0,
                    ">=" => cmp >= 0,
                    _ => false
                };
            }

            return false;
        }

        private static bool AreEqual(OperandValue left, OperandValue right)
        {
            if (!left.Exists && !right.Exists) return true;
            if (!left.Exists || !right.Exists) return false;
            if (left.Node is null && right.Node is null) return true;
            if (left.Node is null || right.Node is null) return false;

            if (TryGetDouble(left.Node, out double ld) && TryGetDouble(right.Node, out double rd))
            {
                return Math.Abs(ld - rd) < 1e-12;
            }

            if (TryGetBool(left.Node, out bool lb) && TryGetBool(right.Node, out bool rb))
            {
                return lb == rb;
            }

            if (TryGetString(left.Node, out string? ls) && TryGetString(right.Node, out string? rs))
            {
                return string.Equals(ls, rs, StringComparison.Ordinal);
            }

            return JsonNode.DeepEquals(left.Node, right.Node);
        }

        private static bool TryGetDouble(JsonNode? node, out double value)
        {
            value = 0;
            if (node is not JsonValue jv) return false;
            using var doc = JsonDocument.Parse(jv.ToJsonString());
            if (doc.RootElement.ValueKind == JsonValueKind.Number && doc.RootElement.TryGetDouble(out value))
            {
                return true;
            }
            return false;
        }

        private static bool TryGetBool(JsonNode? node, out bool value)
        {
            value = false;
            if (node is not JsonValue jv) return false;
            using var doc = JsonDocument.Parse(jv.ToJsonString());
            if (doc.RootElement.ValueKind == JsonValueKind.True) { value = true; return true; }
            if (doc.RootElement.ValueKind == JsonValueKind.False) { value = false; return true; }
            return false;
        }

        private static bool TryGetString(JsonNode? node, out string? value)
        {
            value = null;
            if (node is not JsonValue jv) return false;
            using var doc = JsonDocument.Parse(jv.ToJsonString());
            if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                value = doc.RootElement.GetString();
                return true;
            }
            return false;
        }

        private string ReadQuotedLiteral()
        {
            char quote = _expr[_pos++];
            var sb = new StringBuilder();
            while (_pos < _expr.Length)
            {
                char c = _expr[_pos++];
                if (c == '\\' && _pos < _expr.Length)
                {
                    char next = _expr[_pos++];
                    sb.Append(next switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => next
                    });
                }
                else if (c == quote)
                {
                    return sb.ToString();
                }
                else
                {
                    sb.Append(c);
                }
            }
            throw new FormatException("Unterminated string literal in filter predicate.");
        }

        private void SkipWhitespace()
        {
            while (_pos < _expr.Length && char.IsWhiteSpace(_expr[_pos])) _pos++;
        }

        private char PeekChar() => _pos < _expr.Length ? _expr[_pos] : '\0';

        private bool PeekLiteral(string lit)
        {
            return _pos + lit.Length <= _expr.Length &&
                   string.Compare(_expr, _pos, lit, 0, lit.Length, StringComparison.Ordinal) == 0;
        }

        private bool MatchLiteral(string lit)
        {
            if (PeekLiteral(lit))
            {
                _pos += lit.Length;
                return true;
            }
            return false;
        }

        private bool MatchWord(string word)
        {
            if (_pos + word.Length > _expr.Length) return false;
            if (string.Compare(_expr, _pos, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            int end = _pos + word.Length;
            if (end < _expr.Length && (char.IsLetterOrDigit(_expr[end]) || _expr[end] == '_')) return false;
            _pos = end;
            return true;
        }
    }

    private static List<string> SplitCommaOutsideQuotes(string text)
    {
        var list = new List<string>();
        bool inSingle = false;
        bool inDouble = false;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && (inSingle || inDouble) && i + 1 < text.Length) { i++; continue; }
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == ',' && !inSingle && !inDouble)
            {
                list.Add(text[start..i]);
                start = i + 1;
            }
        }
        list.Add(text[start..]);
        return list;
    }

    private static string UnquoteString(string raw)
    {
        if (raw.Length < 2 || (raw[0] != '\'' && raw[0] != '"') || raw[^1] != raw[0])
        {
            throw new FormatException($"Expected quoted property name near '{raw}'.");
        }

        string inner = raw[1..^1];
        var sb = new StringBuilder(inner.Length);
        for (int i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length)
            {
                sb.Append(inner[++i]);
            }
            else
            {
                sb.Append(inner[i]);
            }
        }
        return sb.ToString();
    }
}

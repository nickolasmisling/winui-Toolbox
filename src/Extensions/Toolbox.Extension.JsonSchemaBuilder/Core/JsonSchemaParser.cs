using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Result of parsing an existing JSON Schema document into a <see cref="SchemaNode"/> tree.
/// </summary>
public sealed record ParsedSchemaResult(SchemaNode Root, SchemaDraft Draft);

/// <summary>
/// Parses existing JSON Schema JSON text back into a mutable <see cref="SchemaNode"/> hierarchy
/// so users can import, inspect, and visually edit schemas.
/// </summary>
public sealed class JsonSchemaParser
{
    /// <summary>
    /// Parses a JSON Schema string into a <see cref="ParsedSchemaResult"/> containing both the root node and detected draft.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when <paramref name="schemaJson"/> is empty or root is not a JSON object.</exception>
    /// <exception cref="JsonException">Thrown when <paramref name="schemaJson"/> is not valid JSON.</exception>
    public ParsedSchemaResult Parse(string schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            throw new ArgumentException("Schema JSON cannot be empty.", nameof(schemaJson));
        }

        using JsonDocument doc = JsonDocument.Parse(schemaJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("JSON Schema root must be a JSON object.", nameof(schemaJson));
        }

        SchemaDraft draft = SchemaDraft.Draft202012;
        if (doc.RootElement.TryGetProperty("$schema", out JsonElement schemaUriEl) &&
            schemaUriEl.ValueKind == JsonValueKind.String)
        {
            SchemaDraftExtensions.TryParseUri(schemaUriEl.GetString(), out draft);
        }

        SchemaNode root = ParseElement(doc.RootElement, name: string.Empty);
        return new ParsedSchemaResult(root, draft);
    }

    /// <summary>
    /// Convenience method that returns only the parsed root <see cref="SchemaNode"/>.
    /// </summary>
    public SchemaNode ParseNode(string schemaJson) => Parse(schemaJson).Root;

    private SchemaNode ParseElement(JsonElement element, string name)
    {
        var node = new SchemaNode
        {
            Name = name
        };

        if (element.ValueKind != JsonValueKind.Object)
        {
            node.Type = SchemaTypes.Object;
            return node;
        }

        if (TryGetString(element, "title", out string? title))
        {
            node.Title = title;
        }

        if (TryGetString(element, "description", out string? desc))
        {
            node.Description = desc;
        }

        // Direct $ref or nullable anyOf/oneOf containing [$ref, null]
        if (TryGetString(element, "$ref", out string? refUri) && !string.IsNullOrWhiteSpace(refUri))
        {
            node.Ref = refUri.Trim();
        }
        else if (TryParseNullableRefCombinator(element, out string? combinatorRef))
        {
            node.Ref = combinatorRef;
            node.Nullable = true;
        }

        ParseType(element, node);

        // Parse $defs and legacy definitions blocks
        ParseDefinitions(element, "$defs", node);
        ParseDefinitions(element, "definitions", node);

        // OpenAPI 3.0 nullable compatibility
        if (element.TryGetProperty("nullable", out JsonElement nullableEl) &&
            nullableEl.ValueKind == JsonValueKind.True)
        {
            node.Nullable = true;
        }

        // String constraints
        if (TryGetString(element, "format", out string? format))
        {
            node.Format = format;
        }

        if (TryGetString(element, "pattern", out string? pattern))
        {
            node.Pattern = pattern;
        }

        if (TryGetInt(element, "minLength", out int minLength))
        {
            node.MinLength = minLength;
        }

        if (TryGetInt(element, "maxLength", out int maxLength))
        {
            node.MaxLength = maxLength;
        }

        // Numeric constraints
        if (TryGetDouble(element, "minimum", out double minimum))
        {
            node.Minimum = minimum;
        }

        if (TryGetDouble(element, "maximum", out double maximum))
        {
            node.Maximum = maximum;
        }

        if (TryGetDouble(element, "multipleOf", out double multipleOf))
        {
            node.MultipleOf = multipleOf;
        }

        // Array constraints
        if (TryGetInt(element, "minItems", out int minItems))
        {
            node.MinItems = minItems;
        }

        if (TryGetInt(element, "maxItems", out int maxItems))
        {
            node.MaxItems = maxItems;
        }

        if (element.TryGetProperty("uniqueItems", out JsonElement uniqueEl) &&
            (uniqueEl.ValueKind == JsonValueKind.True || uniqueEl.ValueKind == JsonValueKind.False))
        {
            node.UniqueItems = uniqueEl.GetBoolean();
        }

        // Object constraints
        if (element.TryGetProperty("additionalProperties", out JsonElement addPropsEl) &&
            (addPropsEl.ValueKind == JsonValueKind.True || addPropsEl.ValueKind == JsonValueKind.False))
        {
            node.AdditionalProperties = addPropsEl.GetBoolean();
        }

        // Enum values
        if (element.TryGetProperty("enum", out JsonElement enumEl) &&
            enumEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in enumEl.EnumerateArray())
            {
                node.EnumValues.Add(ConvertScalarToString(item));
            }
        }

        // Default value
        if (element.TryGetProperty("default", out JsonElement defaultEl))
        {
            node.DefaultValue = ConvertScalarToString(defaultEl);
        }

        // Examples (JSON Schema array) or Example (singular)
        if (element.TryGetProperty("examples", out JsonElement examplesEl) &&
            examplesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement ex in examplesEl.EnumerateArray())
            {
                node.ExampleValue = ConvertScalarToString(ex);
                break;
            }
        }
        else if (element.TryGetProperty("example", out JsonElement exampleEl))
        {
            node.ExampleValue = ConvertScalarToString(exampleEl);
        }

        // Properties & required
        var requiredSet = new HashSet<string>(StringComparer.Ordinal);
        if (element.TryGetProperty("required", out JsonElement requiredEl) &&
            requiredEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement reqItem in requiredEl.EnumerateArray())
            {
                if (reqItem.ValueKind == JsonValueKind.String)
                {
                    string? reqName = reqItem.GetString();
                    if (!string.IsNullOrEmpty(reqName))
                    {
                        requiredSet.Add(reqName);
                    }
                }
            }
        }

        if (element.TryGetProperty("properties", out JsonElement propsEl) &&
            propsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in propsEl.EnumerateObject())
            {
                SchemaNode child = ParseElement(prop.Value, prop.Name);
                child.IsRequired = requiredSet.Contains(prop.Name);
                node.Properties.Add(child);
            }
        }

        // Items
        if (element.TryGetProperty("items", out JsonElement itemsEl) &&
            itemsEl.ValueKind == JsonValueKind.Object)
        {
            node.Items = ParseElement(itemsEl, "items");
        }

        return node;
    }

    private void ParseDefinitions(JsonElement element, string keyword, SchemaNode target)
    {
        if (!element.TryGetProperty(keyword, out JsonElement defsEl) || defsEl.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty defProp in defsEl.EnumerateObject())
        {
            if (defProp.Value.ValueKind == JsonValueKind.Object)
            {
                SchemaNode defNode = ParseElement(defProp.Value, defProp.Name);
                target.Definitions[defProp.Name] = defNode;
            }
        }
    }

    private static bool TryParseNullableRefCombinator(JsonElement element, out string? refUri)
    {
        refUri = null;
        JsonElement combinator;
        if (element.TryGetProperty("anyOf", out JsonElement anyOfEl) && anyOfEl.ValueKind == JsonValueKind.Array)
        {
            combinator = anyOfEl;
        }
        else if (element.TryGetProperty("oneOf", out JsonElement oneOfEl) && oneOfEl.ValueKind == JsonValueKind.Array)
        {
            combinator = oneOfEl;
        }
        else
        {
            return false;
        }

        string? foundRef = null;
        bool foundNull = false;
        int count = 0;

        foreach (JsonElement branch in combinator.EnumerateArray())
        {
            count++;
            if (branch.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (TryGetString(branch, "$ref", out string? r) && !string.IsNullOrWhiteSpace(r))
            {
                foundRef = r.Trim();
            }
            else if (TryGetString(branch, "type", out string? t) && string.Equals(t, SchemaTypes.Null, StringComparison.OrdinalIgnoreCase))
            {
                foundNull = true;
            }
            else
            {
                return false;
            }
        }

        if (count == 2 && foundNull && !string.IsNullOrWhiteSpace(foundRef))
        {
            refUri = foundRef;
            return true;
        }

        return false;
    }

    private static void ParseType(JsonElement element, SchemaNode node)
    {
        if (element.TryGetProperty("type", out JsonElement typeEl))
        {
            if (typeEl.ValueKind == JsonValueKind.String)
            {
                string typeStr = NormalizeType(typeEl.GetString());
                node.Type = typeStr;
                if (string.Equals(typeStr, SchemaTypes.Null, StringComparison.Ordinal))
                {
                    node.Nullable = true;
                }
                return;
            }

            if (typeEl.ValueKind == JsonValueKind.Array)
            {
                string? primaryType = null;
                bool hasNull = false;

                foreach (JsonElement item in typeEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string t = NormalizeType(item.GetString());
                    if (string.Equals(t, SchemaTypes.Null, StringComparison.Ordinal))
                    {
                        hasNull = true;
                    }
                    else
                    {
                        primaryType ??= t;
                    }
                }

                node.Type = primaryType ?? SchemaTypes.Null;
                node.Nullable = hasNull;
                return;
            }
        }

        // Infer type from schema keywords when "type" is omitted.
        if (element.TryGetProperty("properties", out _) || element.TryGetProperty("required", out _))
        {
            node.Type = SchemaTypes.Object;
        }
        else if (element.TryGetProperty("items", out _) || element.TryGetProperty("minItems", out _) || element.TryGetProperty("maxItems", out _))
        {
            node.Type = SchemaTypes.Array;
        }
        else if (element.TryGetProperty("minLength", out _) || element.TryGetProperty("maxLength", out _) ||
                 element.TryGetProperty("pattern", out _) || element.TryGetProperty("format", out _))
        {
            node.Type = SchemaTypes.String;
        }
        else if (element.TryGetProperty("minimum", out _) || element.TryGetProperty("maximum", out _) ||
                 element.TryGetProperty("multipleOf", out _))
        {
            node.Type = SchemaTypes.Number;
        }
        else
        {
            node.Type = SchemaTypes.Object;
        }
    }

    private static string NormalizeType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return SchemaTypes.Object;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            SchemaTypes.Object => SchemaTypes.Object,
            SchemaTypes.Array => SchemaTypes.Array,
            SchemaTypes.String => SchemaTypes.String,
            SchemaTypes.Number => SchemaTypes.Number,
            SchemaTypes.Integer => SchemaTypes.Integer,
            SchemaTypes.Boolean => SchemaTypes.Boolean,
            SchemaTypes.Null => SchemaTypes.Null,
            _ => SchemaTypes.Object
        };
    }

    private static bool TryGetString(JsonElement element, string prop, out string? value)
    {
        if (element.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString();
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetInt(JsonElement element, string prop, out int value)
    {
        if (element.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
        {
            value = v;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetDouble(JsonElement element, string prop, out double value)
    {
        if (element.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v))
        {
            value = v;
            return true;
        }

        value = 0;
        return false;
    }

    private static string ConvertScalarToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => el.GetRawText()
    };
}

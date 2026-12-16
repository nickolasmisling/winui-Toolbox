using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Infers a structured <see cref="SchemaNode"/> tree from any valid sample JSON document.
/// Handles nested objects, array element schema merging, optional key detection across heterogeneous
/// array objects, integer-to-number promotion, nullability merging, and string format detection.
/// </summary>
public sealed class JsonSchemaInferrer
{
    /// <summary>
    /// Infers a <see cref="SchemaNode"/> tree from a JSON string.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when <paramref name="json"/> is null or whitespace.</exception>
    /// <exception cref="JsonException">Thrown when <paramref name="json"/> is not valid JSON.</exception>
    public SchemaNode Infer(string json, SchemaInferenceOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("JSON input cannot be empty.", nameof(json));
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        return Infer(doc.RootElement, options);
    }

    /// <summary>
    /// Infers a <see cref="SchemaNode"/> tree from a parsed <see cref="JsonElement"/>.
    /// </summary>
    public SchemaNode Infer(JsonElement element, SchemaInferenceOptions? options = null)
    {
        SchemaInferenceOptions opts = options ?? new SchemaInferenceOptions();
        SchemaNode root = InferElement(element, name: string.Empty, opts);

        if (!string.IsNullOrWhiteSpace(opts.Title))
        {
            root.Title = opts.Title.Trim();
        }

        return root;
    }

    /// <summary>
    /// Detects a well-known JSON Schema string format from a sample string value, or returns null.
    /// </summary>
    public static string? DetectFormat(string? value) => SchemaFormatHelper.DetectFormat(value);

    private SchemaNode InferElement(JsonElement element, string name, SchemaInferenceOptions options)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return InferObject(element, name, options);

            case JsonValueKind.Array:
                return InferArray(element, name, options);

            case JsonValueKind.String:
            {
                string value = element.GetString() ?? string.Empty;
                return new SchemaNode
                {
                    Name = name,
                    Type = SchemaTypes.String,
                    Format = options.InferFormats ? SchemaFormatHelper.DetectFormat(value) : null,
                    ExampleValue = options.IncludeExamples ? value : null
                };
            }

            case JsonValueKind.Number:
            {
                string raw = element.GetRawText();
                bool isInteger = IsIntegerToken(element, raw);
                return new SchemaNode
                {
                    Name = name,
                    Type = isInteger ? SchemaTypes.Integer : SchemaTypes.Number,
                    ExampleValue = options.IncludeExamples ? raw : null
                };
            }

            case JsonValueKind.True:
            case JsonValueKind.False:
                return new SchemaNode
                {
                    Name = name,
                    Type = SchemaTypes.Boolean,
                    ExampleValue = options.IncludeExamples ? (element.ValueKind == JsonValueKind.True ? "true" : "false") : null
                };

            case JsonValueKind.Null:
            default:
                return new SchemaNode
                {
                    Name = name,
                    Type = SchemaTypes.Null,
                    Nullable = true
                };
        }
    }

    private SchemaNode InferObject(JsonElement element, string name, SchemaInferenceOptions options)
    {
        var node = new SchemaNode
        {
            Name = name,
            Type = SchemaTypes.Object,
            AdditionalProperties = options.DisallowAdditionalProperties ? false : null
        };

        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            SchemaNode child = InferElement(prop.Value, prop.Name, options);
            child.IsRequired = options.RequireAllProperties;

            if (indexByName.TryGetValue(prop.Name, out int existingIndex))
            {
                SchemaNode mergedDuplicate = MergeSchemas(node.Properties[existingIndex], child);
                mergedDuplicate.Name = prop.Name;
                mergedDuplicate.IsRequired = options.RequireAllProperties;
                node.Properties[existingIndex] = mergedDuplicate;
            }
            else
            {
                indexByName[prop.Name] = node.Properties.Count;
                node.Properties.Add(child);
            }
        }

        return node;
    }

    private SchemaNode InferArray(JsonElement element, string name, SchemaInferenceOptions options)
    {
        var node = new SchemaNode
        {
            Name = name,
            Type = SchemaTypes.Array
        };

        int count = element.GetArrayLength();
        if (count == 0)
        {
            return node;
        }

        if (!options.MergeArrayObjectSchemas)
        {
            // Take the first non-null element schema (or the first element if all are null),
            // still noting if any element is null or promotes integer -> number.
            SchemaNode? first = null;
            bool sawNull = false;
            bool sawFloat = false;

            foreach (JsonElement item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Null)
                {
                    sawNull = true;
                    continue;
                }

                if (item.ValueKind == JsonValueKind.Number && !IsIntegerToken(item, item.GetRawText()))
                {
                    sawFloat = true;
                }

                first ??= InferElement(item, "items", options);
            }

            if (first is null)
            {
                first = new SchemaNode
                {
                    Name = "items",
                    Type = SchemaTypes.Null,
                    Nullable = true
                };
            }
            else
            {
                if (sawNull)
                {
                    first.Nullable = true;
                }

                if (sawFloat && string.Equals(first.Type, SchemaTypes.Integer, StringComparison.Ordinal))
                {
                    first.Type = SchemaTypes.Number;
                }
            }

            node.Items = first;
            return node;
        }

        SchemaNode? merged = null;
        foreach (JsonElement item in element.EnumerateArray())
        {
            SchemaNode itemSchema = InferElement(item, "items", options);
            merged = merged is null ? itemSchema : MergeSchemas(merged, itemSchema);
        }

        node.Items = merged;
        return node;
    }

    /// <summary>
    /// Merges two inferred <see cref="SchemaNode"/> trees into a unified schema.
    /// </summary>
    public static SchemaNode MergeSchemas(SchemaNode first, SchemaNode second)
    {
        // Case 1: One side is strictly null -> promote to the other side with Nullable = true.
        if (string.Equals(first.Type, SchemaTypes.Null, StringComparison.Ordinal) &&
            !string.Equals(second.Type, SchemaTypes.Null, StringComparison.Ordinal))
        {
            SchemaNode promoted = second.Clone();
            promoted.Name = !string.IsNullOrEmpty(first.Name) ? first.Name : second.Name;
            promoted.Nullable = true;
            promoted.IsRequired = first.IsRequired && second.IsRequired;
            return promoted;
        }

        if (string.Equals(second.Type, SchemaTypes.Null, StringComparison.Ordinal) &&
            !string.Equals(first.Type, SchemaTypes.Null, StringComparison.Ordinal))
        {
            SchemaNode promoted = first.Clone();
            promoted.Nullable = true;
            promoted.IsRequired = first.IsRequired && second.IsRequired;
            return promoted;
        }

        // Case 2: Both are null.
        if (string.Equals(first.Type, SchemaTypes.Null, StringComparison.Ordinal) &&
            string.Equals(second.Type, SchemaTypes.Null, StringComparison.Ordinal))
        {
            SchemaNode nullNode = first.Clone();
            nullNode.Nullable = true;
            nullNode.IsRequired = first.IsRequired && second.IsRequired;
            return nullNode;
        }

        // Case 3: Integer + Number promotion.
        if ((string.Equals(first.Type, SchemaTypes.Integer, StringComparison.Ordinal) &&
             string.Equals(second.Type, SchemaTypes.Number, StringComparison.Ordinal)) ||
            (string.Equals(first.Type, SchemaTypes.Number, StringComparison.Ordinal) &&
             string.Equals(second.Type, SchemaTypes.Integer, StringComparison.Ordinal)))
        {
            SchemaNode num = first.Clone();
            num.Type = SchemaTypes.Number;
            num.Nullable = first.Nullable || second.Nullable;
            num.IsRequired = first.IsRequired && second.IsRequired;
            num.ExampleValue ??= second.ExampleValue;
            return num;
        }

        // Case 4: Object + Object -> merge properties; keys absent in either side become optional.
        if (string.Equals(first.Type, SchemaTypes.Object, StringComparison.Ordinal) &&
            string.Equals(second.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            var merged = new SchemaNode
            {
                Name = !string.IsNullOrEmpty(first.Name) ? first.Name : second.Name,
                Title = first.Title ?? second.Title,
                Description = first.Description ?? second.Description,
                Type = SchemaTypes.Object,
                Nullable = first.Nullable || second.Nullable,
                IsRequired = first.IsRequired && second.IsRequired,
                AdditionalProperties = first.AdditionalProperties == false && second.AdditionalProperties == false
                    ? false
                    : (first.AdditionalProperties ?? second.AdditionalProperties)
            };

            var secondMap = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
            foreach (SchemaNode propB in second.Properties)
            {
                if (secondMap.TryGetValue(propB.Name, out SchemaNode? existingB))
                {
                    SchemaNode combinedB = MergeSchemas(existingB, propB);
                    combinedB.Name = propB.Name;
                    combinedB.IsRequired = existingB.IsRequired || propB.IsRequired;
                    secondMap[propB.Name] = combinedB;
                }
                else
                {
                    secondMap[propB.Name] = propB;
                }
            }

            var mergedIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (SchemaNode propA in first.Properties)
            {
                if (mergedIndexByName.TryGetValue(propA.Name, out int existingIdx))
                {
                    SchemaNode combinedDup = MergeSchemas(merged.Properties[existingIdx], propA);
                    combinedDup.Name = propA.Name;
                    combinedDup.IsRequired = merged.Properties[existingIdx].IsRequired;
                    merged.Properties[existingIdx] = combinedDup;
                    continue;
                }

                if (secondMap.TryGetValue(propA.Name, out SchemaNode? propB))
                {
                    SchemaNode combined = MergeSchemas(propA, propB);
                    combined.Name = propA.Name;
                    combined.IsRequired = propA.IsRequired && propB.IsRequired;
                    mergedIndexByName[propA.Name] = merged.Properties.Count;
                    merged.Properties.Add(combined);
                }
                else
                {
                    // Present in first object only -> optional!
                    SchemaNode optionalCopy = propA.Clone();
                    optionalCopy.IsRequired = false;
                    mergedIndexByName[propA.Name] = merged.Properties.Count;
                    merged.Properties.Add(optionalCopy);
                }
            }

            foreach (SchemaNode propB in secondMap.Values)
            {
                if (!mergedIndexByName.ContainsKey(propB.Name))
                {
                    // Present in second object only -> optional!
                    SchemaNode optionalCopy = propB.Clone();
                    optionalCopy.IsRequired = false;
                    mergedIndexByName[propB.Name] = merged.Properties.Count;
                    merged.Properties.Add(optionalCopy);
                }
            }

            return merged;
        }

        // Case 5: Array + Array -> recursively merge Items.
        if (string.Equals(first.Type, SchemaTypes.Array, StringComparison.Ordinal) &&
            string.Equals(second.Type, SchemaTypes.Array, StringComparison.Ordinal))
        {
            SchemaNode merged = first.Clone();
            merged.Nullable = first.Nullable || second.Nullable;
            merged.IsRequired = first.IsRequired && second.IsRequired;

            if (first.Items is null && second.Items is not null)
            {
                merged.Items = second.Items.Clone();
            }
            else if (first.Items is not null && second.Items is not null)
            {
                merged.Items = MergeSchemas(first.Items, second.Items);
            }

            return merged;
        }

        // Case 6: String + String -> preserve format only if identical across all values.
        if (string.Equals(first.Type, SchemaTypes.String, StringComparison.Ordinal) &&
            string.Equals(second.Type, SchemaTypes.String, StringComparison.Ordinal))
        {
            SchemaNode merged = first.Clone();
            merged.Nullable = first.Nullable || second.Nullable;
            merged.IsRequired = first.IsRequired && second.IsRequired;
            merged.ExampleValue ??= second.ExampleValue;

            if (!string.Equals(first.Format, second.Format, StringComparison.OrdinalIgnoreCase))
            {
                merged.Format = null;
            }

            return merged;
        }

        // Case 7: Identical primitives (boolean+boolean, integer+integer, number+number) or incompatible fallback.
        SchemaNode fallback = first.Clone();
        fallback.Nullable = first.Nullable || second.Nullable;
        fallback.IsRequired = first.IsRequired && second.IsRequired;
        fallback.ExampleValue ??= second.ExampleValue;
        return fallback;
    }

    private static bool IsIntegerToken(JsonElement element, string raw)
    {
        if (raw.Contains('.', StringComparison.Ordinal) ||
            raw.Contains('e', StringComparison.Ordinal) ||
            raw.Contains('E', StringComparison.Ordinal))
        {
            return false;
        }

        return element.TryGetInt64(out _) || element.TryGetUInt64(out _);
    }
}

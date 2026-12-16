using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Serializes a <see cref="SchemaNode"/> tree into formatted JSON Schema text for the chosen <see cref="SchemaDraft"/>.
/// </summary>
public sealed class JsonSchemaSerializer
{
    public string Serialize(SchemaNode root, SchemaDraft draft = SchemaDraft.Draft202012, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(root);

        using var stream = new MemoryStream();
        var writerOptions = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        using (var writer = new Utf8JsonWriter(stream, writerOptions))
        {
            WriteNode(writer, root, root, isRoot: true, draft);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteNode(Utf8JsonWriter writer, SchemaNode node, SchemaNode root, bool isRoot, SchemaDraft draft)
    {
        writer.WriteStartObject();

        if (isRoot)
        {
            writer.WriteString("$schema", draft.GetSchemaUri());
        }

        if (!string.IsNullOrWhiteSpace(node.Title))
        {
            writer.WriteString("title", node.Title.Trim());
        }

        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            writer.WriteString("description", node.Description.Trim());
        }

        // Reference node ($ref) — handles optional nullability via anyOf for cross-draft compatibility
        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            string normalizedRef = NormalizeRefForDraft(node.Ref.Trim(), root, draft);
            if (node.Nullable)
            {
                writer.WriteStartArray("anyOf");
                writer.WriteStartObject();
                writer.WriteString("$ref", normalizedRef);
                writer.WriteEndObject();
                writer.WriteStartObject();
                writer.WriteString("type", SchemaTypes.Null);
                writer.WriteEndObject();
                writer.WriteEndArray();
            }
            else
            {
                writer.WriteString("$ref", normalizedRef);
            }

            if (isRoot && node.Definitions.Count > 0)
            {
                WriteDefinitions(writer, node, root, draft);
            }

            writer.WriteEndObject();
            return;
        }

        // Write "type": either a single type string or [type, "null"] when Nullable is true.
        string effectiveType = string.IsNullOrWhiteSpace(node.Type) ? SchemaTypes.Object : node.Type;
        if (node.Nullable && !string.Equals(effectiveType, SchemaTypes.Null, StringComparison.Ordinal))
        {
            writer.WriteStartArray("type");
            writer.WriteStringValue(effectiveType);
            writer.WriteStringValue(SchemaTypes.Null);
            writer.WriteEndArray();
        }
        else
        {
            writer.WriteString("type", effectiveType);
        }

        // Type-specific keywords
        switch (effectiveType)
        {
            case SchemaTypes.Object:
                WriteObjectKeywords(writer, node, root, draft);
                break;

            case SchemaTypes.Array:
                WriteArrayKeywords(writer, node, root, draft);
                break;

            case SchemaTypes.String:
                WriteStringKeywords(writer, node);
                break;

            case SchemaTypes.Number:
            case SchemaTypes.Integer:
                WriteNumericKeywords(writer, node);
                break;
        }

        // Common keywords
        if (node.EnumValues is { Count: > 0 })
        {
            var nonEmpty = node.EnumValues.Where(v => v is not null).ToList();
            if (nonEmpty.Count > 0)
            {
                writer.WriteStartArray("enum");
                foreach (string val in nonEmpty)
                {
                    WriteTypedValue(writer, val, effectiveType, node.Nullable);
                }
                writer.WriteEndArray();
            }
        }

        if (!string.IsNullOrEmpty(node.DefaultValue))
        {
            writer.WritePropertyName("default");
            WriteTypedValue(writer, node.DefaultValue, effectiveType, node.Nullable);
        }

        if (!string.IsNullOrEmpty(node.ExampleValue))
        {
            writer.WriteStartArray("examples");
            WriteTypedValue(writer, node.ExampleValue, effectiveType, node.Nullable);
            writer.WriteEndArray();
        }

        if (node.Definitions.Count > 0)
        {
            WriteDefinitions(writer, node, root, draft);
        }

        writer.WriteEndObject();
    }

    private static void WriteDefinitions(Utf8JsonWriter writer, SchemaNode node, SchemaNode root, SchemaDraft draft)
    {
        string keyword = draft == SchemaDraft.Draft07 ? "definitions" : "$defs";
        writer.WriteStartObject(keyword);
        foreach ((string defName, SchemaNode defNode) in node.Definitions)
        {
            if (string.IsNullOrWhiteSpace(defName))
            {
                continue;
            }

            writer.WritePropertyName(defName);
            WriteNode(writer, defNode, root, isRoot: false, draft);
        }
        writer.WriteEndObject();
    }

    private static string NormalizeRefForDraft(string refUri, SchemaNode root, SchemaDraft draft)
    {
        if (SchemaNode.TryExtractDefinitionName(refUri, out string defName) &&
            root.Definitions.ContainsKey(defName))
        {
            string escaped = defName
                .Replace("~", "~0", StringComparison.Ordinal)
                .Replace("/", "~1", StringComparison.Ordinal);
            return draft == SchemaDraft.Draft07
                ? $"#/definitions/{escaped}"
                : $"#/$defs/{escaped}";
        }

        return refUri;
    }

    private static void WriteObjectKeywords(Utf8JsonWriter writer, SchemaNode node, SchemaNode root, SchemaDraft draft)
    {
        if (node.Properties.Count > 0)
        {
            writer.WriteStartObject("properties");
            var emittedNames = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (SchemaNode prop in node.Properties)
            {
                if (string.IsNullOrWhiteSpace(prop.Name) || !emittedNames.Add(prop.Name))
                {
                    continue;
                }

                writer.WritePropertyName(prop.Name);
                WriteNode(writer, prop, root, isRoot: false, draft);
            }
            writer.WriteEndObject();

            var requiredProps = node.Properties
                .Where(p => p.IsRequired && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => p.Name)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (requiredProps.Count > 0)
            {
                writer.WriteStartArray("required");
                foreach (string req in requiredProps)
                {
                    writer.WriteStringValue(req);
                }
                writer.WriteEndArray();
            }
        }

        if (node.AdditionalProperties.HasValue)
        {
            writer.WriteBoolean("additionalProperties", node.AdditionalProperties.Value);
        }
    }

    private static void WriteArrayKeywords(Utf8JsonWriter writer, SchemaNode node, SchemaNode root, SchemaDraft draft)
    {
        if (node.Items is not null)
        {
            writer.WritePropertyName("items");
            WriteNode(writer, node.Items, root, isRoot: false, draft);
        }

        if (node.MinItems.HasValue)
        {
            writer.WriteNumber("minItems", node.MinItems.Value);
        }

        if (node.MaxItems.HasValue)
        {
            writer.WriteNumber("maxItems", node.MaxItems.Value);
        }

        if (node.UniqueItems.HasValue)
        {
            writer.WriteBoolean("uniqueItems", node.UniqueItems.Value);
        }
    }

    private static void WriteStringKeywords(Utf8JsonWriter writer, SchemaNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.Format))
        {
            writer.WriteString("format", node.Format.Trim());
        }

        if (!string.IsNullOrEmpty(node.Pattern))
        {
            writer.WriteString("pattern", node.Pattern);
        }

        if (node.MinLength.HasValue)
        {
            writer.WriteNumber("minLength", node.MinLength.Value);
        }

        if (node.MaxLength.HasValue)
        {
            writer.WriteNumber("maxLength", node.MaxLength.Value);
        }
    }

    private static void WriteNumericKeywords(Utf8JsonWriter writer, SchemaNode node)
    {
        if (node.Minimum.HasValue)
        {
            WriteNumberClean(writer, "minimum", node.Minimum.Value);
        }

        if (node.Maximum.HasValue)
        {
            WriteNumberClean(writer, "maximum", node.Maximum.Value);
        }

        if (node.MultipleOf.HasValue && node.MultipleOf.Value > 0)
        {
            WriteNumberClean(writer, "multipleOf", node.MultipleOf.Value);
        }
    }

    private static void WriteNumberClean(Utf8JsonWriter writer, string propertyName, double value)
    {
        if (Math.Abs(value % 1) < 1e-12 && value >= long.MinValue && value <= long.MaxValue)
        {
            writer.WriteNumber(propertyName, (long)Math.Round(value));
        }
        else
        {
            writer.WriteNumber(propertyName, value);
        }
    }

    private static void WriteTypedValue(Utf8JsonWriter writer, string rawValue, string schemaType, bool nullable)
    {
        if (string.Equals(schemaType, SchemaTypes.Null, StringComparison.Ordinal) ||
            (nullable && string.Equals(rawValue, "null", StringComparison.OrdinalIgnoreCase)))
        {
            writer.WriteNullValue();
            return;
        }

        switch (schemaType)
        {
            case SchemaTypes.Integer:
                if (long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long longVal))
                {
                    writer.WriteNumberValue(longVal);
                    return;
                }
                break;

            case SchemaTypes.Number:
                if (decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal decVal))
                {
                    writer.WriteNumberValue(decVal);
                    return;
                }
                if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double dblVal))
                {
                    writer.WriteNumberValue(dblVal);
                    return;
                }
                break;

            case SchemaTypes.Boolean:
                if (bool.TryParse(rawValue, out bool boolVal))
                {
                    writer.WriteBooleanValue(boolVal);
                    return;
                }
                break;
        }

        writer.WriteStringValue(rawValue);
    }
}

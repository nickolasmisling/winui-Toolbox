using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Standard JSON Schema primitive and structural type names.
/// </summary>
public static class SchemaTypes
{
    public const string Object = "object";
    public const string Array = "array";
    public const string String = "string";
    public const string Number = "number";
    public const string Integer = "integer";
    public const string Boolean = "boolean";
    public const string Null = "null";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        Object,
        Array,
        String,
        Number,
        Integer,
        Boolean,
        Null
    };
}

/// <summary>
/// Common JSON Schema string formats.
/// </summary>
public static class SchemaFormats
{
    public const string None = "";
    public const string Email = "email";
    public const string Uri = "uri";
    public const string DateTime = "date-time";
    public const string Date = "date";
    public const string Time = "time";
    public const string Uuid = "uuid";
    public const string Ipv4 = "ipv4";
    public const string Ipv6 = "ipv6";
    public const string Hostname = "hostname";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        None,
        Email,
        Uri,
        DateTime,
        Date,
        Time,
        Uuid,
        Ipv4,
        Ipv6,
        Hostname
    };
}

/// <summary>
/// Mutable hierarchical representation of a JSON Schema node suitable for inference, visual editing,
/// serialization, parsing, and validation.
/// </summary>
public sealed class SchemaNode
{
    public string Name { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string Type { get; set; } = SchemaTypes.Object;
    public bool Nullable { get; set; }
    public bool IsRequired { get; set; }

    // String constraints
    public string? Format { get; set; }
    public string? Pattern { get; set; }
    public int? MinLength { get; set; }
    public int? MaxLength { get; set; }

    // Numeric constraints
    public double? Minimum { get; set; }
    public double? Maximum { get; set; }
    public double? MultipleOf { get; set; }

    // Array constraints
    public int? MinItems { get; set; }
    public int? MaxItems { get; set; }
    public bool? UniqueItems { get; set; }

    // Object constraints
    public bool? AdditionalProperties { get; set; }

    // Generic value annotations / restrictions
    public List<string> EnumValues { get; set; } = new();
    public string? DefaultValue { get; set; }
    public string? ExampleValue { get; set; }

    // Reusable schema definitions & references ($defs / definitions / $ref)
    public string? Ref { get; set; }
    public Dictionary<string, SchemaNode> Definitions { get; set; } = new(StringComparer.Ordinal);

    // Structural children
    public List<SchemaNode> Properties { get; set; } = new();
    public SchemaNode? Items { get; set; }

    /// <summary>
    /// Creates a deep copy of this <see cref="SchemaNode"/> and all nested children and definitions.
    /// </summary>
    public SchemaNode Clone()
    {
        var copy = new SchemaNode
        {
            Name = Name,
            Title = Title,
            Description = Description,
            Type = Type,
            Nullable = Nullable,
            IsRequired = IsRequired,
            Format = Format,
            Pattern = Pattern,
            MinLength = MinLength,
            MaxLength = MaxLength,
            Minimum = Minimum,
            Maximum = Maximum,
            MultipleOf = MultipleOf,
            MinItems = MinItems,
            MaxItems = MaxItems,
            UniqueItems = UniqueItems,
            AdditionalProperties = AdditionalProperties,
            EnumValues = new List<string>(EnumValues),
            DefaultValue = DefaultValue,
            ExampleValue = ExampleValue,
            Ref = Ref,
            Items = Items?.Clone()
        };

        foreach ((string defName, SchemaNode defSchema) in Definitions)
        {
            copy.Definitions[defName] = defSchema.Clone();
        }

        foreach (SchemaNode prop in Properties)
        {
            copy.Properties.Add(prop.Clone());
        }

        return copy;
    }

    /// <summary>
    /// Finds a direct child property by exact name, or null if not found.
    /// </summary>
    public SchemaNode? FindProperty(string name)
    {
        return Properties.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
    }

    /// <summary>
    /// Ensures <see cref="Items"/> is non-null when this node represents an array.
    /// </summary>
    public SchemaNode EnsureArrayItems(string defaultItemType = SchemaTypes.String)
    {
        Items ??= new SchemaNode
        {
            Name = "items",
            Type = defaultItemType
        };
        return Items;
    }

    /// <summary>
    /// Counts all properties recursively across this schema subtree.
    /// </summary>
    public int CountAllProperties()
    {
        int count = Properties.Count;
        foreach (SchemaNode prop in Properties)
        {
            count += prop.CountAllProperties();
        }

        if (Items is not null)
        {
            count += Items.CountAllProperties();
        }

        return count;
    }

    /// <summary>
    /// Resolves an internal <c>#/$defs/...</c> or <c>#/definitions/...</c> reference against this node's
    /// <see cref="Definitions"/> dictionary.
    /// </summary>
    public SchemaNode? ResolveDefinition(string? refUri)
    {
        if (string.IsNullOrWhiteSpace(refUri))
        {
            return null;
        }

        if (!TryExtractDefinitionName(refUri, out string defName))
        {
            return null;
        }

        return Definitions.TryGetValue(defName, out SchemaNode? target) ? target : null;
    }

    /// <summary>
    /// Extracts the definition key from an internal <c>#/$defs/Name</c> or <c>#/definitions/Name</c> pointer.
    /// </summary>
    public static bool TryExtractDefinitionName(string? refUri, out string definitionName)
    {
        definitionName = string.Empty;
        if (string.IsNullOrWhiteSpace(refUri))
        {
            return false;
        }

        string trimmed = refUri.Trim();
        const string defsPrefix = "#/$defs/";
        const string legacyPrefix = "#/definitions/";

        string? rawName = null;
        if (trimmed.StartsWith(defsPrefix, StringComparison.Ordinal))
        {
            rawName = trimmed[defsPrefix.Length..];
        }
        else if (trimmed.StartsWith(legacyPrefix, StringComparison.Ordinal))
        {
            rawName = trimmed[legacyPrefix.Length..];
        }

        if (string.IsNullOrWhiteSpace(rawName) || rawName.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        // Unescape JSON Pointer tokens (~1 -> /, ~0 -> ~) and percent encoding
        string decoded = Uri.UnescapeDataString(rawName)
            .Replace("~1", "/", StringComparison.Ordinal)
            .Replace("~0", "~", StringComparison.Ordinal);

        definitionName = decoded;
        return true;
    }

    /// <summary>
    /// Returns a compact display label for a <c>$ref</c> pointer (e.g. <c>Address</c> for <c>#/$defs/Address</c>).
    /// </summary>
    public static string GetShortRefName(string refUri)
    {
        if (TryExtractDefinitionName(refUri, out string name))
        {
            return name;
        }

        int slash = refUri.LastIndexOf('/');
        return slash >= 0 && slash + 1 < refUri.Length ? refUri[(slash + 1)..] : refUri;
    }

    /// <summary>
    /// Returns a compact type badge label such as <c>string?</c>, <c>array&lt;object&gt;</c>, <c>$ref(Address)</c>, or <c>integer</c>.
    /// </summary>
    public string GetTypeSummary()
    {
        string baseLabel;
        if (!string.IsNullOrWhiteSpace(Ref))
        {
            baseLabel = $"$ref({GetShortRefName(Ref)})";
        }
        else if (string.Equals(Type, SchemaTypes.Array, StringComparison.Ordinal) && Items is not null)
        {
            string inner = !string.IsNullOrWhiteSpace(Items.Ref) ? $"$ref({GetShortRefName(Items.Ref)})" : Items.Type;
            baseLabel = $"array<{inner}>";
        }
        else if (string.Equals(Type, SchemaTypes.String, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(Format))
        {
            baseLabel = $"string ({Format})";
        }
        else
        {
            baseLabel = Type;
        }

        return Nullable && !string.Equals(Type, SchemaTypes.Null, StringComparison.Ordinal)
            ? $"{baseLabel}?"
            : baseLabel;
    }
}

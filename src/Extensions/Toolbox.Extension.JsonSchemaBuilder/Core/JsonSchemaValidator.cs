using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Represents a single validation failure against a JSON Schema rule.
/// </summary>
public sealed record SchemaValidationIssue(string Path, string Rule, string Message);

/// <summary>
/// Aggregate result produced by <see cref="JsonSchemaValidator"/>.
/// </summary>
public sealed class SchemaValidationResult
{
    public SchemaValidationResult(IReadOnlyList<SchemaValidationIssue> issues)
    {
        Issues = issues ?? Array.Empty<SchemaValidationIssue>();
    }

    public bool IsValid => Issues.Count == 0;
    public IReadOnlyList<SchemaValidationIssue> Issues { get; }

    public static SchemaValidationResult Valid() => new(Array.Empty<SchemaValidationIssue>());
}

/// <summary>
/// Validates JSON payloads against a <see cref="SchemaNode"/> tree or JSON Schema document.
/// </summary>
public sealed class JsonSchemaValidator
{
    private readonly JsonSchemaParser _parser = new();

    /// <summary>
    /// Validates a JSON document string against an in-memory <see cref="SchemaNode"/>.
    /// </summary>
    public SchemaValidationResult Validate(string json, SchemaNode schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var issues = new List<SchemaValidationIssue>();
        if (string.IsNullOrWhiteSpace(json))
        {
            issues.Add(new SchemaValidationIssue("$", "json", "JSON input is empty."));
            return new SchemaValidationResult(issues);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            ValidateElement(doc.RootElement, schema, schema, "$", issues, new HashSet<string>(StringComparer.Ordinal));
        }
        catch (JsonException ex)
        {
            issues.Add(new SchemaValidationIssue("$", "json", $"Invalid JSON syntax: {ex.Message}"));
        }

        return new SchemaValidationResult(issues);
    }

    /// <summary>
    /// Parses <paramref name="schemaJson"/> and validates <paramref name="json"/> against it.
    /// </summary>
    public SchemaValidationResult Validate(string json, string schemaJson)
    {
        var issues = new List<SchemaValidationIssue>();
        SchemaNode schema;

        try
        {
            schema = _parser.ParseNode(schemaJson);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            issues.Add(new SchemaValidationIssue("$", "schema", $"Invalid JSON Schema: {ex.Message}"));
            return new SchemaValidationResult(issues);
        }

        return Validate(json, schema);
    }

    private void ValidateElement(
        JsonElement element,
        SchemaNode schema,
        SchemaNode rootSchema,
        string path,
        List<SchemaValidationIssue> issues,
        HashSet<string> activeRefsAtCurrentElement)
    {
        // Internal $ref resolution (#/$defs/... or #/definitions/...)
        if (!string.IsNullOrWhiteSpace(schema.Ref))
        {
            if (element.ValueKind == JsonValueKind.Null && schema.Nullable)
            {
                return;
            }

            if (!activeRefsAtCurrentElement.Add(schema.Ref))
            {
                issues.Add(new SchemaValidationIssue(
                    path,
                    "$ref",
                    $"Cyclic schema reference detected for '{schema.Ref}'."));
                return;
            }

            SchemaNode? resolved = rootSchema.ResolveDefinition(schema.Ref);
            if (resolved is null)
            {
                issues.Add(new SchemaValidationIssue(
                    path,
                    "$ref",
                    $"Unresolved schema reference '{schema.Ref}'."));
                return;
            }

            ValidateElement(element, resolved, rootSchema, path, issues, activeRefsAtCurrentElement);
            return;
        }

        // Null handling
        if (element.ValueKind == JsonValueKind.Null)
        {
            if (string.Equals(schema.Type, SchemaTypes.Null, StringComparison.Ordinal) || schema.Nullable)
            {
                ValidateEnum(element, schema, path, issues);
                return;
            }

            issues.Add(new SchemaValidationIssue(
                path,
                "type",
                $"Expected type '{schema.Type}', but found 'null'."));
            return;
        }

        // Type check
        if (!MatchesType(element, schema.Type))
        {
            string actualType = DescribeActualType(element);
            string expectedType = schema.Nullable ? $"{schema.Type} | null" : schema.Type;
            issues.Add(new SchemaValidationIssue(
                path,
                "type",
                $"Expected type '{expectedType}', but found '{actualType}'."));
            return;
        }

        // Enum check
        ValidateEnum(element, schema, path, issues);

        // Type-specific keyword checks
        switch (schema.Type)
        {
            case SchemaTypes.Object:
                ValidateObject(element, schema, rootSchema, path, issues);
                break;

            case SchemaTypes.Array:
                ValidateArray(element, schema, rootSchema, path, issues);
                break;

            case SchemaTypes.String:
                ValidateString(element, schema, path, issues);
                break;

            case SchemaTypes.Number:
            case SchemaTypes.Integer:
                ValidateNumber(element, schema, path, issues);
                break;
        }
    }

    private void ValidateObject(JsonElement element, SchemaNode schema, SchemaNode rootSchema, string path, List<SchemaValidationIssue> issues)
    {
        var definedProps = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (SchemaNode prop in schema.Properties)
        {
            if (!string.IsNullOrWhiteSpace(prop.Name) && !definedProps.ContainsKey(prop.Name))
            {
                definedProps[prop.Name] = prop;
            }
        }

        var actualProps = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty prop in element.EnumerateObject())
        {
            actualProps[prop.Name] = prop.Value;
        }

        // Required properties
        foreach (SchemaNode propSchema in definedProps.Values)
        {
            if (propSchema.IsRequired && !actualProps.ContainsKey(propSchema.Name))
            {
                issues.Add(new SchemaValidationIssue(
                    AppendPropertyPath(path, propSchema.Name),
                    "required",
                    $"Missing required property '{propSchema.Name}'."));
            }
        }

        // Additional properties & recursive validation
        foreach ((string propName, JsonElement propValue) in actualProps)
        {
            string childPath = AppendPropertyPath(path, propName);
            if (definedProps.TryGetValue(propName, out SchemaNode? childSchema))
            {
                ValidateElement(propValue, childSchema, rootSchema, childPath, issues, new HashSet<string>(StringComparer.Ordinal));
            }
            else if (schema.AdditionalProperties == false)
            {
                issues.Add(new SchemaValidationIssue(
                    childPath,
                    "additionalProperties",
                    $"Additional property '{propName}' is not allowed."));
            }
        }
    }

    private void ValidateArray(JsonElement element, SchemaNode schema, SchemaNode rootSchema, string path, List<SchemaValidationIssue> issues)
    {
        int length = element.GetArrayLength();

        if (schema.MinItems.HasValue && length < schema.MinItems.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "minItems",
                $"Array has {length} item(s), which is fewer than minItems ({schema.MinItems.Value})."));
        }

        if (schema.MaxItems.HasValue && length > schema.MaxItems.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "maxItems",
                $"Array has {length} item(s), which exceeds maxItems ({schema.MaxItems.Value})."));
        }

        HashSet<string>? seenCanonical = schema.UniqueItems == true
            ? new HashSet<string>(StringComparer.Ordinal)
            : null;
        bool reportedUniqueFailure = false;

        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string itemPath = $"{path}[{index}]";

            if (seenCanonical is not null && !reportedUniqueFailure)
            {
                string canonical = GetCanonicalJson(item);
                if (!seenCanonical.Add(canonical))
                {
                    issues.Add(new SchemaValidationIssue(
                        itemPath,
                        "uniqueItems",
                        $"Duplicate array item found at index {index}; items must be unique."));
                    reportedUniqueFailure = true;
                }
            }

            if (schema.Items is not null)
            {
                ValidateElement(item, schema.Items, rootSchema, itemPath, issues, new HashSet<string>(StringComparer.Ordinal));
            }

            index++;
        }
    }

    private static void ValidateString(JsonElement element, SchemaNode schema, string path, List<SchemaValidationIssue> issues)
    {
        string value = element.GetString() ?? string.Empty;
        int codePointLength = value.EnumerateRunes().Count();

        if (schema.MinLength.HasValue && codePointLength < schema.MinLength.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "minLength",
                $"String length {codePointLength} is shorter than minLength ({schema.MinLength.Value})."));
        }

        if (schema.MaxLength.HasValue && codePointLength > schema.MaxLength.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "maxLength",
                $"String length {codePointLength} exceeds maxLength ({schema.MaxLength.Value})."));
        }

        if (!string.IsNullOrEmpty(schema.Pattern))
        {
            try
            {
                if (!Regex.IsMatch(value, schema.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
                {
                    issues.Add(new SchemaValidationIssue(
                        path,
                        "pattern",
                        $"Value '{value}' does not match pattern '{schema.Pattern}'."));
                }
            }
            catch (ArgumentException ex)
            {
                issues.Add(new SchemaValidationIssue(
                    path,
                    "pattern",
                    $"Invalid schema regex pattern '{schema.Pattern}': {ex.Message}"));
            }
            catch (RegexMatchTimeoutException)
            {
                issues.Add(new SchemaValidationIssue(
                    path,
                    "pattern",
                    $"Regex evaluation timed out for pattern '{schema.Pattern}'."));
            }
        }

        if (!string.IsNullOrWhiteSpace(schema.Format) &&
            !SchemaFormatHelper.IsValidFormat(value, schema.Format))
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "format",
                $"Value '{value}' is not a valid '{schema.Format}'."));
        }
    }

    private static void ValidateNumber(JsonElement element, SchemaNode schema, string path, List<SchemaValidationIssue> issues)
    {
        if (!element.TryGetDouble(out double value))
        {
            issues.Add(new SchemaValidationIssue(path, "type", "Value could not be parsed as a finite number."));
            return;
        }

        if (schema.Minimum.HasValue && value < schema.Minimum.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "minimum",
                $"Value {element.GetRawText()} is less than minimum ({schema.Minimum.Value.ToString(CultureInfo.InvariantCulture)})."));
        }

        if (schema.Maximum.HasValue && value > schema.Maximum.Value)
        {
            issues.Add(new SchemaValidationIssue(
                path,
                "maximum",
                $"Value {element.GetRawText()} exceeds maximum ({schema.Maximum.Value.ToString(CultureInfo.InvariantCulture)})."));
        }

        if (schema.MultipleOf.HasValue && schema.MultipleOf.Value > 0)
        {
            if (!IsMultipleOf(element, value, schema.MultipleOf.Value))
            {
                issues.Add(new SchemaValidationIssue(
                    path,
                    "multipleOf",
                    $"Value {element.GetRawText()} is not a multiple of {schema.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)}."));
            }
        }
    }

    private static void ValidateEnum(JsonElement element, SchemaNode schema, string path, List<SchemaValidationIssue> issues)
    {
        if (schema.EnumValues is null || schema.EnumValues.Count == 0)
        {
            return;
        }

        foreach (string allowed in schema.EnumValues)
        {
            if (MatchesEnumValue(element, allowed))
            {
                return;
            }
        }

        string renderedAllowed = string.Join(", ", schema.EnumValues.Select(v => $"'{v}'"));
        issues.Add(new SchemaValidationIssue(
            path,
            "enum",
            $"Value '{DescribeValue(element)}' is not in allowed enum values [{renderedAllowed}]."));
    }

    private static bool MatchesEnumValue(JsonElement element, string allowed)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return string.Equals(element.GetString(), allowed, StringComparison.Ordinal);

            case JsonValueKind.Number:
                if (element.TryGetDecimal(out decimal actualDec) &&
                    decimal.TryParse(allowed, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal allowedDec))
                {
                    return actualDec == allowedDec;
                }
                if (element.TryGetDouble(out double actualDbl) &&
                    double.TryParse(allowed, NumberStyles.Float, CultureInfo.InvariantCulture, out double allowedDbl))
                {
                    return Math.Abs(actualDbl - allowedDbl) < 1e-12;
                }
                return string.Equals(element.GetRawText(), allowed, StringComparison.Ordinal);

            case JsonValueKind.True:
                return string.Equals(allowed, "true", StringComparison.OrdinalIgnoreCase);

            case JsonValueKind.False:
                return string.Equals(allowed, "false", StringComparison.OrdinalIgnoreCase);

            case JsonValueKind.Null:
                return string.Equals(allowed, "null", StringComparison.OrdinalIgnoreCase);

            default:
                return string.Equals(GetCanonicalJson(element), allowed, StringComparison.Ordinal);
        }
    }

    private static bool MatchesType(JsonElement element, string expectedType) => expectedType switch
    {
        SchemaTypes.Object => element.ValueKind == JsonValueKind.Object,
        SchemaTypes.Array => element.ValueKind == JsonValueKind.Array,
        SchemaTypes.String => element.ValueKind == JsonValueKind.String,
        SchemaTypes.Number => element.ValueKind == JsonValueKind.Number,
        SchemaTypes.Integer => element.ValueKind == JsonValueKind.Number && IsMathematicallyInteger(element),
        SchemaTypes.Boolean => element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False,
        SchemaTypes.Null => element.ValueKind == JsonValueKind.Null,
        _ => true
    };

    private static bool IsMathematicallyInteger(JsonElement element)
    {
        if (element.TryGetInt64(out _) || element.TryGetUInt64(out _))
        {
            return true;
        }

        if (element.TryGetDecimal(out decimal d))
        {
            return decimal.Truncate(d) == d;
        }

        if (element.TryGetDouble(out double dbl))
        {
            return !double.IsNaN(dbl) && !double.IsInfinity(dbl) && Math.Floor(dbl) == dbl;
        }

        return false;
    }

    private static bool IsMultipleOf(JsonElement element, double doubleValue, double multipleOf)
    {
        if (element.TryGetDecimal(out decimal valDec) &&
            decimal.TryParse(multipleOf.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal mulDec) &&
            mulDec != 0m)
        {
            return valDec % mulDec == 0m;
        }

        double quotient = doubleValue / multipleOf;
        double nearest = Math.Round(quotient);
        return Math.Abs(quotient - nearest) < 1e-9;
    }

    private static string DescribeActualType(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => SchemaTypes.Object,
        JsonValueKind.Array => SchemaTypes.Array,
        JsonValueKind.String => SchemaTypes.String,
        JsonValueKind.Number => IsMathematicallyInteger(element) ? SchemaTypes.Integer : SchemaTypes.Number,
        JsonValueKind.True or JsonValueKind.False => SchemaTypes.Boolean,
        JsonValueKind.Null => SchemaTypes.Null,
        _ => "unknown"
    };

    private static string DescribeValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        _ => element.GetRawText()
    };

    private static string AppendPropertyPath(string parentPath, string propName)
    {
        if (string.IsNullOrEmpty(propName))
        {
            return parentPath;
        }

        bool simpleIdent = propName.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$');
        return simpleIdent ? $"{parentPath}.{propName}" : $"{parentPath}[\"{propName.Replace("\"", "\\\"", StringComparison.Ordinal)}\"]";
    }

    private static string GetCanonicalJson(JsonElement element)
    {
        var sb = new StringBuilder();
        AppendCanonical(element, sb);
        return sb.ToString();
    }

    private static void AppendCanonical(JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                bool firstProp = true;
                foreach (JsonProperty prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!firstProp) sb.Append(',');
                    firstProp = false;
                    sb.Append(JsonSerializer.Serialize(prop.Name));
                    sb.Append(':');
                    AppendCanonical(prop.Value, sb);
                }
                sb.Append('}');
                break;

            case JsonValueKind.Array:
                sb.Append('[');
                bool firstItem = true;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (!firstItem) sb.Append(',');
                    firstItem = false;
                    AppendCanonical(item, sb);
                }
                sb.Append(']');
                break;

            case JsonValueKind.Number:
                if (element.TryGetDecimal(out decimal dec))
                {
                    sb.Append(dec.ToString("G29", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(element.GetRawText());
                }
                break;

            case JsonValueKind.String:
                sb.Append(JsonSerializer.Serialize(element.GetString() ?? string.Empty));
                break;

            case JsonValueKind.True:
                sb.Append("true");
                break;

            case JsonValueKind.False:
                sb.Append("false");
                break;

            case JsonValueKind.Null:
                sb.Append("null");
                break;
        }
    }
}

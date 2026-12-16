using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Options controlling how <see cref="JsonMockDataGenerator"/> synthesizes realistic JSON payloads
/// from a <see cref="SchemaNode"/> tree.
/// </summary>
public sealed class MockGenerationOptions
{
    /// <summary>
    /// Optional RNG seed for deterministic reproducible mock data. When null, a fresh seed is chosen.
    /// </summary>
    public int? Seed { get; set; }

    /// <summary>
    /// Number of mock records to generate. <c>1</c> emits a single root value; values &gt; 1 emit a JSON array of records.
    /// </summary>
    public int RecordCount { get; set; } = 1;

    /// <summary>
    /// When true, optional properties are included in generated objects so records are richly populated.
    /// </summary>
    public bool IncludeOptionalProperties { get; set; } = true;

    /// <summary>
    /// Probability (0.0 to 1.0) of emitting <c>null</c> for nullable fields. Defaults to 0.0 for complete sample records.
    /// </summary>
    public double NullProbability { get; set; } = 0.0;

    /// <summary>
    /// When true, honors <see cref="SchemaNode.ExampleValue"/> and <see cref="SchemaNode.DefaultValue"/> on the first record
    /// when valid against the node's constraints.
    /// </summary>
    public bool PreferExamplesAndDefaults { get; set; } = true;

    /// <summary>
    /// Indents the output JSON for readability.
    /// </summary>
    public bool Indented { get; set; } = true;

    /// <summary>
    /// Maximum depth when resolving recursive <c>$ref</c> references.
    /// </summary>
    public int MaxRecursionDepth { get; set; } = 4;
}

/// <summary>
/// Generates realistic, schema-compliant sample JSON payloads directly from any <see cref="SchemaNode"/> tree
/// or JSON Schema document, honoring types, formats, enums, defaults, examples, numeric/string/array bounds,
/// and <c>$defs</c>/<c>$ref</c> definitions.
/// </summary>
public sealed class JsonMockDataGenerator
{
    private static readonly string[] FirstNames =
    {
        "Alice", "Marcus", "Priya", "Daniel", "Elena", "Noah", "Sofia", "Liam", "Maya", "Owen"
    };

    private static readonly string[] LastNames =
    {
        "Chen", "Reed", "Patel", "Brooks", "Vargas", "Kim", "Foster", "Novak", "Hayes", "Sato"
    };

    private static readonly string[] Domains =
    {
        "example.com", "acme.dev", "contoso.io", "northwind.org", "toolbox.local"
    };

    private static readonly string[] Cities =
    {
        "Seattle", "London", "Tokyo", "Austin", "Toronto", "Berlin", "Sydney", "Dublin"
    };

    private static readonly string[] Countries =
    {
        "US", "GB", "JP", "CA", "DE", "AU", "IE", "NL"
    };

    private static readonly string[] Streets =
    {
        "420 Pine Street", "12 Baker Avenue", "88 Market Road", "705 Cedar Blvd", "190 Harbor Way"
    };

    private static readonly string[] Titles =
    {
        "Enable dark mode", "Optimize schema engine", "Ship API Studio", "Add split editor", "Upgrade telemetry"
    };

    private static readonly string[] Statuses =
    {
        "active", "pending", "completed", "ok", "ready"
    };

    private static readonly string[] Environments =
    {
        "production", "staging", "development"
    };

    private static readonly string[] Roles =
    {
        "admin", "maintainer", "editor", "viewer"
    };

    private static readonly string[] Tags =
    {
        "winui", "dotnet", "schema", "cloud", "devtools", "api", "performance", "security"
    };

    private static readonly string[] Currencies =
    {
        "USD", "EUR", "GBP", "JPY", "CAD"
    };

    private readonly JsonSchemaParser _parser = new();

    /// <summary>
    /// Generates realistic mock JSON from an in-memory <see cref="SchemaNode"/> tree.
    /// </summary>
    public string Generate(SchemaNode root, MockGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        MockGenerationOptions opts = options ?? new MockGenerationOptions();
        int count = Math.Clamp(opts.RecordCount, 1, 100);
        Random rng = opts.Seed.HasValue ? new Random(opts.Seed.Value) : new Random();

        using var stream = new MemoryStream();
        var writerOptions = new JsonWriterOptions
        {
            Indented = opts.Indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        using (var writer = new Utf8JsonWriter(stream, writerOptions))
        {
            if (count == 1)
            {
                WriteNodeValue(writer, root, root, rng, opts, recordIndex: 0, depth: 0);
            }
            else
            {
                writer.WriteStartArray();
                for (int i = 0; i < count; i++)
                {
                    WriteNodeValue(writer, root, root, rng, opts, recordIndex: i, depth: 0);
                }
                writer.WriteEndArray();
            }
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Parses <paramref name="schemaJson"/> and generates realistic mock JSON conforming to it.
    /// </summary>
    public string GenerateFromSchemaJson(string schemaJson, MockGenerationOptions? options = null)
    {
        SchemaNode root = _parser.ParseNode(schemaJson);
        return Generate(root, options);
    }

    private void WriteNodeValue(
        Utf8JsonWriter writer,
        SchemaNode node,
        SchemaNode root,
        Random rng,
        MockGenerationOptions options,
        int recordIndex,
        int depth)
    {
        // Resolve $ref if present
        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            if (node.Nullable && options.NullProbability > 0 && rng.NextDouble() < options.NullProbability)
            {
                writer.WriteNullValue();
                return;
            }

            if (depth >= options.MaxRecursionDepth)
            {
                if (node.Nullable)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    writer.WriteStartObject();
                    writer.WriteEndObject();
                }
                return;
            }

            SchemaNode? resolved = root.ResolveDefinition(node.Ref);
            if (resolved is not null)
            {
                WriteNodeValue(writer, resolved, root, rng, options, recordIndex, depth + 1);
                return;
            }
        }

        // Pure null type or probabilistic nullable
        if (string.Equals(node.Type, SchemaTypes.Null, StringComparison.Ordinal))
        {
            writer.WriteNullValue();
            return;
        }

        if (node.Nullable && options.NullProbability > 0 && rng.NextDouble() < options.NullProbability)
        {
            writer.WriteNullValue();
            return;
        }

        // Honor enum values first
        if (node.EnumValues is { Count: > 0 })
        {
            string picked = node.EnumValues[rng.Next(node.EnumValues.Count)];
            WriteTypedScalar(writer, picked, node.Type, node.Nullable);
            return;
        }

        // Honor default / example on first record when enabled and valid
        if (options.PreferExamplesAndDefaults && recordIndex == 0)
        {
            string? candidate = !string.IsNullOrEmpty(node.DefaultValue) ? node.DefaultValue : node.ExampleValue;
            if (!string.IsNullOrEmpty(candidate) && IsCandidateValidForNode(candidate, node))
            {
                WriteTypedScalar(writer, candidate, node.Type, node.Nullable);
                return;
            }
        }

        switch (node.Type)
        {
            case SchemaTypes.Object:
                WriteObject(writer, node, root, rng, options, recordIndex, depth);
                break;

            case SchemaTypes.Array:
                WriteArray(writer, node, root, rng, options, recordIndex, depth);
                break;

            case SchemaTypes.String:
                writer.WriteStringValue(GenerateString(node, rng));
                break;

            case SchemaTypes.Integer:
                writer.WriteNumberValue(GenerateInteger(node, rng));
                break;

            case SchemaTypes.Number:
                WriteNumber(writer, node, rng);
                break;

            case SchemaTypes.Boolean:
                writer.WriteBooleanValue(rng.Next(2) == 0);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }

    private void WriteObject(
        Utf8JsonWriter writer,
        SchemaNode node,
        SchemaNode root,
        Random rng,
        MockGenerationOptions options,
        int recordIndex,
        int depth)
    {
        writer.WriteStartObject();
        var written = new HashSet<string>(StringComparer.Ordinal);

        foreach (SchemaNode prop in node.Properties)
        {
            if (string.IsNullOrWhiteSpace(prop.Name) || !written.Add(prop.Name))
            {
                continue;
            }

            if (!prop.IsRequired && !options.IncludeOptionalProperties && rng.NextDouble() < 0.5)
            {
                continue;
            }

            writer.WritePropertyName(prop.Name);
            WriteNodeValue(writer, prop, root, rng, options, recordIndex, depth + 1);
        }

        writer.WriteEndObject();
    }

    private void WriteArray(
        Utf8JsonWriter writer,
        SchemaNode node,
        SchemaNode root,
        Random rng,
        MockGenerationOptions options,
        int recordIndex,
        int depth)
    {
        writer.WriteStartArray();

        if (node.Items is not null && depth < options.MaxRecursionDepth)
        {
            int minItems = Math.Max(0, node.MinItems ?? 2);
            int maxItems = node.MaxItems.HasValue
                ? Math.Max(minItems, node.MaxItems.Value)
                : Math.Max(minItems, Math.Min(minItems + 1, 3));

            int targetCount = minItems == maxItems ? minItems : rng.Next(minItems, maxItems + 1);
            targetCount = Math.Min(targetCount, 25);

            if (node.UniqueItems == true)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                int produced = 0;
                int attempts = 0;
                int maxAttempts = Math.Max(targetCount * 8, 16);

                while (produced < targetCount && attempts < maxAttempts)
                {
                    attempts++;
                    string itemJson = GenerateSingleItemJson(node.Items, root, rng, options, recordIndex + produced, depth + 1);
                    if (seen.Add(itemJson))
                    {
                        using JsonDocument itemDoc = JsonDocument.Parse(itemJson);
                        itemDoc.RootElement.WriteTo(writer);
                        produced++;
                    }
                }
            }
            else
            {
                for (int i = 0; i < targetCount; i++)
                {
                    WriteNodeValue(writer, node.Items, root, rng, options, recordIndex: recordIndex + i, depth + 1);
                }
            }
        }

        writer.WriteEndArray();
    }

    private string GenerateSingleItemJson(
        SchemaNode itemSchema,
        SchemaNode root,
        Random rng,
        MockGenerationOptions options,
        int itemIndex,
        int depth)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            WriteNodeValue(w, itemSchema, root, rng, options, itemIndex, depth);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string GenerateString(SchemaNode node, Random rng)
    {
        string value;
        string? format = node.Format?.Trim().ToLowerInvariant();

        if (!string.IsNullOrEmpty(format))
        {
            value = format switch
            {
                SchemaFormats.Uuid => GenerateDeterministicUuid(rng),
                SchemaFormats.Email => GenerateEmail(rng),
                SchemaFormats.DateTime => GenerateDateTime(rng),
                SchemaFormats.Date => GenerateDate(rng),
                SchemaFormats.Time => $"{rng.Next(0, 24):D2}:{rng.Next(0, 60):D2}:{rng.Next(0, 60):D2}Z",
                SchemaFormats.Uri => $"https://{Domains[rng.Next(Domains.Length)]}/v1/items/{rng.Next(100, 999)}",
                SchemaFormats.Ipv4 => $"192.168.{rng.Next(1, 250)}.{rng.Next(2, 250)}",
                SchemaFormats.Ipv6 => $"2001:db8:{rng.Next(1000, 9999):x}::{rng.Next(100, 999):x}",
                SchemaFormats.Hostname => $"node-{rng.Next(1, 99):D2}.{Domains[rng.Next(Domains.Length)]}",
                _ => GenerateContextualString(node.Name, rng)
            };
        }
        else
        {
            value = GenerateContextualString(node.Name, rng);
        }

        // Enforce MinLength / MaxLength when no rigid fixed format prevents adjustment
        bool isStrictFixedFormat = format is SchemaFormats.Uuid or SchemaFormats.Date or SchemaFormats.DateTime or SchemaFormats.Ipv4;
        if (!isStrictFixedFormat)
        {
            if (node.MaxLength.HasValue && node.MaxLength.Value >= 0 && value.Length > node.MaxLength.Value)
            {
                value = value[..node.MaxLength.Value];
            }

            if (node.MinLength.HasValue && value.Length < node.MinLength.Value)
            {
                var sb = new StringBuilder(value);
                while (sb.Length < node.MinLength.Value)
                {
                    sb.Append((char)('a' + rng.Next(26)));
                }
                value = sb.ToString();
            }
        }

        return value;
    }

    private static string GenerateContextualString(string? propName, Random rng)
    {
        string lower = (propName ?? string.Empty).ToLowerInvariant();

        if (lower.Contains("email", StringComparison.Ordinal))
            return GenerateEmail(rng);
        if (lower.Contains("url", StringComparison.Ordinal) || lower.Contains("website", StringComparison.Ordinal) || lower.Contains("origin", StringComparison.Ordinal))
            return $"https://{Domains[rng.Next(Domains.Length)]}/app";
        if (lower.Contains("username", StringComparison.Ordinal) || lower.Contains("handle", StringComparison.Ordinal))
            return $"{FirstNames[rng.Next(FirstNames.Length)].ToLowerInvariant()}_{LastNames[rng.Next(LastNames.Length)].ToLowerInvariant()}";
        if (lower.Contains("first", StringComparison.Ordinal) && lower.Contains("name", StringComparison.Ordinal))
            return FirstNames[rng.Next(FirstNames.Length)];
        if (lower.Contains("last", StringComparison.Ordinal) && lower.Contains("name", StringComparison.Ordinal))
            return LastNames[rng.Next(LastNames.Length)];
        if (lower.Contains("name", StringComparison.Ordinal))
            return $"{FirstNames[rng.Next(FirstNames.Length)]} {LastNames[rng.Next(LastNames.Length)]}";
        if (lower.Contains("city", StringComparison.Ordinal))
            return Cities[rng.Next(Cities.Length)];
        if (lower.Contains("country", StringComparison.Ordinal))
            return Countries[rng.Next(Countries.Length)];
        if (lower.Contains("street", StringComparison.Ordinal) || lower.Contains("address", StringComparison.Ordinal))
            return Streets[rng.Next(Streets.Length)];
        if (lower.Contains("postal", StringComparison.Ordinal) || lower.Contains("zip", StringComparison.Ordinal))
            return $"{rng.Next(10000, 99999)}";
        if (lower.Contains("phone", StringComparison.Ordinal))
            return $"+1-555-{rng.Next(1000, 9999)}";
        if (lower.Contains("currency", StringComparison.Ordinal))
            return Currencies[rng.Next(Currencies.Length)];
        if (lower.Contains("sku", StringComparison.Ordinal) || lower.Contains("code", StringComparison.Ordinal))
            return $"TBX-{rng.Next(100, 999)}";
        if (lower.Contains("title", StringComparison.Ordinal))
            return Titles[rng.Next(Titles.Length)];
        if (lower.Contains("status", StringComparison.Ordinal) || lower.Contains("state", StringComparison.Ordinal))
            return Statuses[rng.Next(Statuses.Length)];
        if (lower.Contains("env", StringComparison.Ordinal))
            return Environments[rng.Next(Environments.Length)];
        if (lower.Contains("version", StringComparison.Ordinal))
            return $"{rng.Next(1, 4)}.{rng.Next(0, 10)}.{rng.Next(0, 20)}";
        if (lower.Contains("role", StringComparison.Ordinal))
            return Roles[rng.Next(Roles.Length)];
        if (lower.Contains("tag", StringComparison.Ordinal) || lower.Contains("items", StringComparison.Ordinal))
            return $"{Tags[rng.Next(Tags.Length)]}-{rng.Next(1, 99)}";
        if (lower.Contains("region", StringComparison.Ordinal))
            return rng.Next(2) == 0 ? "us-west-2" : "eu-central-1";
        if (lower.Contains("desc", StringComparison.Ordinal) || lower.Contains("bio", StringComparison.Ordinal) || lower.Contains("summary", StringComparison.Ordinal))
            return "Sample generated description for schema validation.";
        if (lower.Contains("level", StringComparison.Ordinal))
            return "Information";
        if (lower.Contains("host", StringComparison.Ordinal))
            return "127.0.0.1";

        return $"sample_{rng.Next(100, 999)}";
    }

    private static string GenerateEmail(Random rng)
    {
        string first = FirstNames[rng.Next(FirstNames.Length)].ToLowerInvariant();
        string last = LastNames[rng.Next(LastNames.Length)].ToLowerInvariant();
        string domain = Domains[rng.Next(Domains.Length)];
        return $"{first}.{last}{rng.Next(1, 99)}@{domain}";
    }

    private static string GenerateDeterministicUuid(Random rng)
    {
        byte[] bytes = new byte[16];
        rng.NextBytes(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40); // Version 4
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // Variant RFC 4122
        return new Guid(bytes).ToString("D");
    }

    private static string GenerateDate(Random rng)
    {
        DateOnly baseDate = new(2024, 1, 1);
        DateOnly chosen = baseDate.AddDays(rng.Next(0, 900));
        return chosen.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static string GenerateDateTime(Random rng)
    {
        DateTimeOffset baseDt = new(2025, 1, 1, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset chosen = baseDt.AddDays(rng.Next(0, 500)).AddMinutes(rng.Next(0, 1440));
        return chosen.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }

    private static long GenerateInteger(SchemaNode node, Random rng)
    {
        long min = node.Minimum.HasValue ? (long)Math.Ceiling(node.Minimum.Value) : 1;
        long max = node.Maximum.HasValue ? (long)Math.Floor(node.Maximum.Value) : Math.Max(min + 100, 100);

        if (max < min)
        {
            max = min;
        }

        long raw;
        if (!node.Minimum.HasValue && !node.Maximum.HasValue)
        {
            string lower = (node.Name ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("port", StringComparison.Ordinal))
                raw = rng.Next(2) == 0 ? 8080 : 8443;
            else if (lower.Contains("age", StringComparison.Ordinal))
                raw = rng.Next(21, 65);
            else if (lower.Contains("year", StringComparison.Ordinal))
                raw = rng.Next(2020, 2027);
            else
                raw = rng.NextInt64(min, max + 1);
        }
        else
        {
            raw = min == max ? min : rng.NextInt64(min, max + 1);
        }

        if (node.MultipleOf.HasValue && node.MultipleOf.Value >= 1)
        {
            long step = Math.Max(1, (long)Math.Round(node.MultipleOf.Value));
            long firstMultiple = min % step == 0 ? min : min + (step - ((min % step + step) % step));
            if (firstMultiple <= max)
            {
                long numSteps = (max - firstMultiple) / step;
                long chosenStep = numSteps > 0 ? rng.NextInt64(0, numSteps + 1) : 0;
                return firstMultiple + chosenStep * step;
            }
            return firstMultiple;
        }

        return raw;
    }

    private static void WriteNumber(Utf8JsonWriter writer, SchemaNode node, Random rng)
    {
        double min = node.Minimum ?? 0.0;
        double max = node.Maximum ?? Math.Max(min + 100.0, 100.0);
        if (max < min)
        {
            max = min;
        }

        if (node.MultipleOf.HasValue && node.MultipleOf.Value > 0)
        {
            if (decimal.TryParse(node.MultipleOf.Value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal step) &&
                step > 0m &&
                min >= (double)decimal.MinValue / 2 &&
                max <= (double)decimal.MaxValue / 2)
            {
                decimal minDec = (decimal)min;
                decimal maxDec = (decimal)max;
                decimal kMin = Math.Ceiling(minDec / step);
                decimal kMax = Math.Floor(maxDec / step);
                if (kMax < kMin)
                {
                    writer.WriteNumberValue(kMin * step);
                    return;
                }

                long span = (long)Math.Min((decimal)int.MaxValue, kMax - kMin);
                decimal k = kMin + (span > 0 ? rng.NextInt64(0, span + 1) : 0);
                writer.WriteNumberValue(k * step);
                return;
            }

            double kMinD = Math.Ceiling(min / node.MultipleOf.Value);
            double kMaxD = Math.Floor(max / node.MultipleOf.Value);
            double chosenK = kMaxD >= kMinD ? kMinD + Math.Floor(rng.NextDouble() * (kMaxD - kMinD + 1)) : kMinD;
            writer.WriteNumberValue(chosenK * node.MultipleOf.Value);
            return;
        }

        double raw = min + rng.NextDouble() * (max - min);
        double rounded = Math.Round(raw, 2);
        if (rounded < min) rounded = min;
        if (rounded > max) rounded = max;
        writer.WriteNumberValue(rounded);
    }

    private static bool IsCandidateValidForNode(string candidate, SchemaNode node)
    {
        switch (node.Type)
        {
            case SchemaTypes.String:
                if (node.MinLength.HasValue && candidate.Length < node.MinLength.Value) return false;
                if (node.MaxLength.HasValue && candidate.Length > node.MaxLength.Value) return false;
                if (!string.IsNullOrWhiteSpace(node.Format) && !SchemaFormatHelper.IsValidFormat(candidate, node.Format)) return false;
                return true;

            case SchemaTypes.Integer:
                if (!long.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return false;
                if (node.Minimum.HasValue && l < node.Minimum.Value) return false;
                if (node.Maximum.HasValue && l > node.Maximum.Value) return false;
                if (node.MultipleOf.HasValue && node.MultipleOf.Value > 0 && Math.Abs(l % node.MultipleOf.Value) > 1e-9) return false;
                return true;

            case SchemaTypes.Number:
                if (!double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return false;
                if (node.Minimum.HasValue && d < node.Minimum.Value) return false;
                if (node.Maximum.HasValue && d > node.Maximum.Value) return false;
                return true;

            case SchemaTypes.Boolean:
                return bool.TryParse(candidate, out _);

            default:
                return false;
        }
    }

    private static void WriteTypedScalar(Utf8JsonWriter writer, string rawValue, string schemaType, bool nullable)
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
                if (long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                {
                    writer.WriteNumberValue(l);
                    return;
                }
                break;

            case SchemaTypes.Number:
                if (decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal dec))
                {
                    writer.WriteNumberValue(dec);
                    return;
                }
                if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl))
                {
                    writer.WriteNumberValue(dbl);
                    return;
                }
                break;

            case SchemaTypes.Boolean:
                if (bool.TryParse(rawValue, out bool b))
                {
                    writer.WriteBooleanValue(b);
                    return;
                }
                break;
        }

        writer.WriteStringValue(rawValue);
    }
}

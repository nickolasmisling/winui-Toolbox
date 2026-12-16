using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Extension.DataStudio.Core;

public sealed class ConversionOptions
{
    public bool SortKeys { get; set; }
    public bool Minify { get; set; }
    public string XmlRootName { get; set; } = "root";
    public string XmlArrayItemName { get; set; } = "item";
}

public sealed class ConversionResult
{
    public bool Success { get; init; }
    public DataFormat SourceFormat { get; init; }
    public DataFormat TargetFormat { get; init; }
    public string Output { get; init; } = string.Empty;
    public JsonNode? CanonicalNode { get; init; }
    public string? CanonicalJson { get; init; }
    public string? ErrorMessage { get; init; }
    public int SourceLines { get; init; }
    public int OutputLines { get; init; }
    public int NodeCount { get; init; }
}

/// <summary>
/// Universal JSON ↔ YAML ↔ XML ↔ TOML ↔ CSV data converter using <see cref="JsonNode"/>
/// as the canonical intermediate AST. 100% pure .NET 8 BCL with zero external dependencies.
/// </summary>
public static class UniversalDataConverter
{
    private static readonly JsonDocumentOptions LenientJsonDocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static ConversionResult Convert(
        string? input,
        DataFormat? sourceFormat,
        DataFormat targetFormat,
        ConversionOptions? options = null,
        string? fileNameHint = null)
    {
        options ??= new ConversionOptions();
        string raw = input ?? string.Empty;
        DataFormat resolvedSource = sourceFormat ?? DataFormatDetector.Detect(raw, fileNameHint);
        int sourceLines = CountLines(raw);

        if (string.IsNullOrWhiteSpace(raw))
        {
            return new ConversionResult
            {
                Success = true,
                SourceFormat = resolvedSource,
                TargetFormat = targetFormat,
                Output = string.Empty,
                CanonicalNode = null,
                CanonicalJson = string.Empty,
                SourceLines = 0,
                OutputLines = 0,
                NodeCount = 0
            };
        }

        try
        {
            JsonNode? node = ParseToJsonNode(raw, resolvedSource);
            if (options.SortKeys && node is not null)
            {
                node = SortKeysRecursively(node);
            }

            string canonicalJson = node is null
                ? "null"
                : node.ToJsonString(PrettyJsonOptions);

            string output = FormatFromJsonNode(node, targetFormat, options);
            int nodeCount = CountNodes(node);

            return new ConversionResult
            {
                Success = true,
                SourceFormat = resolvedSource,
                TargetFormat = targetFormat,
                Output = output,
                CanonicalNode = node,
                CanonicalJson = canonicalJson,
                SourceLines = sourceLines,
                OutputLines = CountLines(output),
                NodeCount = nodeCount
            };
        }
        catch (Exception ex)
        {
            return new ConversionResult
            {
                Success = false,
                SourceFormat = resolvedSource,
                TargetFormat = targetFormat,
                Output = string.Empty,
                CanonicalNode = null,
                CanonicalJson = null,
                ErrorMessage = $"{resolvedSource.GetDisplayName()} → {targetFormat.GetDisplayName()} error: {ex.Message}",
                SourceLines = sourceLines,
                OutputLines = 0,
                NodeCount = 0
            };
        }
    }

    public static JsonNode? ParseToJsonNode(string input, DataFormat format)
    {
        string cleaned = input.TrimStart('\uFEFF');
        return format switch
        {
            DataFormat.Json => JsonNode.Parse(cleaned, new JsonNodeOptions { PropertyNameCaseInsensitive = false }, LenientJsonDocOptions),
            DataFormat.Yaml => YamlCodec.Parse(cleaned),
            DataFormat.Xml => XmlCodec.Parse(cleaned),
            DataFormat.Toml => TomlCodec.Parse(cleaned),
            DataFormat.Csv => CsvCodec.Parse(cleaned),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported source format.")
        };
    }

    public static string FormatFromJsonNode(JsonNode? node, DataFormat targetFormat, ConversionOptions? options = null)
    {
        options ??= new ConversionOptions();
        JsonNode? effective = options.SortKeys && node is not null
            ? SortKeysRecursively(node)
            : node;

        return targetFormat switch
        {
            DataFormat.Json => effective is null
                ? "null"
                : effective.ToJsonString(options.Minify ? CompactJsonOptions : PrettyJsonOptions),
            DataFormat.Yaml => YamlCodec.Emit(effective, options.Minify),
            DataFormat.Xml => XmlCodec.Emit(effective, options.XmlRootName, options.XmlArrayItemName, options.Minify),
            DataFormat.Toml => TomlCodec.Emit(effective, options.Minify),
            DataFormat.Csv => CsvCodec.Emit(effective),
            _ => throw new ArgumentOutOfRangeException(nameof(targetFormat), targetFormat, "Unsupported target format.")
        };
    }

    public static JsonNode? SortKeysRecursively(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonObject obj)
        {
            var sorted = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> kv in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                sorted[kv.Key] = SortKeysRecursively(kv.Value);
            }
            return sorted;
        }

        if (node is JsonArray arr)
        {
            var cloned = new JsonArray();
            foreach (JsonNode? item in arr)
            {
                cloned.Add(SortKeysRecursively(item));
            }
            return cloned;
        }

        return node.DeepClone();
    }

    public static int CountNodes(JsonNode? node)
    {
        if (node is null)
        {
            return 0;
        }

        int count = 1;
        if (node is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                count += CountNodes(kv.Value);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                count += CountNodes(item);
            }
        }

        return count;
    }

    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines++;
            }
        }
        return lines;
    }
}

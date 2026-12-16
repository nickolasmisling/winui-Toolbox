using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DataStudio.Core;

/// <summary>
/// Supported structured data interchange formats in Data Studio.
/// </summary>
public enum DataFormat
{
    Json = 0,
    Yaml = 1,
    Xml = 2,
    Toml = 3,
    Csv = 4
}

public static class DataFormatExtensions
{
    public static string GetDisplayName(this DataFormat format) => format switch
    {
        DataFormat.Json => "JSON",
        DataFormat.Yaml => "YAML",
        DataFormat.Xml => "XML",
        DataFormat.Toml => "TOML",
        DataFormat.Csv => "CSV",
        _ => format.ToString().ToUpperInvariant()
    };

    public static string GetFileExtension(this DataFormat format) => format switch
    {
        DataFormat.Json => ".json",
        DataFormat.Yaml => ".yaml",
        DataFormat.Xml => ".xml",
        DataFormat.Toml => ".toml",
        DataFormat.Csv => ".csv",
        _ => ".txt"
    };

    public static string GetFileTypeLabel(this DataFormat format) => format switch
    {
        DataFormat.Json => "JSON Document",
        DataFormat.Yaml => "YAML Document",
        DataFormat.Xml => "XML Document",
        DataFormat.Toml => "TOML Configuration",
        DataFormat.Csv => "CSV Spreadsheet",
        _ => "Data File"
    };
}

/// <summary>
/// Automatically detects <see cref="DataFormat"/> from filename extensions or raw text content.
/// Pure .NET 8 BCL with zero external dependencies.
/// </summary>
public static class DataFormatDetector
{
    private static readonly Regex TomlSectionRegex = new(
        @"^\s*\[{1,2}\s*[A-Za-z0-9_.\-""']+\s*\]{1,2}\s*(?:#.*)?$",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex TomlKeyValueRegex = new(
        @"^\s*(?:[A-Za-z0-9_.\-]+|""[^""]*""|'[^']*')\s*=\s*.+$",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex YamlKeyValueRegex = new(
        @"^\s*(?:[A-Za-z0-9_.\-@]+|""[^""]*""|'[^']*')\s*:(?:\s+.*|\s*)$",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    public static DataFormat? DetectFromFileName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string ext = Path.GetExtension(filePath).Trim().ToLowerInvariant();
        return ext switch
        {
            ".json" or ".jsonc" or ".geojson" => DataFormat.Json,
            ".yaml" or ".yml" => DataFormat.Yaml,
            ".xml" or ".xsd" or ".xslt" or ".svg" or ".csproj" or ".props" or ".targets" or ".config" or ".xaml" => DataFormat.Xml,
            ".toml" => DataFormat.Toml,
            ".csv" => DataFormat.Csv,
            _ => null
        };
    }

    public static DataFormat Detect(string? content, string? fileName = null)
    {
        if (DetectFromFileName(fileName) is { } fromName)
        {
            return fromName;
        }

        return DetectFromContent(content);
    }

    public static DataFormat DetectFromContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return DataFormat.Json;
        }

        string trimmed = content.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0)
        {
            return DataFormat.Json;
        }

        // 1. JSON: starts with { or [ and parses cleanly as JSON (including comments / trailing commas).
        if (trimmed[0] == '{' || trimmed[0] == '[')
        {
            if (IsValidJson(trimmed))
            {
                return DataFormat.Json;
            }
        }

        // 2. XML: starts with '<' (processing instruction, comment, or element).
        if (trimmed[0] == '<' && trimmed.Contains('>'))
        {
            return DataFormat.Xml;
        }

        string[] lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int tomlSignals = 0;
        int yamlSignals = 0;
        int yamlListSignals = 0;
        int nonCommentLines = 0;
        bool hasYamlDocMarker = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            nonCommentLines++;

            if (line == "---" || line == "...")
            {
                hasYamlDocMarker = true;
                yamlSignals += 3;
                continue;
            }

            if (TomlSectionRegex.IsMatch(line))
            {
                tomlSignals += 3;
                continue;
            }

            if (TomlKeyValueRegex.IsMatch(line))
            {
                // Avoid misclassifying YAML lines containing '=' inside values (e.g., "url: https://a?b=c")
                int colonIdx = FindUnquotedChar(line, ':');
                int eqIdx = FindUnquotedChar(line, '=');
                if (eqIdx > 0 && (colonIdx < 0 || eqIdx < colonIdx))
                {
                    tomlSignals += 2;
                    continue;
                }
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line == "-")
            {
                yamlListSignals++;
                yamlSignals += 2;
                continue;
            }

            if (YamlKeyValueRegex.IsMatch(line))
            {
                int colonIdx = FindUnquotedChar(line, ':');
                if (colonIdx > 0)
                {
                    yamlSignals += 2;
                }
            }
        }

        if (hasYamlDocMarker)
        {
            return DataFormat.Yaml;
        }

        // 3. TOML vs YAML
        if (tomlSignals > 0 && tomlSignals >= yamlSignals)
        {
            return DataFormat.Toml;
        }

        // 4. CSV: >= 2 non-empty lines with consistent comma-separated column count (>= 2 columns),
        //    and not clearly YAML mappings/lists.
        if (LooksLikeCsv(trimmed) && yamlSignals == 0 && tomlSignals == 0)
        {
            return DataFormat.Csv;
        }

        if (yamlSignals > 0 || yamlListSignals > 0)
        {
            return DataFormat.Yaml;
        }

        // 5. Fallback: check CSV even if a value had a colon (e.g. timestamps "2026-01-01T10:00:00Z")
        if (LooksLikeCsv(trimmed))
        {
            return DataFormat.Csv;
        }

        // 6. Scalar JSON literal (string, number, bool, null)
        if (IsValidJson(trimmed))
        {
            return DataFormat.Json;
        }

        return DataFormat.Yaml;
    }

    private static bool IsValidJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool LooksLikeCsv(string text)
    {
        var rows = CsvCodec.ParseRawRows(text, maxRows: 8);
        if (rows.Count < 2)
        {
            return false;
        }

        int headerCols = rows[0].Count;
        if (headerCols < 2)
        {
            return false;
        }

        // Ensure header cells don't look like YAML key: value lines or JSON objects
        foreach (var headerCell in rows[0])
        {
            string h = headerCell.Value.Trim();
            if (h.Contains('{') || h.Contains('}') || h.Contains(": "))
            {
                return false;
            }
        }

        int matchingRows = 0;
        for (int i = 1; i < rows.Count; i++)
        {
            if (rows[i].Count == headerCols)
            {
                matchingRows++;
            }
        }

        return matchingRows >= Math.Max(1, (rows.Count - 1) / 2);
    }

    private static int FindUnquotedChar(string line, char target)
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
            else if (c == target && !inSingle && !inDouble)
            {
                return i;
            }
        }

        return -1;
    }
}

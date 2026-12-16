using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Utility helpers for formatting and inspecting JSON text.
/// </summary>
public static class JsonUtility
{
    /// <summary>
    /// Pretty-prints valid JSON text with 2-space indentation.
    /// </summary>
    public static string FormatJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("JSON input cannot be empty.", nameof(json));
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        using (var writer = new Utf8JsonWriter(stream, options))
        {
            doc.RootElement.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Counts the number of lines in a text string (returns 0 for empty string).
    /// </summary>
    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int count = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }
}

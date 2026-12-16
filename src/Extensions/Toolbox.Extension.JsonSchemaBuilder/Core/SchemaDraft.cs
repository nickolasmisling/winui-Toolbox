using System;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Supported JSON Schema specification drafts.
/// </summary>
public enum SchemaDraft
{
    Draft202012,
    Draft201909,
    Draft07
}

/// <summary>
/// Helpers for converting between <see cref="SchemaDraft"/> values, standard <c>$schema</c> URIs, and display labels.
/// </summary>
public static class SchemaDraftExtensions
{
    public const string Draft202012Uri = "https://json-schema.org/draft/2020-12/schema";
    public const string Draft201909Uri = "https://json-schema.org/draft/2019-09/schema";
    public const string Draft07Uri = "http://json-schema.org/draft-07/schema#";

    public static string GetSchemaUri(this SchemaDraft draft) => draft switch
    {
        SchemaDraft.Draft202012 => Draft202012Uri,
        SchemaDraft.Draft201909 => Draft201909Uri,
        SchemaDraft.Draft07 => Draft07Uri,
        _ => Draft202012Uri
    };

    public static string GetDisplayName(this SchemaDraft draft) => draft switch
    {
        SchemaDraft.Draft202012 => "Draft 2020-12",
        SchemaDraft.Draft201909 => "Draft 2019-09",
        SchemaDraft.Draft07 => "Draft-07",
        _ => "Draft 2020-12"
    };

    public static bool TryParseUri(string? uri, out SchemaDraft draft)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            draft = SchemaDraft.Draft202012;
            return false;
        }

        string normalized = uri.Trim().TrimEnd('#');

        if (normalized.Contains("2020-12", StringComparison.OrdinalIgnoreCase))
        {
            draft = SchemaDraft.Draft202012;
            return true;
        }

        if (normalized.Contains("2019-09", StringComparison.OrdinalIgnoreCase))
        {
            draft = SchemaDraft.Draft201909;
            return true;
        }

        if (normalized.Contains("draft-07", StringComparison.OrdinalIgnoreCase))
        {
            draft = SchemaDraft.Draft07;
            return true;
        }

        draft = SchemaDraft.Draft202012;
        return false;
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Target output languages supported by <see cref="SchemaCodeGenerator"/>.
/// </summary>
public enum CodegenLanguage
{
    CSharp,
    TypeScript,
    Zod,
    PythonPydantic
}

/// <summary>
/// Display and file-extension metadata for <see cref="CodegenLanguage"/>.
/// </summary>
public static class CodegenLanguageExtensions
{
    public static string GetDisplayName(this CodegenLanguage language) => language switch
    {
        CodegenLanguage.CSharp => "C# (System.Text.Json)",
        CodegenLanguage.TypeScript => "TypeScript Interfaces",
        CodegenLanguage.Zod => "Zod Schema (TypeScript)",
        CodegenLanguage.PythonPydantic => "Python (Pydantic v2)",
        _ => "C#"
    };

    public static string GetFileExtension(this CodegenLanguage language) => language switch
    {
        CodegenLanguage.CSharp => ".cs",
        CodegenLanguage.TypeScript => ".ts",
        CodegenLanguage.Zod => ".ts",
        CodegenLanguage.PythonPydantic => ".py",
        _ => ".txt"
    };

    public static string GetFileTypeLabel(this CodegenLanguage language) => language switch
    {
        CodegenLanguage.CSharp => "C# Source File",
        CodegenLanguage.TypeScript => "TypeScript File",
        CodegenLanguage.Zod => "TypeScript Zod Schema",
        CodegenLanguage.PythonPydantic => "Python File",
        _ => "Text File"
    };
}

/// <summary>
/// Options controlling code generation in <see cref="SchemaCodeGenerator"/>.
/// </summary>
public sealed class CodegenOptions
{
    public CodegenLanguage Language { get; set; } = CodegenLanguage.CSharp;
    public string? RootTypeName { get; set; }
    public string Namespace { get; set; } = "Generated.Schemas";
    public bool UseCSharpRecords { get; set; } = true;
}

/// <summary>
/// Converts a <see cref="SchemaNode"/> tree into clean, idiomatic code in C#, TypeScript, Zod, or Python Pydantic v2.
/// </summary>
public sealed class SchemaCodeGenerator
{
    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class",
        "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
        "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
        "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new",
        "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static",
        "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
    };

    private static readonly HashSet<string> PythonKeywords = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue",
        "def", "del", "elif", "else", "except", "finally", "for", "from", "global", "if", "import",
        "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield"
    };

    public string Generate(SchemaNode root, CodegenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        CodegenOptions opts = options ?? new CodegenOptions();
        string rootName = SanitizeTypeName(
            !string.IsNullOrWhiteSpace(opts.RootTypeName) ? opts.RootTypeName : root.Title,
            fallback: "RootSchema");

        return opts.Language switch
        {
            CodegenLanguage.CSharp => GenerateCSharp(root, rootName, opts),
            CodegenLanguage.TypeScript => GenerateTypeScript(root, rootName),
            CodegenLanguage.Zod => GenerateZod(root, rootName),
            CodegenLanguage.PythonPydantic => GeneratePythonPydantic(root, rootName),
            _ => GenerateCSharp(root, rootName, opts)
        };
    }

    // =========================================================================
    // 1. C# (System.Text.Json + DataAnnotations)
    // =========================================================================

    private static string GenerateCSharp(SchemaNode root, string rootName, CodegenOptions opts)
    {
        var typeDecls = new List<string>();
        var usedTypeNames = new HashSet<string>(StringComparer.Ordinal);
        var defTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);

        // Pre-allocate type names for $defs
        foreach (string defKey in root.Definitions.Keys)
        {
            defTypeNames[defKey] = AllocateUniqueName(SanitizeTypeName(defKey, "Definition"), usedTypeNames);
        }

        string rootTypeName = AllocateUniqueName(rootName, usedTypeNames);

        // Emit root type (or alias comment if primitive)
        if (string.Equals(root.Type, SchemaTypes.Object, StringComparison.Ordinal) && string.IsNullOrWhiteSpace(root.Ref))
        {
            EmitCSharpObject(root, rootTypeName, opts.UseCSharpRecords, typeDecls, usedTypeNames, defTypeNames);
        }
        else
        {
            string resolvedType = ResolveCSharpType(root, rootTypeName, opts.UseCSharpRecords, typeDecls, usedTypeNames, defTypeNames);
            string kind = opts.UseCSharpRecords ? "record" : "class";
            typeDecls.Add($"public sealed {kind} {rootTypeName}\n{{\n    public {resolvedType} Value {{ get; init; }}\n}}");
        }

        // Emit $defs object types
        foreach ((string defKey, SchemaNode defNode) in root.Definitions)
        {
            string defTypeName = defTypeNames[defKey];
            if (string.Equals(defNode.Type, SchemaTypes.Object, StringComparison.Ordinal) && string.IsNullOrWhiteSpace(defNode.Ref))
            {
                EmitCSharpObject(defNode, defTypeName, opts.UseCSharpRecords, typeDecls, usedTypeNames, defTypeNames);
            }
            else
            {
                string inner = ResolveCSharpType(defNode, defTypeName + "Value", opts.UseCSharpRecords, typeDecls, usedTypeNames, defTypeNames);
                string kind = opts.UseCSharpRecords ? "record" : "class";
                typeDecls.Add($"public sealed {kind} {defTypeName}\n{{\n    public {inner} Value {{ get; init; }}\n}}");
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.ComponentModel.DataAnnotations;");
        sb.AppendLine("using System.Text.Json.Serialization;");
        sb.AppendLine();
        sb.AppendLine($"namespace {SanitizeNamespace(opts.Namespace)};");
        sb.AppendLine();

        for (int i = 0; i < typeDecls.Count; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.AppendLine(typeDecls[i]);
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static void EmitCSharpObject(
        SchemaNode node,
        string typeName,
        bool useRecord,
        List<string> typeDecls,
        HashSet<string> usedTypeNames,
        Dictionary<string, string> defTypeNames)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            sb.AppendLine("/// <summary>");
            sb.AppendLine($"/// {EscapeXmlDoc(node.Description)}");
            sb.AppendLine("/// </summary>");
        }

        string keyword = useRecord ? "record" : "class";
        sb.AppendLine($"public sealed {keyword} {typeName}");
        sb.AppendLine("{");

        var usedPropNames = new HashSet<string>(StringComparer.Ordinal) { typeName };
        var nestedDecls = new List<string>();

        for (int i = 0; i < node.Properties.Count; i++)
        {
            SchemaNode prop = node.Properties[i];
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                continue;
            }

            if (i > 0) sb.AppendLine();

            string propIdentifier = AllocateUniqueName(SanitizeCSharpPropertyName(prop.Name), usedPropNames);
            string nestedHint = $"{typeName}{propIdentifier}";
            string csType = ResolveCSharpType(prop, nestedHint, useRecord, nestedDecls, usedTypeNames, defTypeNames);

            bool makeNullable = prop.Nullable || !prop.IsRequired;
            string declaredType = makeNullable && !csType.EndsWith("?", StringComparison.Ordinal) ? $"{csType}?" : csType;

            if (!string.IsNullOrWhiteSpace(prop.Description))
            {
                sb.AppendLine("    /// <summary>");
                sb.AppendLine($"    /// {EscapeXmlDoc(prop.Description)}");
                sb.AppendLine("    /// </summary>");
            }

            sb.AppendLine($"    [JsonPropertyName(\"{EscapeString(prop.Name)}\")]");

            if (prop.IsRequired && !prop.Nullable)
            {
                sb.AppendLine("    [Required]");
            }

            AppendCSharpDataAnnotations(sb, prop);

            string reqModifier = prop.IsRequired ? "required " : string.Empty;
            sb.AppendLine($"    public {reqModifier}{declaredType} {propIdentifier} {{ get; init; }}");
        }

        sb.Append('}');
        typeDecls.Add(sb.ToString());
        typeDecls.AddRange(nestedDecls);
    }

    private static void AppendCSharpDataAnnotations(StringBuilder sb, SchemaNode prop)
    {
        if (string.Equals(prop.Type, SchemaTypes.String, StringComparison.Ordinal))
        {
            if (string.Equals(prop.Format, SchemaFormats.Email, StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("    [EmailAddress]");
            }
            else if (string.Equals(prop.Format, SchemaFormats.Uri, StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("    [Url]");
            }

            if (prop.MinLength.HasValue && prop.MaxLength.HasValue)
            {
                sb.AppendLine($"    [StringLength({prop.MaxLength.Value}, MinimumLength = {prop.MinLength.Value})]");
            }
            else if (prop.MinLength.HasValue)
            {
                sb.AppendLine($"    [MinLength({prop.MinLength.Value})]");
            }
            else if (prop.MaxLength.HasValue)
            {
                sb.AppendLine($"    [MaxLength({prop.MaxLength.Value})]");
            }

            if (!string.IsNullOrEmpty(prop.Pattern))
            {
                sb.AppendLine($"    [RegularExpression(\"{EscapeString(prop.Pattern)}\")]");
            }
        }
        else if (string.Equals(prop.Type, SchemaTypes.Integer, StringComparison.Ordinal) ||
                 string.Equals(prop.Type, SchemaTypes.Number, StringComparison.Ordinal))
        {
            if (prop.Minimum.HasValue || prop.Maximum.HasValue)
            {
                string minStr = prop.Minimum.HasValue ? prop.Minimum.Value.ToString(CultureInfo.InvariantCulture) : "double.MinValue";
                string maxStr = prop.Maximum.HasValue ? prop.Maximum.Value.ToString(CultureInfo.InvariantCulture) : "double.MaxValue";
                sb.AppendLine($"    [Range({minStr}, {maxStr})]");
            }
        }

        if (prop.EnumValues.Count > 0)
        {
            IEnumerable<string> literals = prop.EnumValues.Select(v => FormatCSharpLiteral(v, prop.Type));
            sb.AppendLine($"    [AllowedValues({string.Join(", ", literals)})]");
        }
    }

    private static string ResolveCSharpType(
        SchemaNode node,
        string suggestedName,
        bool useRecord,
        List<string> typeDecls,
        HashSet<string> usedTypeNames,
        Dictionary<string, string> defTypeNames)
    {
        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            if (SchemaNode.TryExtractDefinitionName(node.Ref, out string defKey) &&
                defTypeNames.TryGetValue(defKey, out string? mapped))
            {
                return mapped;
            }
            return SanitizeTypeName(SchemaNode.GetShortRefName(node.Ref), "object");
        }

        switch (node.Type)
        {
            case SchemaTypes.Object:
                if (node.Properties.Count == 0)
                {
                    return "Dictionary<string, object?>";
                }
                string nestedName = AllocateUniqueName(SanitizeTypeName(node.Title ?? suggestedName, "NestedObject"), usedTypeNames);
                EmitCSharpObject(node, nestedName, useRecord, typeDecls, usedTypeNames, defTypeNames);
                return nestedName;

            case SchemaTypes.Array:
                if (node.Items is null)
                {
                    return "List<object?>";
                }
                string itemHint = Singularize(suggestedName) + "Item";
                string itemType = ResolveCSharpType(node.Items, itemHint, useRecord, typeDecls, usedTypeNames, defTypeNames);
                if (node.Items.Nullable && !itemType.EndsWith("?", StringComparison.Ordinal))
                {
                    itemType += "?";
                }
                return $"List<{itemType}>";

            case SchemaTypes.String:
                bool hasStringConstraints = node.MinLength.HasValue || node.MaxLength.HasValue ||
                                            !string.IsNullOrEmpty(node.Pattern) || node.EnumValues.Count > 0;
                if (!hasStringConstraints)
                {
                    return node.Format?.Trim().ToLowerInvariant() switch
                    {
                        SchemaFormats.Uuid => "Guid",
                        SchemaFormats.DateTime => "DateTimeOffset",
                        SchemaFormats.Date => "DateOnly",
                        _ => "string"
                    };
                }
                return "string";

            case SchemaTypes.Integer:
                return "long";

            case SchemaTypes.Number:
                return "double";

            case SchemaTypes.Boolean:
                return "bool";

            case SchemaTypes.Null:
                return "object?";

            default:
                return "object?";
        }
    }

    // =========================================================================
    // 2. TypeScript Interfaces
    // =========================================================================

    private static string GenerateTypeScript(SchemaNode root, string rootName)
    {
        var decls = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var defTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string defKey in root.Definitions.Keys)
        {
            defTypeNames[defKey] = AllocateUniqueName(SanitizeTypeName(defKey, "Definition"), usedNames);
        }

        string rootTypeName = AllocateUniqueName(rootName, usedNames);

        // Emit $defs first
        foreach ((string defKey, SchemaNode defNode) in root.Definitions)
        {
            EmitTypeScriptDeclaration(defNode, defTypeNames[defKey], decls, usedNames, defTypeNames);
        }

        // Emit root
        EmitTypeScriptDeclaration(root, rootTypeName, decls, usedNames, defTypeNames);

        return string.Join(Environment.NewLine + Environment.NewLine, decls) + Environment.NewLine;
    }

    private static void EmitTypeScriptDeclaration(
        SchemaNode node,
        string typeName,
        List<string> decls,
        HashSet<string> usedNames,
        Dictionary<string, string> defTypeNames)
    {
        if (string.Equals(node.Type, SchemaTypes.Object, StringComparison.Ordinal) &&
            string.IsNullOrWhiteSpace(node.Ref) &&
            node.Properties.Count > 0)
        {
            var nested = new List<string>();
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(node.Description))
            {
                sb.AppendLine($"/** {node.Description.Replace("*/", "* /", StringComparison.Ordinal)} */");
            }

            sb.AppendLine($"export interface {typeName} {{");
            foreach (SchemaNode prop in node.Properties)
            {
                if (string.IsNullOrWhiteSpace(prop.Name))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(prop.Description))
                {
                    sb.AppendLine($"  /** {prop.Description.Replace("*/", "* /", StringComparison.Ordinal)} */");
                }

                string key = FormatTsPropertyKey(prop.Name);
                string optionalMark = prop.IsRequired ? string.Empty : "?";
                string propType = ResolveTypeScriptType(prop, $"{typeName}{SanitizeTypeName(prop.Name, "Field")}", nested, usedNames, defTypeNames);
                sb.AppendLine($"  {key}{optionalMark}: {propType};");
            }

            if (node.AdditionalProperties == true)
            {
                sb.AppendLine("  [key: string]: unknown;");
            }

            sb.Append('}');
            decls.AddRange(nested);
            decls.Add(sb.ToString());
        }
        else
        {
            var nested = new List<string>();
            string tsType = ResolveTypeScriptType(node, typeName + "Item", nested, usedNames, defTypeNames);
            decls.AddRange(nested);
            decls.Add($"export type {typeName} = {tsType};");
        }
    }

    private static string ResolveTypeScriptType(
        SchemaNode node,
        string suggestedName,
        List<string> decls,
        HashSet<string> usedNames,
        Dictionary<string, string> defTypeNames)
    {
        string baseType;

        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            baseType = SchemaNode.TryExtractDefinitionName(node.Ref, out string defKey) &&
                       defTypeNames.TryGetValue(defKey, out string? mapped)
                ? mapped
                : SanitizeTypeName(SchemaNode.GetShortRefName(node.Ref), "unknown");
        }
        else if (node.EnumValues.Count > 0)
        {
            baseType = string.Join(" | ", node.EnumValues.Select(v => FormatTsLiteral(v, node.Type)));
        }
        else
        {
            switch (node.Type)
            {
                case SchemaTypes.Object:
                    if (node.Properties.Count == 0)
                    {
                        baseType = "Record<string, unknown>";
                    }
                    else
                    {
                        string nestedName = AllocateUniqueName(SanitizeTypeName(node.Title ?? suggestedName, "NestedObject"), usedNames);
                        EmitTypeScriptDeclaration(node, nestedName, decls, usedNames, defTypeNames);
                        baseType = nestedName;
                    }
                    break;

                case SchemaTypes.Array:
                    if (node.Items is null)
                    {
                        baseType = "unknown[]";
                    }
                    else
                    {
                        string itemType = ResolveTypeScriptType(node.Items, Singularize(suggestedName), decls, usedNames, defTypeNames);
                        baseType = itemType.Contains('|', StringComparison.Ordinal) ? $"({itemType})[]" : $"{itemType}[]";
                    }
                    break;

                case SchemaTypes.String:
                    baseType = "string";
                    break;

                case SchemaTypes.Integer:
                case SchemaTypes.Number:
                    baseType = "number";
                    break;

                case SchemaTypes.Boolean:
                    baseType = "boolean";
                    break;

                case SchemaTypes.Null:
                    return "null";

                default:
                    baseType = "unknown";
                    break;
            }
        }

        return node.Nullable ? $"{baseType} | null" : baseType;
    }

    // =========================================================================
    // 3. Zod Schema (TypeScript)
    // =========================================================================

    private static string GenerateZod(SchemaNode root, string rootName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("import { z } from \"zod\";");
        sb.AppendLine();

        var defVarNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string defKey in root.Definitions.Keys)
        {
            defVarNames[defKey] = $"{SanitizeTypeName(defKey, "Definition")}Schema";
        }

        // Emit $defs schemas first
        foreach ((string defKey, SchemaNode defNode) in root.Definitions)
        {
            string varName = defVarNames[defKey];
            string expr = BuildZodExpression(defNode, indent: 0, defVarNames, currentDefKey: defKey);
            sb.AppendLine($"export const {varName} = {expr};");
            sb.AppendLine();
        }

        string rootSchemaVar = $"{rootName}Schema";
        string rootExpr = BuildZodExpression(root, indent: 0, defVarNames, currentDefKey: null);
        sb.AppendLine($"export const {rootSchemaVar} = {rootExpr};");
        sb.AppendLine();
        sb.AppendLine($"export type {rootName} = z.infer<typeof {rootSchemaVar}>;");

        return sb.ToString();
    }

    private static string BuildZodExpression(
        SchemaNode node,
        int indent,
        Dictionary<string, string> defVarNames,
        string? currentDefKey)
    {
        string expr;

        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            if (SchemaNode.TryExtractDefinitionName(node.Ref, out string defKey) &&
                defVarNames.TryGetValue(defKey, out string? mappedVar))
            {
                expr = string.Equals(defKey, currentDefKey, StringComparison.Ordinal)
                    ? $"z.lazy(() => {mappedVar})"
                    : mappedVar;
            }
            else
            {
                expr = "z.unknown()";
            }
        }
        else if (node.EnumValues.Count > 0)
        {
            if (string.Equals(node.Type, SchemaTypes.String, StringComparison.Ordinal))
            {
                string items = string.Join(", ", node.EnumValues.Select(v => $"\"{EscapeString(v)}\""));
                expr = $"z.enum([{items}])";
            }
            else if (node.EnumValues.Count == 1)
            {
                expr = $"z.literal({FormatTsLiteral(node.EnumValues[0], node.Type)})";
            }
            else
            {
                string literals = string.Join(", ", node.EnumValues.Select(v => $"z.literal({FormatTsLiteral(v, node.Type)})"));
                expr = $"z.union([{literals}])";
            }
        }
        else
        {
            switch (node.Type)
            {
                case SchemaTypes.Object:
                    if (node.Properties.Count == 0)
                    {
                        expr = "z.record(z.unknown())";
                    }
                    else
                    {
                        string pad = new(' ', indent + 2);
                        string closePad = new(' ', indent);
                        var objSb = new StringBuilder();
                        objSb.AppendLine("z.object({");
                        foreach (SchemaNode prop in node.Properties)
                        {
                            if (string.IsNullOrWhiteSpace(prop.Name))
                            {
                                continue;
                            }

                            string key = FormatTsPropertyKey(prop.Name);
                            string propExpr = BuildZodExpression(prop, indent + 2, defVarNames, currentDefKey);
                            if (!prop.IsRequired)
                            {
                                propExpr += ".optional()";
                            }
                            objSb.AppendLine($"{pad}{key}: {propExpr},");
                        }
                        objSb.Append($"{closePad}}})");
                        if (node.AdditionalProperties == false)
                        {
                            objSb.Append(".strict()");
                        }
                        else if (node.AdditionalProperties == true)
                        {
                            objSb.Append(".passthrough()");
                        }
                        expr = objSb.ToString();
                    }
                    break;

                case SchemaTypes.Array:
                {
                    string itemExpr = node.Items is not null
                        ? BuildZodExpression(node.Items, indent, defVarNames, currentDefKey)
                        : "z.unknown()";
                    var arrSb = new StringBuilder($"z.array({itemExpr})");
                    if (node.MinItems.HasValue) arrSb.Append($".min({node.MinItems.Value})");
                    if (node.MaxItems.HasValue) arrSb.Append($".max({node.MaxItems.Value})");
                    expr = arrSb.ToString();
                    break;
                }

                case SchemaTypes.String:
                {
                    var strSb = new StringBuilder("z.string()");
                    switch (node.Format?.Trim().ToLowerInvariant())
                    {
                        case SchemaFormats.Email: strSb.Append(".email()"); break;
                        case SchemaFormats.Uuid: strSb.Append(".uuid()"); break;
                        case SchemaFormats.Uri: strSb.Append(".url()"); break;
                        case SchemaFormats.DateTime: strSb.Append(".datetime()"); break;
                        case SchemaFormats.Date: strSb.Append(".date()"); break;
                        case SchemaFormats.Ipv4: strSb.Append(".ip({ version: \"v4\" })"); break;
                        case SchemaFormats.Ipv6: strSb.Append(".ip({ version: \"v6\" })"); break;
                    }
                    if (node.MinLength.HasValue) strSb.Append($".min({node.MinLength.Value})");
                    if (node.MaxLength.HasValue) strSb.Append($".max({node.MaxLength.Value})");
                    if (!string.IsNullOrEmpty(node.Pattern))
                    {
                        strSb.Append($".regex(new RegExp(\"{EscapeString(node.Pattern)}\"))");
                    }
                    expr = strSb.ToString();
                    break;
                }

                case SchemaTypes.Integer:
                case SchemaTypes.Number:
                {
                    var numSb = new StringBuilder("z.number()");
                    if (string.Equals(node.Type, SchemaTypes.Integer, StringComparison.Ordinal))
                    {
                        numSb.Append(".int()");
                    }
                    if (node.Minimum.HasValue) numSb.Append($".min({node.Minimum.Value.ToString(CultureInfo.InvariantCulture)})");
                    if (node.Maximum.HasValue) numSb.Append($".max({node.Maximum.Value.ToString(CultureInfo.InvariantCulture)})");
                    if (node.MultipleOf.HasValue && node.MultipleOf.Value > 0)
                    {
                        numSb.Append($".multipleOf({node.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)})");
                    }
                    expr = numSb.ToString();
                    break;
                }

                case SchemaTypes.Boolean:
                    expr = "z.boolean()";
                    break;

                case SchemaTypes.Null:
                    return "z.null()";

                default:
                    expr = "z.unknown()";
                    break;
            }
        }

        if (node.Nullable && !string.Equals(node.Type, SchemaTypes.Null, StringComparison.Ordinal))
        {
            expr += ".nullable()";
        }

        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            expr += $".describe(\"{EscapeString(node.Description)}\")";
        }

        return expr;
    }

    // =========================================================================
    // 4. Python (Pydantic v2)
    // =========================================================================

    private static string GeneratePythonPydantic(SchemaNode root, string rootName)
    {
        var classDecls = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var defClassNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);

        foreach (string defKey in root.Definitions.Keys)
        {
            defClassNames[defKey] = AllocateUniqueName(SanitizeTypeName(defKey, "Definition"), usedNames);
        }

        string rootClassName = AllocateUniqueName(rootName, usedNames);

        // Emit $defs first
        foreach ((string defKey, SchemaNode defNode) in root.Definitions)
        {
            EmitPythonClass(defNode, defClassNames[defKey], classDecls, usedNames, defClassNames, imports);
        }

        // Emit root
        EmitPythonClass(root, rootClassName, classDecls, usedNames, defClassNames, imports);

        var sb = new StringBuilder();
        sb.AppendLine("from __future__ import annotations");
        sb.AppendLine();

        var datetimeImports = new List<string>();
        if (imports.Contains("date")) datetimeImports.Add("date");
        if (imports.Contains("datetime")) datetimeImports.Add("datetime");
        if (datetimeImports.Count > 0)
        {
            sb.AppendLine($"from datetime import {string.Join(", ", datetimeImports)}");
        }

        var typingImports = new List<string>();
        if (imports.Contains("Any")) typingImports.Add("Any");
        if (imports.Contains("Literal")) typingImports.Add("Literal");
        if (imports.Contains("Optional")) typingImports.Add("Optional");
        if (typingImports.Count > 0)
        {
            sb.AppendLine($"from typing import {string.Join(", ", typingImports)}");
        }

        if (imports.Contains("UUID"))
        {
            sb.AppendLine("from uuid import UUID");
        }

        var pydanticImports = new List<string> { "BaseModel" };
        if (imports.Contains("AnyUrl")) pydanticImports.Add("AnyUrl");
        if (imports.Contains("ConfigDict")) pydanticImports.Add("ConfigDict");
        if (imports.Contains("EmailStr")) pydanticImports.Add("EmailStr");
        if (imports.Contains("Field")) pydanticImports.Add("Field");
        pydanticImports.Sort(StringComparer.Ordinal);
        sb.AppendLine($"from pydantic import {string.Join(", ", pydanticImports)}");
        sb.AppendLine();
        sb.AppendLine();

        sb.Append(string.Join(Environment.NewLine + Environment.NewLine + Environment.NewLine, classDecls));
        sb.AppendLine();
        return sb.ToString();
    }

    private static void EmitPythonClass(
        SchemaNode node,
        string className,
        List<string> classDecls,
        HashSet<string> usedNames,
        Dictionary<string, string> defClassNames,
        HashSet<string> imports)
    {
        var nested = new List<string>();
        var sb = new StringBuilder();
        sb.AppendLine($"class {className}(BaseModel):");

        if (!string.IsNullOrWhiteSpace(node.Description))
        {
            sb.AppendLine($"    \"\"\"{node.Description.Replace("\"\"\"", "\\\"\\\"\\\"", StringComparison.Ordinal)}\"\"\"");
        }

        bool wroteBody = false;
        if (node.AdditionalProperties == false)
        {
            imports.Add("ConfigDict");
            sb.AppendLine("    model_config = ConfigDict(extra=\"forbid\", populate_by_name=True)");
            wroteBody = true;
        }

        if (!string.Equals(node.Type, SchemaTypes.Object, StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(node.Ref))
        {
            string pyType = ResolvePythonType(node, className + "Value", nested, usedNames, defClassNames, imports);
            sb.AppendLine($"    value: {pyType}");
            classDecls.AddRange(nested);
            classDecls.Add(sb.ToString().TrimEnd());
            return;
        }

        var usedFieldNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (SchemaNode prop in node.Properties)
        {
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                continue;
            }

            wroteBody = true;
            string fieldName = AllocateUniqueName(ToSnakeCase(prop.Name), usedFieldNames);
            string baseType = ResolvePythonType(prop, $"{className}{SanitizeTypeName(prop.Name, "Item")}", nested, usedNames, defClassNames, imports);

            bool isOpt = !prop.IsRequired || prop.Nullable;
            string declaredType = baseType;
            if (isOpt && !string.Equals(baseType, "None", StringComparison.Ordinal))
            {
                imports.Add("Optional");
                declaredType = $"Optional[{baseType}]";
            }

            var fieldArgs = new List<string>();
            if (!prop.IsRequired)
            {
                fieldArgs.Add("default=None");
            }
            else if (prop.Nullable)
            {
                fieldArgs.Add("default=None");
            }

            if (!string.Equals(fieldName, prop.Name, StringComparison.Ordinal))
            {
                fieldArgs.Add($"alias=\"{EscapeString(prop.Name)}\"");
            }

            if (string.Equals(prop.Type, SchemaTypes.String, StringComparison.Ordinal))
            {
                if (prop.MinLength.HasValue) fieldArgs.Add($"min_length={prop.MinLength.Value}");
                if (prop.MaxLength.HasValue) fieldArgs.Add($"max_length={prop.MaxLength.Value}");
                if (!string.IsNullOrEmpty(prop.Pattern)) fieldArgs.Add($"pattern=r\"{prop.Pattern.Replace("\"", "\\\"", StringComparison.Ordinal)}\"");
            }
            else if (string.Equals(prop.Type, SchemaTypes.Integer, StringComparison.Ordinal) ||
                     string.Equals(prop.Type, SchemaTypes.Number, StringComparison.Ordinal))
            {
                if (prop.Minimum.HasValue) fieldArgs.Add($"ge={prop.Minimum.Value.ToString(CultureInfo.InvariantCulture)}");
                if (prop.Maximum.HasValue) fieldArgs.Add($"le={prop.Maximum.Value.ToString(CultureInfo.InvariantCulture)}");
                if (prop.MultipleOf.HasValue && prop.MultipleOf.Value > 0)
                {
                    fieldArgs.Add($"multiple_of={prop.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)}");
                }
            }
            else if (string.Equals(prop.Type, SchemaTypes.Array, StringComparison.Ordinal))
            {
                if (prop.MinItems.HasValue) fieldArgs.Add($"min_length={prop.MinItems.Value}");
                if (prop.MaxItems.HasValue) fieldArgs.Add($"max_length={prop.MaxItems.Value}");
            }

            if (!string.IsNullOrWhiteSpace(prop.Description))
            {
                fieldArgs.Add($"description=\"{EscapeString(prop.Description)}\"");
            }

            if (fieldArgs.Count > 0)
            {
                imports.Add("Field");
                sb.AppendLine($"    {fieldName}: {declaredType} = Field({string.Join(", ", fieldArgs)})");
            }
            else if (isOpt)
            {
                sb.AppendLine($"    {fieldName}: {declaredType} = None");
            }
            else
            {
                sb.AppendLine($"    {fieldName}: {declaredType}");
            }
        }

        if (!wroteBody)
        {
            sb.AppendLine("    pass");
        }

        classDecls.AddRange(nested);
        classDecls.Add(sb.ToString().TrimEnd());
    }

    private static string ResolvePythonType(
        SchemaNode node,
        string suggestedName,
        List<string> classDecls,
        HashSet<string> usedNames,
        Dictionary<string, string> defClassNames,
        HashSet<string> imports)
    {
        if (!string.IsNullOrWhiteSpace(node.Ref))
        {
            return SchemaNode.TryExtractDefinitionName(node.Ref, out string defKey) &&
                   defClassNames.TryGetValue(defKey, out string? mapped)
                ? mapped
                : SanitizeTypeName(SchemaNode.GetShortRefName(node.Ref), "Any");
        }

        if (node.EnumValues.Count > 0)
        {
            imports.Add("Literal");
            string literals = string.Join(", ", node.EnumValues.Select(v => FormatPythonLiteral(v, node.Type)));
            return $"Literal[{literals}]";
        }

        switch (node.Type)
        {
            case SchemaTypes.Object:
                if (node.Properties.Count == 0)
                {
                    imports.Add("Any");
                    return "dict[str, Any]";
                }
                string nestedName = AllocateUniqueName(SanitizeTypeName(node.Title ?? suggestedName, "NestedModel"), usedNames);
                EmitPythonClass(node, nestedName, classDecls, usedNames, defClassNames, imports);
                return nestedName;

            case SchemaTypes.Array:
                if (node.Items is null)
                {
                    imports.Add("Any");
                    return "list[Any]";
                }
                string itemType = ResolvePythonType(node.Items, Singularize(suggestedName), classDecls, usedNames, defClassNames, imports);
                if (node.Items.Nullable && !string.Equals(itemType, "None", StringComparison.Ordinal))
                {
                    imports.Add("Optional");
                    itemType = $"Optional[{itemType}]";
                }
                return $"list[{itemType}]";

            case SchemaTypes.String:
                switch (node.Format?.Trim().ToLowerInvariant())
                {
                    case SchemaFormats.Email:
                        imports.Add("EmailStr");
                        return "EmailStr";
                    case SchemaFormats.Uri:
                        imports.Add("AnyUrl");
                        return "AnyUrl";
                    case SchemaFormats.Uuid:
                        imports.Add("UUID");
                        return "UUID";
                    case SchemaFormats.DateTime:
                        imports.Add("datetime");
                        return "datetime";
                    case SchemaFormats.Date:
                        imports.Add("date");
                        return "date";
                    default:
                        return "str";
                }

            case SchemaTypes.Integer:
                return "int";

            case SchemaTypes.Number:
                return "float";

            case SchemaTypes.Boolean:
                return "bool";

            case SchemaTypes.Null:
                return "None";

            default:
                imports.Add("Any");
                return "Any";
        }
    }

    // =========================================================================
    // Identifier & Literal Helpers
    // =========================================================================

    private static string SanitizeTypeName(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var parts = SplitWords(raw);
        if (parts.Count == 0)
        {
            return fallback;
        }

        var sb = new StringBuilder();
        foreach (string part in parts)
        {
            if (part.Length == 0) continue;
            sb.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1) sb.Append(part[1..]);
        }

        string result = sb.ToString();
        if (result.Length == 0 || char.IsDigit(result[0]))
        {
            result = "_" + result;
        }

        return CSharpKeywords.Contains(result) ? result + "Model" : result;
    }

    private static string SanitizeCSharpPropertyName(string raw)
    {
        string pascal = SanitizeTypeName(raw, "Property");
        return CSharpKeywords.Contains(pascal) ? "@" + pascal : pascal;
    }

    private static string SanitizeNamespace(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns))
        {
            return "Generated.Schemas";
        }

        string[] segments = ns.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var clean = segments.Select(s => SanitizeTypeName(s, "Schema")).ToList();
        return clean.Count == 0 ? "Generated.Schemas" : string.Join(".", clean);
    }

    private static string ToSnakeCase(string raw)
    {
        var words = SplitWords(raw);
        if (words.Count == 0)
        {
            return "field";
        }

        string snake = string.Join("_", words.Select(w => w.ToLowerInvariant()));
        if (char.IsDigit(snake[0]))
        {
            snake = "field_" + snake;
        }

        return PythonKeywords.Contains(snake) ? snake + "_" : snake;
    }

    private static List<string> SplitWords(string raw)
    {
        var words = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (current.Length > 0 && char.IsUpper(c) &&
                (char.IsLower(raw[i - 1]) || (i + 1 < raw.Length && char.IsLower(raw[i + 1]) && char.IsUpper(raw[i - 1]))))
            {
                words.Add(current.ToString());
                current.Clear();
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static string Singularize(string name)
    {
        if (name.Length > 3 && name.EndsWith("ies", StringComparison.Ordinal))
        {
            return name[..^3] + "y";
        }
        if (name.Length > 2 && name.EndsWith("s", StringComparison.Ordinal) && !name.EndsWith("ss", StringComparison.Ordinal))
        {
            return name[..^1];
        }
        return name;
    }

    private static string AllocateUniqueName(string candidate, HashSet<string> used)
    {
        if (used.Add(candidate))
        {
            return candidate;
        }

        int suffix = 2;
        while (!used.Add($"{candidate}{suffix}"))
        {
            suffix++;
        }
        return $"{candidate}{suffix}";
    }

    private static string FormatTsPropertyKey(string key)
    {
        bool validIdent = key.Length > 0 &&
                          (char.IsLetter(key[0]) || key[0] == '_' || key[0] == '$') &&
                          key.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$');
        return validIdent ? key : $"\"{EscapeString(key)}\"";
    }

    private static string FormatCSharpLiteral(string raw, string schemaType) => schemaType switch
    {
        SchemaTypes.Integer or SchemaTypes.Number when double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => raw,
        SchemaTypes.Boolean when bool.TryParse(raw, out bool b) => b ? "true" : "false",
        _ => $"\"{EscapeString(raw)}\""
    };

    private static string FormatTsLiteral(string raw, string schemaType) => schemaType switch
    {
        SchemaTypes.Integer or SchemaTypes.Number when double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => raw,
        SchemaTypes.Boolean when bool.TryParse(raw, out bool b) => b ? "true" : "false",
        SchemaTypes.Null => "null",
        _ => $"\"{EscapeString(raw)}\""
    };

    private static string FormatPythonLiteral(string raw, string schemaType) => schemaType switch
    {
        SchemaTypes.Integer or SchemaTypes.Number when double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => raw,
        SchemaTypes.Boolean when bool.TryParse(raw, out bool b) => b ? "True" : "False",
        SchemaTypes.Null => "None",
        _ => $"\"{EscapeString(raw)}\""
    };

    private static string EscapeString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal)
             .Replace("\r", "\\r", StringComparison.Ordinal)
             .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string EscapeXmlDoc(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
             .Replace("<", "&lt;", StringComparison.Ordinal)
             .Replace(">", "&gt;", StringComparison.Ordinal)
             .Replace("\r", " ", StringComparison.Ordinal)
             .Replace("\n", " ", StringComparison.Ordinal);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Fast, deterministic code completion combining language keywords, built-in symbols,
/// and identifiers tokenized from the current document.
/// </summary>
public sealed class CompletionEngine
{
    private static readonly Regex StandardIdentifierRegex = new(
        @"\b[A-Za-z_][A-Za-z0-9_]{1,64}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PowerShellIdentifierRegex = new(
        @"(?:\$[A-Za-z_][A-Za-z0-9_]{0,64}|\b[A-Za-z][A-Za-z0-9_]*(?:-[A-Za-z][A-Za-z0-9_]*)+\b|\b[A-Za-z_][A-Za-z0-9_]{1,64}\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly IReadOnlyDictionary<CodeLanguage, CompletionItem[]> KeywordsByLanguage =
        new Dictionary<CodeLanguage, CompletionItem[]>
        {
            [CodeLanguage.CSharp] = MakeItems(CompletionKind.Keyword, "C# keyword",
                "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch",
                "char", "checked", "class", "const", "continue", "decimal", "default", "delegate",
                "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
                "fixed", "float", "for", "foreach", "get", "goto", "if", "implicit", "in", "init",
                "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "not",
                "null", "object", "operator", "or", "out", "override", "params", "partial", "private",
                "protected", "public", "readonly", "record", "ref", "required", "return", "sbyte",
                "sealed", "set", "short", "sizeof", "stackalloc", "static", "string", "struct",
                "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
                "unsafe", "ushort", "using", "var", "virtual", "void", "volatile", "when", "where",
                "while", "with", "yield"),

            [CodeLanguage.Python] = MakeItems(CompletionKind.Keyword, "Python keyword",
                "False", "None", "True", "and", "as", "assert", "async", "await", "break", "case",
                "class", "continue", "def", "del", "elif", "else", "except", "finally", "for", "from",
                "global", "if", "import", "in", "is", "lambda", "match", "nonlocal", "not", "or",
                "pass", "raise", "return", "self", "try", "while", "with", "yield"),

            [CodeLanguage.JavaScript] = MakeItems(CompletionKind.Keyword, "JavaScript keyword",
                "as", "async", "await", "break", "case", "catch", "class", "const", "continue",
                "debugger", "default", "delete", "do", "else", "export", "extends", "false",
                "finally", "for", "from", "function", "if", "import", "in", "instanceof", "let",
                "new", "null", "of", "return", "static", "super", "switch", "this", "throw", "true",
                "try", "typeof", "undefined", "var", "void", "while", "with", "yield"),

            [CodeLanguage.PowerShell] = MakeItems(CompletionKind.Keyword, "PowerShell keyword",
                "begin", "break", "catch", "class", "continue", "data", "do", "dynamicparam", "else",
                "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from",
                "function", "hidden", "if", "in", "param", "process", "return", "static", "switch",
                "throw", "trap", "try", "until", "using", "while", "$true", "$false", "$null", "$_",
                "$PSItem", "$PSScriptRoot", "$PSVersionTable"),

            [CodeLanguage.Json] = MakeItems(CompletionKind.Keyword, "JSON literal",
                "true", "false", "null"),

            [CodeLanguage.Xml] = MakeItems(CompletionKind.Keyword, "XML syntax",
                "xml", "version", "encoding", "xmlns", "Project", "PropertyGroup", "ItemGroup",
                "PackageReference", "Include", "Version", "Target", "Condition"),

            [CodeLanguage.Sql] = MakeItems(CompletionKind.Keyword, "SQL keyword",
                "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE",
                "CREATE", "TABLE", "ALTER", "DROP", "INDEX", "VIEW", "JOIN", "INNER", "LEFT", "RIGHT",
                "OUTER", "ON", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "LIMIT", "OFFSET",
                "DISTINCT", "AS", "AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "BETWEEN", "CASE",
                "WHEN", "THEN", "ELSE", "END", "UNION", "ALL", "EXISTS", "PRIMARY", "KEY", "FOREIGN",
                "REFERENCES", "BEGIN", "COMMIT", "ROLLBACK", "TRANSACTION", "WITH"),

            [CodeLanguage.PlainText] = Array.Empty<CompletionItem>()
        };

    private static readonly IReadOnlyDictionary<CodeLanguage, CompletionItem[]> BuiltInsByLanguage =
        new Dictionary<CodeLanguage, CompletionItem[]>
        {
            [CodeLanguage.CSharp] = MakeItems(CompletionKind.BuiltIn, ".NET built-in",
                "ArgumentNullException", "CancellationToken", "Console", "DateTime", "DateTimeOffset",
                "Dictionary", "Directory", "Enumerable", "Environment", "Exception", "File", "Guid",
                "HashSet", "IEnumerable", "IReadOnlyDictionary", "IReadOnlyList", "JsonSerializer",
                "List", "Math", "Path", "Process", "Regex", "StringBuilder", "StringComparer",
                "StringComparison", "Task", "TimeSpan", "Uri", "ValueTask", "XDocument",
                "Console.WriteLine", "File.ReadAllTextAsync", "Task.WhenAll", "ArgumentNullException.ThrowIfNull"),

            [CodeLanguage.Python] = MakeItems(CompletionKind.BuiltIn, "Python built-in",
                "abs", "all", "any", "bool", "bytes", "callable", "classmethod", "dict", "dir",
                "enumerate", "eval", "filter", "float", "format", "frozenset", "getattr", "hasattr",
                "hash", "id", "input", "int", "isinstance", "issubclass", "iter", "len", "list",
                "map", "max", "min", "next", "object", "open", "ord", "pathlib", "pow", "print",
                "property", "range", "repr", "reversed", "round", "set", "setattr", "slice", "sorted",
                "staticmethod", "str", "sum", "super", "tuple", "type", "unittest", "vars", "zip",
                "json.dumps", "json.loads", "unittest.TestCase"),

            [CodeLanguage.JavaScript] = MakeItems(CompletionKind.BuiltIn, "JavaScript / Node built-in",
                "Array", "Boolean", "Buffer", "Date", "Error", "JSON", "Map", "Math", "Number",
                "Object", "Promise", "RegExp", "Set", "String", "Symbol", "URL", "clearInterval",
                "clearTimeout", "console", "console.error", "console.log", "console.warn", "crypto",
                "decodeURIComponent", "encodeURIComponent", "fetch", "fs", "globalThis", "isNaN",
                "JSON.parse", "JSON.stringify", "module.exports", "parseFloat", "parseInt", "path",
                "process", "process.argv", "process.env", "Promise.all", "require", "setInterval",
                "setTimeout"),

            [CodeLanguage.PowerShell] = MakeItems(CompletionKind.BuiltIn, "PowerShell cmdlet",
                "ConvertFrom-Json", "ConvertTo-Json", "Copy-Item", "ForEach-Object", "Format-Table",
                "Get-ChildItem", "Get-Command", "Get-Content", "Get-Date", "Get-Item", "Get-Location",
                "Get-Process", "Get-Service", "Invoke-RestMethod", "Invoke-WebRequest", "Join-Path",
                "Measure-Object", "Move-Item", "New-Item", "New-Object", "Out-File", "Out-String",
                "Remove-Item", "Resolve-Path", "Select-Object", "Select-String", "Set-Content",
                "Set-Location", "Sort-Object", "Split-Path", "Start-Process", "Stop-Process",
                "Test-Path", "Where-Object", "Write-Error", "Write-Host", "Write-Output",
                "Write-Warning"),

            [CodeLanguage.Json] = MakeItems(CompletionKind.BuiltIn, "JSON common key",
                "name", "version", "description", "enabled", "timeout", "settings", "items", "id"),

            [CodeLanguage.Xml] = MakeItems(CompletionKind.BuiltIn, "XML common element",
                "TargetFramework", "Nullable", "ImplicitUsings", "ProjectReference", "CopyToOutputDirectory"),

            [CodeLanguage.Sql] = MakeItems(CompletionKind.BuiltIn, "SQL function",
                "AVG", "CAST", "COALESCE", "CONCAT", "COUNT", "CURRENT_TIMESTAMP", "LOWER", "MAX",
                "MIN", "NULLIF", "REPLACE", "ROUND", "ROW_NUMBER", "SUBSTR", "SUM", "TRIM", "UPPER"),

            [CodeLanguage.PlainText] = Array.Empty<CompletionItem>()
        };

    /// <summary>
    /// Extracts the current identifier prefix directly before the caret position.
    /// </summary>
    public CompletionContext ExtractContext(string text, int caretIndex, CodeLanguage language)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new CompletionContext(string.Empty, 0, 0);
        }

        int clampedCaret = Math.Clamp(caretIndex, 0, text.Length);
        int start = clampedCaret;
        while (start > 0 && IsPrefixChar(text[start - 1], language))
        {
            start--;
        }

        // For PowerShell, avoid leading '-' alone being treated as an identifier prefix.
        if (language == CodeLanguage.PowerShell)
        {
            while (start < clampedCaret && text[start] == '-')
            {
                start++;
            }
        }

        int length = clampedCaret - start;
        string prefix = length > 0 ? text.Substring(start, length) : string.Empty;
        return new CompletionContext(prefix, start, length);
    }

    /// <summary>
    /// Computes deterministically ranked completions for the current caret context.
    /// </summary>
    public IReadOnlyList<CompletionItem> GetCompletions(
        string documentText,
        int caretIndex,
        CodeLanguage language,
        int maxResults = 25)
    {
        CompletionContext context = ExtractContext(documentText ?? string.Empty, caretIndex, language);
        return GetCompletionsForPrefix(documentText ?? string.Empty, context.Prefix, language, maxResults, context);
    }

    /// <summary>
    /// Computes deterministically ranked completions for an explicit prefix string.
    /// </summary>
    public IReadOnlyList<CompletionItem> GetCompletionsForPrefix(
        string documentText,
        string prefix,
        CodeLanguage language,
        int maxResults = 25,
        CompletionContext? activeSpan = null)
    {
        if (maxResults <= 0)
        {
            return Array.Empty<CompletionItem>();
        }

        string safeText = documentText ?? string.Empty;
        string safePrefix = prefix ?? string.Empty;

        var candidates = new Dictionary<string, CompletionItem>(StringComparer.Ordinal);

        if (KeywordsByLanguage.TryGetValue(language, out CompletionItem[]? keywords))
        {
            foreach (CompletionItem item in keywords)
            {
                candidates.TryAdd(item.Text, item);
            }
        }

        if (BuiltInsByLanguage.TryGetValue(language, out CompletionItem[]? builtIns))
        {
            foreach (CompletionItem item in builtIns)
            {
                candidates.TryAdd(item.Text, item);
            }
        }

        // Tokenize identifiers from document, ignoring the exact incomplete token currently under the caret
        Regex tokenRegex = language == CodeLanguage.PowerShell ? PowerShellIdentifierRegex : StandardIdentifierRegex;
        foreach (Match match in tokenRegex.Matches(safeText))
        {
            if (activeSpan is { ReplaceLength: > 0 } span &&
                match.Index == span.ReplaceStart &&
                match.Length == span.ReplaceLength)
            {
                continue;
            }

            string token = match.Value;
            if (token.Length < 2)
            {
                continue;
            }

            candidates.TryAdd(token, new CompletionItem(token, CompletionKind.DocumentWord, "Document identifier"));
        }

        IEnumerable<CompletionItem> filtered = candidates.Values;
        if (!string.IsNullOrEmpty(safePrefix))
        {
            filtered = filtered.Where(c => c.Text.StartsWith(safePrefix, StringComparison.OrdinalIgnoreCase));
        }

        return filtered
            .OrderBy(c => GetExactPrefixRank(c.Text, safePrefix))
            .ThenBy(c => GetKindRank(c.Kind))
            .ThenBy(c => c.Text.Length)
            .ThenBy(c => c.Text, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Text, StringComparer.Ordinal)
            .Take(maxResults)
            .ToList();
    }

    /// <summary>
    /// Applies a selected completion item at the given caret index and returns updated text + caret.
    /// </summary>
    public (string UpdatedText, int UpdatedCaretIndex) ApplyCompletion(
        string text,
        int caretIndex,
        CodeLanguage language,
        string completionText)
    {
        string safeText = text ?? string.Empty;
        CompletionContext ctx = ExtractContext(safeText, caretIndex, language);

        string before = safeText[..ctx.ReplaceStart];
        string after = safeText[(ctx.ReplaceStart + ctx.ReplaceLength)..];
        string updated = string.Concat(before, completionText, after);
        return (updated, before.Length + completionText.Length);
    }

    private static int GetExactPrefixRank(string candidate, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return 0;
        }

        // Exact case-sensitive prefix match receives highest boost (rank 0),
        // followed by case-insensitive prefix match (rank 1).
        return candidate.StartsWith(prefix, StringComparison.Ordinal) ? 0 : 1;
    }

    private static int GetKindRank(CompletionKind kind) => kind switch
    {
        CompletionKind.Keyword => 0,
        CompletionKind.BuiltIn => 1,
        CompletionKind.DocumentWord => 2,
        _ => 3
    };

    private static bool IsPrefixChar(char c, CodeLanguage language)
    {
        if (char.IsLetterOrDigit(c) || c == '_')
        {
            return true;
        }

        if (language == CodeLanguage.PowerShell && (c == '-' || c == '$'))
        {
            return true;
        }

        return false;
    }

    private static CompletionItem[] MakeItems(CompletionKind kind, string detail, params string[] words)
    {
        var items = new CompletionItem[words.Length];
        for (int i = 0; i < words.Length; i++)
        {
            items[i] = new CompletionItem(words[i], kind, detail);
        }
        return items;
    }
}

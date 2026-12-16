using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Pure-C# static &amp; structural diagnostics analyzer (balanced delimiters tracking strings/comments,
/// strict JSON/XML parsers with exact line/column, TODO/FIXME/HACK notes, trailing whitespace &amp;
/// mixed-indentation warnings, plus optional external python -m py_compile validation).
/// Every report is stamped with a SHA-256 source hash so callers reject stale results cleanly.
/// </summary>
public sealed class CodeDiagnosticsService
{
    private const int MaxTrailingWhitespaceWarnings = 40;

    private static readonly Regex AnnotationRegex = new(
        @"\b(?<tag>TODO|FIXME|HACK)\b(?<rest>.*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PyCompileLineRegex = new(
        @"line\s+(?<line>\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ComputeSourceHash(string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static bool IsReportCurrent(DiagnosticsReport? report, string currentContent) =>
        report is not null &&
        string.Equals(report.SourceHash, ComputeSourceHash(currentContent ?? string.Empty), StringComparison.Ordinal);

    public DiagnosticsReport Analyze(string content, CodeLanguage language)
    {
        string safeContent = content ?? string.Empty;
        string hash = ComputeSourceHash(safeContent);
        var items = new List<DiagnosticItem>();

        if (language == CodeLanguage.Json)
        {
            AnalyzeJson(safeContent, items);
        }
        else if (language == CodeLanguage.Xml)
        {
            AnalyzeXml(safeContent, items);
        }

        if (language is not CodeLanguage.PlainText and not CodeLanguage.Xml)
        {
            AnalyzeBalancedDelimiters(safeContent, language, items);
        }

        AnalyzeAnnotationsAndFormatting(safeContent, language, items);

        return BuildReport(hash, language, items);
    }

    public async Task<DiagnosticsReport> AnalyzeAsync(
        string content,
        CodeLanguage language,
        bool enableExternalTools = false,
        CancellationToken cancellationToken = default)
    {
        string safeContent = content ?? string.Empty;
        DiagnosticsReport baseReport = Analyze(safeContent, language);

        if (!enableExternalTools || language != CodeLanguage.Python || string.IsNullOrWhiteSpace(safeContent))
        {
            return baseReport;
        }

        IReadOnlyList<DiagnosticItem> externalItems = await TryRunPythonCompileCheckAsync(safeContent, cancellationToken);
        if (externalItems.Count == 0)
        {
            return baseReport;
        }

        var merged = new List<DiagnosticItem>(baseReport.Items.Count + externalItems.Count);
        merged.AddRange(baseReport.Items);
        merged.AddRange(externalItems);
        return BuildReport(baseReport.SourceHash, language, merged);
    }

    private static DiagnosticsReport BuildReport(string hash, CodeLanguage language, List<DiagnosticItem> items)
    {
        items.Sort((a, b) =>
        {
            int sev = a.Severity.CompareTo(b.Severity);
            if (sev != 0) return sev;
            int line = a.Line.CompareTo(b.Line);
            if (line != 0) return line;
            return a.Column.CompareTo(b.Column);
        });

        int errors = 0, warnings = 0, infos = 0;
        foreach (DiagnosticItem item in items)
        {
            switch (item.Severity)
            {
                case DiagnosticSeverity.Error: errors++; break;
                case DiagnosticSeverity.Warning: warnings++; break;
                case DiagnosticSeverity.Info: infos++; break;
            }
        }

        return new DiagnosticsReport(hash, language, items, errors, warnings, infos, DateTimeOffset.UtcNow);
    }

    private static void AnalyzeJson(string content, List<DiagnosticItem> items)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException ex)
        {
            int line = ex.LineNumber.HasValue ? (int)ex.LineNumber.Value + 1 : 1;
            int col = ex.BytePositionInLine.HasValue ? (int)ex.BytePositionInLine.Value + 1 : 1;
            string cleanMessage = ex.Message;
            int lineInfoIdx = cleanMessage.IndexOf(" LineNumber:", StringComparison.Ordinal);
            if (lineInfoIdx > 0)
            {
                cleanMessage = cleanMessage[..lineInfoIdx].TrimEnd('.');
            }

            items.Add(new DiagnosticItem(
                DiagnosticSeverity.Error,
                Math.Max(1, line),
                Math.Max(1, col),
                "JSON001",
                cleanMessage,
                "JsonParser"));
        }
    }

    private static void AnalyzeXml(string content, List<DiagnosticItem> items)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        try
        {
            _ = XDocument.Parse(content, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            items.Add(new DiagnosticItem(
                DiagnosticSeverity.Error,
                Math.Max(1, ex.LineNumber),
                Math.Max(1, ex.LinePosition),
                "XML001",
                ex.Message,
                "XmlParser"));
        }
    }

    private static void AnalyzeBalancedDelimiters(string content, CodeLanguage language, List<DiagnosticItem> items)
    {
        bool supportsSlashComments = language is CodeLanguage.CSharp or CodeLanguage.JavaScript;
        bool supportsHashComments = language is CodeLanguage.Python or CodeLanguage.PowerShell;
        bool supportsDashComments = language is CodeLanguage.Sql;
        bool supportsBlockSlashComments = language is CodeLanguage.CSharp or CodeLanguage.JavaScript or CodeLanguage.Sql;
        bool supportsPowerShellBlockComments = language == CodeLanguage.PowerShell;
        bool supportsBacktickTemplate = language == CodeLanguage.JavaScript;
        bool supportsTripleQuotes = language == CodeLanguage.Python;
        bool supportsSingleQuotes = language is not CodeLanguage.Json;
        bool supportsCSharpVerbatim = language == CodeLanguage.CSharp;

        var stack = new Stack<(char OpenChar, int Line, int Col)>();
        int line = 1;
        int col = 1;
        int len = content.Length;

        int i = 0;
        while (i < len)
        {
            char c = content[i];
            char next = i + 1 < len ? content[i + 1] : '\0';

            if (c == '\r')
            {
                if (next == '\n') i++;
                line++;
                col = 1;
                i++;
                continue;
            }

            if (c == '\n')
            {
                line++;
                col = 1;
                i++;
                continue;
            }

            // Line comments
            if ((supportsSlashComments && c == '/' && next == '/') ||
                (supportsHashComments && c == '#') ||
                (supportsDashComments && c == '-' && next == '-'))
            {
                while (i < len && content[i] != '\n' && content[i] != '\r')
                {
                    i++;
                    col++;
                }
                continue;
            }

            // Block comments /* ... */
            if (supportsBlockSlashComments && c == '/' && next == '*')
            {
                int startLine = line;
                int startCol = col;
                i += 2;
                col += 2;
                bool closed = false;
                while (i < len)
                {
                    if (content[i] == '*' && i + 1 < len && content[i + 1] == '/')
                    {
                        i += 2;
                        col += 2;
                        closed = true;
                        break;
                    }
                    AdvancePosition(content, ref i, ref line, ref col);
                }

                if (!closed)
                {
                    items.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        startLine,
                        startCol,
                        "CW005",
                        "Unterminated block comment '/*'.",
                        "SyntaxCheck"));
                }
                continue;
            }

            // PowerShell block comments <# ... #>
            if (supportsPowerShellBlockComments && c == '<' && next == '#')
            {
                int startLine = line;
                int startCol = col;
                i += 2;
                col += 2;
                bool closed = false;
                while (i < len)
                {
                    if (content[i] == '#' && i + 1 < len && content[i + 1] == '>')
                    {
                        i += 2;
                        col += 2;
                        closed = true;
                        break;
                    }
                    AdvancePosition(content, ref i, ref line, ref col);
                }

                if (!closed)
                {
                    items.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        startLine,
                        startCol,
                        "CW005",
                        "Unterminated PowerShell block comment '<#'.",
                        "SyntaxCheck"));
                }
                continue;
            }

            // C# raw string literals """...""" or verbatim @"..."
            if (supportsCSharpVerbatim && c == '@' && next == '"')
            {
                int startLine = line;
                int startCol = col;
                i += 2;
                col += 2;
                bool closed = false;
                while (i < len)
                {
                    if (content[i] == '"')
                    {
                        if (i + 1 < len && content[i + 1] == '"')
                        {
                            i += 2;
                            col += 2;
                            continue;
                        }
                        i++;
                        col++;
                        closed = true;
                        break;
                    }
                    AdvancePosition(content, ref i, ref line, ref col);
                }

                if (!closed)
                {
                    items.Add(new DiagnosticItem(DiagnosticSeverity.Error, startLine, startCol, "CW001", "Unterminated verbatim string literal.", "SyntaxCheck"));
                }
                continue;
            }

            // Python/C# triple-quoted strings
            if ((supportsTripleQuotes || language == CodeLanguage.CSharp) &&
                (c == '"' || (supportsTripleQuotes && c == '\'')) &&
                i + 2 < len && content[i + 1] == c && content[i + 2] == c)
            {
                char quote = c;
                int startLine = line;
                int startCol = col;
                i += 3;
                col += 3;
                bool closed = false;
                while (i < len)
                {
                    if (supportsTripleQuotes && content[i] == '\\' && i + 1 < len)
                    {
                        i++;
                        col++;
                        AdvancePosition(content, ref i, ref line, ref col);
                        continue;
                    }

                    if (content[i] == quote && i + 2 < len && content[i + 1] == quote && content[i + 2] == quote)
                    {
                        i += 3;
                        col += 3;
                        closed = true;
                        break;
                    }
                    AdvancePosition(content, ref i, ref line, ref col);
                }

                if (!closed)
                {
                    items.Add(new DiagnosticItem(DiagnosticSeverity.Error, startLine, startCol, "CW001", "Unterminated multi-line string literal.", "SyntaxCheck"));
                }
                continue;
            }

            // Standard quoted strings
            if (c == '"' || (supportsSingleQuotes && c == '\'') || (supportsBacktickTemplate && c == '`'))
            {
                char quote = c;
                bool allowMultiline = quote == '`' || language is CodeLanguage.PowerShell or CodeLanguage.Sql;
                char escapeChar = language == CodeLanguage.PowerShell ? '`' : '\\';
                int startLine = line;
                int startCol = col;
                i++;
                col++;
                bool closed = false;

                while (i < len)
                {
                    char curr = content[i];
                    if (curr == '\n' || curr == '\r')
                    {
                        if (!allowMultiline)
                        {
                            break;
                        }
                        AdvancePosition(content, ref i, ref line, ref col);
                        continue;
                    }

                    // SQL doubled single-quote escape
                    if (language == CodeLanguage.Sql && quote == '\'' && curr == '\'' && i + 1 < len && content[i + 1] == '\'')
                    {
                        i += 2;
                        col += 2;
                        continue;
                    }

                    // PowerShell single-quoted strings are literal (doubled '' escapes)
                    if (language == CodeLanguage.PowerShell && quote == '\'')
                    {
                        if (curr == '\'' && i + 1 < len && content[i + 1] == '\'')
                        {
                            i += 2;
                            col += 2;
                            continue;
                        }
                        if (curr == '\'')
                        {
                            i++;
                            col++;
                            closed = true;
                            break;
                        }
                        i++;
                        col++;
                        continue;
                    }

                    if (curr == escapeChar && i + 1 < len && content[i + 1] != '\r' && content[i + 1] != '\n')
                    {
                        i += 2;
                        col += 2;
                        continue;
                    }

                    if (curr == quote)
                    {
                        i++;
                        col++;
                        closed = true;
                        break;
                    }

                    i++;
                    col++;
                }

                if (!closed && language != CodeLanguage.Json)
                {
                    items.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        startLine,
                        startCol,
                        "CW001",
                        $"Unterminated string literal starting with {quote}.",
                        "SyntaxCheck"));
                }
                continue;
            }

            // Delimiters (), [], {}
            if (c is '(' or '[' or '{')
            {
                stack.Push((c, line, col));
            }
            else if (c is ')' or ']' or '}')
            {
                if (stack.Count == 0)
                {
                    if (language != CodeLanguage.Json)
                    {
                        items.Add(new DiagnosticItem(
                            DiagnosticSeverity.Error,
                            line,
                            col,
                            "CW003",
                            $"Unexpected closing delimiter '{c}' with no matching opener.",
                            "DelimiterCheck"));
                    }
                }
                else
                {
                    (char open, int openLine, int _) = stack.Peek();
                    char expected = ExpectedCloser(open);
                    if (expected == c)
                    {
                        stack.Pop();
                    }
                    else
                    {
                        if (language != CodeLanguage.Json)
                        {
                            items.Add(new DiagnosticItem(
                                DiagnosticSeverity.Error,
                                line,
                                col,
                                "CW002",
                                $"Mismatched delimiter '{c}': expected '{expected}' to close '{open}' from line {openLine}.",
                                "DelimiterCheck"));
                        }

                        // Attempt single-level recovery if deeper frame matches
                        if (stack.Count > 1)
                        {
                            var popped = stack.Pop();
                            if (ExpectedCloser(stack.Peek().OpenChar) == c)
                            {
                                stack.Pop();
                            }
                            else
                            {
                                stack.Push(popped);
                            }
                        }
                    }
                }
            }

            i++;
            col++;
        }

        if (language != CodeLanguage.Json)
        {
            while (stack.Count > 0)
            {
                (char open, int openLine, int openCol) = stack.Pop();
                items.Add(new DiagnosticItem(
                    DiagnosticSeverity.Error,
                    openLine,
                    openCol,
                    "CW004",
                    $"Unclosed delimiter '{open}' (expected '{ExpectedCloser(open)}').",
                    "DelimiterCheck"));
            }
        }
    }

    private static void AnalyzeAnnotationsAndFormatting(string content, CodeLanguage language, List<DiagnosticItem> items)
    {
        if (string.IsNullOrEmpty(content))
        {
            return;
        }

        string[] lines = content.Split('\n');
        int trailingWarnings = 0;
        bool hasTabIndentedLine = false;
        bool hasSpaceIndentedLine = false;
        int firstMixedFileLine = -1;

        for (int idx = 0; idx < lines.Length; idx++)
        {
            string rawLine = lines[idx];
            string line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            int lineNum = idx + 1;

            // TODO / FIXME / HACK notes
            Match noteMatch = AnnotationRegex.Match(line);
            if (noteMatch.Success)
            {
                string tag = noteMatch.Groups["tag"].Value.ToUpperInvariant();
                string rest = noteMatch.Groups["rest"].Value.Trim(' ', ':', '-', '\t');
                string msg = string.IsNullOrEmpty(rest) ? $"{tag} annotation found." : $"{tag}: {rest}";
                items.Add(new DiagnosticItem(
                    DiagnosticSeverity.Info,
                    lineNum,
                    noteMatch.Index + 1,
                    "NOTE001",
                    msg,
                    "StaticNotes"));
            }

            // Trailing whitespace warning
            if (line.Length > 0 && (line[^1] == ' ' || line[^1] == '\t') && trailingWarnings < MaxTrailingWhitespaceWarnings)
            {
                int trimmedLen = line.TrimEnd(' ', '\t').Length;
                items.Add(new DiagnosticItem(
                    DiagnosticSeverity.Warning,
                    lineNum,
                    trimmedLen + 1,
                    "FMT001",
                    "Trailing whitespace at end of line.",
                    "Formatting"));
                trailingWarnings++;
            }

            // Leading indentation analysis
            int wsEnd = 0;
            bool lineHasTab = false;
            bool lineHasSpace = false;
            while (wsEnd < line.Length && (line[wsEnd] == ' ' || line[wsEnd] == '\t'))
            {
                if (line[wsEnd] == '\t') lineHasTab = true;
                else lineHasSpace = true;
                wsEnd++;
            }

            if (wsEnd > 0 && wsEnd < line.Length)
            {
                if (lineHasTab && lineHasSpace)
                {
                    items.Add(new DiagnosticItem(
                        language == CodeLanguage.Python ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                        lineNum,
                        1,
                        "FMT002",
                        "Mixed tabs and spaces in leading indentation.",
                        "Formatting"));
                }
                else if (lineHasTab)
                {
                    hasTabIndentedLine = true;
                    if (hasSpaceIndentedLine && firstMixedFileLine < 0) firstMixedFileLine = lineNum;
                }
                else if (lineHasSpace)
                {
                    hasSpaceIndentedLine = true;
                    if (hasTabIndentedLine && firstMixedFileLine < 0) firstMixedFileLine = lineNum;
                }
            }
        }

        if (hasTabIndentedLine && hasSpaceIndentedLine && firstMixedFileLine > 0)
        {
            items.Add(new DiagnosticItem(
                DiagnosticSeverity.Warning,
                firstMixedFileLine,
                1,
                "FMT003",
                "File mixes tab-indented and space-indented lines.",
                "Formatting"));
        }
    }

    private static async Task<IReadOnlyList<DiagnosticItem>> TryRunPythonCompileCheckAsync(
        string content,
        CancellationToken cancellationToken)
    {
        string? pythonExe = FindPythonExecutable();
        if (string.IsNullOrEmpty(pythonExe))
        {
            return Array.Empty<DiagnosticItem>();
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "winuitoolbox-pycheck-" + Guid.NewGuid().ToString("N"));
        string tempFile = Path.Combine(tempDir, "check_target.py");

        try
        {
            Directory.CreateDirectory(tempDir);
            await File.WriteAllTextAsync(tempFile, content, new UTF8Encoding(false), cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = tempDir
            };
            psi.ArgumentList.Add("-B");
            psi.ArgumentList.Add("-m");
            psi.ArgumentList.Add("py_compile");
            psi.ArgumentList.Add(tempFile);
            psi.Environment["PYTHONUTF8"] = "1";

            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                return Array.Empty<DiagnosticItem>();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return Array.Empty<DiagnosticItem>();
            }

            string stdErr = (await stdErrTask).Trim();
            _ = await stdOutTask;

            if (process.ExitCode == 0 || string.IsNullOrWhiteSpace(stdErr))
            {
                return Array.Empty<DiagnosticItem>();
            }

            int errLine = 1;
            Match lineMatch = PyCompileLineRegex.Match(stdErr);
            if (lineMatch.Success && int.TryParse(lineMatch.Groups["line"].Value, out int parsedLine))
            {
                errLine = Math.Max(1, parsedLine);
            }

            string summary = stdErr
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .LastOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? stdErr;

            return new[]
            {
                new DiagnosticItem(DiagnosticSeverity.Error, errLine, 1, "PY001", summary, "py_compile")
            };
        }
        catch
        {
            return Array.Empty<DiagnosticItem>();
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private static string? FindPythonExecutable()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrEmpty(trimmed)) continue;

            // Skip WindowsApps stub if real python exists elsewhere; check python.exe
            string candidate = Path.Combine(trimmed, "python.exe");
            if (File.Exists(candidate) && !trimmed.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
    }

    private static char ExpectedCloser(char open) => open switch
    {
        '(' => ')',
        '[' => ']',
        '{' => '}',
        _ => '\0'
    };

    private static void AdvancePosition(string content, ref int i, ref int line, ref int col)
    {
        if (content[i] == '\r')
        {
            if (i + 1 < content.Length && content[i + 1] == '\n') i++;
            line++;
            col = 1;
            i++;
        }
        else if (content[i] == '\n')
        {
            line++;
            col = 1;
            i++;
        }
        else
        {
            i++;
            col++;
        }
    }
}

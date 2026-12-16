using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.CodeWorkbench.Core;

public enum CodeLanguage
{
    CSharp = 0,
    Python = 1,
    JavaScript = 2,
    PowerShell = 3,
    Json = 4,
    Xml = 5,
    Sql = 6,
    PlainText = 7
}

public static class CodeLanguageExtensions
{
    public static string GetDisplayName(this CodeLanguage language) => language switch
    {
        CodeLanguage.CSharp => "C#",
        CodeLanguage.Python => "Python",
        CodeLanguage.JavaScript => "JavaScript",
        CodeLanguage.PowerShell => "PowerShell",
        CodeLanguage.Json => "JSON",
        CodeLanguage.Xml => "XML",
        CodeLanguage.Sql => "SQL",
        _ => "Plain Text"
    };

    public static string GetDefaultExtension(this CodeLanguage language) => language switch
    {
        CodeLanguage.CSharp => ".cs",
        CodeLanguage.Python => ".py",
        CodeLanguage.JavaScript => ".js",
        CodeLanguage.PowerShell => ".ps1",
        CodeLanguage.Json => ".json",
        CodeLanguage.Xml => ".xml",
        CodeLanguage.Sql => ".sql",
        _ => ".txt"
    };

    public static bool IsRunnable(this CodeLanguage language) =>
        language is CodeLanguage.PowerShell or CodeLanguage.Python or CodeLanguage.JavaScript;

    public static CodeLanguage FromFilePath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return CodeLanguage.PlainText;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".csx" => CodeLanguage.CSharp,
            ".py" or ".pyw" or ".pyi" => CodeLanguage.Python,
            ".js" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".jsx" => CodeLanguage.JavaScript,
            ".ps1" or ".psm1" or ".psd1" => CodeLanguage.PowerShell,
            ".json" or ".jsonc" => CodeLanguage.Json,
            ".xml" or ".csproj" or ".props" or ".targets" or ".config" or ".xaml" or ".svg" or ".nuspec" => CodeLanguage.Xml,
            ".sql" => CodeLanguage.Sql,
            _ => CodeLanguage.PlainText
        };
    }
}

public sealed class CodeDraft
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = "Untitled";

    public string? FilePath { get; set; }

    public CodeLanguage Language { get; set; } = CodeLanguage.CSharp;

    public string SavedBaseline { get; set; } = string.Empty;

    public string CurrentContent { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsDirty => !string.Equals(SavedBaseline, CurrentContent, StringComparison.Ordinal);

    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public void MarkSaved(string? filePath = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            FilePath = filePath;
            Title = Path.GetFileName(filePath);
        }

        SavedBaseline = CurrentContent;
        UpdatedUtc = DateTimeOffset.UtcNow;
    }

    public CodeDraft Clone() => new()
    {
        Id = Id,
        Title = Title,
        FilePath = FilePath,
        Language = Language,
        SavedBaseline = SavedBaseline,
        CurrentContent = CurrentContent,
        UpdatedUtc = UpdatedUtc
    };
}

public enum CompletionKind
{
    Keyword = 0,
    BuiltIn = 1,
    DocumentWord = 2
}

public sealed record CompletionItem(
    string Text,
    CompletionKind Kind,
    string Detail);

public readonly record struct CompletionContext(
    string Prefix,
    int ReplaceStart,
    int ReplaceLength);

public enum DiagnosticSeverity
{
    Error = 0,
    Warning = 1,
    Info = 2
}

public sealed record DiagnosticItem(
    DiagnosticSeverity Severity,
    int Line,
    int Column,
    string Code,
    string Message,
    string Source);

public sealed record DiagnosticsReport(
    string SourceHash,
    CodeLanguage Language,
    IReadOnlyList<DiagnosticItem> Items,
    int ErrorCount,
    int WarningCount,
    int InfoCount,
    DateTimeOffset AnalyzedUtc);

public sealed class PatchEntry
{
    public string TargetPath { get; set; } = string.Empty;

    public string OriginalContent { get; set; } = string.Empty;

    public string ProposedContent { get; set; } = string.Empty;

    public bool UsesCrLf { get; set; }

    public int AddedLines { get; set; }

    public int RemovedLines { get; set; }

    public bool IsSelected { get; set; } = true;

    public bool HasConflict { get; set; }

    public string? ConflictReason { get; set; }

    public string? BaselineSha256 { get; set; }

    public bool IsNewFile { get; set; }

    public string DiffPreview { get; set; } = string.Empty;
}

public sealed record PatchParseResult(
    bool Success,
    IReadOnlyList<PatchEntry> Entries,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public sealed record PatchApplyResult(
    bool Success,
    int AppliedCount,
    int ConflictCount,
    IReadOnlyList<string> AppliedPaths,
    IReadOnlyList<string> Errors,
    string? UndoBatchId);

public sealed record PatchUndoResult(
    bool Success,
    int RestoredCount,
    IReadOnlyList<string> RestoredPaths,
    IReadOnlyList<string> Errors);

public enum TestRunnerKind
{
    DotNet = 0,
    PythonUnittest = 1
}

public enum TestRunStatus
{
    NotRun = 0,
    Passed = 1,
    Failed = 2,
    Skipped = 3
}

public sealed class DiscoveredTestItem
{
    public string Id { get; set; } = string.Empty;

    public string Suite { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public TestRunnerKind Runner { get; set; }

    public string FilePath { get; set; } = string.Empty;

    public int LineNumber { get; set; }

    public TestRunStatus LastStatus { get; set; } = TestRunStatus.NotRun;

    public double DurationMs { get; set; }

    public string ErrorOutput { get; set; } = string.Empty;

    public string? ProjectPath { get; set; }

    public string? ModulePath { get; set; }

    public string FrameworkTag { get; set; } = string.Empty;
}

public sealed record TestRunDelta(
    int NewlyPassed,
    int NewlyFailed,
    int Regressions,
    int Fixes,
    int Unchanged);

public sealed record TestRunSummary(
    bool Success,
    bool Cancelled,
    int TotalRun,
    int Passed,
    int Failed,
    int Skipped,
    double TotalDurationMs,
    string RawOutput,
    TestRunDelta Delta);

public enum LibraryRuntime
{
    DotNet = 0,
    Python = 1,
    Node = 2
}

public sealed record LibraryPackageItem(
    string Name,
    string Version,
    LibraryRuntime Runtime,
    string Source,
    string Summary,
    string Location);

public sealed record CodeRunResult(
    long Generation,
    bool Success,
    bool Cancelled,
    bool TimedOut,
    int ExitCode,
    string StdOut,
    string StdErr,
    string Executable,
    double ElapsedMs);

public sealed record CodeStarterTemplate(
    string Id,
    string Title,
    CodeLanguage Language,
    string Description,
    string Content);

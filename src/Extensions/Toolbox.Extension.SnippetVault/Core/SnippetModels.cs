using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.SnippetVault.Core;

/// <summary>
/// Represents a reusable developer code snippet supporting <c>{{placeholder}}</c>
/// and <c>{{placeholder:defaultValue}}</c> live expansion.
/// </summary>
public sealed class SnippetItem
{
    public static readonly IReadOnlyList<string> SupportedLanguages =
    [
        "C#",
        "SQL",
        "PowerShell",
        "JSON",
        "Git",
        "Docker",
        "Regex",
        "HTTP"
    ];

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Title { get; set; } = "Untitled Snippet";

    public string Language { get; set; } = "C#";

    public string Category { get; set; } = "General";

    public List<string> Tags { get; set; } = new();

    public string Description { get; set; } = string.Empty;

    public string Code { get; set; } = string.Empty;

    public bool IsFavorite { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public SnippetItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        Language = Language,
        Category = Category,
        Tags = Tags is null ? new List<string>() : new List<string>(Tags),
        Description = Description,
        Code = Code,
        IsFavorite = IsFavorite,
        UpdatedUtc = UpdatedUtc
    };
}

/// <summary>
/// Descriptor for a placeholder token extracted from a snippet template.
/// </summary>
public sealed class SnippetPlaceholder
{
    public string Name { get; set; } = string.Empty;

    public string DefaultValue { get; set; } = string.Empty;

    public bool HasDefault { get; set; }

    public int OccurrenceCount { get; set; } = 1;
}

/// <summary>
/// Auto-detected semantic content classification for captured clipboard text.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClipboardContentKind
{
    PlainText = 0,
    Json = 1,
    Jwt = 2,
    Url = 3,
    Uuid = 4,
    HexColor = 5,
    Sql = 6,
    Base64 = 7,
    Multiline = 8
}

/// <summary>
/// A single entry in the deduplicated, pin-preserving smart clipboard history ring buffer.
/// </summary>
public sealed class ClipboardEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Text { get; set; } = string.Empty;

    public ClipboardContentKind DetectedKind { get; set; } = ClipboardContentKind.PlainText;

    public DateTimeOffset CapturedUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool IsPinned { get; set; }

    public int CharCount { get; set; }

    public int LineCount { get; set; }

    public ClipboardEntry Clone() => new()
    {
        Id = Id,
        Text = Text,
        DetectedKind = DetectedKind,
        CapturedUtc = CapturedUtc,
        IsPinned = IsPinned,
        CharCount = CharCount,
        LineCount = LineCount
    };
}

/// <summary>
/// Composable text transformation operations supported by <see cref="TextPipelineEngine"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PipelineStepKind
{
    TrimLines = 0,
    RemoveEmptyLines = 1,
    DeduplicateLines = 2,
    SortLinesAsc = 3,
    SortLinesDesc = 4,
    ReverseLines = 5,
    AddPrefixSuffix = 6,
    WrapQuoteJoin = 7,
    RegexReplace = 8,
    Base64Encode = 9,
    Base64Decode = 10,
    UrlEncode = 11,
    UrlDecode = 12,
    JsonPrettify = 13,
    JsonMinify = 14,
    CaseConvert = 15,
    ExtractPattern = 16,
    Sha256Hash = 17,
    NumberLines = 18
}

/// <summary>
/// A single configurable step in a composable text transformation pipeline.
/// </summary>
public sealed class PipelineStep
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

    public PipelineStepKind Kind { get; set; } = PipelineStepKind.TrimLines;

    public bool IsEnabled { get; set; } = true;

    public string Param1 { get; set; } = string.Empty;

    public string Param2 { get; set; } = string.Empty;

    public PipelineStep Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        IsEnabled = IsEnabled,
        Param1 = Param1,
        Param2 = Param2
    };
}

/// <summary>
/// Named, reusable multi-step transformation pipeline recipe.
/// </summary>
public sealed class PipelineRecipe
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Name { get; set; } = "Untitled Recipe";

    public string Description { get; set; } = string.Empty;

    public string SampleInput { get; set; } = string.Empty;

    public bool IsBuiltIn { get; set; }

    public List<PipelineStep> Steps { get; set; } = new();

    public PipelineRecipe Clone() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        SampleInput = SampleInput,
        IsBuiltIn = IsBuiltIn,
        Steps = Steps is null ? new List<PipelineStep>() : Steps.Select(s => s.Clone()).ToList()
    };
}

/// <summary>
/// Diagnostic trace &amp; intermediate output captured after executing a single pipeline step.
/// </summary>
public sealed class PipelineStepOutput
{
    public string StepId { get; set; } = string.Empty;

    public int StepIndex { get; set; }

    public PipelineStepKind Kind { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public bool WasEnabled { get; set; }

    public string Output { get; set; } = string.Empty;

    public int InputCharCount { get; set; }

    public int OutputCharCount { get; set; }

    public int CharDelta => OutputCharCount - InputCharCount;

    public int InputLineCount { get; set; }

    public int OutputLineCount { get; set; }

    public int LineDelta => OutputLineCount - InputLineCount;

    public double ElapsedMs { get; set; }

    public string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}

/// <summary>
/// Full result of executing a sequence of <see cref="PipelineStep"/> operations.
/// </summary>
public sealed class PipelineRunResult
{
    public string FinalOutput { get; set; } = string.Empty;

    public List<PipelineStepOutput> StepOutputs { get; set; } = new();

    public string? ErrorMessage { get; set; }

    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);

    public double TotalElapsedMs { get; set; }
}

/// <summary>
/// Serializable JSON interchange bundle for exporting/importing snippets and custom recipes.
/// </summary>
public sealed class SnippetVaultExportBundle
{
    public int Version { get; set; } = 1;

    public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<SnippetItem> Snippets { get; set; } = new();

    public List<PipelineRecipe> Recipes { get; set; } = new();
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Compatibility classification for a schema change between Baseline (v1) and Candidate (v2).
/// </summary>
public enum SchemaChangeSeverity
{
    NonBreaking = 0,
    Breaking = 1
}

/// <summary>
/// Semantic category describing what changed in a schema node.
/// </summary>
public enum SchemaChangeKind
{
    PropertyRemoved,
    PropertyAdded,
    RequiredAdded,
    RequiredRemoved,
    TypeChanged,
    NullabilityChanged,
    FormatChanged,
    PatternChanged,
    ConstraintTightened,
    ConstraintRelaxed,
    EnumValueRemoved,
    EnumValueAdded,
    AdditionalPropertiesChanged,
    ArrayItemsChanged,
    RefChanged,
    DefinitionRemoved,
    DefinitionAdded,
    MetadataChanged
}

/// <summary>
/// Represents a single structural or constraint difference between two JSON Schemas.
/// </summary>
public sealed record SchemaDiffChange(
    string Path,
    SchemaChangeSeverity Severity,
    SchemaChangeKind Kind,
    string Summary,
    string? BaselineValue = null,
    string? CandidateValue = null);

/// <summary>
/// Aggregate comparison result produced by <see cref="JsonSchemaDiffer"/>.
/// </summary>
public sealed class SchemaDiffResult
{
    public SchemaDiffResult(IReadOnlyList<SchemaDiffChange> changes)
    {
        Changes = changes ?? Array.Empty<SchemaDiffChange>();
        BreakingCount = Changes.Count(c => c.Severity == SchemaChangeSeverity.Breaking);
        NonBreakingCount = Changes.Count(c => c.Severity == SchemaChangeSeverity.NonBreaking);
    }

    public IReadOnlyList<SchemaDiffChange> Changes { get; }
    public int BreakingCount { get; }
    public int NonBreakingCount { get; }
    public bool HasBreakingChanges => BreakingCount > 0;
    public bool IsIdentical => Changes.Count == 0;
}

/// <summary>
/// Compares two JSON Schemas (Baseline v1 vs Candidate v2) and classifies every change as
/// <see cref="SchemaChangeSeverity.Breaking"/> or <see cref="SchemaChangeSeverity.NonBreaking"/>.
/// </summary>
public sealed class JsonSchemaDiffer
{
    private readonly JsonSchemaParser _parser = new();

    /// <summary>
    /// Compares two in-memory <see cref="SchemaNode"/> trees.
    /// </summary>
    public SchemaDiffResult Diff(SchemaNode baseline, SchemaNode candidate)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);

        var changes = new List<SchemaDiffChange>();
        CompareNodes(baseline, candidate, "$", changes);
        CompareDefinitions(baseline.Definitions, candidate.Definitions, changes);
        return new SchemaDiffResult(changes);
    }

    /// <summary>
    /// Parses two JSON Schema strings and compares Baseline v1 against Candidate v2.
    /// </summary>
    public SchemaDiffResult Diff(string baselineSchemaJson, string candidateSchemaJson)
    {
        SchemaNode baseline = _parser.ParseNode(baselineSchemaJson);
        SchemaNode candidate = _parser.ParseNode(candidateSchemaJson);
        return Diff(baseline, candidate);
    }

    private void CompareDefinitions(
        Dictionary<string, SchemaNode> baselineDefs,
        Dictionary<string, SchemaNode> candidateDefs,
        List<SchemaDiffChange> changes)
    {
        foreach ((string defName, SchemaNode baseDef) in baselineDefs)
        {
            string defPath = $"#/$defs/{defName}";
            if (!candidateDefs.TryGetValue(defName, out SchemaNode? candDef))
            {
                changes.Add(new SchemaDiffChange(
                    defPath,
                    SchemaChangeSeverity.Breaking,
                    SchemaChangeKind.DefinitionRemoved,
                    $"Reusable definition '{defName}' was removed.",
                    BaselineValue: baseDef.GetTypeSummary(),
                    CandidateValue: "(removed)"));
            }
            else
            {
                CompareNodes(baseDef, candDef, defPath, changes);
            }
        }

        foreach ((string defName, SchemaNode candDef) in candidateDefs)
        {
            if (!baselineDefs.ContainsKey(defName))
            {
                changes.Add(new SchemaDiffChange(
                    $"#/$defs/{defName}",
                    SchemaChangeSeverity.NonBreaking,
                    SchemaChangeKind.DefinitionAdded,
                    $"Added reusable definition '{defName}'.",
                    BaselineValue: "(none)",
                    CandidateValue: candDef.GetTypeSummary()));
            }
        }
    }

    private void CompareNodes(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        // Metadata changes (non-breaking)
        if (!string.Equals(baseline.Title ?? string.Empty, candidate.Title ?? string.Empty, StringComparison.Ordinal))
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.MetadataChanged,
                $"Title changed from '{baseline.Title ?? "(none)"}' to '{candidate.Title ?? "(none)"}'.",
                baseline.Title,
                candidate.Title));
        }

        if (!string.Equals(baseline.Description ?? string.Empty, candidate.Description ?? string.Empty, StringComparison.Ordinal))
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.MetadataChanged,
                "Description updated.",
                baseline.Description,
                candidate.Description));
        }

        // $ref comparison
        bool baseHasRef = !string.IsNullOrWhiteSpace(baseline.Ref);
        bool candHasRef = !string.IsNullOrWhiteSpace(candidate.Ref);
        if (baseHasRef || candHasRef)
        {
            if (!string.Equals(NormalizeRefKey(baseline.Ref), NormalizeRefKey(candidate.Ref), StringComparison.Ordinal))
            {
                changes.Add(new SchemaDiffChange(
                    path,
                    SchemaChangeSeverity.Breaking,
                    SchemaChangeKind.RefChanged,
                    $"Reference changed from '{baseline.Ref ?? baseline.Type}' to '{candidate.Ref ?? candidate.Type}'.",
                    baseline.Ref ?? baseline.Type,
                    candidate.Ref ?? candidate.Type));
            }

            CompareNullability(baseline, candidate, path, changes);
            return;
        }

        // Type comparison
        if (!string.Equals(baseline.Type, candidate.Type, StringComparison.Ordinal))
        {
            bool isWideningIntToNumber =
                string.Equals(baseline.Type, SchemaTypes.Integer, StringComparison.Ordinal) &&
                string.Equals(candidate.Type, SchemaTypes.Number, StringComparison.Ordinal);

            changes.Add(new SchemaDiffChange(
                path,
                isWideningIntToNumber ? SchemaChangeSeverity.NonBreaking : SchemaChangeSeverity.Breaking,
                SchemaChangeKind.TypeChanged,
                isWideningIntToNumber
                    ? "Type widened from 'integer' to 'number'."
                    : $"Type changed from '{baseline.Type}' to '{candidate.Type}'.",
                baseline.Type,
                candidate.Type));

            // Structural comparison stops when fundamental type changed (except int <-> number).
            bool bothNumeric =
                (baseline.Type is SchemaTypes.Integer or SchemaTypes.Number) &&
                (candidate.Type is SchemaTypes.Integer or SchemaTypes.Number);
            if (!bothNumeric)
            {
                return;
            }
        }

        // Nullability
        CompareNullability(baseline, candidate, path, changes);

        // Enum comparison
        CompareEnums(baseline, candidate, path, changes);

        // Type-specific comparisons
        if (string.Equals(candidate.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            CompareObjects(baseline, candidate, path, changes);
        }
        else if (string.Equals(candidate.Type, SchemaTypes.Array, StringComparison.Ordinal))
        {
            CompareArrays(baseline, candidate, path, changes);
        }
        else if (string.Equals(candidate.Type, SchemaTypes.String, StringComparison.Ordinal))
        {
            CompareStrings(baseline, candidate, path, changes);
        }
        else if (candidate.Type is SchemaTypes.Integer or SchemaTypes.Number)
        {
            CompareNumbers(baseline, candidate, path, changes);
        }
    }

    private static void CompareNullability(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        if (baseline.Nullable == candidate.Nullable)
        {
            return;
        }

        if (baseline.Nullable && !candidate.Nullable)
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.Breaking,
                SchemaChangeKind.NullabilityChanged,
                "Field is no longer nullable (null values are now rejected).",
                "nullable",
                "non-nullable"));
        }
        else
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.NullabilityChanged,
                "Field became nullable (null values are now allowed).",
                "non-nullable",
                "nullable"));
        }
    }

    private void CompareObjects(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        // additionalProperties comparison
        bool baseAllowsAdditional = baseline.AdditionalProperties != false;
        bool candAllowsAdditional = candidate.AdditionalProperties != false;
        if (baseAllowsAdditional != candAllowsAdditional)
        {
            if (baseAllowsAdditional && !candAllowsAdditional)
            {
                changes.Add(new SchemaDiffChange(
                    path,
                    SchemaChangeSeverity.Breaking,
                    SchemaChangeKind.AdditionalPropertiesChanged,
                    "additionalProperties tightened to false (unknown properties are now rejected).",
                    baseline.AdditionalProperties?.ToString() ?? "default (true)",
                    "false"));
            }
            else
            {
                changes.Add(new SchemaDiffChange(
                    path,
                    SchemaChangeSeverity.NonBreaking,
                    SchemaChangeKind.AdditionalPropertiesChanged,
                    "additionalProperties relaxed (unknown properties are now allowed).",
                    "false",
                    candidate.AdditionalProperties?.ToString() ?? "default (true)"));
            }
        }

        var baseProps = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (SchemaNode p in baseline.Properties)
        {
            if (!string.IsNullOrWhiteSpace(p.Name) && !baseProps.ContainsKey(p.Name))
            {
                baseProps[p.Name] = p;
            }
        }

        var candProps = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (SchemaNode p in candidate.Properties)
        {
            if (!string.IsNullOrWhiteSpace(p.Name) && !candProps.ContainsKey(p.Name))
            {
                candProps[p.Name] = p;
            }
        }

        // Removed or modified properties
        foreach ((string propName, SchemaNode baseProp) in baseProps)
        {
            string childPath = $"{path}.{propName}";
            if (!candProps.TryGetValue(propName, out SchemaNode? candProp))
            {
                changes.Add(new SchemaDiffChange(
                    childPath,
                    SchemaChangeSeverity.Breaking,
                    SchemaChangeKind.PropertyRemoved,
                    $"Property '{propName}' was removed.",
                    baseProp.GetTypeSummary(),
                    "(removed)"));
            }
            else
            {
                if (!baseProp.IsRequired && candProp.IsRequired)
                {
                    changes.Add(new SchemaDiffChange(
                        childPath,
                        SchemaChangeSeverity.Breaking,
                        SchemaChangeKind.RequiredAdded,
                        $"Optional property '{propName}' became required.",
                        "optional",
                        "required"));
                }
                else if (baseProp.IsRequired && !candProp.IsRequired)
                {
                    changes.Add(new SchemaDiffChange(
                        childPath,
                        SchemaChangeSeverity.NonBreaking,
                        SchemaChangeKind.RequiredRemoved,
                        $"Required property '{propName}' became optional.",
                        "required",
                        "optional"));
                }

                CompareNodes(baseProp, candProp, childPath, changes);
            }
        }

        // Added properties
        foreach ((string propName, SchemaNode candProp) in candProps)
        {
            if (!baseProps.ContainsKey(propName))
            {
                string childPath = $"{path}.{propName}";
                bool isBreaking = candProp.IsRequired;
                changes.Add(new SchemaDiffChange(
                    childPath,
                    isBreaking ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
                    SchemaChangeKind.PropertyAdded,
                    isBreaking
                        ? $"New required property '{propName}' ({candProp.GetTypeSummary()}) was added."
                        : $"New optional property '{propName}' ({candProp.GetTypeSummary()}) was added.",
                    "(none)",
                    candProp.GetTypeSummary()));
            }
        }
    }

    private void CompareArrays(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        CompareLowerBound(path, "minItems", baseline.MinItems, candidate.MinItems, changes);
        CompareUpperBound(path, "maxItems", baseline.MaxItems, candidate.MaxItems, changes);

        bool baseUnique = baseline.UniqueItems == true;
        bool candUnique = candidate.UniqueItems == true;
        if (baseUnique != candUnique)
        {
            changes.Add(new SchemaDiffChange(
                path,
                candUnique ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
                candUnique ? SchemaChangeKind.ConstraintTightened : SchemaChangeKind.ConstraintRelaxed,
                candUnique ? "uniqueItems enabled (duplicate array items now rejected)." : "uniqueItems disabled.",
                baseUnique.ToString().ToLowerInvariant(),
                candUnique.ToString().ToLowerInvariant()));
        }

        if (baseline.Items is null && candidate.Items is not null)
        {
            changes.Add(new SchemaDiffChange(
                $"{path}[]",
                SchemaChangeSeverity.Breaking,
                SchemaChangeKind.ArrayItemsChanged,
                $"Array items schema added ({candidate.Items.GetTypeSummary()}).",
                "(unconstrained)",
                candidate.Items.GetTypeSummary()));
        }
        else if (baseline.Items is not null && candidate.Items is null)
        {
            changes.Add(new SchemaDiffChange(
                $"{path}[]",
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.ArrayItemsChanged,
                "Array items constraint removed.",
                baseline.Items.GetTypeSummary(),
                "(unconstrained)"));
        }
        else if (baseline.Items is not null && candidate.Items is not null)
        {
            CompareNodes(baseline.Items, candidate.Items, $"{path}[]", changes);
        }
    }

    private static void CompareStrings(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        CompareLowerBound(path, "minLength", baseline.MinLength, candidate.MinLength, changes);
        CompareUpperBound(path, "maxLength", baseline.MaxLength, candidate.MaxLength, changes);

        string baseFmt = baseline.Format?.Trim() ?? string.Empty;
        string candFmt = candidate.Format?.Trim() ?? string.Empty;
        if (!string.Equals(baseFmt, candFmt, StringComparison.OrdinalIgnoreCase))
        {
            bool isRemoval = !string.IsNullOrEmpty(baseFmt) && string.IsNullOrEmpty(candFmt);
            changes.Add(new SchemaDiffChange(
                path,
                isRemoval ? SchemaChangeSeverity.NonBreaking : SchemaChangeSeverity.Breaking,
                SchemaChangeKind.FormatChanged,
                isRemoval
                    ? $"Format constraint '{baseFmt}' was removed."
                    : string.IsNullOrEmpty(baseFmt)
                        ? $"Format constraint '{candFmt}' was added."
                        : $"Format changed from '{baseFmt}' to '{candFmt}'.",
                string.IsNullOrEmpty(baseFmt) ? "(none)" : baseFmt,
                string.IsNullOrEmpty(candFmt) ? "(none)" : candFmt));
        }

        string basePat = baseline.Pattern ?? string.Empty;
        string candPat = candidate.Pattern ?? string.Empty;
        if (!string.Equals(basePat, candPat, StringComparison.Ordinal))
        {
            bool isRemoval = !string.IsNullOrEmpty(basePat) && string.IsNullOrEmpty(candPat);
            changes.Add(new SchemaDiffChange(
                path,
                isRemoval ? SchemaChangeSeverity.NonBreaking : SchemaChangeSeverity.Breaking,
                SchemaChangeKind.PatternChanged,
                isRemoval
                    ? $"Regex pattern '{basePat}' was removed."
                    : string.IsNullOrEmpty(basePat)
                        ? $"Regex pattern '{candPat}' was added."
                        : $"Regex pattern changed from '{basePat}' to '{candPat}'.",
                string.IsNullOrEmpty(basePat) ? "(none)" : basePat,
                string.IsNullOrEmpty(candPat) ? "(none)" : candPat));
        }
    }

    private static void CompareNumbers(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        CompareLowerBoundDouble(path, "minimum", baseline.Minimum, candidate.Minimum, changes);
        CompareUpperBoundDouble(path, "maximum", baseline.Maximum, candidate.Maximum, changes);

        if (baseline.MultipleOf != candidate.MultipleOf)
        {
            if (baseline.MultipleOf.HasValue && !candidate.MultipleOf.HasValue)
            {
                changes.Add(new SchemaDiffChange(
                    path,
                    SchemaChangeSeverity.NonBreaking,
                    SchemaChangeKind.ConstraintRelaxed,
                    $"multipleOf ({baseline.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)}) removed.",
                    baseline.MultipleOf.Value.ToString(CultureInfo.InvariantCulture),
                    "(none)"));
            }
            else if (!baseline.MultipleOf.HasValue && candidate.MultipleOf.HasValue)
            {
                changes.Add(new SchemaDiffChange(
                    path,
                    SchemaChangeSeverity.Breaking,
                    SchemaChangeKind.ConstraintTightened,
                    $"multipleOf ({candidate.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)}) added.",
                    "(none)",
                    candidate.MultipleOf.Value.ToString(CultureInfo.InvariantCulture)));
            }
            else if (baseline.MultipleOf.HasValue && candidate.MultipleOf.HasValue)
            {
                double b = baseline.MultipleOf.Value;
                double c = candidate.MultipleOf.Value;
                bool relaxed = c > 0 && Math.Abs((b / c) - Math.Round(b / c)) < 1e-9;
                changes.Add(new SchemaDiffChange(
                    path,
                    relaxed ? SchemaChangeSeverity.NonBreaking : SchemaChangeSeverity.Breaking,
                    relaxed ? SchemaChangeKind.ConstraintRelaxed : SchemaChangeKind.ConstraintTightened,
                    $"multipleOf changed from {b.ToString(CultureInfo.InvariantCulture)} to {c.ToString(CultureInfo.InvariantCulture)}.",
                    b.ToString(CultureInfo.InvariantCulture),
                    c.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    private static void CompareEnums(SchemaNode baseline, SchemaNode candidate, string path, List<SchemaDiffChange> changes)
    {
        var baseSet = new HashSet<string>(baseline.EnumValues, StringComparer.Ordinal);
        var candSet = new HashSet<string>(candidate.EnumValues, StringComparer.Ordinal);

        if (baseSet.Count == 0 && candSet.Count == 0)
        {
            return;
        }

        if (baseSet.Count == 0 && candSet.Count > 0)
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.Breaking,
                SchemaChangeKind.ConstraintTightened,
                $"Enum restriction added: [{string.Join(", ", candSet)}].",
                "(unrestricted)",
                string.Join(", ", candSet)));
            return;
        }

        if (baseSet.Count > 0 && candSet.Count == 0)
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.ConstraintRelaxed,
                "Enum restriction removed.",
                string.Join(", ", baseSet),
                "(unrestricted)"));
            return;
        }

        foreach (string removed in baseSet.Where(v => !candSet.Contains(v)))
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.Breaking,
                SchemaChangeKind.EnumValueRemoved,
                $"Allowed enum value '{removed}' was removed.",
                removed,
                "(removed)"));
        }

        foreach (string added in candSet.Where(v => !baseSet.Contains(v)))
        {
            changes.Add(new SchemaDiffChange(
                path,
                SchemaChangeSeverity.NonBreaking,
                SchemaChangeKind.EnumValueAdded,
                $"Allowed enum value '{added}' was added.",
                "(none)",
                added));
        }
    }

    private static void CompareLowerBound(string path, string keyword, int? baseline, int? candidate, List<SchemaDiffChange> changes)
    {
        if (baseline == candidate) return;

        bool tightened = (!baseline.HasValue && candidate.HasValue) ||
                         (baseline.HasValue && candidate.HasValue && candidate.Value > baseline.Value);

        changes.Add(new SchemaDiffChange(
            path,
            tightened ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
            tightened ? SchemaChangeKind.ConstraintTightened : SchemaChangeKind.ConstraintRelaxed,
            $"{keyword} changed from {FormatBound(baseline)} to {FormatBound(candidate)}.",
            FormatBound(baseline),
            FormatBound(candidate)));
    }

    private static void CompareUpperBound(string path, string keyword, int? baseline, int? candidate, List<SchemaDiffChange> changes)
    {
        if (baseline == candidate) return;

        bool tightened = (!baseline.HasValue && candidate.HasValue) ||
                         (baseline.HasValue && candidate.HasValue && candidate.Value < baseline.Value);

        changes.Add(new SchemaDiffChange(
            path,
            tightened ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
            tightened ? SchemaChangeKind.ConstraintTightened : SchemaChangeKind.ConstraintRelaxed,
            $"{keyword} changed from {FormatBound(baseline)} to {FormatBound(candidate)}.",
            FormatBound(baseline),
            FormatBound(candidate)));
    }

    private static void CompareLowerBoundDouble(string path, string keyword, double? baseline, double? candidate, List<SchemaDiffChange> changes)
    {
        if (baseline == candidate) return;

        bool tightened = (!baseline.HasValue && candidate.HasValue) ||
                         (baseline.HasValue && candidate.HasValue && candidate.Value > baseline.Value);

        changes.Add(new SchemaDiffChange(
            path,
            tightened ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
            tightened ? SchemaChangeKind.ConstraintTightened : SchemaChangeKind.ConstraintRelaxed,
            $"{keyword} changed from {FormatBound(baseline)} to {FormatBound(candidate)}.",
            FormatBound(baseline),
            FormatBound(candidate)));
    }

    private static void CompareUpperBoundDouble(string path, string keyword, double? baseline, double? candidate, List<SchemaDiffChange> changes)
    {
        if (baseline == candidate) return;

        bool tightened = (!baseline.HasValue && candidate.HasValue) ||
                         (baseline.HasValue && candidate.HasValue && candidate.Value < baseline.Value);

        changes.Add(new SchemaDiffChange(
            path,
            tightened ? SchemaChangeSeverity.Breaking : SchemaChangeSeverity.NonBreaking,
            tightened ? SchemaChangeKind.ConstraintTightened : SchemaChangeKind.ConstraintRelaxed,
            $"{keyword} changed from {FormatBound(baseline)} to {FormatBound(candidate)}.",
            FormatBound(baseline),
            FormatBound(candidate)));
    }

    private static string FormatBound(int? val) => val.HasValue ? val.Value.ToString(CultureInfo.InvariantCulture) : "(none)";
    private static string FormatBound(double? val) => val.HasValue ? val.Value.ToString(CultureInfo.InvariantCulture) : "(none)";

    private static string NormalizeRefKey(string? refUri)
    {
        if (string.IsNullOrWhiteSpace(refUri)) return string.Empty;
        return SchemaNode.TryExtractDefinitionName(refUri, out string defName) ? $"def:{defName}" : refUri.Trim();
    }
}

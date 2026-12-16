namespace Toolbox.Extension.JsonSchemaBuilder.Core;

/// <summary>
/// Options controlling how <see cref="JsonSchemaInferrer"/> converts sample JSON into a <see cref="SchemaNode"/> tree.
/// </summary>
public sealed class SchemaInferenceOptions
{
    public SchemaDraft Draft { get; set; } = SchemaDraft.Draft202012;
    public string? Title { get; set; }
    public bool RequireAllProperties { get; set; } = true;
    public bool InferFormats { get; set; } = true;
    public bool DisallowAdditionalProperties { get; set; } = false;
    public bool IncludeExamples { get; set; } = false;
    public bool MergeArrayObjectSchemas { get; set; } = true;
}

using System.Text.Json;
using Toolbox.Extension.JsonSchemaBuilder.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class JsonSchemaBuilderV2Tests
{
    private readonly JsonSchemaSerializer _serializer = new();
    private readonly JsonSchemaParser _parser = new();
    private readonly JsonSchemaValidator _validator = new();
    private readonly JsonMockDataGenerator _mockGen = new();
    private readonly SchemaCodeGenerator _codegen = new();
    private readonly JsonSchemaDiffer _differ = new();

    private static SchemaNode BuildSchemaWithDefs()
    {
        var addressDef = new SchemaNode
        {
            Name = "Address",
            Type = SchemaTypes.Object,
            AdditionalProperties = false,
            Properties =
            {
                new SchemaNode { Name = "city", Type = SchemaTypes.String, IsRequired = true, MinLength = 2 },
                new SchemaNode { Name = "zip", Type = SchemaTypes.String, IsRequired = true, Pattern = "^[0-9]{5}$" }
            }
        };

        var root = new SchemaNode
        {
            Title = "Customer",
            Type = SchemaTypes.Object,
            AdditionalProperties = false,
            Definitions = new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
            {
                ["Address"] = addressDef
            },
            Properties =
            {
                new SchemaNode { Name = "id", Type = SchemaTypes.String, Format = SchemaFormats.Uuid, IsRequired = true },
                new SchemaNode { Name = "email", Type = SchemaTypes.String, Format = SchemaFormats.Email, IsRequired = true },
                new SchemaNode { Name = "tier", Type = SchemaTypes.String, EnumValues = { "free", "pro", "enterprise" }, IsRequired = true },
                new SchemaNode { Name = "age", Type = SchemaTypes.Integer, Minimum = 18, Maximum = 99, IsRequired = true },
                new SchemaNode { Name = "billingAddress", Type = SchemaTypes.Object, Ref = "#/$defs/Address", IsRequired = true },
                new SchemaNode { Name = "shippingAddress", Type = SchemaTypes.Object, Ref = "#/$defs/Address", Nullable = true, IsRequired = false }
            }
        };

        return root;
    }

    [Theory]
    [InlineData(SchemaDraft.Draft202012, "$defs", "#/$defs/Address")]
    [InlineData(SchemaDraft.Draft07, "definitions", "#/definitions/Address")]
    public void DefsAndRef_RoundTripsAndValidatesAcrossDrafts(SchemaDraft draft, string expectedDefsKey, string expectedRefUri)
    {
        var schema = BuildSchemaWithDefs();
        var json = _serializer.Serialize(schema, draft);

        using (var doc = JsonDocument.Parse(json))
        {
            Assert.True(doc.RootElement.TryGetProperty(expectedDefsKey, out var defsEl));
            Assert.True(defsEl.TryGetProperty("Address", out _));
            Assert.Equal(expectedRefUri, doc.RootElement.GetProperty("properties").GetProperty("billingAddress").GetProperty("$ref").GetString());
        }

        var parsed = _parser.Parse(json);
        Assert.Equal(draft, parsed.Draft);
        Assert.True(parsed.Root.Definitions.ContainsKey("Address"));
        Assert.True(parsed.Root.FindProperty("shippingAddress")?.Nullable);

        // Valid payload passes
        const string validPayload = """
        {
          "id": "550e8400-e29b-41d4-a716-446655440000",
          "email": "ada@example.com",
          "tier": "pro",
          "age": 34,
          "billingAddress": { "city": "Seattle", "zip": "98101" },
          "shippingAddress": null
        }
        """;
        var validRes = _validator.Validate(validPayload, parsed.Root);
        Assert.True(validRes.IsValid, string.Join("; ", validRes.Issues));

        // Invalid nested $ref property is caught with accurate path
        const string badRefPayload = """
        {
          "id": "550e8400-e29b-41d4-a716-446655440000",
          "email": "ada@example.com",
          "tier": "pro",
          "age": 34,
          "billingAddress": { "city": "X", "zip": "BAD" }
        }
        """;
        var invalidRes = _validator.Validate(badRefPayload, parsed.Root);
        Assert.False(invalidRes.IsValid);
        Assert.Contains(invalidRes.Issues, i => i.Path == "$.billingAddress.city" && i.Rule == "minLength");
        Assert.Contains(invalidRes.Issues, i => i.Path == "$.billingAddress.zip" && i.Rule == "pattern");
    }

    [Fact]
    public void MockDataGenerator_GeneratesDeterministicSchemaCompliantSingleAndBatchPayloads()
    {
        var schema = BuildSchemaWithDefs();
        // Remove regex pattern on zip for generic mock generator check (keep minLength, formats, enum, bounds, $defs)
        schema.Definitions["Address"].FindProperty("zip")!.Pattern = null;

        var mockA = _mockGen.Generate(schema, new MockGenerationOptions { Seed = 12345, RecordCount = 1 });
        var mockB = _mockGen.Generate(schema, new MockGenerationOptions { Seed = 12345, RecordCount = 1 });
        Assert.Equal(mockA, mockB); // deterministic for same seed

        var validation = _validator.Validate(mockA, schema);
        Assert.True(validation.IsValid, $"Generated mock failed validation: {string.Join("; ", validation.Issues)}\nPayload:\n{mockA}");

        // Batch of 5 records
        var batch = _mockGen.Generate(schema, new MockGenerationOptions { Seed = 42, RecordCount = 5 });
        using var batchDoc = JsonDocument.Parse(batch);
        Assert.Equal(JsonValueKind.Array, batchDoc.RootElement.ValueKind);
        Assert.Equal(5, batchDoc.RootElement.GetArrayLength());

        foreach (var record in batchDoc.RootElement.EnumerateArray())
        {
            var rVal = _validator.Validate(record.GetRawText(), schema);
            Assert.True(rVal.IsValid, string.Join("; ", rVal.Issues));
        }
    }

    [Fact]
    public void SchemaCodeGenerator_ProducesIdiomaticCodeInAllFourLanguages()
    {
        var schema = BuildSchemaWithDefs();

        var csharp = _codegen.Generate(schema, new CodegenOptions { Language = CodegenLanguage.CSharp, Namespace = "Demo.Models" });
        Assert.Contains("namespace Demo.Models;", csharp);
        Assert.Contains("public sealed record Customer", csharp);
        Assert.Contains("public sealed record Address", csharp);
        Assert.Contains("[JsonPropertyName(\"email\")]", csharp);
        Assert.Contains("[EmailAddress]", csharp);
        Assert.Contains("Address? ShippingAddress", csharp);

        var ts = _codegen.Generate(schema, new CodegenOptions { Language = CodegenLanguage.TypeScript });
        Assert.Contains("export interface Customer", ts);
        Assert.Contains("export interface Address", ts);
        Assert.Contains("\"free\" | \"pro\" | \"enterprise\"", ts);
        Assert.Contains("shippingAddress?: Address | null;", ts);

        var zod = _codegen.Generate(schema, new CodegenOptions { Language = CodegenLanguage.Zod });
        Assert.Contains("import { z } from \"zod\";", zod);
        Assert.Contains("z.object(", zod);
        Assert.Contains(".email()", zod);
        Assert.Contains(".uuid()", zod);
        Assert.Contains(".nullable()", zod);

        var py = _codegen.Generate(schema, new CodegenOptions { Language = CodegenLanguage.PythonPydantic });
        Assert.Contains("class Customer(BaseModel):", py);
        Assert.Contains("class Address(BaseModel):", py);
        Assert.Contains("Literal[\"free\", \"pro\", \"enterprise\"]", py);
        Assert.Contains("Field(", py);
    }

    [Fact]
    public void JsonSchemaDiffer_ClassifiesBreakingAndNonBreakingChangesAccurately()
    {
        var v1 = new SchemaNode
        {
            Title = "User",
            Type = SchemaTypes.Object,
            AdditionalProperties = true,
            Properties =
            {
                new SchemaNode { Name = "id", Type = SchemaTypes.Integer, IsRequired = true, Minimum = 1 },
                new SchemaNode { Name = "legacy", Type = SchemaTypes.String, IsRequired = false },
                new SchemaNode { Name = "status", Type = SchemaTypes.String, IsRequired = true, EnumValues = { "active", "paused" } },
                new SchemaNode { Name = "score", Type = SchemaTypes.Integer, IsRequired = true }
            }
        };

        var v2 = new SchemaNode
        {
            Title = "User v2", // non-breaking metadata
            Type = SchemaTypes.Object,
            AdditionalProperties = false, // breaking tightening
            Properties =
            {
                new SchemaNode { Name = "id", Type = SchemaTypes.Integer, IsRequired = true, Minimum = 10 }, // breaking raised min
                // "legacy" removed -> breaking
                new SchemaNode { Name = "status", Type = SchemaTypes.String, IsRequired = true, EnumValues = { "active", "archived" } }, // "paused" removed (breaking), "archived" added (non-breaking)
                new SchemaNode { Name = "score", Type = SchemaTypes.Number, IsRequired = false }, // int->number widening (non-breaking) + required->optional (non-breaking)
                new SchemaNode { Name = "mustHave", Type = SchemaTypes.String, IsRequired = true }, // new required (breaking)
                new SchemaNode { Name = "nickname", Type = SchemaTypes.String, IsRequired = false } // new optional (non-breaking)
            }
        };

        var diff = _differ.Diff(v1, v2);
        Assert.True(diff.HasBreakingChanges);
        Assert.False(diff.IsIdentical);

        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.PropertyRemoved && c.Severity == SchemaChangeSeverity.Breaking && c.Path == "$.legacy");
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.PropertyAdded && c.Severity == SchemaChangeSeverity.Breaking && c.Path == "$.mustHave");
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.PropertyAdded && c.Severity == SchemaChangeSeverity.NonBreaking && c.Path == "$.nickname");
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.ConstraintTightened && c.Severity == SchemaChangeSeverity.Breaking && c.Path == "$.id");
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.EnumValueRemoved && c.Severity == SchemaChangeSeverity.Breaking);
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.EnumValueAdded && c.Severity == SchemaChangeSeverity.NonBreaking);
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.AdditionalPropertiesChanged && c.Severity == SchemaChangeSeverity.Breaking);
        Assert.Contains(diff.Changes, c => c.Kind == SchemaChangeKind.TypeChanged && c.Severity == SchemaChangeSeverity.NonBreaking && c.Path == "$.score");

        var identical = _differ.Diff(v1, v1.Clone());
        Assert.True(identical.IsIdentical);
        Assert.False(identical.HasBreakingChanges);
    }
}

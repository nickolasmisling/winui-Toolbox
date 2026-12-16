using System.Text.Json;
using Toolbox.Extension.JsonSchemaBuilder.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class JsonSchemaBuilderCoreTests
{
    private readonly JsonSchemaInferrer _inferrer = new();
    private readonly JsonSchemaSerializer _serializer = new();
    private readonly JsonSchemaParser _parser = new();
    private readonly JsonSchemaValidator _validator = new();

    [Fact]
    public void Infer_HandlesNestedObjectsPrimitivesIntVsNumberNullableAndFormats()
    {
        const string json = """
        {
          "id": "550e8400-e29b-41d4-a716-446655440000",
          "email": "user@example.com",
          "site": "https://example.org/docs",
          "createdAt": "2026-01-15T09:30:00Z",
          "birthDate": "1990-05-20",
          "ip": "192.168.1.42",
          "count": 42,
          "ratio": 3.14,
          "active": true,
          "emptyNote": null,
          "nested": {
            "label": "hello",
            "scores": [1, 2.5, null]
          }
        }
        """;

        var root = _inferrer.Infer(json, new SchemaInferenceOptions
        {
            Title = "TestModel",
            RequireAllProperties = true,
            InferFormats = true,
            DisallowAdditionalProperties = true,
            IncludeExamples = true
        });

        Assert.Equal("TestModel", root.Title);
        Assert.Equal(SchemaTypes.Object, root.Type);
        Assert.Equal(false, root.AdditionalProperties);

        Assert.Equal(SchemaFormats.Uuid, root.FindProperty("id")?.Format);
        Assert.Equal(SchemaFormats.Email, root.FindProperty("email")?.Format);
        Assert.Equal(SchemaFormats.Uri, root.FindProperty("site")?.Format);
        Assert.Equal(SchemaFormats.DateTime, root.FindProperty("createdAt")?.Format);
        Assert.Equal(SchemaFormats.Date, root.FindProperty("birthDate")?.Format);
        Assert.Equal(SchemaFormats.Ipv4, root.FindProperty("ip")?.Format);

        Assert.Equal(SchemaTypes.Integer, root.FindProperty("count")?.Type);
        Assert.Equal("42", root.FindProperty("count")?.ExampleValue);
        Assert.Equal(SchemaTypes.Number, root.FindProperty("ratio")?.Type);
        Assert.Equal(SchemaTypes.Boolean, root.FindProperty("active")?.Type);
        Assert.Equal(SchemaTypes.Null, root.FindProperty("emptyNote")?.Type);
        Assert.True(root.FindProperty("emptyNote")?.Nullable);

        var nested = root.FindProperty("nested");
        Assert.NotNull(nested);
        Assert.Equal(SchemaTypes.Object, nested!.Type);
        Assert.Equal(false, nested.AdditionalProperties);

        // Array [1, 2.5, null] -> integer promoted to number AND Nullable = true
        var scores = nested.FindProperty("scores");
        Assert.NotNull(scores);
        Assert.Equal(SchemaTypes.Array, scores!.Type);
        Assert.NotNull(scores.Items);
        Assert.Equal(SchemaTypes.Number, scores.Items!.Type);
        Assert.True(scores.Items.Nullable);
    }

    [Fact]
    public void Infer_MergesHeterogeneousArrayObjects_MarksMissingKeysOptional_AndResolvesFormatConflicts()
    {
        const string json = """
        {
          "items": [
            {
              "id": 1,
              "score": 10,
              "contact": "a@example.com",
              "onlyFirst": "x",
              "nullableField": null
            },
            {
              "id": 2,
              "score": 9.5,
              "contact": "plain-text-not-email",
              "onlySecond": true,
              "nullableField": "now-a-string"
            },
            {
              "id": 3,
              "score": 8,
              "contact": "b@example.com",
              "onlyFirst": "y",
              "nullableField": "still-string"
            }
          ]
        }
        """;

        var root = _inferrer.Infer(json, new SchemaInferenceOptions
        {
            RequireAllProperties = true,
            InferFormats = true,
            MergeArrayObjectSchemas = true
        });

        var itemsProp = root.FindProperty("items");
        Assert.NotNull(itemsProp);
        var itemSchema = itemsProp!.Items;
        Assert.NotNull(itemSchema);
        Assert.Equal(SchemaTypes.Object, itemSchema!.Type);

        // Present in all 3 items -> required
        Assert.True(itemSchema.FindProperty("id")?.IsRequired);
        Assert.Equal(SchemaTypes.Integer, itemSchema.FindProperty("id")?.Type);

        // Promoted integer -> number across elements
        Assert.True(itemSchema.FindProperty("score")?.IsRequired);
        Assert.Equal(SchemaTypes.Number, itemSchema.FindProperty("score")?.Type);

        // Conflicting string format ("email" vs plain string) clears format
        Assert.True(itemSchema.FindProperty("contact")?.IsRequired);
        Assert.Null(itemSchema.FindProperty("contact")?.Format);

        // Missing from at least one object -> optional
        Assert.False(itemSchema.FindProperty("onlyFirst")?.IsRequired);
        Assert.False(itemSchema.FindProperty("onlySecond")?.IsRequired);

        // Null in first item + string in subsequent items -> string, Nullable = true
        var nullableField = itemSchema.FindProperty("nullableField");
        Assert.NotNull(nullableField);
        Assert.Equal(SchemaTypes.String, nullableField!.Type);
        Assert.True(nullableField.Nullable);
        Assert.True(nullableField.IsRequired);

        // Merged schema validates the original heterogeneous payload cleanly!
        var validation = _validator.Validate(json, root);
        Assert.True(validation.IsValid, string.Join("; ", validation.Issues.Select(i => $"{i.Path}: {i.Message}")));
    }

    [Fact]
    public void Infer_HandlesDuplicateKeysInArrayObjects_WithoutThrowing()
    {
        const string jsonWithDupKey = """[{"a": 1}, {"a": 2, "a": 3}]""";
        var root = _inferrer.Infer(jsonWithDupKey);
        Assert.Equal(SchemaTypes.Array, root.Type);
        Assert.NotNull(root.Items);
        Assert.Equal(SchemaTypes.Integer, root.Items!.FindProperty("a")?.Type);
    }

    [Theory]
    [InlineData(SchemaDraft.Draft202012, SchemaDraftExtensions.Draft202012Uri)]
    [InlineData(SchemaDraft.Draft201909, SchemaDraftExtensions.Draft201909Uri)]
    [InlineData(SchemaDraft.Draft07, SchemaDraftExtensions.Draft07Uri)]
    public void SerializeAndParse_RoundTripsAllDraftsAndAllConstraints(SchemaDraft draft, string expectedUri)
    {
        var root = new SchemaNode
        {
            Title = "OrderSchema",
            Description = "Complete constraint test schema",
            Type = SchemaTypes.Object,
            AdditionalProperties = false,
            Properties =
            {
                new SchemaNode
                {
                    Name = "code",
                    Type = SchemaTypes.String,
                    IsRequired = true,
                    Pattern = "^ORD-[0-9]{4}$",
                    MinLength = 8,
                    MaxLength = 8,
                    Description = "Order identifier",
                    ExampleValue = "ORD-1234"
                },
                new SchemaNode
                {
                    Name = "status",
                    Type = SchemaTypes.String,
                    IsRequired = true,
                    EnumValues = { "pending", "paid", "shipped" },
                    DefaultValue = "pending"
                },
                new SchemaNode
                {
                    Name = "amount",
                    Type = SchemaTypes.Number,
                    IsRequired = true,
                    Nullable = true,
                    Minimum = 0,
                    Maximum = 10000.5,
                    MultipleOf = 0.5
                },
                new SchemaNode
                {
                    Name = "tags",
                    Type = SchemaTypes.Array,
                    IsRequired = false,
                    MinItems = 1,
                    MaxItems = 5,
                    UniqueItems = true,
                    Items = new SchemaNode { Name = "items", Type = SchemaTypes.String, MinLength = 2 }
                }
            }
        };

        var serialized = _serializer.Serialize(root, draft);
        using (var doc = JsonDocument.Parse(serialized))
        {
            Assert.Equal(expectedUri, doc.RootElement.GetProperty("$schema").GetString());
        }

        var parsed = _parser.Parse(serialized);
        Assert.Equal(draft, parsed.Draft);
        Assert.Equal("OrderSchema", parsed.Root.Title);
        Assert.Equal("Complete constraint test schema", parsed.Root.Description);
        Assert.Equal(false, parsed.Root.AdditionalProperties);
        Assert.Equal(4, parsed.Root.Properties.Count);

        var code = parsed.Root.FindProperty("code")!;
        Assert.True(code.IsRequired);
        Assert.Equal("^ORD-[0-9]{4}$", code.Pattern);
        Assert.Equal(8, code.MinLength);
        Assert.Equal(8, code.MaxLength);
        Assert.Equal("ORD-1234", code.ExampleValue);

        var status = parsed.Root.FindProperty("status")!;
        Assert.Equal(["pending", "paid", "shipped"], status.EnumValues);
        Assert.Equal("pending", status.DefaultValue);

        var amount = parsed.Root.FindProperty("amount")!;
        Assert.True(amount.Nullable);
        Assert.Equal(0, amount.Minimum);
        Assert.Equal(10000.5, amount.Maximum);
        Assert.Equal(0.5, amount.MultipleOf);

        var tags = parsed.Root.FindProperty("tags")!;
        Assert.False(tags.IsRequired);
        Assert.Equal(1, tags.MinItems);
        Assert.Equal(5, tags.MaxItems);
        Assert.Equal(true, tags.UniqueItems);
        Assert.Equal(SchemaTypes.String, tags.Items?.Type);
        Assert.Equal(2, tags.Items?.MinLength);
    }

    [Fact]
    public void Validator_CatchesAllConstraintViolations()
    {
        var schema = new SchemaNode
        {
            Type = SchemaTypes.Object,
            AdditionalProperties = false,
            Properties =
            {
                new SchemaNode { Name = "id", Type = SchemaTypes.Integer, IsRequired = true, Minimum = 1, Maximum = 100, MultipleOf = 2 },
                new SchemaNode { Name = "email", Type = SchemaTypes.String, IsRequired = true, Format = SchemaFormats.Email },
                new SchemaNode { Name = "code", Type = SchemaTypes.String, IsRequired = true, MinLength = 3, MaxLength = 5, Pattern = "^[A-Z]+$" },
                new SchemaNode { Name = "role", Type = SchemaTypes.String, IsRequired = true, EnumValues = { "admin", "user" } },
                new SchemaNode { Name = "price", Type = SchemaTypes.Number, IsRequired = true, MultipleOf = 0.1 },
                new SchemaNode
                {
                    Name = "tags",
                    Type = SchemaTypes.Array,
                    IsRequired = true,
                    MinItems = 2,
                    MaxItems = 3,
                    UniqueItems = true,
                    Items = new SchemaNode { Name = "items", Type = SchemaTypes.String }
                }
            }
        };

        // Valid payload passes (including decimal multipleOf 0.3 / 0.1)
        const string validJson = """
        {
          "id": 10,
          "email": "dev@example.com",
          "code": "ABCD",
          "role": "admin",
          "price": 0.3,
          "tags": ["alpha", "beta"]
        }
        """;
        var validResult = _validator.Validate(validJson, schema);
        Assert.True(validResult.IsValid, string.Join("; ", validResult.Issues));

        // Invalid payload triggers every rule
        const string invalidJson = """
        {
          "id": 105,
          "email": "not-an-email",
          "code": "a1",
          "role": "guest",
          "price": 0.35,
          "tags": ["dup", "dup", "x", "y"],
          "extra": true
        }
        """;
        var invalidResult = _validator.Validate(invalidJson, schema);
        Assert.False(invalidResult.IsValid);
        var rules = invalidResult.Issues.Select(i => i.Rule).ToHashSet();
        Assert.Contains("maximum", rules);
        Assert.Contains("multipleOf", rules);
        Assert.Contains("format", rules);
        Assert.Contains("minLength", rules);
        Assert.Contains("pattern", rules);
        Assert.Contains("enum", rules);
        Assert.Contains("maxItems", rules);
        Assert.Contains("uniqueItems", rules);
        Assert.Contains("additionalProperties", rules);

        // Missing required property + type mismatch (float for integer)
        const string missingAndTypeJson = """{ "id": 2.5 }""";
        var missingResult = _validator.Validate(missingAndTypeJson, schema);
        Assert.Contains(missingResult.Issues, i => i.Path == "$.id" && i.Rule == "type");
        Assert.Contains(missingResult.Issues, i => i.Path == "$.email" && i.Rule == "required");

        // Invalid JSON syntax & invalid schema JSON
        var badJson = _validator.Validate("{bad", schema);
        Assert.False(badJson.IsValid);
        Assert.Contains(badJson.Issues, i => i.Rule == "json");

        var badSchema = _validator.Validate("{}", "not-json");
        Assert.False(badSchema.IsValid);
        Assert.Contains(badSchema.Issues, i => i.Rule == "schema");
    }

    [Fact]
    public void FormatHelper_ValidatesAndDetectsCommonFormatsAccurately()
    {
        Assert.Equal(SchemaFormats.Uuid, SchemaFormatHelper.DetectFormat("550e8400-e29b-41d4-a716-446655440000"));
        Assert.Equal(SchemaFormats.DateTime, SchemaFormatHelper.DetectFormat("2026-06-01T14:22:10Z"));
        Assert.Equal(SchemaFormats.Date, SchemaFormatHelper.DetectFormat("2024-02-29")); // valid leap year
        Assert.Null(SchemaFormatHelper.DetectFormat("2025-02-29")); // invalid non-leap day
        Assert.Equal(SchemaFormats.Email, SchemaFormatHelper.DetectFormat("ada.lovelace@example.org"));
        Assert.Equal(SchemaFormats.Ipv4, SchemaFormatHelper.DetectFormat("127.0.0.1"));
        Assert.Equal(SchemaFormats.Uri, SchemaFormatHelper.DetectFormat("https://json-schema.org/draft/2020-12/schema"));

        Assert.False(SchemaFormatHelper.IsValidEmail("bad..dots@example.com"));
        Assert.False(SchemaFormatHelper.IsValidIpv4("256.1.1.1"));
        Assert.True(SchemaFormatHelper.IsValidIpv6("2001:db8::1"));
        Assert.False(SchemaFormatHelper.IsValidDateTime("2026-06-01T25:00:00Z"));
        Assert.True(SchemaFormatHelper.IsValidFormat("anything", "custom-unknown-format"));
    }

    [Fact]
    public void SchemaTemplates_AllFiveTemplates_InferSerializeParseAndSelfValidate()
    {
        Assert.Equal(5, SchemaTemplates.All.Count);

        foreach (var template in SchemaTemplates.All)
        {
            Assert.NotNull(SchemaTemplates.FindById(template.Id));
            var inferred = _inferrer.Infer(template.SampleJson, new SchemaInferenceOptions
            {
                Draft = template.DefaultDraft,
                Title = template.Name,
                InferFormats = true,
                MergeArrayObjectSchemas = true
            });

            var serialized = _serializer.Serialize(inferred, template.DefaultDraft);
            var parsed = _parser.Parse(serialized);
            Assert.Equal(template.DefaultDraft, parsed.Draft);

            var validation = _validator.Validate(template.SampleJson, serialized);
            Assert.True(validation.IsValid, $"Template '{template.Name}' failed self-validation: {string.Join("; ", validation.Issues)}");
        }
    }
}

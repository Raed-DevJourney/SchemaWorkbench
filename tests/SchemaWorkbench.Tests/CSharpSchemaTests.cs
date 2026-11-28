using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SchemaWorkbench.Core.CSharp;

namespace SchemaWorkbench.Tests;

public sealed class CSharpSchemaTests
{
    [Fact]
    public void AppliesSerializationAndValidationAttributesToTheWireContract()
    {
        CSharpSchemaSource source = CSharpSchemaSource.Parse("""
            using System.ComponentModel;
            using System.ComponentModel.DataAnnotations;
            using System.Text.Json.Serialization;

            namespace Demo;

            [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
            [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
            [Description("Shipping details")]
            public class Shipment : Entity
            {
                [Required, StringLength(20, MinimumLength = 2), JsonPropertyName("customer_name")]
                public string? CustomerName { get; init; }

                [RegularExpression("[A-Z]{2}")]
                public string Region { get; init; } = "";

                [Range(1, 10, MaximumIsExclusive = true)]
                public int Quantity { get; init; }

                [JsonIgnore]
                public string Secret { get; init; } = "";

                [JsonInclude]
                internal bool Available;

                public bool IgnoredField;

                [JsonNamingPolicy(JsonKnownNamingPolicy.SnakeCaseLower)]
                public string? CustomerNotes { get; init; }

                public required string SourceName { get; init; }

                [JsonRequired]
                public int? BatchNumber { get; init; }
            }

            public class Entity { public int Id { get; init; } }
            """);

        Assert.Empty(source.Diagnostics);
        Assert.Equal(["Demo.Shipment", "Demo.Entity"], source.RootTypes.Select(type => type.Id));
        JsonObject generated = source.Generate("Demo.Shipment", out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal("Shipping details", generated["description"]!.GetValue<string>());
        Assert.Equal(["customer_name", "sourceName", "batchNumber"], ((JsonArray)generated["required"]!).Select(item => item!.GetValue<string>()));
        Assert.Null(generated["properties"]!["secret"]);
        Assert.Null(generated["properties"]!["ignoredField"]);
        Assert.NotNull(generated["properties"]!["available"]);

        JsonSchema schema = ReadAndValidate(generated);
        Assert.True(Accepts(schema, """{"customer_name":"Amy","region":"GB","sourceName":"Sales","batchNumber":null,"quantity":4,"customer_notes":null,"id":8,"available":true}"""));
        Assert.False(Accepts(schema, """{"customer_name":null,"sourceName":"Sales","batchNumber":0}"""));
        Assert.False(Accepts(schema, """{"customer_name":"  ","sourceName":"Sales","batchNumber":0}"""));
        Assert.False(Accepts(schema, """{"customer_name":"Amy","sourceName":"Sales","batchNumber":0,"quantity":10}"""));
        Assert.False(Accepts(schema, """{"customer_name":"Amy","sourceName":"Sales","batchNumber":0,"region":"AGB"}"""));
        Assert.False(Accepts(schema, """{"customer_name":"Amy","sourceName":"Sales","batchNumber":0,"secret":"code"}"""));
        Assert.False(Accepts(schema, """{"customer_name":"Amy","sourceName":"Sales"}"""));
    }

    [Fact]
    public void FollowsRecursiveReferencesAndKeepsNullableGenericInstantiationsDistinct()
    {
        CSharpSchemaSource source = CSharpSchemaSource.Parse("""
            using System.ComponentModel;

            namespace Demo;

            public record Tree(List<Tree?> Children, Dictionary<string, Leaf?> Leaves, Box<string> Text, Box<string?> OptionalText);
            public record Leaf([property: Description("Sample value")] bool Value, Tree? Parent);
            public class Box<T> { public T Value { get; init; } = default!; }
            """);

        Assert.Empty(source.Diagnostics);
        Assert.DoesNotContain(source.RootTypes, type => type.DisplayName.Contains("Box", StringComparison.Ordinal));
        JsonObject generated = source.Generate("Demo.Tree", out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal("#", generated["properties"]!["Children"]!["items"]!["anyOf"]![0]!["$ref"]!.GetValue<string>());
        Assert.Equal("Sample value", generated["$defs"]!["Demo.Leaf"]!["properties"]!["Value"]!["description"]!.GetValue<string>());

        JsonSchema schema = ReadAndValidate(generated);
        Assert.True(Accepts(schema, """{"Children":[null,{"Children":[null]}],"Leaves":{"a":null,"b":{"Value":true,"Parent":null}},"Text":{"Value":"a"},"OptionalText":{"Value":null}}"""));
        Assert.False(Accepts(schema, """{"Children":[42]}"""));
        Assert.False(Accepts(schema, """{"Leaves":{"a":{"Value":42}}}"""));
        Assert.False(Accepts(schema, """{"Text":{"Value":null}}"""));
        Assert.False(Accepts(schema, """{"OptionalText":{"Value":42}}"""));
    }

    [Fact]
    public void RepresentsBuiltInConvertersAndExtensionData()
    {
        CSharpSchemaSource source = CSharpSchemaSource.Parse("""
            using System.Text.Json;
            using System.Text.Json.Serialization;

            public class Document
            {
                [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
                public int Votes { get; init; }
                public Kind Category { get; init; }
                public byte[] Payload { get; init; } = [];
                public Guid Id { get; init; }
                [JsonExtensionData]
                public Dictionary<string, JsonElement> Extra { get; init; } = [];
            }

            [JsonConverter(typeof(JsonStringEnumConverter<Kind>))]
            public enum Kind { First, [JsonStringEnumMemberName("Second value")] Second }
            """);

        Assert.Empty(source.Diagnostics);
        JsonObject generated = source.Generate("Document", out var diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal("base64", generated["properties"]!["Payload"]!["contentEncoding"]!.GetValue<string>());
        Assert.Equal("uuid", generated["properties"]!["Id"]!["format"]!.GetValue<string>());
        Assert.Null(generated["properties"]!["Extra"]);
        Assert.NotNull(generated["additionalProperties"]);

        JsonSchema schema = ReadAndValidate(generated);
        Assert.True(Accepts(schema, """{"Votes":"12","Category":"Second value","Payload":"aGk=","runtime":null}"""));
        Assert.True(Accepts(schema, """{"Votes":12,"Category":1,"runtime":{"any":true}}"""));
        Assert.False(Accepts(schema, """{"Votes":"12.5"}"""));
        Assert.False(Accepts(schema, """{"Category":"Third"}"""));
        Assert.False(Accepts(schema, """{"Payload":[0]}"""));
    }

    [Fact]
    public void RetainsWideIntegerBoundsAndProducesAValidLengthKeyword()
    {
        CSharpSchemaSource source = CSharpSchemaSource.Parse("""
            using System.ComponentModel.DataAnnotations;

            public class Counters
            {
                [Range(typeof(ulong), "0", "18446744073709551614")]
                public ulong Count { get; init; }

                [MaxLength(4)]
                public byte[] Bytes { get; init; } = [];

                [MinLength(-1), MaxLength(4)]
                public List<int> Items { get; init; } = [];
            }
            """);

        Assert.Empty(source.Diagnostics);
        JsonObject generated = source.Generate("Counters");
        Assert.Equal("18446744073709551614", generated["properties"]!["Count"]!["maximum"]!.ToJsonString());
        Assert.Null(generated["properties"]!["Bytes"]!["maxLength"]);
        Assert.Null(generated["properties"]!["Items"]!["minItems"]);
        Assert.Equal(4, generated["properties"]!["Items"]!["maxItems"]!.GetValue<int>());
        ReadAndValidate(generated);
    }

    [Fact]
    public void ReportsMissingTypesAndCustomConvertersWithoutExecutingUserCode()
    {
        CSharpSchemaSource source = CSharpSchemaSource.Parse("""
            using System.Text.Json;
            using System.Text.Json.Serialization;

            public class Document
            {
                public MissingDependency Unknown { get; init; }
                [JsonConverter(typeof(CustomConverter))]
                public int Custom { get; init; }
            }

            public sealed class CustomConverter : JsonConverter<int>
            {
                public CustomConverter() => throw new InvalidOperationException("This must never execute.");
                public override int Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new InvalidOperationException();
                public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => throw new InvalidOperationException();
            }
            """);

        Assert.Contains(source.Diagnostics, diagnostic => diagnostic.Contains("CS0246", StringComparison.Ordinal));
        JsonObject generated = source.Generate("Document", out var diagnostics);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Contains("Unknown", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Contains("custom converter", StringComparison.Ordinal));
        Assert.True(Accepts(ReadAndValidate(generated), """{"Unknown":{},"Custom":false}"""));
    }

    [Fact]
    public void ReportsMalformedSourceAndRejectsArbitraryRootIds()
    {
        CSharpSchemaSource malformed = CSharpSchemaSource.Parse("class Sample { string Value { get; set; }");
        Assert.NotEmpty(malformed.Diagnostics);
        Assert.Throws<FormatException>(() => malformed.Generate("Sample"));

        CSharpSchemaSource valid = CSharpSchemaSource.Parse("class Sample { }");
        Assert.Throws<ArgumentException>(() => valid.Generate("Other"));
    }

    private static JsonSchema ReadAndValidate(JsonObject generated)
    {
        string schemaText = generated.ToJsonString();
        Assert.True(Accepts(MetaSchemas.Draft202012, schemaText));
        return JsonSchema.FromText(schemaText);
    }

    private static bool Accepts(JsonSchema schema, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return schema.Evaluate(document.RootElement).IsValid;
    }
}

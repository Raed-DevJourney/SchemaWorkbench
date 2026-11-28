using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SchemaWorkbench.Core.JsonSamples;

namespace SchemaWorkbench.Tests;

public sealed class JsonSampleSchemaTests
{
    [Fact]
    public void MixedNestedSampleProducesValidDraft202012Schema()
    {
        const string sample = """
            [
              {"id": 1, "value": null, "extra": "yes", "details": {"left": true}},
              {"id": 2.3, "value": [null, true], "details": {"right": false}},
              false,
              [1, 2],
              [],
              "raw"
            ]
            """;

        var generated = JsonSampleSchemaGenerator.Generate(sample);
        var schemaText = generated.ToJsonString();

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", generated["$schema"]!.GetValue<string>());
        Assert.True(Accepts(MetaSchemas.Draft202012, schemaText));
        var schema = JsonSchema.FromText(schemaText);
        Assert.True(Accepts(schema, sample));
        Assert.True(Accepts(schema, """[{"id": 4, "value": [false], "details": {}}, [3], false]"""));
        Assert.False(Accepts(schema, """[{"value": null, "details": {}}]"""));
        Assert.False(Accepts(schema, """[{"id": 4, "value": [3], "details": {}}]"""));
        Assert.False(Accepts(schema, """[{"id": 4, "value": null, "details": {"left": 1}}]"""));
        Assert.False(Accepts(schema, """[[false]]"""));
        Assert.False(Accepts(schema, """[null]"""));
    }

    [Fact]
    public void RequiredPropertiesAreSharedByAllObservedObjects()
    {
        var generated = JsonSampleSchemaGenerator.Generate("""[{"id":1,"extra":true},{"id":2}]""");
        var required = Assert.IsType<JsonArray>(generated["items"]!["required"]);
        Assert.Equal("id", Assert.Single(required)!.GetValue<string>());

        var schema = JsonSchema.FromText(generated.ToJsonString());
        Assert.True(Accepts(schema, """[{"id":50}]"""));
        Assert.False(Accepts(schema, """[{}]"""));
        Assert.False(Accepts(schema, """[{"id":1.5}]"""));
        Assert.False(Accepts(schema, """[{"id":50,"extra":4}]"""));

        var withEmptyObject = JsonSampleSchemaGenerator.Generate("""[{"id":1},{}]""");
        Assert.Null(withEmptyObject["items"]!["required"]);
    }

    [Fact]
    public void EmptyArrayLeavesItemTypeUnconstrained()
    {
        var generated = JsonSampleSchemaGenerator.Generate("[]");
        Assert.Null(generated["items"]);
        Assert.True(Accepts(JsonSchema.FromText(generated.ToJsonString()), """[null, false, {}, 0, ""]"""));
    }

    [Fact]
    public void PreservesEmptyAndCaseSensitiveObjectMemberNames()
    {
        var generated = JsonSampleSchemaGenerator.Generate("""{"":1,"A":false,"a":"test","~ /":null}""");
        var properties = Assert.IsType<JsonObject>(generated["properties"]);

        Assert.Equal(4, properties.Count);
        Assert.Equal("integer", properties[""]!["type"]!.GetValue<string>());
        Assert.Equal("boolean", properties["A"]!["type"]!.GetValue<string>());
        Assert.Equal("string", properties["a"]!["type"]!.GetValue<string>());
        Assert.Equal("null", properties["~ /"]!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("null", "null")]
    [InlineData("true", "boolean")]
    [InlineData("\"content\"", "string")]
    [InlineData("{}", "object")]
    [InlineData("[]", "array")]
    [InlineData("1234567890123456789012345678901", "integer")]
    [InlineData("0.0", "integer")]
    [InlineData("-0e-1234567890123456789012345678901", "integer")]
    [InlineData("-1000e-3", "integer")]
    [InlineData("12e-1", "number")]
    [InlineData("0.0012e4", "integer")]
    [InlineData("0.0012e3", "number")]
    [InlineData("1e2147483648", "integer")]
    [InlineData("1e-2147483649", "number")]
    [InlineData("100E-00000000000000000000000000000000000000000000002", "integer")]
    [InlineData("10E-00000000000000000000000000000000000000000000002", "number")]
    [InlineData("0.000000000000000000000000000000000001", "number")]
    public void InfersScalarAndNumericalTypesWithoutConvertingToFloatingPoint(string sample, string type)
    {
        Assert.Equal(type, JsonSampleSchemaGenerator.Generate(sample)["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("[1,]")]
    [InlineData("true false")]
    [InlineData("{\"a\":2,\"a\":3}")]
    [InlineData("{\"a\":2,\"\\u0061\":3}")]
    public void RejectsMalformedOrAmbiguousJson(string sample)
    {
        Assert.ThrowsAny<JsonException>(() => JsonSampleSchemaGenerator.Generate(sample));
    }

    [Fact]
    public void PreservesMaximumSupportedSourceNesting()
    {
        const int sourceDepth = 64;
        var sample = string.Concat(Enumerable.Repeat("{\"child\":", sourceDepth)) + "null" + new string('}', sourceDepth);

        var generated = JsonSampleSchemaGenerator.Generate(sample);
        var schemaText = generated.ToJsonString(new JsonSerializerOptions { MaxDepth = 160 });
        using var document = JsonDocument.Parse(schemaText, new JsonDocumentOptions { MaxDepth = 160 });

        var current = document.RootElement;
        for (var depth = 0; depth < sourceDepth; depth++)
        {
            Assert.Equal("object", current.GetProperty("type").GetString());
            current = current.GetProperty("properties").GetProperty("child");
        }

        Assert.Equal("null", current.GetProperty("type").GetString());
    }

    private static bool Accepts(JsonSchema schema, string json)
    {
        using var document = JsonDocument.Parse(json);
        return schema.Evaluate(document.RootElement).IsValid;
    }
}

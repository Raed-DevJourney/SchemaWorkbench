using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;

namespace SchemaWorkbench.Core.CSharp;

internal static class ValidationAnnotations
{
    public static void Apply(JsonObject schema, ImmutableArray<AttributeData> attributes, string path, Action<string> warn)
    {
        string? jsonType = schema["type"]?.GetValue<string>();
        if ((jsonType is "string" or "array" || schema.ContainsKey("additionalProperties")) && !schema.ContainsKey("contentEncoding"))
        {
            ApplyLength(schema, attributes, jsonType);
        }

        if (jsonType == "string")
        {
            ApplyStringConstraints(schema, attributes, path, warn);
        }

        if (jsonType is "number" or "integer" && attributes.Validation("RangeAttribute") is { } range)
        {
            ApplyRange(schema, range, path, warn);
        }
    }

    private static void ApplyLength(JsonObject schema, ImmutableArray<AttributeData> attributes, string? jsonType)
    {
        string suffix = jsonType switch
        {
            "string" => "Length",
            "array" => "Items",
            _ => "Properties"
        };

        AttributeData? length = attributes.Validation("LengthAttribute");
        AttributeData? stringLength = jsonType == "string" ? attributes.Validation("StringLengthAttribute") : null;
        ApplyMinimum(schema, "min" + suffix, Length(attributes.Validation("MinLengthAttribute")?.Argument().Value));
        ApplyMinimum(schema, "min" + suffix, Length(length?.Argument().Value));
        ApplyMinimum(schema, "min" + suffix, Length(stringLength?.Named("MinimumLength").Value));
        ApplyMaximum(schema, "max" + suffix, Length(attributes.Validation("MaxLengthAttribute")?.Argument().Value));
        ApplyMaximum(schema, "max" + suffix, Length(length?.Argument(1).Value));
        ApplyMaximum(schema, "max" + suffix, Length(stringLength?.Argument().Value));
    }

    private static void ApplyStringConstraints(JsonObject schema, ImmutableArray<AttributeData> attributes, string path, Action<string> warn)
    {
        if (attributes.Validation("RequiredAttribute") is { } required && required.Named("AllowEmptyStrings").Value is not true)
        {
            ApplyMinimum(schema, "minLength", JsonValue.Create(1));
            AddPattern(schema, @"\S");
        }

        if (attributes.Validation("RegularExpressionAttribute")?.Argument().Value is string pattern)
        {
            if (HasDotNetOnlyRegexFeatures(pattern))
            {
                warn($"{path}: the .NET regular expression uses syntax that cannot be translated to a JSON Schema pattern.");
            }
            else
            {
                // RegularExpressionAttribute ignores the empty string and otherwise requires a full match.
                AddPattern(schema, $@"^(?:|(?:{pattern}))(?![\s\S])");
            }
        }

        string? format = attributes.Validation("DataTypeAttribute")?.Argument().EnumName() switch
        {
            "EmailAddress" => "email",
            "Url" => "uri",
            "Date" => "date",
            "Time" => "time",
            "DateTime" => "date-time",
            _ => null
        };
        format = attributes.Validation("EmailAddressAttribute") is not null ? "email" : format;
        format = attributes.Validation("UrlAttribute") is not null ? "uri" : format;
        if (format is not null && schema["format"] is null)
        {
            schema["format"] = format;
        }
    }

    private static bool HasDotNetOnlyRegexFeatures(string pattern) => pattern.Contains("(?i", StringComparison.Ordinal)
        || pattern.Contains("(?m", StringComparison.Ordinal) || pattern.Contains("(?s", StringComparison.Ordinal)
        || pattern.Contains("(?x", StringComparison.Ordinal) || pattern.Contains("(?n", StringComparison.Ordinal)
        || pattern.Contains("(?-", StringComparison.Ordinal) || pattern.Contains("(?>", StringComparison.Ordinal)
        || pattern.Contains("(?(", StringComparison.Ordinal) || pattern.Contains("(?<", StringComparison.Ordinal)
        || pattern.Contains(@"\A", StringComparison.Ordinal) || pattern.Contains(@"\z", StringComparison.Ordinal)
        || pattern.Contains(@"\Z", StringComparison.Ordinal) || pattern.Contains(@"\p{Is", StringComparison.Ordinal)
        || pattern.Contains("-[", StringComparison.Ordinal);

    private static void AddPattern(JsonObject schema, string pattern)
    {
        if (schema["pattern"] is null)
        {
            schema["pattern"] = pattern;
            return;
        }

        if (schema["allOf"] is not JsonArray requirements)
        {
            schema["allOf"] = requirements = [];
        }

        requirements.Add(new JsonObject { ["pattern"] = pattern });
    }

    private static void ApplyRange(JsonObject schema, AttributeData range, string path, Action<string> warn)
    {
        int firstIndex = range.ConstructorArguments.Length == 3 ? 1 : 0;
        JsonValue? minimum = Number(range.Argument(firstIndex).Value);
        JsonValue? maximum = Number(range.Argument(firstIndex + 1).Value);
        if (minimum is null || maximum is null)
        {
            warn($"{path}: Range bounds could not be converted to JSON numbers.");
            return;
        }

        ApplyMinimum(schema, range.Named("MinimumIsExclusive").Value is true ? "exclusiveMinimum" : "minimum", minimum);
        ApplyMaximum(schema, range.Named("MaximumIsExclusive").Value is true ? "exclusiveMaximum" : "maximum", maximum);
    }

    private static JsonValue? Number(object? value) => value switch
    {
        int number => JsonValue.Create(number),
        double number when double.IsFinite(number) => JsonValue.Create(number),
        string text when BigInteger.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out BigInteger number) =>
            (JsonValue)JsonNode.Parse(number.ToString(CultureInfo.InvariantCulture))!,
        string text when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) => JsonValue.Create(number),
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) => JsonValue.Create(number),
        _ => null
    };

    private static JsonValue? Length(object? value) => value is int length && length >= 0 ? JsonValue.Create(length) : null;

    private static int CompareNumbers(JsonNode left, JsonNode right)
    {
        string first = left.ToJsonString();
        string second = right.ToJsonString();
        CultureInfo invariant = CultureInfo.InvariantCulture;
        if (BigInteger.TryParse(first, NumberStyles.Integer, invariant, out BigInteger leftInteger)
            && BigInteger.TryParse(second, NumberStyles.Integer, invariant, out BigInteger rightInteger))
        {
            return leftInteger.CompareTo(rightInteger);
        }

        if (decimal.TryParse(first, NumberStyles.Float, invariant, out decimal leftDecimal)
            && decimal.TryParse(second, NumberStyles.Float, invariant, out decimal rightDecimal))
        {
            return leftDecimal.CompareTo(rightDecimal);
        }

        double leftDouble = double.Parse(first, NumberStyles.Float, invariant);
        double rightDouble = double.Parse(second, NumberStyles.Float, invariant);
        return leftDouble.CompareTo(rightDouble);
    }

    private static void ApplyMinimum(JsonObject schema, string keyword, JsonValue? bound)
    {
        if (bound is not null && (schema[keyword] is not { } oldBound || CompareNumbers(oldBound, bound) < 0))
        {
            schema[keyword] = bound;
        }
    }

    private static void ApplyMaximum(JsonObject schema, string keyword, JsonValue? bound)
    {
        if (bound is not null && (schema[keyword] is not { } oldBound || CompareNumbers(oldBound, bound) > 0))
        {
            schema[keyword] = bound;
        }
    }
}

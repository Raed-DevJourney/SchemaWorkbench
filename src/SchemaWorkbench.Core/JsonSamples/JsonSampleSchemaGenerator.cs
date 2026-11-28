using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SchemaWorkbench.Core.JsonSamples;

public static class JsonSampleSchemaGenerator
{
    /// <summary>Infers a JSON Schema Draft 2020-12 schema from one JSON sample.</summary>
    /// <exception cref="JsonException">The sample is malformed or has duplicate object member names.</exception>
    public static JsonObject Generate(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowDuplicateProperties = false
        });

        var shape = new SampleShape();
        shape.Observe(document.RootElement);

        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema"
        };
        shape.WriteSchema(schema);
        return schema;
    }

    [Flags]
    private enum JsonTypes
    {
        Object = 1,
        Array = 2,
        String = 4,
        Integer = 8,
        Number = 16,
        Boolean = 32,
        Null = 64
    }

    private sealed class SampleShape
    {
        private static readonly (JsonTypes Flag, string Name)[] TypeNames =
        [
            (JsonTypes.Object, "object"),
            (JsonTypes.Array, "array"),
            (JsonTypes.String, "string"),
            (JsonTypes.Integer, "integer"),
            (JsonTypes.Number, "number"),
            (JsonTypes.Boolean, "boolean"),
            (JsonTypes.Null, "null")
        ];

        private JsonTypes _types;
        private int _objectCount;
        private Dictionary<string, PropertyObservation>? _properties;
        private SampleShape? _arrayItems;

        public void Observe(JsonElement value)
        {
            _types |= value.ValueKind switch
            {
                JsonValueKind.Object => JsonTypes.Object,
                JsonValueKind.Array => JsonTypes.Array,
                JsonValueKind.String => JsonTypes.String,
                JsonValueKind.Number => IsMathematicalInteger(value.GetRawText()) ? JsonTypes.Integer : JsonTypes.Number,
                JsonValueKind.False or JsonValueKind.True => JsonTypes.Boolean,
                JsonValueKind.Null => JsonTypes.Null,
                _ => throw new InvalidOperationException($"Unexpected JSON value kind {value.ValueKind}.")
            };

            if (value.ValueKind is JsonValueKind.Object)
            {
                ObserveObject(value);
            }
            else if (value.ValueKind is JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                {
                    (_arrayItems ??= new SampleShape()).Observe(item);
                }
            }
        }

        private void ObserveObject(JsonElement value)
        {
            _objectCount++;
            foreach (var property in value.EnumerateObject())
            {
                _properties ??= new Dictionary<string, PropertyObservation>(StringComparer.Ordinal);
                if (!_properties.TryGetValue(property.Name, out var observation))
                {
                    observation = new PropertyObservation();
                    _properties.Add(property.Name, observation);
                }

                observation.ObjectCount++;
                observation.Shape.Observe(property.Value);
            }
        }

        public void WriteSchema(JsonObject schema)
        {
            var types = _types;
            if (types.HasFlag(JsonTypes.Number))
            {
                types &= ~JsonTypes.Integer;
            }

            var names = TypeNames.Where(entry => types.HasFlag(entry.Flag)).Select(entry => entry.Name).ToArray();
            if (names.Length == 1)
            {
                schema["type"] = names[0];
            }
            else
            {
                var typeArray = new JsonArray();
                foreach (var name in names)
                {
                    typeArray.Add(name);
                }

                schema["type"] = typeArray;
            }

            if (_properties is { } properties)
            {
                WriteObjectKeywords(schema, properties);
            }

            if (_arrayItems is not null)
            {
                var items = new JsonObject();
                _arrayItems.WriteSchema(items);
                schema["items"] = items;
            }
        }

        private void WriteObjectKeywords(JsonObject schema, Dictionary<string, PropertyObservation> observations)
        {
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var (name, observation) in observations)
            {
                var propertySchema = new JsonObject();
                observation.Shape.WriteSchema(propertySchema);
                properties[name] = propertySchema;
                if (observation.ObjectCount == _objectCount)
                {
                    required.Add(name);
                }
            }

            schema["properties"] = properties;
            if (required.Count > 0)
            {
                schema["required"] = required;
            }
        }

        private sealed class PropertyObservation
        {
            public int ObjectCount { get; set; }
            public SampleShape Shape { get; } = new();
        }
    }

    private static bool IsMathematicalInteger(ReadOnlySpan<char> number)
    {
        var exponentMarker = number.IndexOfAny('e', 'E');
        var significand = exponentMarker < 0 ? number : number[..exponentMarker];
        var decimalPoint = significand.IndexOf('.');
        if (decimalPoint < 0 && exponentMarker < 0)
        {
            return true;
        }

        var lastNonZero = significand.LastIndexOfAnyInRange('1', '9');
        if (lastNonZero < 0)
        {
            return true;
        }

        // Count how far the decimal point must move after discarding trailing zeros.
        var fractionalDigits = decimalPoint < 0 ? 0 : significand.Length - decimalPoint - 1;
        var trailingZeros = significand.Length - lastNonZero - 1;
        if (decimalPoint > lastNonZero)
        {
            trailingZeros--;
        }

        var minimumExponent = fractionalDigits - trailingZeros;
        if (exponentMarker < 0)
        {
            return minimumExponent <= 0;
        }

        var exponent = number[(exponentMarker + 1)..];
        var negative = exponent[0] == '-';
        if (exponent[0] is '-' or '+')
        {
            exponent = exponent[1..];
        }

        exponent = exponent.TrimStart('0');
        if (exponent.IsEmpty)
        {
            return minimumExponent <= 0;
        }

        if (!int.TryParse(exponent, NumberStyles.None, CultureInfo.InvariantCulture, out var magnitude))
        {
            // JSON permits exponents that exceed the digit count in any .NET string.
            return !negative;
        }

        return (negative ? -magnitude : magnitude) >= minimumExponent;
    }
}

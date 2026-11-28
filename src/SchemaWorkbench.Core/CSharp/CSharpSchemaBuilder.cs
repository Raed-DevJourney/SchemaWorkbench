using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;

namespace SchemaWorkbench.Core.CSharp;

internal sealed class CSharpSchemaBuilder(IAssemblySymbol sourceAssembly, INamedTypeSymbol root)
{
    private const string Draft = "https://json-schema.org/draft/2020-12/schema";
    private const int MaximumDepth = 80;
    private const int MaximumDefinitions = 256;
    private static readonly SymbolDisplayFormat DefinitionNameFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private readonly JsonObject definitions = new();
    private readonly List<string> diagnostics = [];

    public IReadOnlyList<string> Diagnostics => diagnostics;

    public JsonObject Build()
    {
        JsonObject shape = BuildShape(root, null, JsonNumberHandling.Strict, root.Name, 0);
        var schema = new JsonObject { ["$schema"] = Draft, ["title"] = ClrShapes.FullName(root) };
        AddDescription(schema, root, root.GetAttributes());
        foreach ((string name, JsonNode? value) in shape)
        {
            schema[name] = value?.DeepClone();
        }

        if (definitions.Count > 0)
        {
            schema["$defs"] = definitions;
        }

        return schema;
    }

    private JsonObject BuildValue(ITypeSymbol type, AttributeData? converter, JsonNumberHandling handling, string path,
        int depth, ISymbol? member = null, ImmutableArray<AttributeData> attributes = default)
    {
        bool nullable = type.NullableAnnotation != NullableAnnotation.NotAnnotated && type.IsReferenceType;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } underlying)
        {
            type = underlying.TypeArguments[0];
            nullable = true;
        }

        if (member is not null)
        {
            nullable = (nullable || HasCodeAnalysisAttribute(attributes, "AllowNullAttribute"))
                && !HasCodeAnalysisAttribute(attributes, "DisallowNullAttribute")
                && attributes.Validation("RequiredAttribute") is null;
        }

        JsonObject schema = BuildShape(type, converter, handling, path, depth);
        if (member is not null)
        {
            ValidationAnnotations.Apply(schema, attributes, path, Warn);
        }

        bool hasRange = member is not null && attributes.Validation("RangeAttribute") is not null;
        schema = ApplyNumberHandling(schema, type, handling, hasRange, path);
        if (nullable)
        {
            schema = AddNull(schema);
        }
        else if (member is not null && (HasCodeAnalysisAttribute(attributes, "DisallowNullAttribute")
            || attributes.Validation("RequiredAttribute") is not null) && schema["type"] is null)
        {
            schema["not"] = ClrShapes.Type("null");
        }

        if (member is not null)
        {
            AddDescription(schema, member, attributes);
            if (attributes.Validation("DisplayAttribute")?.Named("Name").Value is string title && title.Length > 0)
            {
                schema["title"] = title;
            }
        }

        return schema;
    }

    private JsonObject BuildShape(ITypeSymbol type, AttributeData? converter, JsonNumberHandling handling, string path, int depth)
    {
        if (depth > MaximumDepth)
        {
            Warn($"{path}: the schema nesting limit was reached.");
            return new JsonObject();
        }

        if (type.TypeKind is TypeKind.Error or TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer || type.IsRefLikeType)
        {
            Warn($"{path}: no JSON shape is known for {ClrShapes.FullName(type)}.");
            return new JsonObject();
        }

        converter ??= type.JsonOrDerived("JsonConverterAttribute");
        bool usesStringEnumConverter = IsStringEnumConverter(converter);
        if (converter is not null && !(type.TypeKind == TypeKind.Enum && usesStringEnumConverter))
        {
            Warn($"{path}: the JSON shape of the custom converter for {ClrShapes.FullName(type)} could not be inferred.");
            return new JsonObject();
        }

        if (depth > 0 && handling == JsonNumberHandling.Strict && SymbolEqualityComparer.Default.Equals(type, root))
        {
            return RootReference();
        }

        if (type is IArrayTypeSymbol array)
        {
            return BuildArray(array, handling, path, depth);
        }

        if (ClrShapes.Scalar(type) is { } scalar)
        {
            return scalar;
        }

        if (type is not INamedTypeSymbol named)
        {
            return new JsonObject();
        }

        if (named.TypeKind == TypeKind.Enum)
        {
            return EnumSchema.Build(named, usesStringEnumConverter);
        }

        if (BuildCollection(named, handling, path, depth) is { } collection)
        {
            return collection;
        }

        if (IsSourceType(named) || IsFrameworkObject(named))
        {
            return depth == 0 ? BuildObject(named, path, depth) : MakeReference(named, path, depth);
        }

        Warn($"{path}: no JSON shape is known for {ClrShapes.FullName(type)}.");
        return new JsonObject();
    }

    private JsonObject BuildArray(IArrayTypeSymbol array, JsonNumberHandling handling, string path, int depth)
    {
        if (array.Rank != 1)
        {
            Warn($"{path}: System.Text.Json does not support multidimensional arrays without a converter.");
            return new JsonObject();
        }

        return array.ElementType.SpecialType == SpecialType.System_Byte ? ClrShapes.Binary()
            : ArrayOf(array.ElementType, handling, path, depth);
    }

    private JsonObject? BuildCollection(INamedTypeSymbol type, JsonNumberHandling handling, string path, int depth)
    {
        if (ClrShapes.Dictionary(type) is { } dictionary)
        {
            ITypeSymbol key = dictionary.TypeArguments[0];
            if (!ClrShapes.FrameworkDictionaryKey(key))
            {
                Warn($"{path}: dictionary keys of type {ClrShapes.FullName(key)} may require a JSON converter.");
            }

            return new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = BuildValue(dictionary.TypeArguments[1], null, handling, path + "[key]", depth + 1)
            };
        }

        if (ClrShapes.IsLegacyDictionary(type))
        {
            return ClrShapes.Type("object");
        }

        if (ClrShapes.IsMemory(type))
        {
            ITypeSymbol item = type.TypeArguments[0];
            return item.SpecialType == SpecialType.System_Byte ? ClrShapes.Binary() : ArrayOf(item, handling, path, depth);
        }

        if (ClrShapes.Enumerable(type) is { } enumerable)
        {
            JsonObject schema = ArrayOf(enumerable.TypeArguments[0], handling, path, depth);
            if (ClrShapes.IsSet(type))
            {
                schema["uniqueItems"] = true;
            }

            return schema;
        }

        return ClrShapes.IsLegacyEnumerable(type) ? ClrShapes.Type("array") : null;
    }

    private JsonObject ArrayOf(ITypeSymbol item, JsonNumberHandling handling, string path, int depth) => new()
    {
        ["type"] = "array", ["items"] = BuildValue(item, null, handling, path + "[]", depth + 1)
    };

    private JsonObject MakeReference(INamedTypeSymbol type, string path, int depth)
    {
        if (SymbolEqualityComparer.Default.Equals(type, root))
        {
            return RootReference();
        }

        string key = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(DefinitionNameFormat);
        if (!definitions.ContainsKey(key))
        {
            if (definitions.Count >= MaximumDefinitions)
            {
                Warn($"{path}: the limit of {MaximumDefinitions} definitions was reached.");
                return new JsonObject();
            }

            // Reserve the key before expanding it so mutually recursive shapes resolve to the same definition.
            definitions[key] = null;
            JsonObject definition = BuildObject(type, path, depth);
            AddDescription(definition, type, type.GetAttributes());
            definitions[key] = definition;
        }

        string pointer = key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
        return new JsonObject { ["$ref"] = "#/$defs/" + Uri.EscapeDataString(pointer) };
    }

    private static JsonObject RootReference() => new() { ["$ref"] = "#" };

    private JsonObject BuildObject(INamedTypeSymbol type, string path, int depth)
    {
        var schema = ClrShapes.Type("object");
        var properties = new JsonObject();
        var required = new JsonArray();
        JsonNumberHandling typeHandling = ReadNumberHandling(type.Json("JsonNumberHandlingAttribute"));
        AttributeData? typeNamingPolicy = type.JsonOrDerived("JsonNamingPolicyAttribute");

        foreach (ISymbol member in JsonMembers.Enumerate(type).OrderBy(PropertyOrder))
        {
            ITypeSymbol memberType = member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type;
            string memberPath = path + "." + member.Name;
            JsonNumberHandling memberHandling = member.Json("JsonNumberHandlingAttribute") is { } numberHandling
                ? ReadNumberHandling(numberHandling) : typeHandling;

            if (member.Json("JsonExtensionDataAttribute") is not null)
            {
                AddExtensionData(schema, memberType, memberPath, depth);
                continue;
            }

            string name = JsonName(member, typeNamingPolicy, memberPath);
            if (properties.ContainsKey(name))
            {
                Warn($"{memberPath}: the JSON name '{name}' is also used by another member.");
                continue;
            }

            ImmutableArray<AttributeData> attributes = JsonMembers.Attributes(member);
            AttributeData? converter = member.JsonOrDerived("JsonConverterAttribute");
            properties.Add(name, BuildValue(memberType, converter, memberHandling, memberPath, depth + 1, member, attributes));
            if (IsRequired(member, attributes))
            {
                required.Add(name);
            }
        }

        schema["properties"] = properties;
        if (required.Count != 0)
        {
            schema["required"] = required;
        }

        if (!schema.ContainsKey("additionalProperties") && type.Json("JsonUnmappedMemberHandlingAttribute")?.Argument().EnumName() == "Disallow")
        {
            schema["additionalProperties"] = false;
        }

        if (type.Json("JsonPolymorphicAttribute") is not null || type.Json("JsonDerivedTypeAttribute") is not null)
        {
            Warn($"{path}: polymorphic discriminator and derived-type variants are not represented by this object schema.");
        }

        return schema;
    }

    private void AddExtensionData(JsonObject schema, ITypeSymbol type, string path, int depth)
    {
        if (type is INamedTypeSymbol named && ClrShapes.Dictionary(named) is { } dictionary)
        {
            schema["additionalProperties"] = BuildValue(dictionary.TypeArguments[1], null, JsonNumberHandling.Strict, path + "[key]", depth + 1);
        }
        else if (ClrShapes.FullName(type) == "System.Text.Json.Nodes.JsonObject")
        {
            schema["additionalProperties"] = true;
        }
        else
        {
            Warn($"{path}: the JSON extension data member does not have a recognized dictionary type.");
        }
    }

    private string JsonName(ISymbol member, AttributeData? typeNamingPolicy, string path)
    {
        if (member.Json("JsonPropertyNameAttribute")?.Argument().Value is string overrideName)
        {
            return overrideName;
        }

        AttributeData? policy = member.JsonOrDerived("JsonNamingPolicyAttribute") ?? typeNamingPolicy;
        JsonNamingPolicy? builtInPolicy = policy?.Argument().EnumName() switch
        {
            "CamelCase" => JsonNamingPolicy.CamelCase,
            "PascalCase" => JsonNamingPolicy.PascalCase,
            "KebabCaseLower" => JsonNamingPolicy.KebabCaseLower,
            "KebabCaseUpper" => JsonNamingPolicy.KebabCaseUpper,
            "SnakeCaseLower" => JsonNamingPolicy.SnakeCaseLower,
            "SnakeCaseUpper" => JsonNamingPolicy.SnakeCaseUpper,
            _ => null
        };
        if (policy is not null && !AttributeFacts.Is(policy.AttributeClass, "System.Text.Json.Serialization", "JsonNamingPolicyAttribute"))
        {
            Warn($"{path}: a custom naming policy was found. The CLR member name was retained.");
        }

        return builtInPolicy?.ConvertName(member.Name) ?? member.Name;
    }

    private static bool IsRequired(ISymbol symbol, ImmutableArray<AttributeData> attributes) => symbol is IPropertySymbol { IsRequired: true }
        or IFieldSymbol { IsRequired: true } || symbol.Json("JsonRequiredAttribute") is not null
        || attributes.Validation("RequiredAttribute") is not null;

    private static int PropertyOrder(ISymbol symbol) => symbol.Json("JsonPropertyOrderAttribute")?.Argument().Value as int? ?? 0;

    private static JsonNumberHandling ReadNumberHandling(AttributeData? attribute) =>
        attribute?.Argument().Value is int value ? (JsonNumberHandling)value : JsonNumberHandling.Strict;

    private JsonObject ApplyNumberHandling(JsonObject schema, ITypeSymbol type, JsonNumberHandling handling, bool hasRange, string path)
    {
        string? valueType = schema["type"]?.GetValue<string>();
        if (handling == JsonNumberHandling.Strict || valueType is not ("number" or "integer") || type.TypeKind == TypeKind.Enum)
        {
            return schema;
        }

        var variants = new JsonArray(schema);
        if ((handling & (JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)) != 0)
        {
            string numericPattern = valueType == "integer"
                ? @"^-?(?:0|[1-9][0-9]*)(?![\s\S])"
                : @"^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?(?![\s\S])";
            variants.Add(new JsonObject { ["type"] = "string", ["pattern"] = numericPattern });
            if (hasRange)
            {
                Warn($"{path}: numeric bounds apply to JSON numbers only. Quoted numbers also match the schema.");
            }
        }

        if ((handling & JsonNumberHandling.AllowNamedFloatingPointLiterals) != 0 && ClrShapes.IsFloatingPoint(type))
        {
            variants.Add(new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("NaN", "Infinity", "-Infinity") });
        }

        return variants.Count > 1 ? new JsonObject { ["anyOf"] = variants } : (JsonObject)variants[0]!.DeepClone();
    }

    private static JsonObject AddNull(JsonObject schema)
    {
        if (schema.Count == 0)
        {
            return schema;
        }

        if (schema["type"] is JsonValue type && !schema.ContainsKey("enum"))
        {
            schema["type"] = new JsonArray(type.GetValue<string>(), "null");
            return schema;
        }

        if (schema["anyOf"] is JsonArray variants && schema.Count == 1)
        {
            variants.Add(ClrShapes.Type("null"));
            return schema;
        }

        return new JsonObject { ["anyOf"] = new JsonArray(schema, ClrShapes.Type("null")) };
    }

    private bool IsSourceType(INamedTypeSymbol type) => SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, sourceAssembly);

    private static bool IsFrameworkObject(INamedTypeSymbol type) => AttributeFacts.Is(type, "System.Collections.Generic", "KeyValuePair`2")
        || (type.Name == "Tuple" || type.Name == "ValueTuple") && type.ContainingNamespace.ToDisplayString() == "System";

    private static bool HasCodeAnalysisAttribute(ImmutableArray<AttributeData> attributes, string name) =>
        AttributeFacts.Find(attributes, "System.Diagnostics.CodeAnalysis", name) is not null;

    private static bool IsStringEnumConverter(AttributeData? converter) => converter?.Argument().Value is INamedTypeSymbol type
        && (AttributeFacts.Is(type, "System.Text.Json.Serialization", "JsonStringEnumConverter")
            || AttributeFacts.Is(type, "System.Text.Json.Serialization", "JsonStringEnumConverter`1"));

    private static void AddDescription(JsonObject schema, ISymbol symbol, ImmutableArray<AttributeData> attributes)
    {
        if (AttributeFacts.Description(symbol, attributes) is { Length: > 0 } description)
        {
            schema["description"] = description;
        }
    }

    private void Warn(string diagnostic)
    {
        if (diagnostics.Count < 100)
        {
            diagnostics.Add(diagnostic);
        }
    }
}

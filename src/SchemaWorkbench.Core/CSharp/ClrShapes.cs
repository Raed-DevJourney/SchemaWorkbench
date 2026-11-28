using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;

namespace SchemaWorkbench.Core.CSharp;

internal static class ClrShapes
{
    public static JsonObject Type(string name) => new() { ["type"] = name };

    public static JsonObject? Scalar(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_Boolean => Type("boolean"),
        SpecialType.System_String => Type("string"),
        SpecialType.System_Char => new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 1 },
        SpecialType.System_Byte => Integer(byte.MinValue, byte.MaxValue),
        SpecialType.System_SByte => Integer(sbyte.MinValue, sbyte.MaxValue),
        SpecialType.System_Int16 => Integer(short.MinValue, short.MaxValue),
        SpecialType.System_UInt16 => Integer(ushort.MinValue, ushort.MaxValue),
        SpecialType.System_Int32 => Integer(int.MinValue, int.MaxValue),
        SpecialType.System_UInt32 => Integer(uint.MinValue, uint.MaxValue),
        SpecialType.System_Int64 => Integer(long.MinValue, long.MaxValue),
        SpecialType.System_UInt64 => Integer(ulong.MinValue, ulong.MaxValue),
        SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal => Type("number"),
        SpecialType.System_Object => new JsonObject(),
        _ => FrameworkScalar(type)
    };

    private static JsonObject Integer<T>(T minimum, T maximum) where T : struct => new()
    {
        ["type"] = "integer", ["minimum"] = JsonValue.Create(minimum), ["maximum"] = JsonValue.Create(maximum)
    };

    private static JsonObject? FrameworkScalar(ITypeSymbol type) => FullName(type) switch
    {
        "System.DateTime" or "System.DateTimeOffset" => Formatted("date-time"),
        "System.DateOnly" => Formatted("date"),
        "System.TimeOnly" => new JsonObject { ["type"] = "string", ["pattern"] = @"^(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]{1,7})?$" },
        "System.Guid" => Formatted("uuid"),
        "System.Uri" => Formatted("uri-reference"),
        "System.TimeSpan" => new JsonObject { ["type"] = "string", ["pattern"] = @"^-?(?:[0-9]+\.)?[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?$" },
        "System.Version" => new JsonObject { ["type"] = "string", ["pattern"] = @"^[0-9]+(?:\.[0-9]+){1,3}$" },
        "System.Half" or "System.BFloat16" or "System.Decimal32" or "System.Decimal64" or "System.Decimal128" => Type("number"),
        "System.Int128" => new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = JsonNode.Parse("-170141183460469231731687303715884105728"),
            ["maximum"] = JsonNode.Parse("170141183460469231731687303715884105727")
        },
        "System.UInt128" => new JsonObject
        {
            ["type"] = "integer", ["minimum"] = 0,
            ["maximum"] = JsonNode.Parse("340282366920938463463374607431768211455")
        },
        "System.Text.Json.JsonDocument" or "System.Text.Json.JsonElement" or "System.Text.Json.Nodes.JsonNode" or
            "System.Text.Json.Nodes.JsonValue" => new JsonObject(),
        "System.Text.Json.Nodes.JsonArray" => Type("array"),
        "System.Text.Json.Nodes.JsonObject" => Type("object"),
        _ when type.TypeKind == TypeKind.Dynamic => new JsonObject(),
        _ => null
    };

    private static JsonObject Formatted(string format) => new() { ["type"] = "string", ["format"] = format };

    public static JsonObject Binary() => new() { ["type"] = "string", ["contentEncoding"] = "base64" };

    public static string FullName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

    public static bool IsFloatingPoint(ITypeSymbol type) => type.SpecialType is SpecialType.System_Single or SpecialType.System_Double
        || FullName(type) is "System.Half" or "System.BFloat16" or "System.Decimal32" or "System.Decimal64" or "System.Decimal128";

    public static INamedTypeSymbol? Dictionary(INamedTypeSymbol type) => FindGeneric(type, "System.Collections.Generic",
        "IDictionary`2", "IReadOnlyDictionary`2");

    public static INamedTypeSymbol? Enumerable(INamedTypeSymbol type) => FindGeneric(type, "System.Collections.Generic",
        "IEnumerable`1", "IAsyncEnumerable`1");

    public static bool IsSet(INamedTypeSymbol type) => FindGeneric(type, "System.Collections.Generic", "ISet`1", "IReadOnlySet`1") is not null;

    public static bool IsLegacyDictionary(INamedTypeSymbol type) => IsLegacyCollection(type, "IDictionary");

    public static bool IsLegacyEnumerable(INamedTypeSymbol type) => IsLegacyCollection(type, "IEnumerable");

    private static bool IsLegacyCollection(INamedTypeSymbol type, string name) =>
        AttributeFacts.Is(type, "System.Collections", name)
        || type.AllInterfaces.Any(candidate => AttributeFacts.Is(candidate, "System.Collections", name));

    private static INamedTypeSymbol? FindGeneric(INamedTypeSymbol type, string @namespace, params string[] names) =>
        names.Any(name => AttributeFacts.Is(type, @namespace, name)) ? type
            : type.AllInterfaces.FirstOrDefault(candidate => names.Any(name => AttributeFacts.Is(candidate, @namespace, name)));

    public static bool IsMemory(INamedTypeSymbol type) => AttributeFacts.Is(type, "System", "Memory`1")
        || AttributeFacts.Is(type, "System", "ReadOnlyMemory`1");

    public static bool FrameworkDictionaryKey(ITypeSymbol key) => key.TypeKind == TypeKind.Enum
        || key.SpecialType is SpecialType.System_Object or SpecialType.System_String or SpecialType.System_Boolean
            or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double
        || FullName(key) is "System.DateTime" or "System.DateTimeOffset" or "System.Guid" or "System.TimeSpan" or "System.Uri"
            or "System.Version" or "System.BFloat16" or "System.Decimal32" or "System.Decimal64" or "System.Decimal128";
}

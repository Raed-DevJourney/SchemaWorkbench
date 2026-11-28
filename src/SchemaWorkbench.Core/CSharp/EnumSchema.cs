using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace SchemaWorkbench.Core.CSharp;

internal static class EnumSchema
{
    public static JsonObject Build(INamedTypeSymbol type, bool asString)
    {
        IFieldSymbol[] fields = type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).ToArray();
        bool isFlags = AttributeFacts.Find(type.GetAttributes(), "System", "FlagsAttribute") is not null;
        JsonObject numeric = type.EnumUnderlyingType is { } underlying
            ? ClrShapes.Scalar(underlying)! : ClrShapes.Type("integer");

        if (!asString)
        {
            object[] constants = fields.Select(field => field.ConstantValue!).Distinct().ToArray();
            if (!isFlags && constants.Length != 0)
            {
                numeric["enum"] = new JsonArray(constants.Select(value => JsonSerializer.SerializeToNode(value)).ToArray());
            }

            return numeric;
        }

        string[] names = fields.Select(field => field.Json("JsonStringEnumMemberNameAttribute")?.Argument().Value as string ?? field.Name)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
        {
            return numeric;
        }

        // The built-in converter's parameterless constructor also permits integer values.
        return new JsonObject { ["anyOf"] = new JsonArray(BuildStrings(names, isFlags), numeric) };
    }

    private static JsonObject BuildStrings(string[] names, bool isFlags)
    {
        JsonObject schema = ClrShapes.Type("string");
        if (isFlags)
        {
            string choices = string.Join('|', names.Select(EscapePattern));
            schema["pattern"] = $@"^(?:{choices})(?:, (?:{choices}))*(?![\s\S])";
        }
        else
        {
            schema["enum"] = new JsonArray(names.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());
        }

        return schema;
    }

    private static string EscapePattern(string value) => Regex.Escape(value)
        .Replace(@"\ ", " ", StringComparison.Ordinal).Replace(@"\#", "#", StringComparison.Ordinal);
}

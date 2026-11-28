using System.Collections.Immutable;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace SchemaWorkbench.Core.CSharp;

internal static class AttributeFacts
{
    private const string JsonNamespace = "System.Text.Json.Serialization";
    private const string ValidationNamespace = "System.ComponentModel.DataAnnotations";

    public static AttributeData? Json(this ISymbol symbol, string name) => Find(symbol.GetAttributes(), JsonNamespace, name);

    public static AttributeData? JsonOrDerived(this ISymbol symbol, string name) => symbol.GetAttributes()
        .FirstOrDefault(attribute => HasBaseAttribute(attribute.AttributeClass, JsonNamespace, name));

    public static AttributeData? Validation(this ImmutableArray<AttributeData> attributes, string name) =>
        Find(attributes, ValidationNamespace, name);

    public static AttributeData? Find(ImmutableArray<AttributeData> attributes, string @namespace, string name) =>
        attributes.FirstOrDefault(attribute => Is(attribute.AttributeClass, @namespace, name));

    public static bool Is(ITypeSymbol? type, string @namespace, string name) => type?.MetadataName == name
        && type.ContainingNamespace.ToDisplayString() == @namespace;

    private static bool HasBaseAttribute(INamedTypeSymbol? attribute, string @namespace, string name)
    {
        for (INamedTypeSymbol? current = attribute; current is not null; current = current.BaseType)
        {
            if (Is(current, @namespace, name))
            {
                return true;
            }
        }

        return false;
    }

    public static TypedConstant Argument(this AttributeData attribute, int position = 0) =>
        position < attribute.ConstructorArguments.Length ? attribute.ConstructorArguments[position] : default;

    public static TypedConstant Named(this AttributeData attribute, string name) =>
        attribute.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value;

    public static bool IsValidation(this AttributeData attribute) =>
        attribute.AttributeClass?.ContainingNamespace.ToDisplayString() == ValidationNamespace;

    public static string? EnumName(this TypedConstant constant) => (constant.Type as INamedTypeSymbol)?.GetMembers()
        .OfType<IFieldSymbol>()
        .FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, constant.Value))?.Name;

    public static string? Description(ISymbol symbol, ImmutableArray<AttributeData> attributes)
    {
        string? description = Find(attributes, "System.ComponentModel", "DescriptionAttribute")?.Argument().Value as string
            ?? attributes.Validation("DisplayAttribute")?.Named("Description").Value as string;
        return string.IsNullOrWhiteSpace(description) ? ReadSummary(symbol) : description;
    }

    private static string? ReadSummary(ISymbol symbol)
    {
        string? xml = symbol.GetDocumentationCommentXml(expandIncludes: false);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            XElement? summary = XElement.Parse(xml).Element("summary");
            return summary is null ? null : string.Join(' ', summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        catch (XmlException)
        {
            return null;
        }
    }
}

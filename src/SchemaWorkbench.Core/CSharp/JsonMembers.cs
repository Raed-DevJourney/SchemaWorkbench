using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SchemaWorkbench.Core.CSharp;

internal static class JsonMembers
{
    public static IEnumerable<ISymbol> Enumerate(INamedTypeSymbol type)
    {
        var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<INamedTypeSymbol> hierarchy = type.TypeKind == TypeKind.Interface
            ? type.AllInterfaces.Prepend(type) : ClassHierarchy(type);

        foreach (INamedTypeSymbol current in hierarchy)
        {
            foreach (ISymbol member in current.GetMembers())
            {
                if (!IsSerializable(member, overridden) || !hidden.Add(member.Name))
                {
                    continue;
                }

                if (member.Json("JsonIgnoreAttribute") is not { } ignored
                    || (ignored.Named("Condition").EnumName() ?? "Always") != "Always")
                {
                    yield return member;
                }
            }
        }
    }

    public static ImmutableArray<AttributeData> Attributes(ISymbol member)
    {
        ImmutableArray<AttributeData> attributes = member.GetAttributes();
        if (member is IPropertySymbol { ContainingType.IsRecord: true } property
            && FindPositionalRecordParameter(property) is { } parameter)
        {
            // A positional record parameter can carry validation attributes on behalf of its property.
            return attributes.AddRange(parameter.GetAttributes().Where(attribute => attribute.IsValidation()));
        }

        return attributes;
    }

    private static IParameterSymbol? FindPositionalRecordParameter(IPropertySymbol property) =>
        property.ContainingType.InstanceConstructors.SelectMany(constructor => constructor.Parameters)
            .FirstOrDefault(parameter => parameter.Name == property.Name && parameter.DeclaringSyntaxReferences
                .Any(reference => reference.GetSyntax() is ParameterSyntax { Parent.Parent: RecordDeclarationSyntax }));

    private static bool IsSerializable(ISymbol member, HashSet<IPropertySymbol> overridden)
    {
        if (member.IsStatic)
        {
            return false;
        }

        bool explicitlyIncluded = member.Json("JsonIncludeAttribute") is not null;
        if (member is IFieldSymbol field)
        {
            return !field.IsConst && explicitlyIncluded;
        }

        if (member is not IPropertySymbol property || property.IsIndexer || overridden.Contains(property))
        {
            return false;
        }

        for (IPropertySymbol? baseProperty = property.OverriddenProperty; baseProperty is not null; baseProperty = baseProperty.OverriddenProperty)
        {
            overridden.Add(baseProperty);
        }

        return explicitlyIncluded || property.GetMethod?.DeclaredAccessibility == Accessibility.Public
            || property.SetMethod?.DeclaredAccessibility == Accessibility.Public;
    }

    private static IEnumerable<INamedTypeSymbol> ClassHierarchy(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}

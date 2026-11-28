using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace SchemaWorkbench.Core.CSharp;

/// <summary>A non-generic declaration that can serve as the root of a generated schema.</summary>
/// <param name="Id">The fully qualified identifier accepted by the schema generator.</param>
/// <param name="DisplayName">The label presented in a type selector.</param>
public sealed record CSharpSchemaType(string Id, string DisplayName)
{
    /// <inheritdoc />
    public override string ToString() => DisplayName;
}

/// <summary>A semantic model of a standalone C# file. The compilation is never emitted or executed.</summary>
public sealed class CSharpSchemaSource
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp15, DocumentationMode.Parse);
    private static readonly CSharpCompilationOptions CompilationOptions = new(
        OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
    private static readonly SyntaxTree ImplicitUsings = CSharpSyntaxTree.ParseText("""
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """, ParseOptions, "ImplicitUsings.g.cs");
    private static readonly Lazy<MetadataReference[]> FrameworkReferences = new(FindFrameworkReferences);

    private readonly CSharpCompilation compilation;
    private readonly IReadOnlyDictionary<string, INamedTypeSymbol> types;
    private readonly string? syntaxError;

    private CSharpSchemaSource(CSharpCompilation compilation, IReadOnlyDictionary<string, INamedTypeSymbol> types,
        IReadOnlyList<string> diagnostics, string? syntaxError)
    {
        this.compilation = compilation;
        this.types = types;
        this.syntaxError = syntaxError;
        Diagnostics = diagnostics;
        RootTypes = Array.AsReadOnly(types.Keys.Select(id => new CSharpSchemaType(id, id)).ToArray());
    }

    /// <summary>The available root types, in declaration order.</summary>
    public IReadOnlyList<CSharpSchemaType> RootTypes { get; }

    /// <summary>Compiler errors with source locations, including unresolved references.</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>Analyzes one C# 15 file against the local .NET framework assemblies.</summary>
    /// <remarks>The file uses .NET SDK implicit usings and enabled nullable annotations unless it overrides them.</remarks>
    public static CSharpSchemaSource Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, ParseOptions);
        CSharpCompilation compilation = CSharpCompilation.Create("SchemaInput", [tree, ImplicitUsings],
            FrameworkReferences.Value, CompilationOptions);
        SemanticModel model = compilation.GetSemanticModel(tree);
        var types = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
        foreach (BaseTypeDeclarationSyntax declaration in tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is INamedTypeSymbol type && IsRootType(type))
            {
                types.TryAdd(type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), type);
            }
        }

        Diagnostic? firstSyntaxError = tree.GetDiagnostics().FirstOrDefault(IsError);
        string[] diagnostics = compilation.GetDiagnostics()
            .Where(diagnostic => IsError(diagnostic) && (diagnostic.Location.SourceTree == tree ||
                diagnostic.Location == Location.None))
            .OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)
            .Take(50)
            .Select(FormatDiagnostic)
            .ToArray();
        return new(compilation, types, Array.AsReadOnly(diagnostics),
            firstSyntaxError is null ? null : FormatDiagnostic(firstSyntaxError));
    }

    /// <summary>Generates a JSON Schema Draft 2020-12 document for the selected type.</summary>
    public JsonObject Generate(string rootTypeId) => Generate(rootTypeId, out _);

    /// <summary>Generates a JSON Schema Draft 2020-12 document and reports shapes that could not be inferred.</summary>
    /// <param name="rootTypeId">An identifier from <see cref="RootTypes"/>.</param>
    /// <param name="generationDiagnostics">Warnings that apply to the generated document.</param>
    /// <exception cref="FormatException">The source contains a syntax error.</exception>
    /// <exception cref="ArgumentException">The identifier does not name an available root type.</exception>
    public JsonObject Generate(string rootTypeId, out IReadOnlyList<string> generationDiagnostics)
    {
        ArgumentNullException.ThrowIfNull(rootTypeId);
        if (syntaxError is not null)
        {
            throw new FormatException($"Fix the C# syntax before generating a schema. {syntaxError}");
        }

        if (!types.TryGetValue(rootTypeId, out INamedTypeSymbol? rootType))
        {
            throw new ArgumentException("Select a type declared in the C# file.", nameof(rootTypeId));
        }

        var builder = new CSharpSchemaBuilder(compilation.Assembly, rootType);
        JsonObject schema = builder.Build();
        generationDiagnostics = Array.AsReadOnly(builder.Diagnostics.ToArray());
        return schema;
    }

    private static bool IsRootType(INamedTypeSymbol type)
    {
        if (type.IsStatic || type.IsRefLikeType || type.TypeKind is not
            (TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum))
        {
            return false;
        }

        for (INamedTypeSymbol? containing = type; containing is not null; containing = containing.ContainingType)
        {
            if (containing.Arity != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static MetadataReference[] FindFrameworkReferences()
    {
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string assemblyPaths ||
            string.IsNullOrWhiteSpace(assemblyPaths))
        {
            throw new InvalidOperationException("The .NET host did not provide its managed assembly list.");
        }

        // A self-contained publish directory also holds native System.* DLLs.
        return assemblyPaths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
    }

    private static bool IsError(Diagnostic diagnostic) => diagnostic.Severity == DiagnosticSeverity.Error;

    private static string FormatDiagnostic(Diagnostic diagnostic)
    {
        string message = diagnostic.GetMessage(CultureInfo.CurrentCulture);
        if (!diagnostic.Location.IsInSource)
            return $"{diagnostic.Id}: {message}";

        LinePosition position = diagnostic.Location.GetLineSpan().StartLinePosition;
        return $"Line {position.Line + 1}, column {position.Character + 1} ({diagnostic.Id}): {message}";
    }
}

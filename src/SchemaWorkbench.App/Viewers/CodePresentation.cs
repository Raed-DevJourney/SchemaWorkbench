using ICSharpCode.AvalonEdit.Folding;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SchemaWorkbench.App.Presentation;

namespace SchemaWorkbench.App.Viewers;

internal enum CodeColor
{
    Keyword,
    String,
    Number,
    Declaration,
    Comment,
    Directive
}

internal readonly record struct ColoredToken(int Start, int End, CodeColor Color);

/// <summary>Computes source ranges independently of the live editor and its UI thread.</summary>
internal sealed record CodePresentation(ColoredToken[] Tokens, NewFolding[] Foldings)
{
    internal static CodePresentation? Create(string text, SourceKind language, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
            return null;

        return language switch
        {
            SourceKind.CSharp => ReadCSharp(text, cancellation),
            SourceKind.Json => ReadJson(text, cancellation),
            _ => new([], [])
        };
    }

    private static CodePresentation? ReadCSharp(string text, CancellationToken cancellation)
    {
        // A superseded highlight request is routine. Let Roslyn finish parsing and discard its
        // result quietly so switching files does not raise a cancellation exception in the debugger.
        var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.CSharp15));
        if (cancellation.IsCancellationRequested)
            return null;

        var syntax = tree.GetRoot();
        var lines = tree.GetText().Lines;
        var foldings = new List<NewFolding>();
        var tokens = new List<ColoredToken>();
        var braces = new Stack<int>();
        var regions = new Stack<int>();

        foreach (var token in syntax.DescendantTokens())
        {
            if (cancellation.IsCancellationRequested)
                return null;

            if (token.IsMissing)
                continue;

            if (token.IsKind(SyntaxKind.OpenBraceToken))
                braces.Push(token.SpanStart);
            else if (token.IsKind(SyntaxKind.CloseBraceToken) && braces.TryPop(out var start))
                AddMultilineFolding(lines, foldings, start, token.Span.End);

            if (GetTokenColor(token) is { } color)
                tokens.Add(new ColoredToken(token.SpanStart, token.Span.End, color));
        }

        foreach (var trivia in syntax.DescendantTrivia())
        {
            if (cancellation.IsCancellationRequested)
                return null;

            if (trivia.IsKind(SyntaxKind.RegionDirectiveTrivia))
                regions.Push(trivia.SpanStart);
            else if (trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia) && regions.TryPop(out var start))
                AddMultilineFolding(lines, foldings, start, trivia.Span.End);

            if (GetTriviaColor(trivia) is { } color)
                tokens.Add(new ColoredToken(trivia.SpanStart, trivia.Span.End, color));

            if (trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
                trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                AddMultilineFolding(lines, foldings, trivia.SpanStart, trivia.Span.End);
        }

        return new(
            tokens.OrderBy(token => token.Start).ToArray(),
            foldings.OrderBy(folding => folding.StartOffset).ToArray());
    }

    private static CodeColor? GetTokenColor(SyntaxToken token)
    {
        var kind = token.Kind();
        if (SyntaxFacts.IsKeywordKind(kind))
            return CodeColor.Keyword;

        return kind switch
        {
            SyntaxKind.NumericLiteralToken => CodeColor.Number,
            SyntaxKind.CharacterLiteralToken or SyntaxKind.StringLiteralToken or SyntaxKind.Utf8StringLiteralToken
                or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
                or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
                or SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken
                or SyntaxKind.InterpolatedSingleLineRawStringStartToken or SyntaxKind.InterpolatedMultiLineRawStringStartToken
                or SyntaxKind.InterpolatedStringTextToken or SyntaxKind.InterpolatedStringEndToken
                or SyntaxKind.InterpolatedRawStringEndToken => CodeColor.String,
            SyntaxKind.IdentifierToken when IsDeclaration(token) => CodeColor.Declaration,
            _ => null
        };
    }

    private static bool IsDeclaration(SyntaxToken token) => token.Parent switch
    {
        BaseTypeDeclarationSyntax type => type.Identifier == token,
        MethodDeclarationSyntax method => method.Identifier == token,
        DelegateDeclarationSyntax declaration => declaration.Identifier == token,
        _ => false
    };

    private static CodeColor? GetTriviaColor(SyntaxTrivia trivia) =>
        trivia.IsDirective ? CodeColor.Directive : trivia.Kind() switch
        {
            SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia
                or SyntaxKind.DisabledTextTrivia => CodeColor.Comment,
            _ => null
        };

    private static CodePresentation? ReadJson(string text, CancellationToken cancellation)
    {
        var openings = new Stack<(char Delimiter, int Offset, int Line)>();
        var foldings = new List<NewFolding>();
        var inString = false;
        var escaped = false;
        var line = 0;

        for (var offset = 0; offset < text.Length; offset++)
        {
            if ((offset & 4095) == 0 && cancellation.IsCancellationRequested)
                return null;

            var character = text[offset];
            if (character == '\n' || (character == '\r' && (offset + 1 == text.Length || text[offset + 1] != '\n')))
                line++;

            if (inString)
            {
                if (escaped)
                    escaped = false;
                else if (character == '\\')
                    escaped = true;
                else if (character == '"')
                    inString = false;

                continue;
            }

            if (character == '"')
                inString = true;
            else if (character is '{' or '[')
                openings.Push((character, offset, line));
            else if ((character is '}' or ']') && openings.TryPop(out var open) &&
                     (open.Delimiter, character) is ('{', '}') or ('[', ']') && open.Line != line)
                foldings.Add(CreateFolding(open.Offset, offset + 1));
        }

        return new([], foldings.OrderBy(folding => folding.StartOffset).ToArray());
    }

    private static void AddMultilineFolding(TextLineCollection lines, List<NewFolding> foldings, int start, int end)
    {
        if (end > start && lines.IndexOf(start) != lines.IndexOf(end - 1))
            foldings.Add(CreateFolding(start, end));
    }

    private static NewFolding CreateFolding(int start, int end) => new(start, end) { Name = "…" };
}

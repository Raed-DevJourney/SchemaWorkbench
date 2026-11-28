using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace SchemaWorkbench.App.Viewers;

internal sealed class CodeColorizer : DocumentColorizingTransformer
{
    private static readonly IReadOnlyDictionary<CodeColor, Brush> Palette = new Dictionary<CodeColor, Brush>
    {
        [CodeColor.Keyword] = CreateBrush(36, 68, 159),
        [CodeColor.String] = CreateBrush(160, 62, 38),
        [CodeColor.Number] = CreateBrush(126, 63, 144),
        [CodeColor.Declaration] = CreateBrush(0, 102, 110),
        [CodeColor.Comment] = CreateBrush(47, 110, 65),
        [CodeColor.Directive] = CreateBrush(111, 70, 135)
    };

    internal ColoredToken[] Tokens { get; set; } = [];

    protected override void ColorizeLine(DocumentLine line)
    {
        for (var index = FindFirstOverlappingToken(line.Offset); index < Tokens.Length; index++)
        {
            var token = Tokens[index];
            if (token.Start >= line.EndOffset)
                break;

            var start = Math.Max(line.Offset, token.Start);
            var end = Math.Min(line.EndOffset, token.End);
            if (start < end)
                ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(Palette[token.Color]));
        }
    }

    private int FindFirstOverlappingToken(int offset)
    {
        var left = 0;
        var right = Tokens.Length;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (Tokens[middle].End <= offset)
                left = middle + 1;
            else
                right = middle;
        }

        return left;
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}

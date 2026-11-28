using System.IO;
using System.Text;

namespace SchemaWorkbench.App.Presentation;

public enum SourceKind
{
    None,
    Json,
    CSharp
}

internal sealed record SourceFile(string Path, SourceKind Kind, string Text)
{
    internal const int MaximumBytes = 4 * 1024 * 1024;

    internal static async Task<SourceFile> ReadAsync(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var kind = System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".json" => SourceKind.Json,
            ".cs" => SourceKind.CSharp,
            _ => throw new InvalidDataException("Choose a JSON (.json) or C# (.cs) file.")
        };

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (stream.Length > MaximumBytes)
            throw new InvalidDataException("The source file exceeds the 4 MiB limit.");

        var prefix = new byte[4];
        var prefixLength = await stream.ReadAtLeastAsync(prefix, prefix.Length, false);
        var (encoding, bomLength) = DetectEncoding(prefix.AsSpan(0, prefixLength));
        stream.Position = bomLength;

        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
        var text = await reader.ReadToEndAsync();
        return new SourceFile(path, kind, text);
    }

    // StreamReader's automatic detection replaces the supplied strict decoder for BOM-marked input.
    private static (Encoding Encoding, int BomLength) DetectEncoding(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xFF, 0xFE, 0x00, 0x00, ..] => (new UTF32Encoding(false, false, true), 4),
        [0x00, 0x00, 0xFE, 0xFF, ..] => (new UTF32Encoding(true, false, true), 4),
        [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, false, true), 2),
        [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, false, true), 2),
        [0xEF, 0xBB, 0xBF, ..] => (new UTF8Encoding(false, true), 3),
        _ => (new UTF8Encoding(false, true), 0)
    };
}

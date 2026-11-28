using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Text.Json;
using SchemaWorkbench.Core.CSharp;
using SchemaWorkbench.Core.JsonSamples;

namespace SchemaWorkbench.App.Presentation;

/// <summary>Owns the current source and schema, independent of the editor controls and picker dialogs.</summary>
public sealed class WorkbenchViewModel : INotifyPropertyChanged
{
    private static readonly JsonSerializerOptions DisplayOptions = new(JsonSerializerOptions.Default)
    {
        WriteIndented = true,
        MaxDepth = 256
    };

    private SourceFile? source;
    private CSharpSchemaSource? csharpSource;
    private CSharpSchemaType? selectedRoot;
    private string? formattedSource;
    private IReadOnlyList<string> diagnostics = [];
    private string status = "Ready";
    private bool isBusy;
    private bool showFormatted = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SourceKind Kind => source?.Kind ?? SourceKind.None;
    public string FileName => source is null ? "No file open" : Path.GetFileName(source.Path);
    public string? FilePath => source?.Path;
    public string FileType => Kind switch { SourceKind.CSharp => "C#", SourceKind.Json => "JSON", _ => "" };
    public CodeDocument SourceDocument { get; private set; } = new("", SourceKind.None);
    public IReadOnlyList<CSharpSchemaType> RootTypes => csharpSource?.RootTypes ?? [];
    public bool IsCSharp => Kind is SourceKind.CSharp;
    public bool CanFormat => formattedSource is not null;
    public bool HasSource => source is not null;
    public bool CanGenerate => IsIdle && HasSource && (!IsCSharp || SelectedRoot is not null);
    public bool CanExport => IsIdle && SchemaText.Length != 0;
    public bool IsIdle => !isBusy;
    public string SchemaText => SchemaDocument.Text;
    public CodeDocument SchemaDocument { get; private set; } = new("", SourceKind.Json);
    public IReadOnlyList<string> Diagnostics => diagnostics;
    public bool HasDiagnostics => diagnostics.Count > 0;
    public string DiagnosticsLabel => $"Diagnostics ({diagnostics.Count})";
    public string Status => status;

    public bool ShowFormatted
    {
        get => showFormatted;
        set
        {
            if (showFormatted == value)
                return;
            showFormatted = value;
            Notify();
            UpdateSourceDocument();
        }
    }

    public CSharpSchemaType? SelectedRoot
    {
        get => selectedRoot;
        set
        {
            if (Equals(selectedRoot, value))
                return;

            selectedRoot = value;
            if (SchemaText.Length != 0)
                SetStatus("Root type changed");

            UpdateSchema("");
            UpdateDiagnostics(csharpSource?.Diagnostics ?? []);
            Notify();
            Notify(nameof(CanGenerate));
        }
    }

    internal async Task OpenAsync(string path)
    {
        if (!IsIdle)
            return;

        SetBusy(true, "Opening file…");
        try
        {
            UpdateSchema("");
            UpdateDiagnostics([]);

            var file = await SourceFile.ReadAsync(path);
            var analysis = await Task.Run(() => Analyze(file));
            source = file;
            formattedSource = analysis.Formatted;
            csharpSource = analysis.CSharp;

            Notify(nameof(Kind));
            Notify(nameof(FileName));
            Notify(nameof(FilePath));
            Notify(nameof(FileType));
            Notify(nameof(HasSource));
            UpdateSourceDocument();
            Notify(nameof(IsCSharp));
            Notify(nameof(CanFormat));
            Notify(nameof(RootTypes));
            selectedRoot = RootTypes.FirstOrDefault();
            Notify(nameof(SelectedRoot));

            UpdateDiagnostics(csharpSource?.Diagnostics ?? []);
            if (IsCSharp && selectedRoot is null && !HasDiagnostics)
                UpdateDiagnostics(["No supported type declarations were found in this file."]);

            SetStatus(IsCSharp && selectedRoot is null ? "No root type available" : "Source loaded");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ReportProcessingError("Could not open the file", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    internal async Task GenerateAsync()
    {
        if (!CanGenerate || source is null)
            return;

        var file = source;
        var code = csharpSource;
        var root = SelectedRoot;
        SetBusy(true, "Generating schema…");

        try
        {
            UpdateSchema("");
            UpdateDiagnostics(code?.Diagnostics ?? []);

            var result = await Task.Run(() => BuildSchema(file, code, root));
            UpdateSchema(result.Text);
            UpdateDiagnostics((code?.Diagnostics ?? []).Concat(result.Diagnostics).Distinct().ToArray());
            SetStatus(HasDiagnostics ? "Schema generated with diagnostics" : "Schema generated");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ReportProcessingError("Schema generation failed", exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    internal async Task SaveAsync(string path)
    {
        if (!CanExport)
            return;
        var text = SchemaText;
        SetBusy(true, "Saving schema…");
        try
        {
            var destination = Path.GetFullPath(path);
            if (string.Equals(destination, source?.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a different filename to preserve your source file.");

            await WriteSchemaAsync(destination, text + Environment.NewLine);
            SetStatus($"Saved {Path.GetFileName(path)}");
        }
        catch (Exception exception) when (IsFileError(exception))
        {
            ReportError("Could not save the schema", exception.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    internal void SetStatus(string message)
    {
        status = message;
        Notify(nameof(Status));
    }

    internal void ReportError(string summary, string detail)
    {
        UpdateDiagnostics(diagnostics.Append(detail).Distinct().ToArray());
        SetStatus(summary);
    }

    private void ReportProcessingError(string summary, Exception exception)
    {
        // An operation failure belongs in the diagnostics pane, away from the command dispatcher.
        Trace.TraceError("{0}: {1}", summary, exception);
        ReportError(summary, exception.Message);
    }

    private static (string? Formatted, CSharpSchemaSource? CSharp) Analyze(SourceFile file)
    {
        if (file.Kind is SourceKind.CSharp)
            return (null, CSharpSchemaSource.Parse(file.Text));

        try
        {
            using var json = JsonDocument.Parse(file.Text);
            return (JsonSerializer.Serialize(json.RootElement, DisplayOptions), null);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static (string Text, IReadOnlyList<string> Diagnostics) BuildSchema(
        SourceFile file, CSharpSchemaSource? code, CSharpSchemaType? root)
    {
        if (file.Kind == SourceKind.Json)
            return (JsonSampleSchemaGenerator.Generate(file.Text).ToJsonString(DisplayOptions), []);

        if (code is null || root is null)
            throw new InvalidOperationException("Select a root type for the current C# file.");

        var schema = code.Generate(root.Id, out var warnings);
        return (schema.ToJsonString(DisplayOptions), warnings);
    }

    private static bool IsFileError(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException
            or SecurityException or ArgumentException;

    private static async Task WriteSchemaAsync(string destination, string text)
    {
        var directory = Path.GetDirectoryName(destination)!;
        var temporary = Path.Combine(directory, $".schema-workbench-{Guid.NewGuid():N}.tmp");

        try
        {
            // Replace the destination only after the entire schema has been written successfully.
            await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false));
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void UpdateSourceDocument()
    {
        var text = (ShowFormatted ? formattedSource : null) ?? source?.Text ?? "";
        if (SourceDocument.Text == text && SourceDocument.Language == Kind)
            return;

        SourceDocument = new CodeDocument(text, Kind);
        Notify(nameof(SourceDocument));
    }

    private void UpdateSchema(string value)
    {
        if (SchemaText == value)
            return;

        SchemaDocument = new CodeDocument(value, SourceKind.Json);
        Notify(nameof(SchemaText));
        Notify(nameof(SchemaDocument));
        Notify(nameof(CanExport));
    }

    private void UpdateDiagnostics(IReadOnlyList<string> value)
    {
        diagnostics = value;
        Notify(nameof(Diagnostics));
        Notify(nameof(HasDiagnostics));
        Notify(nameof(DiagnosticsLabel));
    }

    private void SetBusy(bool value, string? message = null)
    {
        isBusy = value;
        if (message is not null)
            SetStatus(message);
        Notify(nameof(IsIdle));
        Notify(nameof(CanGenerate));
        Notify(nameof(CanExport));
    }

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

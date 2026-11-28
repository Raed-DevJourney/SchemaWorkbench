using System.Windows;
using Microsoft.Win32;

namespace SchemaWorkbench.App.Presentation;

internal interface IFilePicker
{
    string? PickSource(Window owner);
    string? PickSchemaDestination(Window owner, string proposedName);
}

internal sealed class WindowsFilePicker : IFilePicker
{
    public string? PickSource(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open source file",
            Filter = "Supported files (*.json;*.cs)|*.json;*.cs|JSON files (*.json)|*.json|C# source files (*.cs)|*.cs",
            CheckFileExists = true
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? PickSchemaDestination(Window owner, string proposedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save JSON schema",
            FileName = proposedName,
            Filter = "JSON Schema (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }
}

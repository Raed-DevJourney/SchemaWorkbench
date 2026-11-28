using System.Windows;

namespace SchemaWorkbench.App.Presentation;

internal interface ISchemaClipboard
{
    void CopyText(string text);
}

internal sealed class WindowsSchemaClipboard : ISchemaClipboard
{
    public void CopyText(string text) => Clipboard.SetText(text);
}

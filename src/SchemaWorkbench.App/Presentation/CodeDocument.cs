namespace SchemaWorkbench.App.Presentation;

/// <summary>The text and language that the code viewer should display together.</summary>
public sealed record CodeDocument(string Text, SourceKind Language);

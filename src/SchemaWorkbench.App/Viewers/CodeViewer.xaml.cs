using System.Windows;
using System.Windows.Controls;
using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Search;
using SchemaWorkbench.App.Presentation;

namespace SchemaWorkbench.App.Viewers;

/// <summary>A read-only code view with native text selection, search, and folding.</summary>
public partial class CodeViewer : UserControl
{
    private static readonly Lazy<IHighlightingDefinition> JsonHighlighting = new(() => LoadHighlighting("Json"));
    private static readonly Lazy<IHighlightingDefinition> SchemaHighlighting = new(() => LoadHighlighting("JsonSchema"));

    public static readonly DependencyProperty DocumentProperty =
        DependencyProperty.Register(nameof(Document), typeof(CodeDocument), typeof(CodeViewer),
            new PropertyMetadata(null, OnDocumentChanged));

    public static readonly DependencyProperty IsSchemaProperty =
        DependencyProperty.Register(nameof(IsSchema), typeof(bool), typeof(CodeViewer),
            new PropertyMetadata(false, OnDocumentChanged));

    public static readonly DependencyProperty WordWrapProperty =
        DependencyProperty.Register(nameof(WordWrap), typeof(bool), typeof(CodeViewer), new PropertyMetadata(false));

    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(CodeViewer), new PropertyMetadata(""));

    private static readonly DependencyPropertyKey PositionPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(Position), typeof(string), typeof(CodeViewer), new PropertyMetadata(""));

    public static readonly DependencyProperty PositionProperty = PositionPropertyKey.DependencyProperty;

    private readonly CodeColorizer colorizer = new();
    private readonly SearchPanel searchPanel;
    private FoldingManager foldingManager;
    private CancellationTokenSource? presentationCancellation;

    public CodeViewer()
    {
        InitializeComponent();
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.IndentationSize = 4;
        Editor.TextArea.TextView.LineTransformers.Add(colorizer);
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdatePosition();
        foldingManager = FoldingManager.Install(Editor.TextArea);
        searchPanel = SearchPanel.Install(Editor);
    }

    public CodeDocument? Document
    {
        get => (CodeDocument?)GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public bool IsSchema
    {
        get => (bool)GetValue(IsSchemaProperty);
        set => SetValue(IsSchemaProperty, value);
    }

    public bool WordWrap
    {
        get => (bool)GetValue(WordWrapProperty);
        set => SetValue(WordWrapProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public string Position => (string)GetValue(PositionProperty);

    internal Task PresentationReady { get; private set; } = Task.CompletedTask;
    internal int FoldingCount => foldingManager.AllFoldings.Count();
    internal bool IsSearchOpen => !searchPanel.IsClosed;
    internal bool HasSyntaxColors => Editor.SyntaxHighlighting is not null || colorizer.Tokens.Length > 0;
    internal string DisplayedText => Editor.Text;

    internal void Find()
    {
        Editor.Focus();
        searchPanel.Open();
        searchPanel.Reactivate();
    }

    internal void CloseFind() => searchPanel.Close();

    private static void OnDocumentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var viewer = (CodeViewer)sender;
        viewer.PresentationReady = viewer.ShowDocumentAsync();
    }

    private async Task ShowDocumentAsync()
    {
        presentationCancellation?.Cancel();
        var text = Document?.Text ?? "";
        var language = Document?.Language ?? SourceKind.None;
        colorizer.Tokens = [];

        if (Editor.Text != text)
        {
            // A fold and its visual lines belong to the editor document that produced them.
            FoldingManager.Uninstall(foldingManager);
            Editor.Document = new TextDocument(text);
            foldingManager = FoldingManager.Install(Editor.TextArea);
            Editor.ScrollToHome();
        }

        Editor.SyntaxHighlighting = language == SourceKind.Json
            ? (IsSchema ? SchemaHighlighting.Value : JsonHighlighting.Value)
            : null;

        EmptyState.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePosition();
        if (text.Length == 0)
        {
            searchPanel.Close();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        presentationCancellation = cancellation;
        try
        {
            var presentation = await Task.Run(() => CodePresentation.Create(text, language, cancellation.Token));
            if (presentation is not null && !cancellation.IsCancellationRequested)
            {
                colorizer.Tokens = presentation.Tokens;
                foldingManager.UpdateFoldings(presentation.Foldings, -1);
                Editor.TextArea.TextView.Redraw();
            }
        }
        finally
        {
            if (ReferenceEquals(presentationCancellation, cancellation))
                presentationCancellation = null;
        }
    }

    private void UpdatePosition()
    {
        var label = IsSchema ? "Schema" : "Source";
        var caret = Editor.TextArea.Caret;
        var value = Editor.Text.Length == 0 ? "" : $"{label}  Ln {caret.Line}, Col {caret.Column}";
        SetValue(PositionPropertyKey, value);
    }

    private static IHighlightingDefinition LoadHighlighting(string resource)
    {
        var resourceName = $"SchemaWorkbench.App.Viewers.{resource}.xshd";
        using var stream = typeof(CodeViewer).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing syntax highlighting resource: {resourceName}");
        using var reader = XmlReader.Create(stream);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}

using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Folding;
using SchemaWorkbench.App;
using SchemaWorkbench.App.Presentation;
using SchemaWorkbench.App.Viewers;

namespace SchemaWorkbench.DesktopSmoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/SchemaWorkbench;component/Themes/Workbench.xaml")
        });

        application.Startup += async (_, _) =>
        {
            try
            {
                VerifySupersededPresentation();
                await VerifyWorkflowAsync(args.FirstOrDefault());
                Console.WriteLine("WPF workflow smoke passed.");
                application.Shutdown(0);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                application.Shutdown(1);
            }
        };

        return application.Run();
    }

    private static void VerifySupersededPresentation()
    {
        using var superseded = new CancellationTokenSource();
        superseded.Cancel();

        Require(CodePresentation.Create("public sealed class Model { }", SourceKind.CSharp, superseded.Token) is null,
            "A superseded C# highlighting request should return without a result or exception.");
        Require(CodePresentation.Create("""{"sample":true}""", SourceKind.Json, superseded.Token) is null,
            "A superseded JSON highlighting request should return without a result or exception.");
    }

    private static async Task VerifyWorkflowAsync(string? screenshotPath)
    {
        var directory = Directory.CreateTempSubdirectory("schema-workbench-smoke-");
        var picker = new TestFilePicker();
        var clipboard = new TestClipboard();
        var window = new MainWindow(picker, clipboard) { Width = 1200, Height = 760 };

        try
        {
            window.Show();
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);

            var viewModel = window.ViewModel;
            Require(!MainWindow.GenerateCommand.CanExecute(null, window), "Generate should start disabled.");

            var jsonPath = Path.Combine(directory.FullName, "orders.json");
            await File.WriteAllTextAsync(jsonPath, """{"orders":[{"id":1},{"id":2,"note":null}]}""");
            await OpenAsync(window, picker, jsonPath);
            await window.SourceViewer.PresentationReady;
            Require(viewModel.Kind == SourceKind.Json, "Opening a JSON file picked the wrong language.");
            Require(window.SourceViewer.DisplayedText.Contains('\n'), "The source pane should format valid JSON.");
            Require(window.SourceViewer.HasSyntaxColors && window.SourceViewer.FoldingCount >= 2,
                "The JSON source pane should have syntax colors and structural folds.");

            viewModel.ShowFormatted = false;
            Require(!window.SourceViewer.DisplayedText.Contains('\n'), "Raw JSON should preserve the original single line.");
            viewModel.ShowFormatted = true;
            window.SourceViewer.Find();
            Require(window.SourceViewer.IsSearchOpen, "The source Find action should show the search panel.");

            await GenerateAsync(window);
            await window.SchemaViewer.PresentationReady;
            Require(viewModel.CanExport && window.SchemaViewer.HasSyntaxColors && window.SchemaViewer.FoldingCount >= 2,
                "The generated schema should be exportable, colored and foldable.");
            var generatedJson = JsonNode.Parse(window.SchemaViewer.DisplayedText);
            Require(generatedJson?["$schema"]?.GetValue<string>() == "https://json-schema.org/draft/2020-12/schema",
                "The schema should declare Draft 2020-12.");
            window.SchemaViewer.Find();
            Require(window.SchemaViewer.IsSearchOpen, "The schema Find action should show the search panel.");

            var destination = Path.Combine(directory.FullName, "generated.schema.json");
            picker.SchemaPath = destination;
            ApplicationCommands.Save.Execute(null, window);
            await WaitUntilAsync(() => viewModel.IsIdle);
            Require(File.Exists(destination) && File.ReadAllText(destination).TrimEnd() == viewModel.SchemaText,
                "The Save command should write the complete displayed schema.");
            Require(picker.ProposedName == "orders.schema.json", "The Save command should propose a descriptive filename.");

            picker.SourcePath = null;
            ApplicationCommands.Open.Execute(null, window);
            Require(viewModel.CanExport && window.SchemaViewer.DisplayedText == viewModel.SchemaText,
                "Canceling the file picker should keep the current schema.");
            CollapseFirstFold(window.SourceViewer);
            CollapseFirstFold(window.SchemaViewer);
            window.UpdateLayout();

            var csharpPath = Path.Combine(directory.FullName, "Models.cs");
            await File.WriteAllTextAsync(csharpPath, """
                #nullable enable
                using System.ComponentModel.DataAnnotations;
                using System.Text.Json.Serialization;

                namespace Examples;

                public sealed class Invoice
                {
                    [Required, JsonPropertyName("invoice_id")]
                    public string Id { get; init; } = "";

                    public InvoiceLine[] Lines { get; init; } = [];
                }

                public sealed class InvoiceLine
                {
                    public string? Note { get; init; }

                    [Range(1, 999)]
                    public int Quantity { get; init; }
                }
                """);
            await OpenAsync(window, picker, csharpPath);
            await GenerateAsync(window);
            var defaultRootSchema = JsonNode.Parse(viewModel.SchemaText);
            Require(defaultRootSchema?["properties"]?["invoice_id"] is not null &&
                    defaultRootSchema["properties"]?["orders"] is null,
                "Generating immediately after the JSON-to-C# switch should use the default C# root.");

            await window.SourceViewer.PresentationReady;
            Require(viewModel.Kind == SourceKind.CSharp && viewModel.RootTypes.Count == 2 && viewModel.SelectedRoot is not null,
                "Opening a C# file should select an available root type.");
            Require(window.RootTypeSelector.Visibility == Visibility.Visible && window.RootTypeSelector.Items.Count == 2,
                "The root selector should display both C# classes.");
            Require(window.SourceViewer.HasSyntaxColors && window.SourceViewer.FoldingCount == 2,
                "The C# pane should color tokens and fold multiline classes.");

            window.RootTypeSelector.SelectedItem = viewModel.RootTypes.Single(type => type.DisplayName.EndsWith("InvoiceLine"));
            await GenerateAsync(window);
            var generatedLine = JsonNode.Parse(viewModel.SchemaText);
            Require(generatedLine?["properties"]?["Quantity"]?["minimum"]?.GetValue<int>() == 1,
                "Changing the C# root should use the selected class and its validation attributes.");

            window.RootTypeSelector.SelectedItem = viewModel.RootTypes.Single(type => type.DisplayName.EndsWith("Invoice"));
            Require(!viewModel.CanExport, "Changing the C# root should clear the previous schema.");
            await GenerateAsync(window);
            Require(JsonNode.Parse(viewModel.SchemaText)?["properties"]?["invoice_id"] is not null,
                "The C# schema should use the JSON property name.");

            var copy = FindButton(window, "Copy schema");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(viewModel.Status == "Schema copied" && clipboard.Text == viewModel.SchemaText,
                "The Copy action should copy the displayed schema.");

            if (screenshotPath is not null)
            {
                await window.SchemaViewer.PresentationReady;
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                SaveScreenshot(window, screenshotPath);
            }

            clipboard.DenyWrites = true;
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(viewModel.Status == "Could not copy the schema" && viewModel.HasDiagnostics,
                "Clipboard access failures should become diagnostics.");

            var malformedEncoding = Path.Combine(directory.FullName, "bad-utf8.json");
            await File.WriteAllBytesAsync(malformedEncoding, [0xEF, 0xBB, 0xBF, 0x22, 0xFF, 0x22]);
            picker.SourcePath = malformedEncoding;
            ApplicationCommands.Open.Execute(null, window);
            await WaitUntilAsync(() => viewModel.IsIdle);
            Require(viewModel.Status == "Could not open the file" && viewModel.FilePath == csharpPath,
                "Malformed BOM-marked input should report a decoding error and preserve the current source.");

            var unicodePath = Path.Combine(directory.FullName, "utf16.json");
            await File.WriteAllTextAsync(unicodePath, """{"city":"بيروت"}""", System.Text.Encoding.Unicode);
            await OpenAsync(window, picker, unicodePath);
            await GenerateAsync(window);
            Require(JsonNode.Parse(viewModel.SchemaText)?["properties"]?["city"] is not null,
                "BOM-marked UTF-16 should decode and generate a schema.");

            var invalidPath = Path.Combine(directory.FullName, "invalid.json");
            await File.WriteAllTextAsync(invalidPath, """{"missing":}""");
            await OpenAsync(window, picker, invalidPath);
            await GenerateAsync(window);
            Require(viewModel.HasDiagnostics && !viewModel.CanExport && window.DiagnosticsPane.IsVisible,
                "Bad JSON should show a diagnostic and should leave export disabled.");

            var invalidCSharpPath = Path.Combine(directory.FullName, "Invalid.cs");
            await File.WriteAllTextAsync(invalidCSharpPath, "public class Invalid { public int Count { get; } = ; }");
            await OpenAsync(window, picker, invalidCSharpPath);
            await GenerateAsync(window);
            Require(viewModel.Status == "Schema generation failed" && viewModel.HasDiagnostics &&
                    window.SchemaViewer.DisplayedText.Length == 0,
                "Invalid C# should show a diagnostic and leave the application open.");

            await OpenAsync(window, picker, csharpPath);
            await GenerateAsync(window);
            Require(JsonNode.Parse(viewModel.SchemaText)?["properties"]?["invoice_id"] is not null,
                "The next valid file should generate after an earlier C# failure.");
        }
        finally
        {
            window.Close();
            directory.Delete(recursive: true);
        }
    }

    private static async Task OpenAsync(MainWindow window, TestFilePicker picker, string path)
    {
        picker.SourcePath = path;
        ApplicationCommands.Open.Execute(null, window);
        bool clearedDuringOpen = window.ViewModel.SchemaText.Length == 0 &&
            window.SchemaViewer.DisplayedText.Length == 0;
        await WaitUntilAsync(() => window.ViewModel.IsIdle);
        Require(clearedDuringOpen, "The previous schema should clear as soon as a new file is selected.");
        Require(window.ViewModel.FilePath == path, $"The Open command should load {Path.GetFileName(path)}.");
    }

    private static async Task GenerateAsync(MainWindow window)
    {
        Require(MainWindow.GenerateCommand.CanExecute(null, window), "Generate should be enabled for a loaded source.");
        MainWindow.GenerateCommand.Execute(null, window);
        await WaitUntilAsync(() => window.ViewModel.IsIdle);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    private static void CollapseFirstFold(CodeViewer viewer)
    {
        var foldingManager = (FoldingManager?)viewer.Editor.TextArea.TextView.GetService(typeof(FoldingManager))
            ?? throw new InvalidOperationException("The code viewer did not install a folding manager.");
        foldingManager.AllFoldings.First().IsFolded = true;
    }

    private static Button FindButton(DependencyObject root, string name)
    {
        if (root is Button button && System.Windows.Automation.AutomationProperties.GetName(button) == name)
            return button;

        return FindButtons(root).First(candidate => System.Windows.Automation.AutomationProperties.GetName(candidate) == name);
    }

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is Button button)
                yield return button;

            foreach (var descendant in FindButtons(child))
                yield return descendant;
        }
    }

    private static void SaveScreenshot(MainWindow window, string path)
    {
        var panel = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class TestFilePicker : IFilePicker
    {
        internal string? SourcePath { get; set; }
        internal string? SchemaPath { get; set; }
        internal string? ProposedName { get; private set; }

        public string? PickSource(Window owner) => SourcePath;

        public string? PickSchemaDestination(Window owner, string proposedName)
        {
            ProposedName = proposedName;
            return SchemaPath;
        }
    }

    private sealed class TestClipboard : ISchemaClipboard
    {
        internal string? Text { get; private set; }
        internal bool DenyWrites { get; set; }

        public void CopyText(string text)
        {
            if (DenyWrites)
                throw new UnauthorizedAccessException("Clipboard write unavailable.");

            Text = text;
        }
    }
}

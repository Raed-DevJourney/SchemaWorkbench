using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.IO;
using SchemaWorkbench.App.Presentation;

namespace SchemaWorkbench.App;

public partial class MainWindow : Window
{
    private readonly IFilePicker filePicker;
    private readonly ISchemaClipboard clipboard;

    public static RoutedUICommand GenerateCommand { get; } =
        new("Generate schema", nameof(GenerateCommand), typeof(MainWindow));

    internal WorkbenchViewModel ViewModel { get; } = new();

    public MainWindow() : this(new WindowsFilePicker(), new WindowsSchemaClipboard())
    {
    }

    internal MainWindow(IFilePicker filePicker, ISchemaClipboard clipboard)
    {
        this.filePicker = filePicker;
        this.clipboard = clipboard;
        InitializeComponent();
        DataContext = ViewModel;
        ViewModel.PropertyChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
    }

    private void CanOpen(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ViewModel.IsIdle;
    private void CanGenerate(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ViewModel.CanGenerate;
    private void CanExport(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ViewModel.CanExport;

    private async void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        if (filePicker.PickSource(this) is { } path)
        {
            SourceViewer.CloseFind();
            SchemaViewer.CloseFind();
            await ViewModel.OpenAsync(path);
        }
    }

    private async void OnGenerate(object sender, ExecutedRoutedEventArgs e) =>
        await ViewModel.GenerateAsync();

    private async void OnSave(object sender, ExecutedRoutedEventArgs e)
    {
        var name = Path.GetFileNameWithoutExtension(ViewModel.FilePath) ?? "output";
        if (filePicker.PickSchemaDestination(this, $"{name}.schema.json") is { } path)
            await ViewModel.SaveAsync(path);
    }

    private void OnFindSource(object sender, RoutedEventArgs e) => SourceViewer.Find();
    private void OnFindSchema(object sender, RoutedEventArgs e) => SchemaViewer.Find();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            clipboard.CopyText(ViewModel.SchemaText);
            ViewModel.SetStatus("Schema copied");
        }
        catch (Exception exception) when (exception is ExternalException or UnauthorizedAccessException)
        {
            ViewModel.ReportError("Could not copy the schema", exception.Message);
        }
    }
}

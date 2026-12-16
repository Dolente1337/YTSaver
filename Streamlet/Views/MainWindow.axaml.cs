using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Streamlet.Services;
using Streamlet.ViewModels;

namespace Streamlet.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel model = new(new MediaService(new ProcessRunner()));

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        Closed += (_, _) => model.Dispose();
        Closing += async (_, e) =>
        {
            if (!model.Busy) return;
            e.Cancel = true;
            model.Stop();
            await model.Current;
            Close();
        };
    }

    private async void Browse(object? sender, RoutedEventArgs args)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Save downloads to" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is string path) model.Folder = path;
        }
        catch (Exception ex)
        {
            model.ShowError($"Folder picker unavailable. Enter a path manually. {ex.Message}");
        }
    }
}

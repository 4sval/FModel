using System.Windows;
using FModel.Settings;
using Ookii.Dialogs.Wpf;

namespace FModel.Views.Resources.Controls;

public partial class OutputDirectoryControl
{
    public OutputDirectoryControl()
    {
        InitializeComponent();
    }

    private OutputDirectorySettings Directories => (OutputDirectorySettings) DataContext;

    private string Browse(string directory)
    {
        var dialog = new VistaFolderBrowserDialog { SelectedPath = directory, ShowNewFolderButton = false };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.SelectedPath : null;
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        var settings = Directories;
        if (Browse(settings.OutputDirectory) is not { } path)
            return;

        settings.OutputDirectory = path;
        if (CustomFolders.IsChecked == true)
            return;

        path = settings.ExportsDirectory;
        settings.RawDataDirectory = path;
        settings.PropertiesDirectory = path;
        settings.TextureDirectory = path;
        settings.AudioDirectory = path;
        settings.CodeDirectory = path;
        settings.ModelDirectory = path;
    }

    private void OnBrowseRawData(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.RawDataDirectory) is { } path) Directories.RawDataDirectory = path;
    }

    private void OnBrowseProperties(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.PropertiesDirectory) is { } path) Directories.PropertiesDirectory = path;
    }

    private void OnBrowseTexture(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.TextureDirectory) is { } path) Directories.TextureDirectory = path;
    }

    private void OnBrowseAudio(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.AudioDirectory) is { } path) Directories.AudioDirectory = path;
    }

    private void OnBrowseCode(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.CodeDirectory) is { } path) Directories.CodeDirectory = path;
    }

    private void OnBrowseModel(object sender, RoutedEventArgs e)
    {
        if (Browse(Directories.ModelDirectory) is { } path) Directories.ModelDirectory = path;
    }
}

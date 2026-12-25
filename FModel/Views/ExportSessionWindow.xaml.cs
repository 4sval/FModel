using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FModel.ViewModels;
using Ookii.Dialogs.Wpf;

namespace FModel.Views;

public partial class ExportSessionWindow
{
    public ExportSessionWindow(int initialTabIndex = 0)
    {
        InitializeComponent();
        ExportSessionViewModel.Instance.Sync.EnsureInitialized();
        if (initialTabIndex >= 0 && initialTabIndex < Tabs.Items.Count)
            Tabs.SelectedIndex = initialTabIndex;
    }

    public void FocusSyncTab()
    {
        ExportSessionViewModel.Instance.Sync.EnsureInitialized();
        Tabs.SelectedIndex = 2;
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ExportSessionViewModel { CanExport: true } viewModel })
        {
            Tabs.SelectedIndex = 0;
            await viewModel.ExportAsync();
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ExportSessionViewModel viewModel })
            viewModel.CancelExport();
    }

    private void OnClearQueueClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ExportSessionViewModel viewModel })
            viewModel.ClearQueue();
    }

    private void OnRemoveFromQueueClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ObjectGroupViewModel item } && DataContext is ExportSessionViewModel viewModel)
            viewModel.RemoveFromQueue(item);
    }

    private void OnMakeDefaultOptions(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ExportSessionViewModel viewModel })
            viewModel.Options.SaveAsUserDefaults();
    }

    private void OnResetOptions(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ExportSessionViewModel viewModel })
            viewModel.Options.ResetToUserDefaults();
    }

    private void OnOpenInExplorerClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path }) return;

        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            }
        }
        catch
        {
            //
        }
    }

    private void OnNewSyncProfileClick(object sender, RoutedEventArgs e)
        => ExportSessionViewModel.Instance.Sync.CreateProfile();

    private void OnDeleteSyncProfileClick(object sender, RoutedEventArgs e)
        => ExportSessionViewModel.Instance.Sync.DeleteSelectedProfile();

    private void OnBrowseSyncOutputClick(object sender, RoutedEventArgs e)
    {
        var sync = ExportSessionViewModel.Instance.Sync;
        var dialog = new VistaFolderBrowserDialog
        {
            SelectedPath = sync.OutputDirectory,
            UseDescriptionForTitle = true,
            Description = "Select sync output directory"
        };
        if (dialog.ShowDialog(this) == true)
            sync.OutputDirectory = dialog.SelectedPath;
    }

    private async void OnSyncCheckDiffClick(object sender, RoutedEventArgs e)
        => await ExportSessionViewModel.Instance.Sync.CheckDiffAsync();

    private async void OnSyncRunClick(object sender, RoutedEventArgs e)
        => await ExportSessionViewModel.Instance.Sync.SyncNowAsync();

    private void OnSyncCancelClick(object sender, RoutedEventArgs e)
        => ExportSessionViewModel.Instance.Sync.Cancel();

    private async void OnSyncAdoptClick(object sender, RoutedEventArgs e)
        => await ExportSessionViewModel.Instance.Sync.AdoptExistingFolderAsync();

    private void OnSyncExportReportClick(object sender, RoutedEventArgs e)
        => ExportSessionViewModel.Instance.Sync.ExportDiffReport();
}

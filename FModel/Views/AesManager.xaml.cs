using System.ComponentModel;
using System.Windows;
using FModel.Services;
using FModel.ViewModels;

namespace FModel.Views;

public partial class AesManager
{
    private ApplicationViewModel _applicationView => ApplicationService.ApplicationView;

    public AesManager()
    {
        DataContext = _applicationView;
        InitializeComponent();
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnRefreshAes(object sender, RoutedEventArgs e)
    {
        await _applicationView.CUE4Parse.RefreshAes();
        if (await _applicationView.AesManager.InitAes())
            _applicationView.AesManager.HasChange = true;
    }

    private async void OnClosing(object sender, CancelEventArgs e)
    {
        if (_applicationView.AesManager.HasChange)
            await _applicationView.ReloadAes();
    }
}

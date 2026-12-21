using System.Windows;
using System.Windows.Controls;
using FModel.Api.Models;
using FModel.Services;

namespace FModel.Views.Resources.Controls;

public partial class CommitDownloaderControl : UserControl
{
    public CommitDownloaderControl()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty CommitProperty =
        DependencyProperty.Register(nameof(Commit), typeof(GitHubCommit), typeof(CommitDownloaderControl), new PropertyMetadata(null));

    public GitHubCommit Commit
    {
        get { return (GitHubCommit)GetValue(CommitProperty); }
        set { SetValue(CommitProperty, value); }
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        UpdateService.Download(Commit);
    }
}


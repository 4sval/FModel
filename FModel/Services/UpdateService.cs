using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using AdonisUI.Controls;
using AutoUpdaterDotNET;
using CUE4Parse.Utils;
using FModel.Api.Models;
using FModel.Settings;
using Serilog;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxButton = AdonisUI.Controls.MessageBoxButton;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;
using MessageBoxResult = AdonisUI.Controls.MessageBoxResult;

namespace FModel.Services;

/// <summary>
/// CModel updates come from its own GitHub releases.
/// FModel's update server is never used because it would replace CModel with an official FModel build.
/// </summary>
public static class UpdateService
{
    public static async Task CheckForUpdates()
    {
        if (DateTime.Now < UserSettings.Default.NextUpdateCheck)
        {
            Log.Warning("Updates have been silenced until {DateTime}", UserSettings.Default.NextUpdateCheck);
            return;
        }

        try
        {
            var release = await ApplicationService.Api.GitHubApi.GetReleaseAsync("qa");
            var latest = release?.Assets?.MaxBy(x => x.CreatedAt);
            if (latest == null) return;

            UserSettings.Default.LastUpdateCheck = DateTime.Now;

            var hash = latest.Name.SubstringBeforeLast(".zip");
            ApplicationService.ApplicationView.IsUpdateAvailable = hash != Constants.APP_COMMIT_ID;
        }
        catch (Exception e)
        {
            Log.Warning(e, "Could not check for updates");
        }
    }

    public static void Download(GitHubCommit commit)
    {
        if (commit.IsCurrent)
        {
            MessageBox.Show(new MessageBoxModel
            {
                Text = "You are already on the latest version.",
                Caption = "Update CModel",
                Icon = MessageBoxImage.Information,
                Buttons = [MessageBoxButtons.Ok()],
                IsSoundEnabled = false
            });
            return;
        }

        var messageBox = new MessageBoxModel
        {
            Text = $"Are you sure you want to update to version '{commit.ShortSha}'?{(!commit.Asset.IsLatest ? "\nThis is not the latest version." : "")}",
            Caption = "Update CModel",
            Icon = MessageBoxImage.Question,
            Buttons = MessageBoxButtons.YesNo(),
            IsSoundEnabled = false
        };

        MessageBox.Show(messageBox);
        if (messageBox.Result != MessageBoxResult.Yes) return;

        try
        {
            if (AutoUpdater.DownloadUpdate(new UpdateInfoEventArgs { DownloadURL = commit.Asset.BrowserDownloadUrl }))
            {
                Application.Current.Shutdown();
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, exception.GetType().ToString(), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

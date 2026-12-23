using System;
using System.Windows;
using AdonisUI.Controls;
using AutoUpdaterDotNET;
using CUE4Parse.Utils;
using FModel.Api.Models;
using FModel.Extensions;
using FModel.Settings;
using FModel.Views;
using Newtonsoft.Json;
using Serilog;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxButton = AdonisUI.Controls.MessageBoxButton;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;
using MessageBoxResult = AdonisUI.Controls.MessageBoxResult;

namespace FModel.Services;

public static class UpdateService
{
    static UpdateService()
    {
        AutoUpdater.ParseUpdateInfoEvent += ParseUpdateInfoEvent;
        AutoUpdater.CheckForUpdateEvent += CheckForUpdateEvent;
    }

    public static void CheckForUpdates()
    {
        if (DateTime.Now < UserSettings.Default.NextUpdateCheck)
        {
            Log.Warning("Updates have been silenced until {DateTime}", UserSettings.Default.NextUpdateCheck);
            return;
        }

        AutoUpdater.Start("https://api.fmodel.app/v1/infos/Qa");
    }

    private static void ParseUpdateInfoEvent(ParseUpdateInfoEventArgs args)
    {
        var info = JsonConvert.DeserializeObject<Info>(args.RemoteData);
        if (info != null)
        {
            args.UpdateInfo = new UpdateInfoEventArgs
            {
                CurrentVersion = info.Version.SubstringBefore('-'),
                ChangelogURL = info.ChangelogUrl,
                DownloadURL = info.DownloadUrl,
                Mandatory = new CustomMandatory
                {
                    CommitHash = info.Version.SubstringAfter('+')
                }
            };
        }
    }

    private static void CheckForUpdateEvent(UpdateInfoEventArgs args)
    {
        if (args is { CurrentVersion: { } })
        {
            UserSettings.Default.LastUpdateCheck = DateTime.Now;

            var targetHash = ((CustomMandatory) args.Mandatory).CommitHash;
            ApplicationService.ApplicationView.IsUpdateAvailable = targetHash != Constants.APP_COMMIT_ID;
            if (targetHash == Constants.APP_COMMIT_ID)
            {
                if (UserSettings.Default.ShowChangelog)
                    ShowChangelog(args);

                return;
            }

            var currentVersion = new System.Version(args.CurrentVersion);
            UserSettings.Default.ShowChangelog = currentVersion != args.InstalledVersion;

            const string message = "A new update is available!";
            Log.Warning("{message} Version {CurrentVersion} ({Hash})", message, currentVersion, targetHash);
            Helper.OpenWindow<AdonisWindow>(message, () => new UpdateView { Title = message, ResizeMode = ResizeMode.NoResize }.ShowDialog());
        }
        else
        {
            MessageBox.Show(
                "There is a problem reaching the update server, please check your internet connection or try again later.",
                "Update Check Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void ShowChangelog(UpdateInfoEventArgs args)
    {
        var content = ApplicationService.Api.FModelApi.GetChangelog(args.ChangelogURL);
        if (string.IsNullOrEmpty(content)) return;

        var tabs = ApplicationService.ApplicationView.CUE4Parse.TabControl;
        tabs.AddTab($"Release Notes: {args.CurrentVersion}");
        tabs.SelectedTab.Highlighter = AvalonExtensions.HighlighterSelector("changelog");
        tabs.SelectedTab.SetDocumentText(content, false, false);
        UserSettings.Default.ShowChangelog = false;
    }

    public static void Download(GitHubCommit commit)
    {
        if (commit.IsCurrent)
        {
            MessageBox.Show(new MessageBoxModel
            {
                Text = "You are already on the latest version.",
                Caption = "Update FModel",
                Icon = MessageBoxImage.Information,
                Buttons = [MessageBoxButtons.Ok()],
                IsSoundEnabled = false
            });
            return;
        }

        var messageBox = new MessageBoxModel
        {
            Text = $"Are you sure you want to update to version '{commit.ShortSha}'?{(!commit.Asset.IsLatest ? "\nThis is not the latest version." : "")}",
            Caption = "Update FModel",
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
            UserSettings.Default.ShowChangelog = false;
            MessageBox.Show(exception.Message, exception.GetType().ToString(), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed class CustomMandatory : Mandatory
    {
        public string CommitHash { get; set; }
        public string ShortCommitHash => CommitHash[..7];
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CUE4Parse.MappingsProvider.Usmap;
using FModel.Settings;
using FModel.ViewModels;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> StatusTools() =>
    [
        Read("get_status", "Current state of CModel: game, archives, whether it is busy, open tabs, export queue and open windows. Start here.",
            Schema.Object(), GetStatusAsync),
        Read("get_log", "Last lines of the log panel.",
            Schema.Object(("lines", Schema.Int("How many lines, 50 by default"))),
            args => Task.FromResult(McpResult.Text(McpLog.Last(args.Int("lines", 50, 1, 1000)) is { Length: > 0 } lines ? string.Join('\n', lines) : "The log is empty."))),
        Write("cancel_operation", "Stops what CModel is currently loading or exporting.", Schema.Object(), CancelAsync),
        Destructive("app_control", "Restarts or closes CModel. Settings are saved first. The connection comes back once CModel has restarted.",
            Schema.Object(("action", Schema.Enum("What to do", ["restart", "close"]).Required())), ControlAppAsync)
    ];

    private static async Task<McpResult> GetStatusAsync(McpArguments args)
    {
        if (!IsWindowLoaded)
        {
            return McpResult.Json(new
            {
                State = "Starting, or waiting for a game to be selected (list_games, select_game)",
                OpenWindows = await OnUi(OpenWindowTitles).ConfigureAwait(false)
            });
        }

        return McpResult.Json(await OnUi(() =>
        {
            var directory = UserSettings.Default.CurrentDir;
            var session = ExportSessionViewModel.Instance;
            return new
            {
                State = IsReady ? Main.Status.Kind.ToString() : "Starting",
                Detail = Main.Status.Label,
                Busy = !IsReady || !Main.Status.IsReady || session.IsRunning,
                Game = new
                {
                    Name = Main.GameDisplayName,
                    Project = IsReady ? Provider.ProjectName : null,
                    Directory = directory.GameDirectory,
                    directory.UeVersion,
                    Mappings = (Provider.MappingsContainer as FileUsmapTypeMappingsProvider)?.FileName ?? (Provider.MappingsContainer != null ? "loaded" : "none")
                },
                Archives = new
                {
                    Mounted = Provider.MountedVfs.Count,
                    Unmounted = Provider.UnloadedVfs.Count,
                    MissingAesKeys = Provider.RequiredKeys.Count,
                    Files = Provider.Files.Count,
                    FolderTreeLoaded = Cue.AssetsFolder.Folders.Count > 0
                },
                SelectedFolder = Cue.AssetsFolder.SelectedFolder?.PathAtThisPoint,
                Tabs = DescribeTabs(),
                Export = new
                {
                    Queued = session.Session.TotalQueued,
                    session.IsRunning,
                    Succeeded = session.SucceededCount,
                    Failed = session.FailedCount
                },
                OpenWindows = OpenWindowTitles()
            };
        }).ConfigureAwait(false));
    }

    private static async Task<McpResult> CancelAsync(McpArguments args)
    {
        RequireWindow();
        return await OnUi(() =>
        {
            var stopped = new List<string>();
            if (Worker.CanBeCanceled)
            {
                Main.Status.SetStatus(EStatusKind.Stopping);
                Worker.Cancel();
                stopped.Add("the current operation");
            }
            if (ExportSessionViewModel.Instance.IsRunning)
            {
                ExportSessionViewModel.Instance.CancelExport();
                stopped.Add("the export");
            }
            return McpResult.Text(stopped.Count > 0 ? $"Stopping {string.Join(" and ", stopped)}." : "Nothing is running.");
        }).ConfigureAwait(false);
    }

    private static Task<McpResult> ControlAppAsync(McpArguments args)
    {
        var restart = args.Required("action") switch
        {
            "restart" => true,
            "close" => false,
            var other => throw new McpException($"Unknown action '{other}'.")
        };
        CloseSoon(restart);
        return Task.FromResult(McpResult.Text(restart ? "CModel is restarting. Wait a few seconds, then call get_status." : "CModel is closing."));
    }

    /// <summary>leaves enough time for the answer to reach Claude</summary>
    private static void CloseSoon(bool restart) => _ = Task.Run(async () =>
    {
        await Task.Delay(700).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (restart) ((FModel.App) Application.Current).Restart();
            else Application.Current.Shutdown();
        }).ConfigureAwait(false);
    });
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using FModel.Settings;
using FModel.ViewModels;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> ExportTools() =>
    [
        Write("export_assets", "Saves files or whole folders to the user's export folders, like the right click menu. Formats come from the settings (get_settings, set_settings). Existing exports of the same assets are replaced.",
            Schema.Object(
                ("type", Schema.Enum("raw: original files, properties: JSON, code: decompiled Blueprints, embedded_files: files stored inside packages",
                    ["raw", "properties", "textures", "models", "worlds", "animations", "audio", "code", "embedded_files"]).Required()),
                ("files", Schema.Strings("File paths")),
                ("folders", Schema.Strings("Folder paths, exported with everything below them. The folder tree must be loaded (load_archives)")),
                ("queue_only", Schema.Bool("Only add models, worlds, animations and raw files to the export session instead of exporting them right away")),
                WaitSeconds), ExportAssetsAsync),
        Destructive("export_session", "Shows or controls the export session: the queue of models, worlds, animations and raw files waiting to be saved.",
            Schema.Object(
                ("action", Schema.Enum("What to do", ["status", "start", "cancel", "clear", "remove"]).Required()),
                ("object", Schema.String("Object path to remove from the queue")),
                WaitSeconds), ExportSessionAsync)
    ];

    private static async Task<McpResult> ExportAssetsAsync(McpArguments args)
    {
        RequireReady();
        var trigger = args.Required("type") switch
        {
            "raw" => "Save_Data",
            "properties" => "Save_Properties",
            "textures" => "Save_Textures",
            "models" => "Save_Models",
            "worlds" => "Save_Worlds",
            "animations" => "Save_Animations",
            "audio" => "Save_Audio",
            "code" => "Save_Code",
            "embedded_files" => "Save_EmbeddedFiles",
            var other => throw new McpException($"Unknown type '{other}'.")
        };

        var items = args.Strings("files").Select(x => (object) FindFile(x)).ToList();
        if (args.Strings("folders") is { Length: > 0 } folders)
            items.AddRange(await OnUi(() => folders.Select(FindFolder).ToArray()).ConfigureAwait(false));
        if (items.Count == 0)
            throw new McpException("Give at least one entry in 'files' or 'folders'.");

        IReadOnlyList<ExportResult> results = null;
        return await WorkAsync(args, async () =>
        {
            // exporting a single file writes through the selected tab
            if (Cue.TabControl.HasNoTabs) Cue.TabControl.AddTab();

            await Main.RightClickMenuCommand.ExecuteAsync(Main, new object[] { trigger, items.ToArray() });
            if (Main.Status.Kind is EStatusKind.Failed or EStatusKind.Stopped || args.Bool("queue_only")) return;

            results = await ExportSessionViewModel.Instance.ExportAsync();
        }, log => Task.FromResult(DescribeExport(results, log))).ConfigureAwait(false);
    }

    private static McpResult DescribeExport(IReadOnlyList<ExportResult> results, string log)
    {
        if (results is not { Count: > 0 })
        {
            var queued = ExportSessionViewModel.Instance.Session.TotalQueued;
            return McpResult.Text($"{(queued > 0 ? $"{queued} items are waiting in the export session, use export_session to start." : "Done.")}{log}");
        }

        const int max = 100;
        var files = results.Where(x => x.Success).SelectMany(x => x.DiskFilePaths ?? []).ToArray();
        var failures = results.Where(x => !x.Success).ToArray();
        var text = $"Exported {results.Count - failures.Length} of {results.Count} items, {files.Length} files:\n{string.Join('\n', files.Take(max))}";
        if (files.Length > max) text += $"\n... and {files.Length - max} more";
        if (failures.Length > 0)
            text += $"\n\nFailed:\n{string.Join('\n', failures.Take(max).Select(x => $"{x.ObjectPath}: {x.Error?.Message}"))}";

        text += log;
        return failures.Length == results.Count ? McpResult.Error(text) : McpResult.Text(text);
    }

    private static async Task<McpResult> ExportSessionAsync(McpArguments args)
    {
        RequireReady();
        var session = ExportSessionViewModel.Instance;
        switch (args.Required("action"))
        {
            case "status":
                break;
            case "start":
            {
                if (session.IsRunning) throw new McpException("The export session is already running.");
                if (session.Session.TotalQueued == 0) throw new McpException("Nothing is queued. Use export_assets first.");

                IReadOnlyList<ExportResult> results = null;
                return await WorkAsync(args, async () => results = await session.ExportAsync(), log => Task.FromResult(DescribeExport(results, log))).ConfigureAwait(false);
            }
            case "cancel":
                await OnUi(session.CancelExport).ConfigureAwait(false);
                break;
            case "clear":
                if (session.IsRunning) throw new McpException("The export session is running, cancel it first.");
                await OnUi(session.ClearQueue).ConfigureAwait(false);
                break;
            case "remove":
            {
                var path = args.Required("object");
                await OnUi(() =>
                {
                    var item = session.ClassGroups.SelectMany(x => x.Objects).FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ??
                               throw new McpException($"'{path}' is not in the export session.");
                    session.RemoveFromQueue(item);
                }).ConfigureAwait(false);
                break;
            }
            case var other:
                throw new McpException($"Unknown action '{other}'.");
        }

        return McpResult.Json(await OnUi(() => new
        {
            Queued = session.Session.TotalQueued,
            session.IsRunning,
            Completed = session.CompletedCount,
            Succeeded = session.SucceededCount,
            Failed = session.FailedCount,
            Current = session.CurrentItemName,
            Elapsed = session.ElapsedTime.ToString(@"hh\:mm\:ss"),
            OutputDirectory = UserSettings.Default.ModelDirectory,
            Objects = session.ClassGroups.SelectMany(group => group.Objects.Select(x => new
            {
                Class = group.Name,
                x.Path,
                File = x.FirstFilePath,
                Errors = x.ErrorCount > 0 ? x.Entries.Where(entry => entry.Exception != null).Select(entry => entry.Message).ToArray() : null
            })).Take(200).ToArray()
        }).ConfigureAwait(false));
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using FModel.Services;
using FModel.ViewModels;

namespace FModel.Mcp;

/// <summary>
/// everything Claude can do in CModel.
/// The list is also built by the stdio bridge, which has no window: describing a tool must never touch the application.
/// </summary>
public static partial class McpTools
{
    /// <summary>the main window exists, before that only the game selector can be open</summary>
    public static volatile bool IsWindowLoaded;
    /// <summary>startup is over: archives are mounted, keys and mappings are loaded</summary>
    public static volatile bool IsReady;

    public static IReadOnlyList<McpTool> All { get; } =
    [
        .. StatusTools(),
        .. BrowseTools(),
        .. AssetTools(),
        .. ExportTools(),
        .. GameTools(),
        .. SettingsTools(),
        .. MediaTools(),
        .. InterfaceTools()
    ];

    private static readonly Dictionary<string, McpTool> _byName = All.ToDictionary(x => x.Name);

    private static ApplicationViewModel Main => ApplicationService.ApplicationView;
    private static CUE4ParseViewModel Cue => Main.CUE4Parse;
    private static AbstractVfsFileProvider Provider => Cue.Provider;
    private static ThreadWorkerViewModel Worker => ApplicationService.ThreadWorkerView;

    public static Task<McpResult> CallAsync(string name, McpArguments arguments)
        => _byName.TryGetValue(name, out var tool) ? tool.Handler(arguments) : throw new McpException($"There is no tool named '{name}'.");

    private static McpTool Read(string name, string description, Newtonsoft.Json.Linq.JObject schema, Func<McpArguments, Task<McpResult>> handler)
        => new(name, description, schema, true, false, handler);
    private static McpTool Write(string name, string description, Newtonsoft.Json.Linq.JObject schema, Func<McpArguments, Task<McpResult>> handler)
        => new(name, description, schema, false, false, handler);
    private static McpTool Destructive(string name, string description, Newtonsoft.Json.Linq.JObject schema, Func<McpArguments, Task<McpResult>> handler)
        => new(name, description, schema, false, true, handler);

    private static Task<T> OnUi<T>(Func<T> function) => Application.Current.Dispatcher.InvokeAsync(function).Task;
    private static Task OnUi(Action action) => Application.Current.Dispatcher.InvokeAsync(action).Task;

    private static void RequireWindow()
    {
        if (!IsWindowLoaded)
            throw new McpException("CModel has not opened its main window yet. It is either still starting, or waiting for a game: use list_games then select_game, or ui_snapshot to see what is on screen.");
    }

    private static void RequireReady()
    {
        RequireWindow();
        if (!IsReady)
            throw new McpException($"CModel is still loading the game ({Main.Status.Label}). Try again in a few seconds.");
    }

    /// <summary>
    /// runs something that goes through the app's background worker, exactly like a click would,
    /// and gives up waiting (without stopping the work) when it takes too long
    /// </summary>
    private static async Task<McpResult> WorkAsync(McpArguments args, Func<Task> work, Func<string, Task<McpResult>> onDone = null)
    {
        RequireReady();

        var mark = McpLog.Mark();
        Task running = null;
        await OnUi(() =>
        {
            if (!Main.Status.IsReady)
                throw new McpException($"CModel is busy ({Main.Status.Label}). Wait for it with get_status, or use cancel_operation.");
            Main.Status.SetStatus(EStatusKind.Ready); // forget how the previous operation ended
            running = work();
        }).ConfigureAwait(false);

        var limit = TimeSpan.FromSeconds(args.Int("wait_seconds", 45, 1, 600));
        if (await Task.WhenAny(running, Task.Delay(limit)).ConfigureAwait(false) != running)
        {
            var windows = await OnUi(OpenWindowTitles).ConfigureAwait(false);
            return McpResult.Text($"Still running after {limit.TotalSeconds:0}s ({Main.Status.Label}). Check get_status until the state is no longer Loading.\nOpen windows (one may be waiting for an answer): {string.Join(", ", windows)}{Printed(mark)}");
        }

        await running.ConfigureAwait(false);
        await FlushUiAsync().ConfigureAwait(false);

        var log = Printed(mark);
        if (Main.Status.Kind is EStatusKind.Failed or EStatusKind.Stopped)
            return McpResult.Error($"The operation {(Main.Status.Kind is EStatusKind.Stopped ? "was cancelled" : "failed")}.{log}");

        return onDone == null ? McpResult.Text($"Done.{log}") : await onDone(log).ConfigureAwait(false);
    }

    /// <summary>lets queued interface updates and log lines go through</summary>
    private static Task FlushUiAsync() => Task.WhenAny(
        Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle).Task,
        Task.Delay(2000));

    private static string Printed(long mark)
    {
        var lines = McpLog.Since(mark);
        if (lines.Length == 0) return string.Empty;

        const int max = 40;
        var skipped = lines.Length > max ? $"\n... {lines.Length - max} earlier lines, see get_log" : string.Empty;
        return $"\n\nLog:{skipped}\n{string.Join('\n', lines.TakeLast(max))}";
    }

    private static string[] OpenWindowTitles() => Application.Current.Windows.OfType<Window>().Where(x => x.IsVisible).Select(x => x.Title).ToArray();

    private static string NormalizePath(string path) => path.Trim().Replace('\\', '/').Trim('/');

    private static GameFile FindFile(string path)
    {
        path = NormalizePath(path);
        if (Provider.TryGetGameFile(path, out var file)) return file;

        var sameName = Provider.Files.Values
            .Where(x => !x.IsUePackagePayload && (x.Name.Equals(path, StringComparison.OrdinalIgnoreCase) || x.NameWithoutExtension.Equals(path, StringComparison.OrdinalIgnoreCase)))
            .Take(6).ToArray();
        return sameName.Length switch
        {
            1 => sameName[0],
            0 => throw new McpException($"'{path}' was not found. Use search_files to get the exact path."),
            _ => throw new McpException($"Several files are named '{path}': {string.Join(", ", sameName.Select(x => x.Path))}")
        };
    }

    /// <summary>must run on the interface thread</summary>
    private static TreeItem FindFolder(string path)
    {
        if (Cue.AssetsFolder.Folders.Count == 0)
            throw new McpException("The folder tree is empty. Call load_archives first.");

        var current = Cue.AssetsFolder.Folders.AsEnumerable();
        TreeItem folder = null;
        foreach (var part in NormalizePath(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var children = current as IReadOnlyCollection<TreeItem> ?? current.ToArray();
            folder = children.FirstOrDefault(x => x.Header == part) ?? children.FirstOrDefault(x => x.Header.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (folder == null)
                throw new McpException($"The folder '{path}' was not found ('{part}' does not exist). Use list_folder to look around.");
            current = folder.Folders;
        }

        return folder ?? throw new McpException("A folder path is required.");
    }

    /// <summary>
    /// checks a destination picked by Claude: only harmless file types, and nothing is overwritten by accident
    /// </summary>
    private static string CheckOutputPath(McpArguments args, string path, params string[] extensions)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new McpException($"'{path}' must be a full path, such as C:\\Folder\\File{extensions[0]}");

        path = Path.GetFullPath(path);
        if (!extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new McpException($"The file name must end with {string.Join(" or ", extensions)}");
        if (File.Exists(path) && !args.Bool("overwrite"))
            throw new McpException($"'{path}' already exists. Pick another name, or set overwrite to true if the user agrees to replace it.");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}

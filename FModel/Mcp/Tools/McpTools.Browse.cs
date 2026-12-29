using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Settings;
using FModel.ViewModels;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> BrowseTools() =>
    [
        Read("list_archives", "Lists the game's archives (.pak, .utoc) with their size, file count, and whether they are mounted.",
            Schema.Object(("filter", Schema.String("Only archives whose name contains this"))), ListArchivesAsync),
        Write("load_archives", "Fills the folder tree, like the Load button. Needed before go_to and before exporting whole folders.",
            Schema.Object(
                ("mode", Schema.Enum("all (default); selected: only the given archives; new or modified: compare with a backup; except_patched: hide outdated duplicates", ["all", "selected", "new", "modified", "except_patched"])),
                ("archives", Schema.Strings("Archive names, for the selected mode")),
                ("backup_file", Schema.String("Name or full path of a .fbkp backup, for the new and modified modes. See the backups tool")),
                WaitSeconds), LoadArchivesAsync),
        Read("search_files", "Searches every mounted file by path. Works without loading the folder tree. Returns one 'path | size | archive' per line.",
            Schema.Object(
                ("query", Schema.String("Words that must all be in the path, or a regular expression").Required()),
                ("regex", Schema.Bool("Treat the query as a regular expression")),
                ("match_case", Schema.Bool("Case sensitive search")),
                ("folder", Schema.String("Only search below this folder")),
                ("extension", Schema.String("Only files with this extension, such as uasset")),
                ("sort_by_size", Schema.Bool("Biggest files first")),
                ("offset", Schema.Int("Skip this many results")),
                ("limit", Schema.Int("Maximum number of results, 100 by default, up to 1000"))), SearchFilesAsync),
        Read("list_folder", "Lists the subfolders and files directly inside a folder. Leave path empty for the root.",
            Schema.Object(
                ("path", Schema.String("Folder path, such as Game/Content/Characters")),
                ("offset", Schema.Int("Skip this many files")),
                ("limit", Schema.Int("Maximum number of files, 200 by default, up to 1000"))), ListFolderAsync),
        Write("go_to", "Shows a folder or file to the user in the main window, optionally filtering what is listed there.",
            Schema.Object(
                ("path", Schema.String("Folder or file path").Required()),
                ("filter", Schema.String("Text filter to apply to the folder")),
                ("category", Schema.String("Asset category to filter by, such as Texture, Mesh, Animation, Media, Blueprints, or All"))), GoToAsync),
        Write("find_references", "Finds the packages that use a given package and shows them in the search window. Only works with IoStore (.utoc) games.",
            Schema.Object(("path", Schema.String("Package path").Required()), WaitSeconds), FindReferencesAsync),
        Destructive("favorite_directories", "Manages the user's favorite directories (Packages menu).",
            Schema.Object(
                ("action", Schema.Enum("What to do", ["list", "add", "edit", "delete"]).Required()),
                ("name", Schema.String("Favorite to add, edit or delete")),
                ("path", Schema.String("Folder path, when adding")),
                ("new_name", Schema.String("New name, when editing")),
                ("new_path", Schema.String("New path, when editing"))), FavoritesAsync)
    ];

    private static (string, Newtonsoft.Json.Linq.JObject) WaitSeconds
        => ("wait_seconds", Schema.Int("How long to wait before returning while the work continues, 45 by default, up to 600"));

    private static async Task<McpResult> ListArchivesAsync(McpArguments args)
    {
        RequireWindow();
        var filter = args.String("filter", string.Empty);
        return McpResult.Json(await OnUi(() => Cue.GameDirectory.DirectoryFiles
            .Where(x => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new
            {
                x.Name,
                Size = FormatSize(x.Length),
                Files = x.FileCount,
                Mounted = x.IsEnabled,
                Encrypted = x.IsEncrypted,
                Guid = x.IsEncrypted ? x.Guid.ToString() : null,
                x.MountPoint
            }).ToArray()).ConfigureAwait(false));
    }

    private static async Task<McpResult> LoadArchivesAsync(McpArguments args)
    {
        RequireReady();
        var mode = args.String("mode", "all") switch
        {
            "all" => ELoadingMode.All,
            "selected" => ELoadingMode.Multiple,
            "new" => ELoadingMode.AllButNew,
            "modified" => ELoadingMode.AllButModified,
            "except_patched" => ELoadingMode.AllButPatched,
            var other => throw new McpException($"Unknown mode '{other}'.")
        };

        string backup = null;
        if (mode is ELoadingMode.AllButNew or ELoadingMode.AllButModified)
            backup = FindBackup(args.Required("backup_file"));

        IList selection = Array.Empty<FileItem>();
        if (mode == ELoadingMode.Multiple)
        {
            var names = args.Strings("archives");
            if (names.Length == 0) throw new McpException("'archives' is required in the selected mode. Use list_archives.");

            selection = await OnUi(() => names.Select(name =>
                Cue.GameDirectory.DirectoryFiles.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
                throw new McpException($"There is no archive named '{name}'.")).ToArray()).ConfigureAwait(false);
            if (selection.Cast<FileItem>().FirstOrDefault(x => !x.IsEnabled) is { } unmounted)
                throw new McpException($"'{unmounted.Name}' is not mounted, it probably needs an AES key.");
        }

        return await WorkAsync(args, () =>
        {
            UserSettings.Default.LoadingMode = mode;
            return Main.LoadingModes.LoadCommand.LoadAsync(selection, backup);
        }, async log => await OnUi(() =>
        {
            var folders = Cue.AssetsFolder.Folders;
            return folders.Count == 0
                ? McpResult.Error($"Nothing was loaded.{log}")
                : McpResult.Text($"Loaded {Cue.SearchVm.SearchResults.Count:N0} packages. Root folders: {string.Join(", ", folders.Select(x => x.Header))}{log}");
        }).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private static Task<McpResult> SearchFilesAsync(McpArguments args)
    {
        RequireWindow();
        var query = args.Required("query");
        var matchCase = args.Bool("match_case");
        var offset = args.Int("offset", 0);
        var limit = args.Int("limit", 100, 1, 1000);
        var extension = args.String("extension")?.TrimStart('.');
        var folder = args.String("folder") is { Length: > 0 } value ? NormalizePath(value) + '/' : null;

        Func<GameFile, bool> matches;
        if (args.Bool("regex"))
        {
            try
            {
                var regex = new Regex(query, (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                matches = x => regex.IsMatch(x.Path);
            }
            catch (ArgumentException e)
            {
                throw new McpException($"Invalid regular expression: {e.Message}");
            }
        }
        else
        {
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            matches = x => words.All(word => x.Path.Contains(word, comparison));
        }

        return Task.Run(() =>
        {
            var found = Provider.Files.Values.Where(x => !x.IsUePackagePayload &&
                (extension == null || x.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)) &&
                (folder == null || x.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) &&
                matches(x));

            var sorted = (args.Bool("sort_by_size")
                ? found.OrderByDescending(x => x.Size)
                : found.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase)).ToArray();

            return McpResult.Text(FormatFiles(sorted, offset, limit));
        });
    }

    private static string FormatFiles(IReadOnlyCollection<GameFile> files, int offset, int limit)
    {
        var page = files.Skip(offset).Take(limit).ToArray();
        var sb = new StringBuilder($"{files.Count:N0} files");
        if (files.Count > page.Length && page.Length > 0)
            sb.Append($", showing {offset + 1} to {offset + page.Length}");
        sb.AppendLine();
        foreach (var file in page)
            sb.AppendLine($"{file.Path} | {FormatSize(file.Size)} | {(file is VfsEntry entry ? entry.Vfs.Name : "loose file")}");
        return sb.ToString().TrimEnd();
    }

    private static Task<McpResult> ListFolderAsync(McpArguments args)
    {
        RequireWindow();
        var path = NormalizePath(args.String("path", string.Empty));
        var prefix = path.Length > 0 ? path + '/' : string.Empty;

        return Task.Run(() =>
        {
            var folders = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var files = new List<GameFile>();
            foreach (var file in Provider.Files.Values)
            {
                if (file.IsUePackagePayload || !file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                var separator = file.Path.IndexOf('/', prefix.Length);
                if (separator < 0) files.Add(file);
                else
                {
                    var name = file.Path[prefix.Length..separator];
                    folders[name] = folders.GetValueOrDefault(name) + 1;
                }
            }

            if (folders.Count == 0 && files.Count == 0)
                return McpResult.Error(path.Length > 0 ? $"The folder '{path}' does not exist or is empty." : "No files are mounted.");

            files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
            var sb = new StringBuilder();
            foreach (var (name, count) in folders) sb.AppendLine($"[folder] {name} ({count:N0} files)");
            sb.Append(FormatFiles(files, args.Int("offset", 0), args.Int("limit", 200, 1, 1000)));
            return McpResult.Text(sb.ToString());
        });
    }

    private static async Task<McpResult> GoToAsync(McpArguments args)
    {
        RequireReady();
        var path = NormalizePath(args.Required("path"));
        var category = EAssetCategory.All;
        if (args.String("category") is { } name && !(Enum.TryParse(name, true, out category) && Enum.IsDefined(category)))
            throw new McpException($"Unknown category '{name}'. Use one of: {string.Join(", ", Enum.GetNames<EAssetCategory>())}");

        return await OnUi(() =>
        {
            GameFile file = null;
            var isFile = Path.HasExtension(path) && Provider.TryGetGameFile(path, out file);
            var folder = FindFolder(isFile ? file.Directory : path);
            folder.SearchText = args.String("filter", string.Empty);
            folder.SelectedCategory = category;

            Main.IsAssetsExplorerVisible = true;
            Cue.AssetsFolder.Reveal(folder);
            MainWindow.Instance.SelectFolder(folder);

            if (!isFile)
                return McpResult.Text($"Showing {folder}");

            var asset = folder.AssetsList.Assets.FirstOrDefault(x => x.Asset.Path == file.Path) ??
                        throw new McpException($"'{file.Path}' is not in the loaded folder tree. Use load_archives with the mode all.");
            MainWindow.Instance.SelectAsset(asset);
            return McpResult.Text($"Selected {file.Path}");
        }).ConfigureAwait(false);
    }

    private static async Task<McpResult> FindReferencesAsync(McpArguments args)
    {
        RequireReady();
        var file = FindFile(args.Required("path"));
        return await WorkAsync(args, () => Worker.Begin(_ => Cue.FindReferences(file)), async log =>
        {
            var files = await OnUi(() => Cue.RefVm.SearchResults.ToArray()).ConfigureAwait(false);
            return McpResult.Text($"Packages using {file.Path}: {FormatFiles(files, 0, 500)}{log}");
        }).ConfigureAwait(false);
    }

    private static async Task<McpResult> FavoritesAsync(McpArguments args)
    {
        RequireWindow();
        return await OnUi(() =>
        {
            var favorites = Main.CustomDirectories;
            var action = args.Required("action");
            if (action == "add")
            {
                favorites.Add(new CustomDirectory(args.Required("name"), NormalizePath(args.Required("path"))));
            }
            else if (action is "edit" or "delete")
            {
                var name = args.Required("name");
                var current = UserSettings.Default.CurrentDir.Directories.FirstOrDefault(x => x.Header.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
                              throw new McpException($"There is no favorite named '{name}'.");
                var index = favorites.GetIndex(current);
                if (index < 2) throw new McpException($"There is no favorite named '{name}'.");

                favorites.Delete(index);
                if (action == "edit")
                    favorites.Add(new CustomDirectory(args.String("new_name", current.Header), NormalizePath(args.String("new_path", current.DirectoryPath))));
            }
            else if (action != "list")
            {
                throw new McpException($"Unknown action '{action}'.");
            }

            if (action != "list") UserSettings.Save();
            return McpResult.Json(UserSettings.Default.CurrentDir.Directories.Select(x => new { Name = x.Header, Path = x.DirectoryPath }).ToArray());
        }).ConfigureAwait(false);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return FormattableString.Invariant($"{size:0.##} {units[unit]}");
    }

    private static string FindBackup(string nameOrPath)
    {
        var path = Path.IsPathFullyQualified(nameOrPath) ? nameOrPath : Path.Combine(UserSettings.Default.BackupsDirectory, nameOrPath);
        return File.Exists(path) ? path : throw new McpException($"The backup '{path}' does not exist. Use the backups tool to list, download or create one.");
    }
}

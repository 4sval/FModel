using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Versions;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using FModel.Views;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> GameTools() =>
    [
        Read("list_games", "Lists the games CModel detected on this computer or that the user added.", Schema.Object(), ListGamesAsync),
        Destructive("select_game", "Switches to another game, or adds one from a folder that contains .pak/.utoc files (or an .apk/.xapk file). CModel restarts to apply it.",
            Schema.Object(
                ("game", Schema.String("Name or directory from list_games, or the full path of a new game folder").Required()),
                ("name", Schema.String("Name to give to a new game")),
                ("ue_version", Schema.String("Unreal Engine version, such as 5.4, or a game preset from list_ue_versions. Detected automatically for new games")),
                ("aes_key", Schema.String("Main AES key, 0x followed by 64 characters"))), SelectGameAsync),
        Read("list_ue_versions", "Lists the Unreal Engine versions and game specific presets that can be used as a version.",
            Schema.Object(("filter", Schema.String("Only names containing this, such as UE5 or Fortnite").Required())),
            args =>
            {
                var names = Enum.GetNames<EGame>().Where(x => x.Contains(args.Required("filter"), StringComparison.OrdinalIgnoreCase)).ToArray();
                return Task.FromResult(McpResult.Text(names.Length > 0 ? string.Join('\n', names) : "No version matches."));
            }),
        Write("aes_keys", "Lists the AES keys that decrypt the archives, sets some of them, or downloads the latest ones when the game has an AES endpoint. After a change the folder tree must be loaded again with load_archives.",
            Schema.Object(
                ("action", Schema.Enum("What to do", ["list", "set", "refresh"]).Required()),
                ("main_key", Schema.String("New main key, 0x followed by 64 characters")),
                ("dynamic_keys", Schema.Any("Other keys to change, as {\"archive name or guid\": \"0x...\"}")),
                WaitSeconds), AesKeysAsync),
        Write("mappings", "Shows, reloads, picks or generates the mappings (.usmap) needed to read unversioned properties.",
            Schema.Object(
                ("action", Schema.Enum("reload: download the latest ones again, load_file: use a local file, generate: create them from the game's executable", ["status", "reload", "load_file", "generate"]).Required()),
                ("path", Schema.String("Full path of a .usmap or .jmap file for load_file. For generate, the game's .exe or .so if it cannot be found automatically")),
                WaitSeconds), MappingsAsync),
        Write("backups", "Backups (.fbkp) are lists of every file in a game version. Comparing with an older one shows what is new or modified (load_archives).",
            Schema.Object(
                ("action", Schema.Enum("list: local backups, create: from the current game, list_online: ready-made ones, download: one of those", ["list", "create", "list_online", "download"]).Required()),
                ("name", Schema.String("File name to download")),
                WaitSeconds), BackupsAsync)
    ];

    private static async Task<McpResult> ListGamesAsync(McpArguments args)
    {
        return McpResult.Json(await OnUi(() =>
        {
            var current = UserSettings.Default.CurrentDir?.GameDirectory;
            return GetGameSelector().DetectedDirectories.Select(x => new
            {
                Name = x.GameName,
                Directory = x.GameDirectory,
                x.UeVersion,
                AddedByUser = x.IsManual,
                Current = x.GameDirectory == current
            }).ToArray();
        }).ConfigureAwait(false));
    }

    /// <summary>must run on the interface thread</summary>
    private static GameSelectorViewModel GetGameSelector()
        => Application.Current.Windows.OfType<DirectorySelector>().FirstOrDefault()?.DataContext as GameSelectorViewModel ??
           new GameSelectorViewModel(UserSettings.Default.GameDirectory);

    private static EGame ParseVersion(string text)
    {
        text = text.Trim();
        var match = Regex.Match(text, @"^(?:GAME_)?(?:UE)?\s*(\d+)[._](\d+)$", RegexOptions.IgnoreCase);
        if (match.Success) text = $"GAME_UE{match.Groups[1].Value}_{match.Groups[2].Value}";
        else if (!text.StartsWith("GAME_", StringComparison.OrdinalIgnoreCase)) text = $"GAME_{text}";

        return Enum.TryParse<EGame>(text, true, out var version) && Enum.IsDefined(version)
            ? version
            : throw new McpException($"Unknown Unreal Engine version '{text}'. Use list_ue_versions.");
    }

    private static string ParseAesKey(string key)
    {
        key = key.Trim();
        if (!key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) key = $"0x{key}";
        return key.Length == 66 && key.AsSpan(2).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            ? Helper.FixKey(key)
            : throw new McpException("An AES key must be 0x followed by 64 hexadecimal characters.");
    }

    private static async Task<McpResult> SelectGameAsync(McpArguments args)
    {
        var game = args.Required("game");
        EGame? version = args.String("ue_version") is { } text ? ParseVersion(text) : null;
        var key = args.String("aes_key") is { } aes ? ParseAesKey(aes) : null;

        var restart = false;
        var result = await OnUi(() =>
        {
            var window = Application.Current.Windows.OfType<DirectorySelector>().FirstOrDefault();
            var selector = GetGameSelector();
            var directory = selector.DetectedDirectories.FirstOrDefault(x =>
                x.GameName.Equals(game, StringComparison.OrdinalIgnoreCase) || x.GameDirectory.Equals(game, StringComparison.OrdinalIgnoreCase));
            if (directory == null)
            {
                if (!Path.IsPathFullyQualified(game) || !GameDiscoveryService.IsGameDirectoryAvailable(game))
                    throw new McpException($"'{game}' is not a known game, nor an existing folder. Use list_games.");

                selector.AddUndetectedDir(args.String("name") ?? GameDiscoveryService.GetGameName(game), game);
                directory = selector.SelectedDirectory;
            }

            selector.SelectedDirectory = directory;
            if (version is { } value) directory.UeVersion = value;
            if (key != null) directory.AesKeys.MainKey = key;

            if (window != null && !IsWindowLoaded)
            {
                // first launch, the selector is waiting for an answer
                window.DialogResult = true;
                return McpResult.Text($"{directory.GameName} is opening with {directory.UeVersion}. Call get_status in a few seconds.");
            }

            window?.Close();
            UserSettings.Default.GameDirectory = directory.GameDirectory;
            UserSettings.Default.PerDirectory[directory.GameDirectory] = directory;
            UserSettings.Default.CurrentDir = directory;
            restart = true;
            return McpResult.Text($"CModel is restarting with {directory.GameName} ({directory.UeVersion}). Wait a few seconds, then call get_status.");
        }).ConfigureAwait(false);

        if (restart) CloseSoon(true);
        return result;
    }

    private static async Task<McpResult> AesKeysAsync(McpArguments args)
    {
        RequireReady();
        switch (args.Required("action"))
        {
            case "list":
                return McpResult.Json(await OnUi(DescribeKeys).ConfigureAwait(false));
            case "refresh":
                if (!UserSettings.IsEndpointValid(EEndpointType.Aes, out _))
                    throw new McpException("This game has no AES endpoint. Set the keys by hand, or configure AesEndpoint.Url and AesEndpoint.Path with set_settings.");

                return await WorkAsync(args, async () =>
                {
                    await Cue.RefreshAes();
                    await Main.AesManager.InitAes();
                    Main.AesManager.HasChange = true;
                    await Main.UpdateProvider(false);
                    UserSettings.Save();
                }, DescribeKeysAsync).ConfigureAwait(false);
            case "set":
            {
                var main = args.String("main_key") is { } value ? ParseAesKey(value) : null;
                var changes = (args["dynamic_keys"] as Newtonsoft.Json.Linq.JObject)?.Properties().ToDictionary(x => x.Name, x => ParseAesKey(x.Value.ToString())) ?? new Dictionary<string, string>();
                if (main == null && changes.Count == 0)
                    throw new McpException("Give 'main_key' or 'dynamic_keys'.");

                return await WorkAsync(args, async () =>
                {
                    var keys = Main.AesManager.AesKeys;
                    var targets = changes.Select(change => (Item: keys.Skip(1).FirstOrDefault(x =>
                        x.Name.Equals(change.Key, StringComparison.OrdinalIgnoreCase) || x.Guid.ToString().Equals(change.Key, StringComparison.OrdinalIgnoreCase)) ??
                        throw new McpException($"No encrypted archive matches '{change.Key}'. Use the list action."), Key: change.Value)).ToArray();

                    if (main != null) keys[0].Key = main;
                    foreach (var (item, key) in targets) item.Key = key;

                    await Main.UpdateProvider(false);
                    UserSettings.Save();
                }, DescribeKeysAsync).ConfigureAwait(false);
            }
            case var other:
                throw new McpException($"Unknown action '{other}'.");
        }
    }

    private static async Task<McpResult> DescribeKeysAsync(string log)
        => McpResult.Json(await OnUi(DescribeKeys).ConfigureAwait(false)).AddText($"Call load_archives to fill the folder tree again if the keys changed.{log}");

    /// <summary>must run on the interface thread</summary>
    private static object DescribeKeys() => new
    {
        Mounted = Provider.MountedVfs.Count,
        Unmounted = Provider.UnloadedVfs.Count,
        MissingKeyGuids = Provider.RequiredKeys.Select(x => x.ToString()).ToArray(),
        Keys = Main.AesManager.AesKeys?.Select(x => new { x.Name, Guid = x.Guid.ToString(), x.Key }).ToArray()
    };

    private static async Task<McpResult> MappingsAsync(McpArguments args)
    {
        RequireReady();
        switch (args.Required("action"))
        {
            case "status":
                break;
            case "reload":
                return await WorkAsync(args, async () =>
                {
                    await Cue.InitMappings(true);
                    Main.RefreshAssetResolution();
                }, DescribeMappingsAsync).ConfigureAwait(false);
            case "load_file":
            {
                var path = args.Required("path");
                if (!File.Exists(path)) throw new McpException($"'{path}' does not exist.");
                return await WorkAsync(args, async () =>
                {
                    await Task.Run(() => Cue.ApplyMappingFile(path));
                    Main.RefreshAssetResolution();
                    UserSettings.Save();
                }, DescribeMappingsAsync).ConfigureAwait(false);
            }
            case "generate":
            {
                var binary = args.String("path");
                if (binary != null && !File.Exists(binary)) throw new McpException($"'{binary}' does not exist.");
                return await WorkAsync(args, async () =>
                {
                    var settings = Main.SettingsView;
                    if (!settings.CanGenerateMapping) throw new McpException("Generating mappings needs Unreal Engine 4.18 or later.");

                    settings.Initialize();
                    var endpoint = settings.MappingEndpoint;
                    var overwrite = endpoint.Overwrite;
                    endpoint.Overwrite = true; // only possible with local mappings
                    var before = endpoint.FilePath;
                    var binaryRequested = false;
                    await settings.GenerateMappingAsync(Cue, _ =>
                    {
                        binaryRequested = true;
                        return binary;
                    });

                    if (endpoint.FilePath == before || !File.Exists(endpoint.FilePath))
                    {
                        endpoint.Overwrite = overwrite;
                        if (binaryRequested && binary == null)
                            throw new McpException("The game's executable was not found automatically. Give its full path in 'path'.");
                    }

                    Main.RefreshAssetResolution();
                    UserSettings.Save();
                }, DescribeMappingsAsync).ConfigureAwait(false);
            }
            case var other:
                throw new McpException($"Unknown action '{other}'.");
        }

        return await DescribeMappingsAsync(string.Empty).ConfigureAwait(false);
    }

    private static Task<McpResult> DescribeMappingsAsync(string log) => OnUi(() =>
    {
        var endpoint = UserSettings.Default.CurrentDir.Endpoints[(int) EEndpointType.Mapping];
        return McpResult.Json(new
        {
            Current = (Provider.MappingsContainer as FileUsmapTypeMappingsProvider)?.FileName ?? (Provider.MappingsContainer != null ? "loaded" : "none"),
            LocalFile = endpoint.Overwrite ? endpoint.FilePath : null,
            endpoint.Url,
            GeneratedMappingsFolder = UserSettings.Default.MappingsDirectory
        }).AddText($"Reopen assets that were already open to read them with these mappings.{log}");
    });

    private static async Task<McpResult> BackupsAsync(McpArguments args)
    {
        RequireReady();
        var action = args.Required("action");
        if (action == "list") return ListLocalBackups();
        if (action is not ("create" or "list_online" or "download")) throw new McpException($"Unknown action '{action}'.");

        var name = action == "download" ? args.Required("name") : null;
        var manager = await OnUi(() => new BackupManagerViewModel(Provider.ProjectName)).ConfigureAwait(false);
        return await WorkAsync(args, async () =>
        {
            if (action == "create")
            {
                await manager.CreateBackup();
                return;
            }

            await manager.Initialize();
            if (action != "download") return;

            manager.SelectedBackup = manager.Backups.FirstOrDefault(x => x.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
                                     throw new McpException($"There is no online backup named '{name}'. Use list_online.");
            await manager.Download();
        }, log => Task.FromResult(action == "list_online"
            ? McpResult.Json(manager.Backups.Select(x => x.FileName).ToArray())
            : ListLocalBackups().AddText($"Done.{log}"))).ConfigureAwait(false);
    }

    private static McpResult ListLocalBackups()
    {
        var folder = new DirectoryInfo(UserSettings.Default.BackupsDirectory);
        return McpResult.Json(new
        {
            Folder = folder.FullName,
            Backups = folder.Exists
                ? folder.GetFiles("*.fbkp").OrderByDescending(x => x.LastWriteTime).Select(x => new { x.Name, Size = FormatSize(x.Length), Modified = x.LastWriteTime.ToString("yyyy-MM-dd HH:mm") }).ToArray()
                : []
        });
    }
}

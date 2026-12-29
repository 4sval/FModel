using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using CUE4Parse.UE4.Versions;
using FModel.Integrations;
using FModel.Settings;
using Microsoft.Win32;
using Newtonsoft.Json;
using Serilog;

namespace FModel.Services;

public static partial class GameDiscoveryService
{
    public static bool IsGameDirectoryAvailable(string gameDirectory)
        => gameDirectory is Constants._FN_LIVE_TRIGGER /* or Constants._VAL_LIVE_TRIGGER */ || GamePath.IsAllowed(gameDirectory) && (Directory.Exists(gameDirectory) || AndroidPackage.IsPackage(gameDirectory));

    public static string GetGameName(string path)
    {
        if (AndroidPackage.GetDisplayName(path) is { } displayName)
            return displayName;

        // Use the GameName folder when the user selects a content directory
        //
        // UE4 / UE5 / UE6               UE3
        // install_folder/               install_folder/
        // ├─ Engine/                    ├─ Binaries/
        // └─ GameName/                  └─ GameName/
        //    ├─ Binaries/                  └─ CookedPC/ or CookedPCConsole/
        //    └─ Content/
        //       └─ Paks/
        var folder = new DirectoryInfo(path);
        if (IsCooked(folder))
            return folder.Parent.Name;

        if (IsPaks(folder) && Directory.Exists(Path.Combine(GetProjectDirectory(folder).FullName, "Binaries")))
            return GetProjectDirectory(folder).Name;

        return folder.Name;
    }

    public static EGame DetectEngineVersion(string gameDirectory, int? steamId = null)
    {
        if (Directory.Exists(gameDirectory))
        {
            var root = new DirectoryInfo(gameDirectory);
            var content = FindContent(root);
            var project = content == null ? root : GetProjectDirectory(content);

            if (content != null && DetectCustomVersion(project, IsCooked(content), steamId) is { } preset)
                return preset;

            if (!gameDirectory.EndsWith("Paks", StringComparison.OrdinalIgnoreCase) && Directory.GetFiles(gameDirectory, "*.exe") is { Length: 1 } exe && FromExe(exe[0]) is { } bootstrap)
                return bootstrap;

            foreach (var binary in WindowsExecutables(project).Concat(EngineExecutables(project)))
            {
                if (FromExe(binary) is { } version)
                    return version;
            }

            foreach (var manifest in FindManifests(content?.FullName ?? gameDirectory))
            {
                try
                {
                    using var stream = File.OpenRead(manifest);
                    if (ReadManifest(stream, manifest) is { } version)
                        return version;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Could not read Android manifest {Path}", manifest);
                }
            }
        }

        foreach (var package in AndroidPackage.Enumerate(gameDirectory))
        {
            try
            {
                foreach (var manifest in AndroidPackage.ReadManifests(package))
                {
                    using var stream = new MemoryStream(manifest);
                    if (ReadManifest(stream, package) is { } version)
                        return version;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read Android manifest from {Package}", package);
            }
        }

        Log.Warning("Failed to detect UE version for {GameDirectory}", gameDirectory);
        return EGame.GAME_UE4_LATEST;
    }

    public static bool HasAndroidManifest(string path) => FindManifests(path).Any();

    private static IEnumerable<string> FindManifests(string directory)
    {
        for (var current = new DirectoryInfo(directory); current.Parent != null; current = current.Parent)
        {
            var manifest = Path.Combine(current.FullName, AndroidPackage.Manifest);
            if (File.Exists(manifest))
                yield return manifest;

            var baseManifest = Path.Combine(current.FullName, "base", AndroidPackage.Manifest);
            if (File.Exists(baseManifest))
                yield return baseManifest;
        }
    }

    private static readonly EnumerationOptions _folderOptions = new() { AttributesToSkip = FileAttributes.ReparsePoint };

    private static bool IsPaks(DirectoryInfo folder) =>
        folder.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase) &&
        folder.Parent?.Name.Equals("Content", StringComparison.OrdinalIgnoreCase) == true;

    private static DirectoryInfo GetProjectDirectory(DirectoryInfo content) =>
        IsPaks(content) ? content.Parent.Parent : content.Parent;

    private static bool IsCooked(DirectoryInfo folder) =>
        folder.Name.Equals("CookedPC", StringComparison.OrdinalIgnoreCase) ||
        folder.Name.Equals("CookedPCConsole", StringComparison.OrdinalIgnoreCase);

    private static DirectoryInfo FindContent(DirectoryInfo root)
    {
        if (IsPaks(root) || IsCooked(root))
            return root;

        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return root.EnumerateDirectories("*", options).FirstOrDefault(folder =>
            (IsPaks(folder) || IsCooked(folder)) &&
            !GetProjectDirectory(folder).Name.Equals("CrashReportClient", StringComparison.OrdinalIgnoreCase) &&
            !GetProjectDirectory(folder).Name.Equals("Engine", StringComparison.OrdinalIgnoreCase));
    }

    public static string FindWindowsExecutable(DirectoryInfo project, string platform = "Win64", bool requireUnique = true)
    {
        var binaries = Path.Combine(project.FullName, "Binaries", platform);
        if (!Directory.Exists(binaries))
            return null;

        var preferred = Path.Combine(binaries, $"{project.Name}-{platform}-Shipping.exe");
        if (File.Exists(preferred))
            return preferred;

        var executable = Path.Combine(binaries, $"{project.Name}.exe");
        if (File.Exists(executable))
            return executable;

        var shipping = Directory.EnumerateFiles(binaries, "*-Shipping.exe").Take(2).ToArray();
        if (requireUnique && shipping.Length > 1)
            throw new FileNotFoundException($"Found multiple shipping executables in '{binaries}'.");

        return shipping.FirstOrDefault();
    }

    private static IEnumerable<string> WindowsExecutables(DirectoryInfo project)
    {
        foreach (var platform in new[] { "Win64", "WinGDK", "Win32" })
        {
            if (FindWindowsExecutable(project, platform, requireUnique: false) is { } shipping)
                yield return shipping;

            else
            {
                var binaries = Path.Combine(project.FullName, "Binaries", platform);
                if (Directory.Exists(binaries) && Directory.GetFiles(binaries, "*.exe") is { Length: < 3 } exes)
                    foreach (var exe in exes)
                        yield return exe;
            }
        }
    }

    internal static IEnumerable<(string Path, bool IsGameBinary)> IconExecutables(DirectoryInfo root)
    {
        if (IsCooked(root) && root.Parent?.Parent is { } gameRoot)
        {
            foreach (var exe in WindowsExecutables(gameRoot))
            {
                yield return (exe, true);
            }

            yield break;
        }

        var content = IsPaks(root) ? root.Parent : root;
        var project = content?.Name.Equals("Content", StringComparison.OrdinalIgnoreCase) == true ? content.Parent : root;
        if (project == null)
            yield break;

        var install = project;
        if (project != root || Directory.Exists(Path.Combine(project.FullName, "Binaries")))
        {
            foreach (var exe in WindowsExecutables(project))
            {
                yield return (exe, true);
            }

            install = project.Parent ?? project;
        }
        else
        {
            foreach (var child in project.EnumerateDirectories("*", _folderOptions))
            {
                if (child.Name.Equals("Engine", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(Path.Combine(child.FullName, "Content")))
                    continue;

                foreach (var exe in WindowsExecutables(child))
                {
                    yield return (exe, true);
                }
            }
        }

        foreach (var file in install.EnumerateFiles("*.exe", _folderOptions).OrderByDescending(x => x.Name.StartsWith(project.Name, StringComparison.OrdinalIgnoreCase)))
        {
            yield return (file.FullName, false);
        }
    }

    private static IEnumerable<string> EngineExecutables(DirectoryInfo project)
    {
        var engine = Path.Combine(project.FullName, "..", "Engine", "Binaries", "Win64");
        if (!Directory.Exists(engine))
            yield break;

        var crashReporter = Path.Combine(engine, "CrashReportClient.exe");
        if (File.Exists(crashReporter))
            yield return crashReporter;

        foreach (var exe in Directory.GetFiles(engine, "*-Win64-Shipping.exe"))
            yield return exe;
    }

    private static EGame? FromExe(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return ToGame(info.FileMajorPart, info.FileMinorPart, path);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not read executable version from {Path}", path);
            return null;
        }
    }

    // Android uses binary XML and that's where UE version is stored
    private static EGame? ReadManifest(Stream stream, string path)
    {
        if (stream.Length is < 8 or > AndroidPackage.MaxManifestSize)
            return null;

        const string suffix = ".GameActivity.EngineVersion";

        string value;
        string package;
        if (AndroidPackage.IsBinaryManifest(stream))
        {
            var application = AndroidPackage.ReadBinaryApplication(stream, out package);
            var metadata = application?.ChildNodes.GetValueOrDefault("meta-data");
            var engine = metadata?.FirstOrDefault(item => item.Attributes.GetValueOrDefault("name")?.FirstOrDefault()?.EndsWith(suffix, StringComparison.Ordinal) == true);
            value = engine?.Attributes.GetValueOrDefault("value")?.FirstOrDefault();
        }
        else
        {
            XNamespace android = AndroidPackage.AndroidNamespace;
            var manifest = XElement.Load(stream);
            if (manifest.Attribute("split") != null)
                return null;

            package = manifest.Attribute("package")?.Value;
            var engine = manifest.Descendants("meta-data").FirstOrDefault(item => item.Attribute(android + "name")?.Value.EndsWith(suffix, StringComparison.Ordinal) == true);
            value = engine?.Attribute(android + "value")?.Value;
        }

        foreach (var preset in _androidPresets)
        {
            if (preset.Packages.Contains(package))
                return preset.Version;
        }

        return Version.TryParse(value, out var version) ? ToGame(version.Major, version.Minor, path) : null;
    }

    private static EGame? ToGame(int major, int minor, string path)
    {
        var game = GameUtils.FromEngineVersion(major, minor);

        if (game != null)
            Log.Information("Detected UE version {Game} from {Path}", game, path);

        return game;
    }

    public static bool IsLiveGame(string path) => path is Constants._FN_LIVE_TRIGGER or Constants._VAL_LIVE_TRIGGER;

    public static IEnumerable<GameSettings> LiveGames()
    {
        yield return GameSettings.Default("Fortnite [LIVE]", Constants._FN_LIVE_TRIGGER, ue: EGame.GAME_UE6_0);
        // yield return GameSettings.Default("VALORANT [LIVE]", Constants._VAL_LIVE_TRIGGER, ue: EGame.GAME_Valorant);
    }

    public const int MaxSearchDepth = 6;

    public static IEnumerable<GameSettings> DiscoverGames(string folder = null, int depth = 2, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depth, MaxSearchDepth);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installs = folder == null ? LauncherInstalls() : [new Install(null, folder)];
        foreach (var install in installs)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(install.Root) || !GamePath.IsAllowed(install.Root))
                continue;

            var root = new DirectoryInfo(install.Root);
            foreach (var path in FindGameFolders(root, folder == null ? 1 : depth, token))
            {
                if (!seen.Add(path) || !GamePath.IsAllowed(path))
                    continue;

                GameSettings game;
                try
                {
                    var name = install.Name ?? GetProjectDirectory(new DirectoryInfo(path)).Name;
                    game = GameSettings.Default(name, path, ue: DetectEngineVersion(path, install.SteamId));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(ex, "Unable to inspect game at {Path}", path);
                    continue;
                }

                yield return game;
            }
        }
    }

    private static IEnumerable<string> FindGameFolders(DirectoryInfo folder, int remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (folder.Name.Equals("Engine", StringComparison.OrdinalIgnoreCase) ||
            folder.Name.Equals("CrashReportClient", StringComparison.OrdinalIgnoreCase))
            yield break;

        if (ContentPath(folder) is { } path)
        {
            yield return path;
            yield break;
        }

        if (remaining == 0)
            yield break;

        foreach (var child in folder.EnumerateDirectories("*", _folderOptions))
        {
            foreach (var game in FindGameFolders(child, remaining - 1, token))
            {
                yield return game;
            }
        }
    }

    private static string ContentPath(DirectoryInfo project)
    {
        foreach (var relative in new[] { @"Content\Paks", "CookedPCConsole", "CookedPC" })
        {
            var path = Path.Combine(project.FullName, relative);
            if (Directory.Exists(path))
                return path;
        }

        return null;
    }

    private sealed record Install(string Name, string Root, int? SteamId = null);

    private static IEnumerable<Install> LauncherInstalls() => SteamInstalls().Concat(EpicInstalls()).Concat(RiotInstalls()).Concat(RegistryInstalls());

    private static IEnumerable<Install> EpicInstalls()
    {
        var epic = ReadLauncher<EpicManifest>(@"Epic\UnrealEngineLauncher\LauncherInstalled.dat");
        foreach (var app in epic?.InstallationList ?? [])
        {
            if (string.IsNullOrWhiteSpace(app?.InstallLocation))
                continue;

            var root = Path.TrimEndingDirectorySeparator(app.InstallLocation);
            yield return new Install(Path.GetFileName(root), root);
        }
    }

    private static IEnumerable<Install> RiotInstalls()
    {
        var riot = ReadLauncher<RiotManifest>(@"Riot Games\RiotClientInstalls.json");
        if (riot?.AssociatedClient == null)
            yield break;

        foreach (var path in riot.AssociatedClient.Keys)
        {
            if (path.Contains("VALORANT", StringComparison.OrdinalIgnoreCase))
                yield return new Install("VALORANT", path);
        }
    }

    private static IEnumerable<Install> RegistryInstalls()
    {
        const string uninstall = @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var title in new[] { "GTA III", "GTA San Andreas", "GTA Vice City" })
        {
            var name = title + " - Definitive Edition";
            if (RegistryString($@"{uninstall}\{name}", "InstallLocation") is { } root)
                yield return new Install(name, root);
        }

        const string tower = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\tof_launcher";
        if (RegistryString(tower, "GameInstallPath") is { } location)
            yield return new Install(RegistryString(tower, "DisplayName") ?? "Tower of Fantasy", location);
    }

    private static string RegistryString(string key, string value)
    {
        try
        {
            return Registry.GetValue(key, value, null) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Debug(ex, "Cannot read launcher registry key {Key}", key);
            return null;
        }
    }

    private sealed record EpicManifest(Installation[] InstallationList);
    private sealed record Installation(string InstallLocation);
    private sealed record RiotManifest([property: JsonProperty("associated_client")] Dictionary<string, string> AssociatedClient);

    private static T ReadLauncher<T>(string relativePath)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), relativePath);
        if (!File.Exists(path))
            return default;

        try
        {
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning(ex, "Unable to read launcher manifest {Path}", path);
            return default;
        }
    }

    private static IEnumerable<Install> SteamInstalls()
    {
        var steam = RegistryString(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (!Directory.Exists(steam))
            yield break;

        var config = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        var libraries = SteamFields(config).Where(pair => pair.Key == "path").Select(pair => pair.Value);
        foreach (var library in libraries.Prepend(steam).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps))
                continue;

            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf", _folderOptions))
            {
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in SteamFields(manifest))
                    fields.TryAdd(key, value);

                if (fields.TryGetValue("name", out var name) &&
                    fields.TryGetValue("installdir", out var folder) &&
                    int.TryParse(fields.GetValueOrDefault("appid"), out var id))
                {
                    yield return new Install(name, Path.Combine(apps, "common", folder), id);
                }
            }
        }
    }

    private static IEnumerable<(string Key, string Value)> SteamFields(string path)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Cannot read Steam manifest {Path}", path);
            yield break;
        }

        foreach (var line in lines)
        {
            var match = SteamKeyValueRegex().Match(line);
            if (match.Success)
                yield return (match.Groups[1].Value, match.Groups[2].Value.Replace(@"\\", @"\"));
        }
    }

    [GeneratedRegex(@"^\s*""(\w+)""\s+""(.*)""")]
    private static partial Regex SteamKeyValueRegex();
}

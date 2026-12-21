using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CUE4Parse.UE4.Versions;
using FModel.Integrations;
using FModel.Settings;
using Microsoft.Win32;
using Newtonsoft.Json;
using Serilog;

namespace FModel.Services;

public sealed class GameDiscoveryService
{
    public static bool IsGameDirectoryAvailable(string gameDirectory)
        => gameDirectory is Constants._FN_LIVE_TRIGGER or Constants._VAL_LIVE_TRIGGER || Directory.Exists(gameDirectory) || AndroidPackage.IsPackage(gameDirectory);

    public static string GetGameName(string path)
    {
        if (AndroidPackage.GetDisplayName(path) is { } displayName)
            return displayName;

        // install_folder/
        //     ├─ Engine/
        //     ├─ GameName/
        //     │  ├─ Binaries/
        //     │  ├─ Content/
        //     │  │  ├─ Paks/
        // our goal is to get the GameName folder
        var dir = new DirectoryInfo(path);
        if (dir.Name.Equals("Paks", StringComparison.InvariantCulture) && dir.Parent is { Parent: not null } &&
                dir.Parent.Name.Equals("Content", StringComparison.InvariantCulture) &&
                dir.Parent.Parent.GetDirectories().Any(x => x.Name == "Binaries"))
        {
            return dir.Parent.Parent.Name;
        }

        return dir.Name;
    }

    public static EGame DetectEngineVersion(string gameDirectory)
    {
        if (Directory.Exists(gameDirectory))
        {
            var paks = gameDirectory;
            if (!gameDirectory.EndsWith("Paks", StringComparison.OrdinalIgnoreCase))
            {
                var dirs = Directory.GetDirectories(gameDirectory, "Paks", SearchOption.AllDirectories);
                paks = dirs.Length == 1 ? dirs[0] : dirs.FirstOrDefault(x => !x.EndsWith(@"Engine\Programs\CrashReportClient\Content\Paks")) ?? gameDirectory;

                if (Directory.GetFiles(gameDirectory, "*.exe") is { Length: 1 } exe && FromExe(exe[0]) is { } bootstrap)
                    return bootstrap;
            }

            foreach (var exe in WindowsExecutables(Path.Combine(paks, "..", "..")))
            {
                if (FromExe(exe) is { } version)
                    return version;
            }

            foreach (var manifest in FindManifests(paks))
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

    private static IEnumerable<string> WindowsExecutables(string project)
    {
        var binaries = Path.Combine(project, "Binaries", "Win64");
        if (Directory.Exists(binaries))
        {
            var candidates = Directory.GetFiles(binaries, "*-Win64-Shipping.exe");
            if (candidates.Length == 0 && Directory.GetFiles(binaries, "*.exe") is { Length: < 3 } exes)
                candidates = exes;

            foreach (var exe in candidates)
            {
                yield return exe;
            }
        }

        var engine = Path.Combine(project, "..", "Engine", "Binaries", "Win64");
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
        if (AndroidPackage.IsBinaryManifest(stream))
        {
            var application = AndroidPackage.ReadBinaryApplication(stream);
            var metadata = application?.ChildNodes.GetValueOrDefault("meta-data");
            var engine = metadata?.FirstOrDefault(item => item.Attributes.GetValueOrDefault("name")?.FirstOrDefault()?.EndsWith(suffix, StringComparison.Ordinal) == true);
            value = engine?.Attributes.GetValueOrDefault("value")?.FirstOrDefault();
        }
        else
        {
            XNamespace android = AndroidPackage.AndroidNamespace;
            var engine = XElement.Load(stream).Descendants("meta-data").FirstOrDefault(item => item.Attribute(android + "name")?.Value.EndsWith(suffix, StringComparison.Ordinal) == true);
            value = engine?.Attribute(android + "value")?.Value;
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

    public IEnumerable<DirectorySettings> EnumerateInstalledGames() => EnumerateDetectedGames().Where(game => game != null);

    private IEnumerable<DirectorySettings> EnumerateDetectedGames()
    {
        yield return GetUnrealEngineGame("Fortnite", "\\FortniteGame\\Content\\Paks", EGame.GAME_UE6_0);
        yield return DirectorySettings.Default("Fortnite [LIVE]", Constants._FN_LIVE_TRIGGER, ue: EGame.GAME_UE6_0);
        yield return GetUnrealEngineGame("Pewee", "\\RogueCompany\\Content\\Paks", EGame.GAME_RogueCompany);
        yield return GetUnrealEngineGame("Rosemallow", "\\Indiana\\Content\\Paks", EGame.GAME_UE4_21);
        yield return GetUnrealEngineGame("Catnip", "\\OakGame\\Content\\Paks", EGame.GAME_Borderlands3);
        yield return GetUnrealEngineGame("AzaleaAlpha", "\\Prospect\\Content\\Paks", EGame.GAME_UE4_27);
        yield return GetUnrealEngineGame("shoebill", "\\SwGame\\Content\\Paks", EGame.GAME_StarWarsJediFallenOrder);
        yield return GetUnrealEngineGame("Snoek", "\\StateOfDecay2\\Content\\Paks", EGame.GAME_StateOfDecay2);
        yield return GetUnrealEngineGame("711c5e95dc094ca58e5f16bd48e751d6", "\\MultiVersus\\Content\\Paks", EGame.GAME_UE4_26);
        yield return GetUnrealEngineGame("9361c8c6d2f34b42b5f2f61093eedf48", "\\TslGame\\Content\\Paks", EGame.GAME_PlayerUnknownsBattlegrounds);
        yield return GetRiotGame("VALORANT", "ShooterGame\\Content\\Paks", EGame.GAME_Valorant);
        yield return DirectorySettings.Default("VALORANT [LIVE]", Constants._VAL_LIVE_TRIGGER, ue: EGame.GAME_Valorant);
        yield return GetSteamGame(381210, "\\DeadByDaylight\\Content\\Paks", EGame.GAME_DeadByDaylight, aesKey: "0x22b1639b548124925cf7b9cbaa09f9ac295fcf0324586d6b37ee1d42670b39b3"); // Dead By Daylight
        yield return GetSteamGame(578080, "\\TslGame\\Content\\Paks", EGame.GAME_PlayerUnknownsBattlegrounds); // PUBG
        yield return GetSteamGame(1172380, "\\SwGame\\Content\\Paks", EGame.GAME_StarWarsJediFallenOrder); // STAR WARS Jedi: Fallen Order™
        yield return GetSteamGame(677620, "\\PortalWars\\Content\\Paks", EGame.GAME_Splitgate); // Splitgate
        yield return GetSteamGame(1172620, "\\Athena\\Content\\Paks", EGame.GAME_SeaOfThieves); // Sea of Thieves
        yield return GetSteamGame(1665460, "\\pak", EGame.GAME_UE4_26); // eFootball 2023
        yield return GetRockstarGamesGame("GTA III - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetRockstarGamesGame("GTA San Andreas - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetRockstarGamesGame("GTA Vice City - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetLevelInfiniteGame("tof_launcher", "\\Hotta\\Content\\Paks", EGame.GAME_TowerOfFantasy);
    }

    private LauncherInstalled _launcherInstalled;
    private DirectorySettings GetUnrealEngineGame(string gameName, string pakDirectory, EGame ueVersion)
    {
        _launcherInstalled ??= GetDriveLauncherInstalls<LauncherInstalled>("ProgramData\\Epic\\UnrealEngineLauncher\\LauncherInstalled.dat");
        if (_launcherInstalled?.InstallationList != null)
        {
            foreach (var installationList in _launcherInstalled.InstallationList)
            {
                var gameDir = $"{installationList.InstallLocation}{pakDirectory}";
                if (installationList.AppName.Equals(gameName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(gameDir))
                {
                    Log.Debug("Found {GameName} in LauncherInstalled.dat", gameName);
                    return DirectorySettings.Default(installationList.AppName, gameDir, ue: ueVersion);
                }
            }
        }

        return null;
    }

    private RiotClientInstalls _riotClientInstalls;
    private DirectorySettings GetRiotGame(string gameName, string pakDirectory, EGame ueVersion)
    {
        _riotClientInstalls ??= GetDriveLauncherInstalls<RiotClientInstalls>("ProgramData\\Riot Games\\RiotClientInstalls.json");
        if (_riotClientInstalls is { AssociatedClient: { } })
        {
            foreach (var (key, _) in _riotClientInstalls.AssociatedClient)
            {
                var gameDir = $"{key.Replace('/', '\\')}{pakDirectory}";
                if (key.Contains(gameName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(gameDir))
                {
                    Log.Debug("Found {GameName} in RiotClientInstalls.json", gameName);
                    return DirectorySettings.Default(gameName, gameDir, ue: ueVersion);
                }
            }
        }

        return null;
    }

    private static DirectorySettings GetSteamGame(int id, string pakDirectory, EGame ueVersion, string aesKey = "")
    {
        var steamInfo = SteamDetection.GetSteamGameById(id);
        if (steamInfo is not null)
        {
            Log.Debug("Found {GameName} in steam manifests", steamInfo.Name);
            return DirectorySettings.Default(steamInfo.Name, $"{steamInfo.GameRoot}{pakDirectory}", ue: ueVersion, aes: aesKey);
        }

        return null;
    }

    private static string GetRegistryValue(string path, string name, RegistryHive root)
    {
        using var hive = RegistryKey.OpenBaseKey(root, RegistryView.Default);
        using var key = hive.OpenSubKey(path);
        return key?.GetValue(name) as string ?? string.Empty;
    }

    private static DirectorySettings GetRockstarGamesGame(string key, string pakDirectory, EGame ueVersion)
    {
        var installLocation = string.Empty;
        try
        {
            installLocation = GetRegistryValue(@$"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{key}", "InstallLocation", RegistryHive.LocalMachine);
        }
        catch
        {
            // ignored
        }

        var gameDir = $"{installLocation}{pakDirectory}";
        if (Directory.Exists(gameDir))
        {
            Log.Debug("Found {GameName} in the registry", key);
            return DirectorySettings.Default(key, gameDir, ue: ueVersion);
        }

        return null;
    }

    private static DirectorySettings GetLevelInfiniteGame(string key, string pakDirectory, EGame ueVersion)
    {
        var installLocation = string.Empty;
        var displayName = string.Empty;

        try
        {
            installLocation = GetRegistryValue($@"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{key}", "GameInstallPath", RegistryHive.CurrentUser);
            displayName = GetRegistryValue($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{key}", "DisplayName", RegistryHive.CurrentUser);
        }
        catch
        {
            // ignored
        }

        var gameDir = $"{installLocation}{pakDirectory}";
        if (Directory.Exists(gameDir))
        {
            Log.Debug("Found {GameName} in the registry", key);
            return DirectorySettings.Default(displayName, gameDir, ue: ueVersion);
        }

        return null;
    }

    private static T GetDriveLauncherInstalls<T>(string jsonFile)
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            var launcher = $"{drive.Name}{jsonFile}";
            if (!File.Exists(launcher)) continue;

            Log.Debug("\"{Launcher}\" found in drive \"{DriveName}\"", launcher, drive.Name);
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(launcher));
        }

        return default;
    }

#pragma warning disable 649
    private class LauncherInstalled
    {
        public Installation[] InstallationList;
    }

    private class Installation
    {
        public string InstallLocation;
        public string AppName;
        public string AppVersion;
    }

    private class RiotClientInstalls
    {
        [JsonProperty("associated_client", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> AssociatedClient;

        [JsonProperty("patchlines", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> Patchlines;

        [JsonProperty("rc_default", NullValueHandling = NullValueHandling.Ignore)]
        public string RcDefault;

        [JsonProperty("rc_live", NullValueHandling = NullValueHandling.Ignore)]
        public string RcLive;
    }

    private class LauncherSettings
    {
        [JsonProperty("channel", NullValueHandling = NullValueHandling.Ignore)]
        public string Channel;

        [JsonProperty("customChannels", NullValueHandling = NullValueHandling.Ignore)]
        public object[] CustomChannels;

        [JsonProperty("deviceId", NullValueHandling = NullValueHandling.Ignore)]
        public string DeviceId;

        [JsonProperty("formatVersion", NullValueHandling = NullValueHandling.Ignore)]
        public int FormatVersion;

        [JsonProperty("locale", NullValueHandling = NullValueHandling.Ignore)]
        public string Locale;

        [JsonProperty("productLibraryDir", NullValueHandling = NullValueHandling.Ignore)]
        public string ProductLibraryDir;
    }
#pragma warning restore 649

    // https://stackoverflow.com/questions/54767662/finding-game-launcher-executables-in-directory-c-sharp/67679123#67679123
    private static class SteamDetection
    {
        private static readonly List<AppInfo> _steamApps;

        static SteamDetection()
        {
            _steamApps = GetSteamApps(GetSteamLibs());
        }

        public static AppInfo GetSteamGameById(int id) => _steamApps.FirstOrDefault(app => app.Id == id.ToString());

        private static List<AppInfo> GetSteamApps(IEnumerable<string> steamLibs)
        {
            var apps = new List<AppInfo>();
            foreach (var files in steamLibs
                         .Select(lib => Path.Combine(lib, "SteamApps"))
                         .Select(appMetaDataPath => Directory.Exists(appMetaDataPath) ? Directory.GetFiles(appMetaDataPath, "*.acf") : null)
                         .Where(files => files != null))
            {
                apps.AddRange(files.Select(GetAppInfo).Where(appInfo => appInfo != null));
            }

            return apps;
        }

        private static AppInfo GetAppInfo(string appMetaFile)
        {
            var fileDataLines = File.ReadAllLines(appMetaFile);
            var dic = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in fileDataLines)
            {
                var match = Regex.Match(line, @"\s*""(?<key>\w+)""\s+""(?<val>.*)""");
                if (!match.Success) continue;
                var key = match.Groups["key"].Value;
                var val = match.Groups["val"].Value;
                dic[key] = val;
            }

            if (!dic.TryGetValue("appid", out var appId) ||
                !dic.TryGetValue("name", out var name) ||
                !dic.TryGetValue("installDir", out var installDir)) return null;

            var path = Path.GetDirectoryName(appMetaFile) ?? "";
            var libGameRoot = Path.Combine(path, "common", installDir);

            return Directory.Exists(libGameRoot) ? new AppInfo { Id = appId, Name = name, GameRoot = libGameRoot } : null;
        }

        private static List<string> GetSteamLibs()
        {
            var steamPath = GetSteamPath();
            if (steamPath == null || !Directory.Exists(steamPath)) return new List<string>();
            var libraries = new List<string> { steamPath };

            var listFile = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
            if (!File.Exists(listFile)) return new List<string>();
            var lines = File.ReadAllLines(listFile);
            foreach (var line in lines)
            {
                var match = Regex.Match(line, @"""(?<path>\w:\\\\.*)""");
                if (!match.Success) continue;
                var path = match.Groups["path"].Value.Replace(@"\\", @"\");
                if (Directory.Exists(path) && !libraries.Contains(path))
                {
                    libraries.Add(path);
                }
            }

            return libraries;
        }

        private static string GetSteamPath() => (string) Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", ""); // Win64, we don't support Win32

        public class AppInfo
        {
            public string Id { get; internal set; }
            public string Name { get; internal set; }
            public string GameRoot { get; internal set; }

            public override string ToString()
            {
                return $"{Name} ({Id})";
            }
        }
    }
}

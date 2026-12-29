using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CUE4Parse.UE4.Lua.unluac;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> SettingsTools() =>
    [
        Read("get_settings", "Reads CModel's settings: export folders and formats, previews, language, hotkeys, Unreal Engine version, endpoints...",
            Schema.Object(("filter", Schema.String("Only settings whose name contains this, such as Texture, Mesh, Directory or Endpoint"))), GetSettingsAsync),
        Destructive("set_settings", "Changes one or more settings and saves them. Everything is checked before anything is changed. Some settings only apply after a restart, the answer says so.",
            Schema.Object(
                ("settings", Schema.Any("Names from get_settings with their new values, such as {\"TextureExportFormat\": \"Tga\", \"KeepDirectoryStructure\": false}").Required()),
                ("restart", Schema.Bool("Restart right away if a changed setting needs it"))), SetSettingsAsync)
    ];

    private sealed record Setting(string Name, object Target, PropertyInfo Property)
    {
        public Type Type => Nullable.GetUnderlyingType(Property.PropertyType) ?? Property.PropertyType;
        public object Value => Property.GetValue(Target);
    }

    /// <summary>
    /// account tokens are never exposed, games and window state have their own tools or do not concern Claude
    /// </summary>
    private static readonly HashSet<string> _hiddenSettings =
    [
        nameof(UserSettings.LastAuthResponse), nameof(UserSettings.PerDirectory), nameof(UserSettings.ManualGames), nameof(UserSettings.CurrentDir),
        nameof(UserSettings.GameDirectory), nameof(UserSettings.MainWindowBounds), nameof(UserSettings.MainWindowMaximized), nameof(UserSettings.AvalonImageSize),
        nameof(UserSettings.LastOpenedSettingTab), nameof(UserSettings.LastUpdateCheck), nameof(UserSettings.NextUpdateCheck), nameof(UserSettings.ShowChangelog)
    ];

    private static readonly HashSet<string> _restartSettings =
    [
        nameof(DirectorySettings.UeVersion), "Versioning.CustomVersions", "Versioning.Options", "Versioning.MapStructTypes"
    ];

    private static readonly JsonSerializer _settingsSerializer = JsonSerializer.Create(new JsonSerializerSettings { Converters = { new StringEnumConverter() } });

    private static IEnumerable<Setting> EnumerateSettings()
    {
        static IEnumerable<Setting> Of(object target, string prefix, params string[] only) => target.GetType()
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(x => x.GetIndexParameters().Length == 0 && x.GetMethod?.IsPublic == true && x.SetMethod?.IsPublic == true)
            .Where(x => only.Length > 0 ? only.Contains(x.Name) : !_hiddenSettings.Contains(x.Name))
            .Select(x => new Setting(prefix + x.Name, target, x));

        var directory = UserSettings.Default.CurrentDir;
        var settings = Of(UserSettings.Default, "")
            .Concat(Of(directory, "", nameof(directory.UeVersion), nameof(directory.TexturePlatform), nameof(directory.CriwareDecryptionKey), nameof(directory.UnluacOpCodeMap)));
        if (directory.Versioning != null)
            settings = settings.Concat(Of(directory.Versioning, "Versioning."));
        for (var i = 0; i < directory.Endpoints.Length; i++)
        {
            settings = settings.Concat(Of(directory.Endpoints[i], $"{(EEndpointType) i}Endpoint.",
                nameof(EndpointSettings.Url), nameof(EndpointSettings.Path), nameof(EndpointSettings.Overwrite), nameof(EndpointSettings.FilePath)));
        }
        return settings;
    }

    private static async Task<McpResult> GetSettingsAsync(McpArguments args)
    {
        RequireWindow();
        var filter = args.String("filter", string.Empty);
        return await OnUi(() =>
        {
            const int maxOptions = 40;
            var result = new JObject();
            foreach (var setting in EnumerateSettings().Where(x => x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                var value = setting.Value is { } current ? JToken.FromObject(current, _settingsSerializer) : JValue.CreateNull();
                if (setting.Type.IsEnum && Enum.GetNames(setting.Type) is { Length: <= maxOptions } options)
                    result[setting.Name] = new JObject { ["value"] = value, ["options"] = string.Join(", ", options) };
                else
                    result[setting.Name] = value;
            }
            return result.Count > 0 ? McpResult.Text(result.ToString(Formatting.Indented)) : McpResult.Error($"No setting contains '{filter}'.");
        }).ConfigureAwait(false);
    }

    private static object ParseSetting(Setting setting, JToken token)
    {
        try
        {
            if (setting.Name == nameof(DirectorySettings.UeVersion)) return ParseVersion(token.ToString());
            if (setting.Type.IsEnum && token.Type == JTokenType.String)
            {
                if (!Enum.TryParse(setting.Type, token.ToString(), true, out var parsed))
                    throw new McpException($"'{token}' is not a valid value for {setting.Name}. Options: {string.Join(", ", Enum.GetNames(setting.Type).Take(100))}");
                return parsed;
            }

            var value = token.ToObject(setting.Property.PropertyType, _settingsSerializer);
            if (value == null && setting.Type.IsValueType) throw new McpException($"{setting.Name} cannot be empty.");
            if (setting.Name.EndsWith("Directory", StringComparison.Ordinal) && (value is not string path || !Path.IsPathFullyQualified(path)))
                throw new McpException($"{setting.Name} must be a full folder path.");
            return value;
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException or OverflowException or InvalidCastException)
        {
            throw new McpException($"{token.ToString(Formatting.None)} is not a valid value for {setting.Name}.");
        }
    }

    private static async Task<McpResult> SetSettingsAsync(McpArguments args)
    {
        RequireReady();
        if (args["settings"] is not JObject { Count: > 0 } requested)
            throw new McpException("'settings' must be an object with at least one setting.");

        var mark = McpLog.Mark();
        var (changed, language) = await OnUi(() =>
        {
            if (!Main.Status.IsReady) throw new McpException($"CModel is busy ({Main.Status.Label}).");

            var known = EnumerateSettings().ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            var changes = requested.Properties().Select(x => known.TryGetValue(x.Name, out var setting)
                ? (Setting: setting, Value: ParseSetting(setting, x.Value))
                : throw new McpException($"There is no setting named '{x.Name}'. Use get_settings.")).ToArray();

            foreach (var (setting, value) in changes)
            {
                if (setting.Name.EndsWith("Directory", StringComparison.Ordinal)) Directory.CreateDirectory((string) value);
            }

            var previousLanguage = UserSettings.Default.AssetLanguage;
            foreach (var (setting, value) in changes) setting.Property.SetValue(setting.Target, value);

            foreach (var endpoint in UserSettings.Default.CurrentDir.Endpoints)
            {
                if (changes.Any(x => ReferenceEquals(x.Setting.Target, endpoint)))
                    endpoint.IsValid = !string.IsNullOrEmpty(endpoint.Url) && !string.IsNullOrEmpty(endpoint.Path);
            }

            return (changes.Select(x => x.Setting.Name).ToArray(), previousLanguage != UserSettings.Default.AssetLanguage);
        }).ConfigureAwait(false);

        // same follow-up as the OK button of the settings window
        await await Dispatch(async () =>
        {
            var settings = UserSettings.Default;
            Provider.ReadScriptData = settings.ReadScriptData;
            Provider.ReadShaderMaps = settings.ReadShaderMaps;
            Provider.Versions.Platform = settings.CurrentDir.TexturePlatform;

            if (language)
            {
                Cue.LocalizedResourcesCount = 0;
                Cue.LocalResourcesDone = false;
                Cue.HotfixedResourcesDone = false;
                await Cue.LoadLocalizedResources();
            }
            if (Cue.HasMappingSettingsChanged() || changed.Any(x => x.StartsWith("MappingEndpoint", StringComparison.Ordinal))) await Cue.InitMappings();
            if (changed.Contains(nameof(settings.DecompileLua)) && settings.DecompileLua && UnluacHelper.Instance is null) await ApplicationViewModel.InitUnluac();
        }).ConfigureAwait(false);

        await OnUi(() =>
        {
            if (UserSettings.Default.DiscordRpc == EDiscordRpc.Never) DiscordService.Instance.Shutdown();
            if (changed.Contains(nameof(UserSettings.AudioPlayerVolume))) Main.AudioPlayer.Volume();
            UserSettings.Save();
            ExportSessionViewModel.Instance.Options.ResetToUserDefaults();
            Main.SettingsView.Options.ResetToUserDefaults();
            Main.RefreshAssetResolution();
        }).ConfigureAwait(false);

        var text = $"Saved {string.Join(", ", changed)}.{Printed(mark)}";
        if (!changed.Any(_restartSettings.Contains)) return McpResult.Text(text);
        if (!args.Bool("restart")) return McpResult.Text($"{text}\n\nCModel must be restarted to apply this, use app_control.");

        CloseSoon(true);
        return McpResult.Text($"{text}\n\nCModel is restarting to apply this. Wait a few seconds, then call get_status.");
    }

    /// <summary>runs asynchronous work that has to start on the interface thread</summary>
    private static Task<Task> Dispatch(Func<Task> work) => System.Windows.Application.Current.Dispatcher.InvokeAsync(work).Task;
}

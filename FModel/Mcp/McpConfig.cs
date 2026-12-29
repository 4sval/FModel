using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace FModel.Mcp;

/// <summary>
/// kept out of <see cref="Settings.UserSettings"/> because the stdio bridge needs it while CModel is running,
/// and because the token must never be readable through the settings tools
/// </summary>
public sealed class McpConfig
{
    public const int DefaultPort = 47821;

    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CModel", "mcp.json");

    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = DefaultPort;
    public string Token { get; set; }

    [JsonIgnore] public string BaseUrl => $"http://localhost:{Port}";
    [JsonIgnore] public string Url => $"{BaseUrl}/mcp";

    public static McpConfig Load()
    {
        McpConfig config = null;
        try
        {
            if (File.Exists(FilePath))
                config = JsonConvert.DeserializeObject<McpConfig>(File.ReadAllText(FilePath));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // a new file is written below
        }

        config ??= new McpConfig();
        var changed = false;
        if (config.Port is < 1024 or > 65535)
        {
            config.Port = DefaultPort;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(config.Token))
        {
            config.RenewToken();
            changed = true;
        }

        if (changed) config.Save();
        return config;
    }

    public void RenewToken() => Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonConvert.SerializeObject(this, Formatting.Indented));
    }
}

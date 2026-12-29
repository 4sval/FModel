using System;
using System.IO;
using System.Threading.Tasks;
using RestSharp;

namespace FModel.Api;

public sealed class ApiClient
{
    private readonly RestClient _client = new (new RestClientOptions
    {
        UserAgent = $"CModel/{Constants.APP_VERSION} (fork of FModel)",
        Timeout = TimeSpan.FromSeconds(5)
    }, configureSerialization: s => s.UseSerializer<JsonNetSerializer>());

    public FortniteApiEndpoint FortniteApi { get; }
    public ValorantApiEndpoint ValorantApi { get; }
    public DillyApiEndpoint DillyApi { get; }
    public EpicApiEndpoint EpicApi { get; }
    public FModelApiEndpoint FModelApi { get; }
    public GitHubApiEndpoint GitHubApi { get; }
    public DynamicApiEndpoint DynamicApi { get; }

    public ApiClient()
    {
        FortniteApi = new FortniteApiEndpoint(_client);
        ValorantApi = new ValorantApiEndpoint(_client);
        DillyApi = new DillyApiEndpoint(_client);
        EpicApi = new EpicApiEndpoint(_client);
        FModelApi = new FModelApiEndpoint(_client);
        GitHubApi = new GitHubApiEndpoint(_client);
        DynamicApi = new DynamicApiEndpoint(_client);
    }

    public async Task DownloadFileAsync(string fileLink, string installationPath)
    {
        var request = new FRestRequest(fileLink);
        var data = _client.DownloadData(request) ?? Array.Empty<byte>();
        await File.WriteAllBytesAsync(installationPath, data);
    }

    public void DownloadFile(string fileLink, string installationPath)
    {
        DownloadFileAsync(fileLink, installationPath).GetAwaiter().GetResult();
    }
}

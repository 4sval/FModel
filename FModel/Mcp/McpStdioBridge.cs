using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FModel.Mcp;

/// <summary>
/// lets clients that only know how to start a program (stdio transport) talk to the CModel window.
/// CModel is opened on the first tool call if it isn't running yet, not when the client starts.
/// </summary>
public static class McpStdioBridge
{
    public const string Argument = "--mcp-stdio";

    private static readonly TimeSpan _launchTimeout = TimeSpan.FromSeconds(90);
    private static readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim _launchLock = new(1);
    private static readonly SemaphoreSlim _outputLock = new(1);

    public static int Run()
    {
        RunAsync().GetAwaiter().GetResult();
        return 0;
    }

    private static async Task RunAsync()
    {
        var encoding = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), encoding);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), encoding);
        output.NewLine = "\n";
        output.AutoFlush = true;

        var pending = new List<Task>();
        while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            pending.RemoveAll(x => x.IsCompleted);
            pending.Add(Task.Run(() => ProcessAsync(line, output)));
        }

        await Task.WhenAny(Task.WhenAll(pending), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
    }

    private static async Task ProcessAsync(string line, TextWriter output)
    {
        JToken response;
        try
        {
            response = await McpProtocol.HandleAsync(JToken.Parse(line), CallToolAsync).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            response = McpProtocol.Failure(null, -32700, "Parse error");
        }

        if (response == null) return;

        await _outputLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await output.WriteLineAsync(response.ToString(Formatting.None)).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // the client closed the pipe
        }
        finally
        {
            _outputLock.Release();
        }
    }

    private static async Task<JObject> CallToolAsync(string name, JObject arguments)
    {
        try
        {
            var config = McpConfig.Load();
            if (!config.Enabled)
                return McpResult.Error("The MCP server is turned off in CModel. Ask the user to turn it on in CModel's Claude menu.").ToJson();

            await EnsureRunningAsync(config).ConfigureAwait(false);

            var message = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = name, ["arguments"] = arguments }
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, config.Url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.Token);
            request.Content = new StringContent(message.ToString(Formatting.None), Encoding.UTF8, "application/json");

            using var response = await _client.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var body = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            return body["result"] as JObject ?? McpResult.Error(body["error"]?["message"]?.ToString() ?? "CModel returned an empty response.").ToJson();
        }
        catch (McpException e)
        {
            return McpResult.Error(e.Message).ToJson();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException)
        {
            return McpResult.Error($"Lost the connection to CModel, it may have been closed or restarted: {e.Message}").ToJson();
        }
    }

    private static async Task EnsureRunningAsync(McpConfig config)
    {
        if (await IsRunningAsync(config).ConfigureAwait(false)) return;

        await _launchLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (await IsRunningAsync(config).ConfigureAwait(false)) return;

            // UseShellExecute so CModel does not inherit, and keep open, the pipes of this process
            Process.Start(new ProcessStartInfo { FileName = Environment.ProcessPath!, UseShellExecute = true })?.Dispose();

            var started = Stopwatch.StartNew();
            while (started.Elapsed < _launchTimeout)
            {
                await Task.Delay(500).ConfigureAwait(false);
                if (await IsRunningAsync(config).ConfigureAwait(false)) return;
            }

            throw new McpException("CModel was started but its MCP server is not answering. The Claude menu in CModel shows why.");
        }
        finally
        {
            _launchLock.Release();
        }
    }

    private static async Task<bool> IsRunningAsync(McpConfig config)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var body = await _client.GetStringAsync($"{config.BaseUrl}/health", timeout.Token).ConfigureAwait(false);
            return body.Contains("CModel", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }
}

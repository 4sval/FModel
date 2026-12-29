using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FModel.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace FModel.Mcp;

public sealed record McpCall(DateTime Time, string Tool, string Outcome);

/// <summary>
/// MCP server (streamable http) living inside CModel.
/// It only listens on the loopback interface, requires a secret token, and refuses requests made by web pages.
/// </summary>
public sealed class McpServer : ViewModel
{
    private const int MaxBodyLength = 8 * 1024 * 1024;
    private const int MaxCalls = 200;

    public static McpServer Instance { get; } = new();

    public McpConfig Config { get; } = McpConfig.Load();
    public ObservableCollection<McpCall> Calls { get; } = [];

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    private string _status = "Off";
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private readonly object _lock = new();
    private CancellationTokenSource _cts;

    private McpServer() { }

    public void Start()
    {
        lock (_lock)
        {
            if (!Config.Enabled || _cts != null) return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => RunAsync(token));
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _cts?.Cancel();
            _cts = null;
            IsRunning = false;
            Status = "Off";
        }
    }

    public void Restart()
    {
        Stop();
        Start();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // the previous instance may still be closing when CModel restarts itself
        const int attempts = 30;
        for (var attempt = 1; !cancellationToken.IsCancellationRequested; attempt++)
        {
            HttpListener listener;
            try
            {
                listener = Listen();
            }
            catch (HttpListenerException e)
            {
                Status = $"Port {Config.Port} is not available ({e.Message.Trim()})";
                if (attempt == attempts)
                {
                    Log.Error("MCP server could not start. {Status}", Status);
                    return;
                }

                try
                {
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            await using var registration = cancellationToken.Register(listener.Close);
            if (cancellationToken.IsCancellationRequested) return;

            IsRunning = true;
            Status = $"Listening on {Config.Url}";
            Log.Information("MCP server listening on {Url}", Config.Url);

            while (!cancellationToken.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    break;
                }

                _ = Task.Run(() => ProcessAsync(context), CancellationToken.None);
            }

            return;
        }
    }

    private HttpListener Listen()
    {
        const int accessDenied = 5;
        var localhost = $"http://localhost:{Config.Port}/";
        try
        {
            return Listen(localhost, $"http://127.0.0.1:{Config.Port}/");
        }
        catch (HttpListenerException e) when (e.ErrorCode == accessDenied)
        {
            // "localhost" is the only name Windows always allows without administrator rights
            return Listen(localhost);
        }
    }

    private static HttpListener Listen(params string[] prefixes)
    {
        var listener = new HttpListener();
        try
        {
            foreach (var prefix in prefixes) listener.Prefixes.Add(prefix);
            listener.Start();
            return listener;
        }
        catch
        {
            listener.Close();
            throw;
        }
    }

    private async Task ProcessAsync(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            if (!IsAllowedOrigin(request.Headers["Origin"]))
            {
                Respond(context, HttpStatusCode.Forbidden);
                return;
            }

            var path = request.Url?.AbsolutePath.TrimEnd('/');
            if (path == "/health" && request.HttpMethod == "GET")
            {
                Respond(context, HttpStatusCode.OK, new JObject { ["app"] = "CModel" });
                return;
            }

            if (path != "/mcp")
            {
                Respond(context, HttpStatusCode.NotFound);
                return;
            }

            if (!IsAuthorized(request.Headers["Authorization"]))
            {
                Respond(context, HttpStatusCode.Unauthorized);
                return;
            }

            if (request.HttpMethod != "POST")
            {
                context.Response.AddHeader("Allow", "POST");
                Respond(context, HttpStatusCode.MethodNotAllowed);
                return;
            }

            if (request.ContentLength64 > MaxBodyLength)
            {
                Respond(context, HttpStatusCode.RequestEntityTooLarge);
                return;
            }

            JToken message;
            try
            {
                using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                message = JToken.Parse(await reader.ReadToEndAsync().ConfigureAwait(false));
            }
            catch (JsonException)
            {
                Respond(context, HttpStatusCode.BadRequest, McpProtocol.Failure(null, -32700, "Parse error"));
                return;
            }

            var response = await McpProtocol.HandleAsync(message, CallToolAsync).ConfigureAwait(false);
            if (response == null) Respond(context, HttpStatusCode.Accepted);
            else Respond(context, HttpStatusCode.OK, response);
        }
        catch (Exception e)
        {
            Log.Warning(e, "MCP request failed");
            try
            {
                context.Response.Abort();
            }
            catch
            {
                // the client is already gone
            }
        }
    }

    private async Task<JObject> CallToolAsync(string name, JObject arguments)
    {
        var started = Stopwatch.GetTimestamp();
        McpResult result;
        try
        {
            result = await McpTools.CallAsync(name, new McpArguments(arguments)).ConfigureAwait(false);
        }
        catch (McpException e)
        {
            result = McpResult.Error(e.Message);
        }
        catch (Exception e)
        {
            Log.Error(e, "MCP tool {Tool} failed", name);
            result = McpResult.Error($"{e.GetType().Name}: {e.Message}");
        }

        var outcome = $"{(result.IsError ? "failed" : "done")} in {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0}s";
        Log.Information("Claude used {Tool}, {Outcome}", name, outcome);
        _ = Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            Calls.Insert(0, new McpCall(DateTime.Now, name, outcome));
            if (Calls.Count > MaxCalls) Calls.RemoveAt(Calls.Count - 1);
        });

        return result.ToJson();
    }

    private bool IsAuthorized(string header)
    {
        const string scheme = "Bearer ";
        return header != null && header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[scheme.Length..].Trim()), Encoding.UTF8.GetBytes(Config.Token));
    }

    private static bool IsAllowedOrigin(string origin)
        => string.IsNullOrEmpty(origin) || Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback;

    private static void Respond(HttpListenerContext context, HttpStatusCode code, JToken body = null)
    {
        context.Response.StatusCode = (int) code;
        if (body == null)
        {
            context.Response.Close();
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.Close(bytes, false);
    }
}

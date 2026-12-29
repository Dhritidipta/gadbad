using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gadbad.Api;
using Gadbad.Faults;
using Gadbad.Storage;
using Gadbad.Traffic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Gadbad.Tests;

/// <summary>A real Gadbad in front of a real API, each on free ports of this computer.</summary>
public sealed class GadbadHost : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static int _lastPort = Random.Shared.Next(20_000, 30_000);

    private readonly string _folder = Directory.CreateTempSubdirectory("gadbad-tests-").FullName;
    private readonly WebApplication _api;
    private WebApplication _gadbad;
    private Options _options;

    private GadbadHost(WebApplication api, string apiUrl)
    {
        _api = api;
        ApiUrl = apiUrl;
        _options = new Options { Port = FreePort(), ProxyPort = FreePort(), DemoPort = FreePort(), Target = apiUrl, Data = _folder };
        _gadbad = GadbadApp.Build(_options);
        (Client, Dashboard) = CreateClients();
    }

    public string ApiUrl { get; }

    public Addresses Addresses => _options.Addresses;

    /// <summary>Talks to the API through the proxy.</summary>
    public HttpClient Client { get; private set; }

    public HttpClient Dashboard { get; private set; }

    public static async Task<GadbadHost> StartAsync(params FaultRule[] rules)
    {
        var url = $"http://localhost:{FreePort()}";
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(url);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.RequestHeaderEncodingSelector = _ => Encoding.UTF8;
            k.ResponseHeaderEncodingSelector = _ => Encoding.UTF8;
        });
        var api = builder.Build();
        MapApi(api, url);
        await api.StartAsync();

        var host = new GadbadHost(api, url);
        await host._gadbad.StartAsync();
        (await host.Dashboard.PutAsJsonAsync("/api/rules", rules, Json)).EnsureSuccessStatusCode();
        return host;
    }

    public Task StopApiAsync() => _api.StopAsync();

    /// <summary>Stops Gadbad and starts it again with the same folder, but without a target on the command line.</summary>
    public async Task RestartAsync()
    {
        await _gadbad.StopAsync();
        await _gadbad.DisposeAsync();
        _options = _options with { Target = null };
        _gadbad = GadbadApp.Build(_options);
        await _gadbad.StartAsync();
        (Client, Dashboard) = CreateClients();
    }

    public async Task SetModeAsync(ProxyMode mode) =>
        (await Dashboard.PutAsJsonAsync("/api/mode", new ModeChange(mode), Json)).EnsureSuccessStatusCode();

    /// <summary>Waits for the latest exchange to finish. The log closes just after the client sees its answer.</summary>
    public async Task<Exchange> LatestAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            var all = await Dashboard.GetFromJsonAsync<List<Exchange>>("/api/traffic", Json);
            if (all is [.., { FinishedMs: not null } last])
            {
                return last;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("No exchange finished.");
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        Dashboard.Dispose();
        await _gadbad.DisposeAsync();
        await _api.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private (HttpClient Client, HttpClient Dashboard) CreateClients()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8
        })
        {
            BaseAddress = new Uri(Addresses.Proxy),
        };
        var dashboard = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(Addresses.Dashboard) };
        dashboard.DefaultRequestHeaders.Add(DashboardApi.GuardHeader, "tests");
        return (client, dashboard);
    }

    private static void MapApi(WebApplication api, string url)
    {
        api.UseWebSockets();
        api.Map("/chat", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(context.WebSockets.WebSocketRequestedProtocols.FirstOrDefault());
            var buffer = new byte[1024];
            while (true)
            {
                var received = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (received.CloseStatus is not null)
                {
                    await socket.CloseAsync(received.CloseStatus.Value, "bye", context.RequestAborted);
                    return;
                }

                await socket.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, context.RequestAborted);
            }
        });
        api.MapGet("/latin", (HttpContext context) =>
        {
            context.Response.Headers["X-Echo"] = context.Request.Headers["X-Name"];
        });
        var count = 0;
        api.MapGet("/dish", () => new { id = 7, name = "Kathi roll", tags = new[] { "wrap", "egg" } });
        api.MapGet("/count", () => Interlocked.Increment(ref count));
        api.MapGet("/moved", () => Results.Redirect(url + "/dish"));
        api.MapGet("/moved-away", () => Results.Redirect("https://example.com/dish"));
        api.MapGet("/login", (HttpContext context) =>
        {
            context.Response.Cookies.Append("session", "secret");
            return "hello";
        });
        api.MapDelete("/dish", () => Results.NoContent());
        api.MapPost("/count", () => Results.Created("/count", Interlocked.Increment(ref count)));
        api.MapPost("/echo", async (HttpContext context) =>
        {
            context.Response.ContentType = context.Request.ContentType;
            await context.Request.Body.CopyToAsync(context.Response.Body);
        });
        api.Map("/inspect/{**rest}", (HttpContext context) => new
        {
            target = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()!.RawTarget,
            host = context.Request.Host.Value,
            headers = context.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()),
        });
        api.MapGet("/ticks", async (HttpContext context) =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: first\n\n");
            await context.Response.Body.FlushAsync();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
    }

    /// <summary>
    /// Hands out each port once. A port that the system picks can be taken again, by another test or by an outgoing
    /// connection, before the server opens it. These are below the ranges that systems pick from.
    /// </summary>
    private static int FreePort()
    {
        while (true)
        {
            var port = Interlocked.Increment(ref _lastPort);
            if (IsFree(IPAddress.Loopback, port) && IsFree(IPAddress.IPv6Loopback, port))
            {
                return port;
            }
        }
    }

    private static bool IsFree(IPAddress address, int port)
    {
        try
        {
            using var listener = new TcpListener(address, port);
            listener.Start();
            return true;
        }
        catch (SocketException error)
        {
            // Without IPv6 there is nothing to be in the way.
            return error.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable;
        }
    }
}

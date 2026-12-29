using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Gadbad.Api;
using Gadbad.Faults;
using Gadbad.Storage;
using Gadbad.Traffic;

namespace Gadbad.Tests;

public class ProxyTests
{
    [Fact]
    public async Task Passes_a_request_through_unchanged()
    {
        await using var host = await GadbadHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/inspect/a%2Fb?q=x%20y&q=z");
        request.Headers.Add("Authorization", "Bearer abc");
        request.Headers.Add("Connection", "X-Private");
        request.Headers.Add("X-Private", "1");
        request.Content = new StringContent("hi");

        using var response = await host.Client.SendAsync(request);
        var seen = await response.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal("/inspect/a%2Fb?q=x%20y&q=z", (string?)seen!["target"]);
        Assert.Equal(new Uri(host.ApiUrl).Authority, (string?)seen["host"]);
        Assert.Equal("Bearer abc", (string?)seen["headers"]!["authorization"]);
        Assert.Null(seen["headers"]!["x-private"]);
        Assert.Equal(Outcome.Passed, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Carries_a_large_binary_body_both_ways()
    {
        await using var host = await GadbadHost.StartAsync();
        var bytes = new byte[3_000_000];
        new Random(1).NextBytes(bytes);

        using var response = await host.Client.PostAsync("/echo", new ByteArrayContent(bytes));

        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(bytes.Length, (await host.LatestAsync()).ResponseBytes);
    }

    [Fact]
    public async Task Passes_on_an_answer_without_a_body()
    {
        await using var host = await GadbadHost.StartAsync();

        using var response = await host.Client.DeleteAsync("/dish");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Points_redirects_back_at_the_proxy()
    {
        await using var host = await GadbadHost.StartAsync();

        using var inside = await host.Client.GetAsync("/moved");
        using var outside = await host.Client.GetAsync("/moved-away");

        Assert.Equal(host.Addresses.Proxy + "/dish", inside.Headers.Location!.OriginalString);
        Assert.Equal("https://example.com/dish", outside.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Streams_events_as_they_arrive()
    {
        await using var host = await GadbadHost.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await using var stream = await host.Client.GetStreamAsync("/ticks", limit.Token);
        using var reader = new StreamReader(stream);

        Assert.Equal("data: first", await reader.ReadLineAsync(limit.Token));
    }

    [Fact]
    public async Task Refuses_with_the_status_and_lets_browsers_read_it()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Status, StatusCode = 503, RetryAfterSeconds = 2 }));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/count");
        request.Headers.Add("Origin", "http://localhost:5173");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(2), response.Headers.RetryAfter!.Delta);
        Assert.Equal("http://localhost:5173", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var exchange = await host.LatestAsync();
        Assert.Equal(Outcome.Refused, exchange.Outcome);
        Assert.Null(exchange.ForwardedMs);
    }

    [Fact]
    public async Task Drops_the_connection()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Drop }));

        await Assert.ThrowsAsync<HttpRequestException>(() => host.Client.GetAsync("/dish"));

        Assert.Equal(Outcome.Dropped, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Loses_an_answer_after_the_api_did_the_work()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.LoseAnswer }) with { MaxHits = 1 });

        await Assert.ThrowsAsync<HttpRequestException>(() => host.Client.PostAsync("/count", null));
        var lost = await host.LatestAsync();
        Assert.Equal((Outcome.AnswerLost, null, 201), (lost.Outcome, lost.Status, lost.LostStatus));
        Assert.True(lost.IsTransientFailure);

        using var second = await host.Client.PostAsync("/count", null);
        Assert.Equal("2", await second.Content.ReadAsStringAsync()); // So the first one was counted.
        Assert.NotEqual(lost.AnswerHash, (await host.LatestAsync()).AnswerHash);
    }

    [Fact]
    public async Task Loses_an_answer_that_never_ends()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.LoseAnswer }));

        await Assert.ThrowsAsync<HttpRequestException>(() => host.Client.GetAsync("/ticks"));

        Assert.Equal((Outcome.AnswerLost, ""), ((await host.LatestAsync()).Outcome, (await host.LatestAsync()).AnswerHash));
    }

    [Theory]
    [InlineData("/dish")]
    [InlineData("/ticks")]
    public async Task Cuts_an_answer_off(string path)
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.CutOff }));

        using var response = await host.Client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Outcome.CutOff, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Delays_and_drips()
    {
        await using var host = await GadbadHost.StartAsync(
            Rule(new() { Kind = FaultKind.Delay, DelayMs = 200 }),
            Rule(new() { Kind = FaultKind.Drip, BytesPerSecond = 100 }));
        var watch = Stopwatch.StartNew();

        using var response = await host.Client.PostAsync("/echo", new StringContent(new string('x', 40)));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(40, text.Length);
        Assert.InRange(watch.ElapsedMilliseconds, 480, 5000);
    }

    [Fact]
    public async Task Notices_a_client_that_stops_waiting()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Delay, DelayMs = 30_000 }));
        using var patience = new CancellationTokenSource(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Client.GetAsync("/dish", patience.Token));

        Assert.Equal(Outcome.ClientGone, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Mangles_json_and_leaves_other_text_alone()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Mangle, Mangle = MangleStyle.NumbersAsText }));

        var dish = await host.Client.GetFromJsonAsync<JsonObject>("/dish");
        var text = await host.Client.GetStringAsync("/login");

        Assert.Equal(JsonValueKind.String, dish!["id"]!.GetValueKind());
        Assert.Equal("hello", text);
    }

    [Fact]
    public async Task Does_nothing_when_the_master_switch_is_off()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Drop }));
        await host.Dashboard.PutAsJsonAsync("/api/faults", new FaultSwitch(false));

        using var response = await host.Client.GetAsync("/dish");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Explains_when_the_api_is_down()
    {
        await using var host = await GadbadHost.StartAsync();
        await host.StopApiAsync();

        using var response = await host.Client.GetAsync("/dish");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(host.ApiUrl, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(Outcome.ApiDown, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Replays_the_tape_after_a_restart_with_the_api_off()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Mangle, Mangle = MangleStyle.Nulls }));
        await host.SetModeAsync(ProxyMode.Record);
        using (await host.Client.GetAsync("/dish"))
        using (await host.Client.PostAsync("/echo", new StringContent("one")))
        using (await host.Client.PostAsync("/echo", new StringContent("two")))
        using (await host.Client.GetAsync("/login"))
        {
        }

        await host.LatestAsync();
        await host.SetModeAsync(ProxyMode.Replay);
        await host.Dashboard.PutAsJsonAsync("/api/faults", new FaultSwitch(false));
        await host.StopApiAsync();
        await host.RestartAsync();

        // The tape holds what the API said, not what the fault made of it.
        Assert.Equal("""{"id":7,"name":"Kathi roll","tags":["wrap","egg"]}""", await host.Client.GetStringAsync("/dish"));
        using var one = await host.Client.PostAsync("/echo", new StringContent("one"));
        Assert.Equal("one", await one.Content.ReadAsStringAsync());
        using var login = await host.Client.GetAsync("/login");
        Assert.False(login.Headers.Contains("Set-Cookie"));
        Assert.Equal(Outcome.Replayed, (await host.LatestAsync()).Outcome);

        using var unknown = await host.Client.PostAsync("/echo", new StringContent("three"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(Outcome.NotOnTape, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Keeps_headers_that_are_not_ascii()
    {
        await using var host = await GadbadHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/latin");
        request.Headers.TryAddWithoutValidation("X-Name", "ধৃতি");

        using var response = await host.Client.SendAsync(request);

        Assert.Equal("ধৃতি", response.Headers.GetValues("X-Echo").Single());
    }

    [Fact]
    public async Task Carries_a_websocket()
    {
        await using var host = await GadbadHost.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("json");

        await socket.ConnectAsync(ChatOf(host), limit.Token);
        await socket.SendAsync("namaskar"u8.ToArray(), WebSocketMessageType.Text, true, limit.Token);
        var buffer = new byte[100];
        var received = await socket.ReceiveAsync(buffer, limit.Token);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);

        Assert.Equal("json", socket.SubProtocol);
        Assert.Equal("namaskar", Encoding.UTF8.GetString(buffer, 0, received.Count));
        Assert.Equal("bye", socket.CloseStatusDescription);
        var exchange = await host.LatestAsync();
        Assert.Equal((Outcome.Passed, 101, 8), (exchange.Outcome, exchange.Status, exchange.ResponseBytes));
    }

    [Fact]
    public async Task Refuses_a_websocket_when_a_fault_strikes()
    {
        await using var host = await GadbadHost.StartAsync(Rule(new() { Kind = FaultKind.Status, StatusCode = 503 }));
        using var socket = new ClientWebSocket();

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(ChatOf(host), CancellationToken.None));

        Assert.Equal(Outcome.Refused, (await host.LatestAsync()).Outcome);
    }

    [Fact]
    public async Task Closes_the_log_when_a_websocket_client_vanishes()
    {
        await using var host = await GadbadHost.StartAsync();
        using (var socket = new ClientWebSocket())
        {
            await socket.ConnectAsync(ChatOf(host), CancellationToken.None);
            socket.Abort();
        }

        Assert.False((await host.LatestAsync()).IsFailure);
    }

    private static Uri ChatOf(GadbadHost host) => new(host.Addresses.Proxy.Replace("http:", "ws:", StringComparison.Ordinal) + "/chat");

    private static FaultRule Rule(FaultSettings fault) => new() { Name = fault.Kind.ToString(), Fault = fault };
}

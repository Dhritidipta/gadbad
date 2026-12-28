using System.Net.Http.Json;
using Gadbad.Traffic;

namespace Gadbad.Demo;

/// <summary>
/// Two small programs that use the demo stall through the proxy. One handles failure well and the other
/// handles it badly, so that the difference can be seen.
/// </summary>
public sealed class SampleClients(string proxyUrl, EventStream events) : IDisposable
{
    private static readonly TimeSpan RunTime = TimeSpan.FromSeconds(45);

    private readonly Lock _lock = new();
    private CancellationTokenSource? _run;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _run is not null;
            }
        }
    }

    public void Start()
    {
        CancellationTokenSource run;
        lock (_lock)
        {
            if (_run is not null)
            {
                return;
            }

            _run = run = new CancellationTokenSource(RunTime);
        }

        events.Publish("settings", new { });
        _ = RunAsync(run);
    }

    public void Stop()
    {
        lock (_lock)
        {
            _run?.Cancel();
        }
    }

    public void Dispose() => Stop();

    private async Task RunAsync(CancellationTokenSource run)
    {
        await Task.WhenAll(
            VisitAsync("careful-app/1.0", new CarefulHabits(), run.Token),
            VisitAsync("careless-app/1.0", new CarelessHabits(), run.Token));

        lock (_lock)
        {
            _run = null;
        }

        run.Dispose();
        events.Publish("settings", new { });
    }

    private async Task VisitAsync(string name, IHabits habits, CancellationToken cancellation)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(proxyUrl) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(name);

        // Few different requests, so that a short recording is enough to replay.
        // Finish the round before stopping, so that a request cut short doesn't look like a timeout.
        while (!cancellation.IsCancellationRequested)
        {
            await habits.SendAsync(http, () => new HttpRequestMessage(HttpMethod.Get, "/menu"));
            await habits.SendAsync(http, () => new HttpRequestMessage(HttpMethod.Get, $"/menu/{Random.Shared.Next(1, 6)}"));

            var order = new DemoShop.OrderRequest(Random.Shared.Next(1, 6), Random.Shared.Next(1, 3));
            await habits.SendAsync(http, () => new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(order) });

            var track = $"/orders/{Random.Shared.Next(101, 107)}/track";
            await habits.SendAsync(http, () => new HttpRequestMessage(HttpMethod.Get, track));
            await Task.Delay(Random.Shared.Next(400, 1200), CancellationToken.None);
        }
    }

    private interface IHabits
    {
        Task SendAsync(HttpClient http, Func<HttpRequestMessage> create);
    }

    /// <summary>Sets a timeout, backs off, listens to Retry-After, and marks repeats with an Idempotency-Key.</summary>
    private sealed class CarefulHabits : IHabits
    {
        private const int MaxAttempts = 4;
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

        public async Task SendAsync(HttpClient http, Func<HttpRequestMessage> create)
        {
            var key = Guid.NewGuid().ToString();
            for (var attempt = 1; ; attempt++)
            {
                var pause = TimeSpan.FromMilliseconds((250 * Math.Pow(2, attempt - 1)) + Random.Shared.Next(100));
                using var timeout = new CancellationTokenSource(Patience);

                try
                {
                    using var request = create();
                    if (request.Method == HttpMethod.Post)
                    {
                        request.Headers.Add("Idempotency-Key", key);
                    }

                    using var response = await http.SendAsync(request, timeout.Token);
                    if ((int)response.StatusCode < 500)
                    {
                        return;
                    }

                    if (response.Headers.RetryAfter?.Delta is { } asked && asked > pause)
                    {
                        pause += asked;
                    }
                }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
                {
                    // Dropped or timed out. Try again below.
                }

                if (attempt == MaxAttempts)
                {
                    return;
                }

                await Task.Delay(pause);
            }
        }
    }

    /// <summary>Repeats everything at once, without a timeout, a pause or a key.</summary>
    private sealed class CarelessHabits : IHabits
    {
        private const int MaxAttempts = 8;

        public async Task SendAsync(HttpClient http, Func<HttpRequestMessage> create)
        {
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                try
                {
                    using var request = create();
                    using var response = await http.SendAsync(request);
                    if (response.IsSuccessStatusCode)
                    {
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                    // Try again at once.
                }
            }
        }
    }
}

using Gadbad.Api;
using Gadbad.Storage;
using Gadbad.Traffic;

namespace Gadbad;

/// <summary>Command line options, such as <c>--target https://localhost:7241 --no-open true</c>.</summary>
public sealed record Options
{
    public int Port { get; init; } = 4100;

    public int ProxyPort { get; init; } = 4200;

    public int DemoPort { get; init; } = 4300;

    public string? Target { get; init; }

    public string Data { get; init; } = DataFolder.DefaultPath();

    public bool NoOpen { get; init; }

    /// <summary>How many requests are remembered.</summary>
    public int MaxTraffic { get; init; } = TrafficLog.DefaultCapacity;

    public Addresses Addresses => new($"http://localhost:{Port}", $"http://localhost:{ProxyPort}", $"http://localhost:{DemoPort}");

    public static Options Parse(string[] args)
    {
        // Lets --no-open stand on its own.
        var normalised = args.Select(a => a == "--no-open" ? "--no-open=true" : a).ToArray();
        var switches = new Dictionary<string, string>
        {
            ["--proxy-port"] = nameof(ProxyPort),
            ["--demo-port"] = nameof(DemoPort),
            ["--no-open"] = nameof(NoOpen),
        };
        return new ConfigurationBuilder().AddCommandLine(normalised, switches).Build().Get<Options>() ?? new Options();
    }
}

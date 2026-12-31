using System.Net;
using System.Net.Sockets;
using Gadbad.Api;
using Gadbad.Coping;
using Gadbad.Faults;
using Gadbad.Storage;
using Gadbad.Traffic;

namespace Gadbad.Run;

/// <summary>
/// <c>gadbad run</c>: puts a command, usually a test suite, behind the proxy once per scene, and fails when the
/// app coped badly. Nothing of the user's own Gadbad is changed, so it can run beside it and in a build.
/// </summary>
public static class RunCommand
{
    public const int Passed = 0;
    public const int CopedBadly = 1;
    public const int NotUnderstood = 2;
    public const int Interrupted = 130;

    private const int MaxTraffic = 10_000;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ExitTolerance = TimeSpan.FromMilliseconds(250);

    /// <summary>Starts a command with some environment variables, and returns its exit code.</summary>
    public delegate Task<int> CommandRunner(
        IReadOnlyList<string> command, IReadOnlyDictionary<string, string> variables, CancellationToken cancellation);

    public static async Task<int> ExecuteAsync(
        IReadOnlyList<string> args, TextWriter output, TextWriter errors, CommandRunner? runner = null)
    {
        try
        {
            var options = RunOptions.Parse(args);
            return await ExecuteAsync(options, output, runner ?? ChildCommand.RunAsync);
        }
        catch (ArgumentException error)
        {
            await errors.WriteLineAsync($"{error.Message}\n\n{RunOptions.Usage}");
            return NotUnderstood;
        }
        catch (OperationCanceledException)
        {
            return Interrupted;
        }
    }

    private static async Task<int> ExecuteAsync(RunOptions options, TextWriter output, CommandRunner runner)
    {
        var scenes = ChooseScenes(options);
        var scratch = Directory.CreateTempSubdirectory("gadbad-run-").FullName;
        try
        {
            await using var app = GadbadApp.Build(HostOptions(options, scratch));
            await app.StartAsync();
            var stopping = app.Lifetime.ApplicationStopping;

            var results = new List<SceneResult>();
            foreach (var scene in scenes)
            {
                await output.WriteLineAsync($"\nGadbad: {scene.Name}. {scene.Description}\n");
                results.Add(await PlayAsync(app.Services, scene, options, runner, stopping));
            }

            await app.StopAsync();
            await output.WriteLineAsync($"\n{RunReport.ForConsole(results)}");
            await SaveReportAsync(RunReport.ForMarkdown(results), options.ReportFile);
            return ExitCode(results, options.FailOn);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static async Task<SceneResult> PlayAsync(
        IServiceProvider services, Scene scene, RunOptions options, CommandRunner runner, CancellationToken stopping)
    {
        var traffic = services.GetRequiredService<TrafficLog>();
        var planner = services.GetRequiredService<FaultPlanner>();
        var settings = services.GetRequiredService<SettingsStore>();
        var proxy = services.GetRequiredService<Addresses>().Proxy;

        traffic.Clear();
        planner.ResetHits();
        var rules = settings.Update(s => s with { FaultsOn = true, Rules = DashboardApi.WithIds(scene.Rules) }).Rules;

        var variables = options.Variables.Distinct().ToDictionary(name => name, _ => proxy);
        var exitCode = await runner(options.Command, variables, stopping);
        var seen = await SettledTrafficAsync(traffic, DateTimeOffset.UtcNow, stopping);

        var hits = planner.Hits();
        // The command is over, so whoever has not tried again by now never will.
        var judgedAt = DateTimeOffset.UtcNow + CopingAnalyst.RetryWindow;
        return new SceneResult(
            scene.Name,
            exitCode,
            seen.Count,
            [.. rules.Select(rule => new RuleUse(rule, hits.GetValueOrDefault(rule.Id)))],
            CopingAnalyst.FindIncidents(seen, judgedAt));
    }

    /// <summary>
    /// Waits for the last requests to be written down. Those that were cut short because the command ended are
    /// left out: that is not a client losing its patience.
    /// </summary>
    private static async Task<IReadOnlyList<Exchange>> SettledTrafficAsync(TrafficLog traffic, DateTimeOffset exitedAt, CancellationToken stopping)
    {
        var deadline = exitedAt + SettleTime;
        while (DateTimeOffset.UtcNow < deadline && traffic.All().Any(e => e.Outcome == Outcome.Pending))
        {
            await Task.Delay(20, stopping);
        }

        return [.. traffic.All().Where(e => CopingAnalyst.IsRelevant(e) && !EndedWithTheCommand(e))];

        bool EndedWithTheCommand(Exchange exchange) =>
            exchange.Outcome == Outcome.Pending
            || (exchange.Outcome == Outcome.ClientGone && exchange.StartedAt.AddMilliseconds(exchange.FinishedMs ?? 0) > exitedAt - ExitTolerance);
    }

    private static int ExitCode(List<SceneResult> results, Verdict? failOn)
    {
        if (results.Find(r => r.CommandExitCode != 0) is { } failed)
        {
            return failed.CommandExitCode;
        }

        // A run that never reached the proxy proves nothing, and would otherwise look like a pass.
        var copedBadly = results.Exists(r => r.Requests == 0 || (failOn is { } limit && r.Incidents.Any(i => i.Verdict >= limit)));
        return copedBadly ? CopedBadly : Passed;
    }

    private static List<Scene> ChooseScenes(RunOptions options)
    {
        var known = new Lazy<IReadOnlyList<Scene>>(() =>
            [.. new DataFolder(options.Data, Microsoft.Extensions.Logging.Abstractions.NullLogger<DataFolder>.Instance).LoadSettings()?.Scenes ?? [], .. Scenes.All]);

        var chosen = options.Scenes.SelectMany(name => name == "all" ? Scenes.All : [Find(name)]).ToList();
        if (options.RulesFile is { } file)
        {
            var rules = FaultRuleFile.Read(file);
            chosen.Add(new Scene("file", Path.GetFileName(file), string.Join(", ", rules.Select(r => r.Name)), rules));
        }

        return chosen;

        Scene Find(string name) =>
            known.Value.FirstOrDefault(s => s.Id == name || s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"There is no scene \"{name}\". There are: {string.Join(", ", known.Value.Select(s => s.IsOwn ? s.Name : s.Id))}.");
    }

    private static Options HostOptions(RunOptions options, string scratch)
    {
        var free = FreePorts(3);
        return new Options
        {
            Port = free[0],
            ProxyPort = options.ProxyPort ?? free[1],
            DemoPort = free[2],
            Target = options.Target,
            Data = scratch,
            NoOpen = true,
            MaxTraffic = MaxTraffic,
        };
    }

    private static int[] FreePorts(int count)
    {
        // All are held at once, so that no port is handed out twice.
        var listeners = Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToList();
        listeners.ForEach(listener => listener.Start());
        var ports = listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
        listeners.ForEach(listener => listener.Dispose());
        return ports;
    }

    /// <summary>GitHub shows whatever a step appends to its summary file on the page of the build.</summary>
    private static async Task SaveReportAsync(string report, string? file)
    {
        if (file is not null)
        {
            await File.WriteAllTextAsync(file, report);
        }

        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
        {
            await File.AppendAllTextAsync(summary, report);
        }
    }
}

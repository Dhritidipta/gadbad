using Gadbad.Coping;
using Gadbad.Storage;

namespace Gadbad.Run;

/// <summary>What <c>gadbad run</c> was asked to do: which faults, against which API, around which command.</summary>
public sealed record RunOptions
{
    public const string Usage = """
        Usage: dotnet Gadbad.dll run --target <address> (--scene <name> | --rules <file>) [options] -- <command>

          --target <address>   Your API, for example https://localhost:7241
          --scene <name>       A scene to run the command against. Repeat it to try several, or say "all"
          --rules <file>       Faults from a file that the dashboard saved
          --env <name>         An environment variable of your app that should hold the proxy's address.
                               GADBAD_URL always does
          --proxy-port <port>  A fixed port for the proxy. Without it, any free one is used
          --fail-on <verdict>  bad (the default), shaky, or never
          --report <file>      Write the report as Markdown
        """;

    /// <summary>Set for the command in every run, besides the names given with --env.</summary>
    public const string AddressVariable = "GADBAD_URL";

    public string Target { get; init; } = "";

    public IReadOnlyList<string> Scenes { get; init; } = [];

    public string? RulesFile { get; init; }

    public IReadOnlyList<string> Variables { get; init; } = [AddressVariable];

    public int? ProxyPort { get; init; }

    /// <summary>The mildest verdict that fails the run. Null when none does.</summary>
    public Verdict? FailOn { get; init; } = Verdict.Bad;

    public string? ReportFile { get; init; }

    /// <summary>Where the user's own scenes are kept.</summary>
    public string Data { get; init; } = DataFolder.DefaultPath();

    public IReadOnlyList<string> Command { get; init; } = [];

    /// <exception cref="ArgumentException">Something is missing or not understood. The message says what.</exception>
    public static RunOptions Parse(IReadOnlyList<string> args)
    {
        var options = new RunOptions();
        var i = 0;
        for (; i < args.Count && args[i] != "--"; i++)
        {
            var (name, inlineValue) = Split(args[i]);
            var value = inlineValue ?? (i + 1 < args.Count && args[i + 1] != "--" ? args[++i] : throw new ArgumentException($"{name} needs a value."));
            options = options.With(name, value);
        }

        options = options with { Command = [.. args.Skip(i + 1)] };
        return options switch
        {
            { Target: "" } => throw new ArgumentException("Say where your API is, with --target."),
            { Scenes: [], RulesFile: null } => throw new ArgumentException("Choose what goes wrong, with --scene or --rules."),
            { Command: [] } => throw new ArgumentException("Put the command to run at the end, after --"),
            _ => options,
        };
    }

    private RunOptions With(string name, string value) => name switch
    {
        "--target" => this with { Target = value },
        "--scene" => this with { Scenes = [.. Scenes, value] },
        "--rules" => this with { RulesFile = value },
        "--env" => this with { Variables = [.. Variables, value] },
        "--report" => this with { ReportFile = value },
        "--data" => this with { Data = value },
        "--proxy-port" => this with
        {
            ProxyPort = int.TryParse(value, out var port) && port is > 0 and <= 65535
                ? port : throw new ArgumentException($"{value} is not a port."),
        },
        "--fail-on" => this with
        {
            FailOn = value.ToLowerInvariant() switch
            {
                "bad" => Verdict.Bad,
                "shaky" => Verdict.Shaky,
                "never" => null,
                _ => throw new ArgumentException("--fail-on takes bad, shaky or never."),
            },
        },
        _ => throw new ArgumentException($"There is no option {name}. Is the -- before your command missing?"),
    };

    private static (string Name, string? Value) Split(string arg) =>
        arg.StartsWith("--", StringComparison.Ordinal) && arg.IndexOf('=') is > 0 and var at ? (arg[..at], arg[(at + 1)..]) : (arg, null);
}

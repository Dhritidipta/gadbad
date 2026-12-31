using System.Text;
using Gadbad.Run;

namespace Gadbad.Tests;

/// <summary>Runs the whole command. In place of a separate program, a few lines here play the app under test.</summary>
public sealed class RunCommandTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _errors = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("gadbad-run-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Passes_when_the_app_waits_and_tries_again()
    {
        await using var host = await GadbadHost.StartAsync();

        var code = await RunAsync(host, OneRefusal("\"retryAfterSeconds\": 1"), async client =>
        {
            await client.GetAsync("/items");
            await Task.Delay(1100);
            await client.GetAsync("/items");
        });

        Assert.Equal(RunCommand.Passed, code);
        Assert.Contains("1 good, 0 shaky, 0 bad", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_when_the_app_hammers_a_struggling_API_and_says_so_in_the_report()
    {
        await using var host = await GadbadHost.StartAsync();
        var report = Path.Combine(_folder, "report.md");

        var code = await RunAsync(host, OneRefusal(), async client =>
        {
            await client.GetAsync("/items");
            await client.GetAsync("/items");
        }, "--report", report);

        Assert.Equal(RunCommand.CopedBadly, code);
        Assert.Contains("A struggling API needs a pause", await File.ReadAllTextAsync(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Judges_at_once_an_app_that_never_tried_again()
    {
        await using var host = await GadbadHost.StartAsync();

        var code = await RunAsync(host, OneRefusal(), client => client.GetAsync("/items"), "--fail-on", "shaky");

        Assert.Equal(RunCommand.CopedBadly, code);
        Assert.Contains("Never tried again", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Does_not_pass_when_nothing_came_through_the_proxy()
    {
        await using var host = await GadbadHost.StartAsync();

        var code = await RunAsync(host, OneRefusal(), _ => Task.CompletedTask);

        Assert.Equal(RunCommand.CopedBadly, code);
        Assert.Contains("No request came through the proxy", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_that_ends_mid_request_did_not_give_up()
    {
        await using var host = await GadbadHost.StartAsync();
        var slow = """[{ "path": "/items", "fault": { "kind": "delay", "delayMs": 20000 } }]""";

        var code = await RunAsync(host, slow, async client =>
        {
            await client.GetAsync("/other");
            _ = client.GetAsync("/items");
            await Task.Delay(300);
        }, "--fail-on", "shaky");

        Assert.Equal(RunCommand.Passed, code);
    }

    [Fact]
    public async Task Plays_each_scene_and_passes_on_the_exit_code_of_the_command()
    {
        await using var host = await GadbadHost.StartAsync();
        var runs = 0;

        var code = await RunCommand.ExecuteAsync(
            ["--target", host.ApiUrl, "--scene", "deploy", "--scene", "Rate limited", "--", "app"], _output, _errors,
            (_, _, _) => Task.FromResult(++runs == 2 ? 7 : 0));

        Assert.Equal(2, runs);
        Assert.Equal(7, code);
    }

    [Theory]
    [InlineData("""[{ "chnace": 50 }]""", "chnace")]
    [InlineData("""[{ "name": "Often", "chance": 500 }]""", "\"Often\": Use a chance from 1 to 100")]
    [InlineData("[]", "no faults")]
    public async Task Explains_what_is_wrong_with_a_file_of_faults(string rules, string expected)
    {
        await using var host = await GadbadHost.StartAsync();

        var code = await RunAsync(host, rules, _ => Task.CompletedTask);

        Assert.Equal(RunCommand.NotUnderstood, code);
        Assert.Contains(expected, _errors.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starts_a_real_command_with_its_arguments_and_variables()
    {
        Assert.Equal(0, await ChildCommand.RunAsync(["dotnet", "--version"], new Dictionary<string, string>(), default));
        await Assert.ThrowsAsync<ArgumentException>(() => ChildCommand.RunAsync(["no-such-program"], new Dictionary<string, string>(), default));
    }

    [Fact]
    public void Finds_the_scripts_that_Windows_would_not_start_by_name()
    {
        var script = Path.Combine("tools", "npm.cmd");

        Assert.Equal(script, ChildCommand.FindScript("npm", $"other{Path.PathSeparator}tools", script.Equals));
        Assert.Null(ChildCommand.FindScript("npm.cmd", "tools", _ => true));
        Assert.Null(ChildCommand.FindScript("./npm", "tools", _ => true));
    }

    private static string OneRefusal(string more = "\"jitterMs\": 0") =>
        $$"""[{ "name": "Busy", "path": "/items", "maxHits": 1, "fault": { "kind": "status", "statusCode": 503, {{more}} } }]""";

    private async Task<int> RunAsync(GadbadHost host, string rules, Func<HttpClient, Task> app, params string[] more)
    {
        var file = Path.Combine(_folder, "faults.json");
        await File.WriteAllTextAsync(file, rules, Encoding.UTF8);
        return await RunCommand.ExecuteAsync(
            ["--target", host.ApiUrl, "--rules", file, .. more, "--", "app"], _output, _errors,
            async (_, variables, _) =>
            {
                using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(variables[RunOptions.AddressVariable]) };
                await app(client);
                return 0;
            });
    }
}

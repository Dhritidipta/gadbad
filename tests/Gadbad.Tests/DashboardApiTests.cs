using System.Net;
using System.Net.Http.Json;
using System.Text;
using Gadbad.Api;
using Gadbad.Coping;
using Gadbad.Faults;
using Gadbad.Traffic;

namespace Gadbad.Tests;

public class DashboardApiTests
{
    [Fact]
    public async Task Refuses_changes_without_the_guard_header()
    {
        await using var host = await GadbadHost.StartAsync();
        host.Dashboard.DefaultRequestHeaders.Remove(DashboardApi.GuardHeader);

        using var response = await host.Dashboard.PostAsync("/api/scenes/deploy", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Refuses_other_host_names()
    {
        await using var host = await GadbadHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/traffic");
        request.Headers.Host = $"evil.example:{new Uri(host.Addresses.Dashboard).Port}";

        using var response = await host.Dashboard.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Is_not_reachable_through_the_demo_port()
    {
        await using var host = await GadbadHost.StartAsync();

        using var response = await host.Client.GetAsync(host.Addresses.Demo + "/api/state");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Writes_the_report_as_Markdown()
    {
        await using var host = await GadbadHost.StartAsync(
            new FaultRule { Id = "a", Name = "Busy *now*", Path = "/items", MaxHits = 1, Fault = new() { Kind = FaultKind.Status } });
        await host.Client.GetAsync("/items");
        await host.Client.GetAsync("/items");
        await host.LatestAsync();

        var report = await host.Dashboard.GetStringAsync("/api/report");

        Assert.Contains(@"- Busy \*now\*: 100% of any method `/items`, struck 1 time", report, StringComparison.Ordinal);
        Assert.Contains("`GET /items` (unnamed client, 2 attempts in", report, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("localhost:5000")]
    [InlineData("ftp://localhost")]
    [InlineData("not an address")]
    [InlineData("http://localhost?x=1")]
    public async Task Refuses_a_target_that_makes_no_sense(string url)
    {
        await using var host = await GadbadHost.StartAsync();

        using var response = await host.Dashboard.PutAsJsonAsync("/api/target", new TargetChange(url));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Refuses_to_proxy_to_itself()
    {
        await using var host = await GadbadHost.StartAsync();

        using var response = await host.Dashboard.PutAsJsonAsync("/api/target", new TargetChange(host.Addresses.Proxy));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Adds_changes_and_deletes_a_rule()
    {
        await using var host = await GadbadHost.StartAsync();

        using var added = await host.Dashboard.PostAsJsonAsync("/api/rules", new FaultRule { Name = "Slow", Method = "get" }, GadbadHost.Json);
        var rule = await added.Content.ReadFromJsonAsync<FaultRule>(GadbadHost.Json);
        Assert.Equal("GET", rule!.Method);

        using var bad = await host.Dashboard.PutAsJsonAsync($"/api/rules/{rule.Id}", rule with { Chance = 400 }, GadbadHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        using var missing = await host.Dashboard.PutAsJsonAsync("/api/rules/none", rule, GadbadHost.Json);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var deleted = await host.Dashboard.DeleteAsync($"/api/rules/{rule.Id}");
        var state = await host.Dashboard.GetFromJsonAsync<StateView>("/api/state", GadbadHost.Json);
        Assert.Empty(state!.Rules);
    }

    [Fact]
    public async Task Refuses_a_rule_with_null_where_a_value_belongs()
    {
        await using var host = await GadbadHost.StartAsync();

        using var response = await host.Dashboard.PostAsJsonAsync("/api/rules", new { path = (string?)null });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Hides_secrets_and_sends_a_request_again()
    {
        await using var host = await GadbadHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/echo");
        request.Headers.Add("Authorization", "Bearer secret-token");
        request.Content = new StringContent("""{"a":1}""", Encoding.UTF8, "application/json");
        using var sent = await host.Client.SendAsync(request);
        var first = await host.LatestAsync();

        var shown = await host.Dashboard.GetStringAsync($"/api/traffic/{first.Id}");
        Assert.DoesNotContain("secret-token", shown, StringComparison.Ordinal);

        using var again = await host.Dashboard.PostAsync($"/api/traffic/{first.Id}/resend", null);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        var second = await host.LatestAsync();
        Assert.Equal(first.Id + 1, second.Id);
        Assert.Equal(first.BodyHash, second.BodyHash);
    }

    [Fact]
    public async Task Keeps_plays_and_deletes_a_scene_of_your_own()
    {
        await using var host = await GadbadHost.StartAsync(new FaultRule { Name = "Slow till" }, new FaultRule { Name = "Lost bill" });

        using var nameless = await host.Dashboard.PostAsJsonAsync("/api/scenes", new NewScene("  "));
        Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);
        using var first = await host.Dashboard.PostAsJsonAsync("/api/scenes", new NewScene("Rush"));
        using var second = await host.Dashboard.PostAsJsonAsync("/api/scenes", new NewScene("rush "));
        var kept = await second.Content.ReadFromJsonAsync<Scene>(GadbadHost.Json);
        await host.Dashboard.PutAsJsonAsync("/api/rules", Array.Empty<FaultRule>(), GadbadHost.Json);
        await host.RestartAsync();

        using var played = await host.Dashboard.PostAsync($"/api/scenes/{kept!.Id}", null);
        var state = await host.Dashboard.GetFromJsonAsync<StateView>("/api/state", GadbadHost.Json);
        Assert.Equal(["Slow till", "Lost bill"], state!.Rules.Select(r => r.Rule.Name));
        Assert.Equal(["rush"], state.Scenes.Where(s => s.IsOwn).Select(s => s.Name));

        using var deleted = await host.Dashboard.DeleteAsync($"/api/scenes/{kept.Id}");
        state = await host.Dashboard.GetFromJsonAsync<StateView>("/api/state", GadbadHost.Json);
        Assert.DoesNotContain(state!.Scenes, s => s.IsOwn);
    }

    [Fact]
    public async Task Reports_how_a_client_coped()
    {
        await using var host = await GadbadHost.StartAsync(
            new FaultRule { MaxHits = 1, Fault = new() { Kind = FaultKind.Status, StatusCode = 503, RetryAfterSeconds = 30 } });

        using (await host.Client.GetAsync("/dish"))
        using (await host.Client.GetAsync("/dish"))
        {
        }

        await host.LatestAsync();
        var incident = Assert.Single((await host.Dashboard.GetFromJsonAsync<List<Incident>>("/api/coping", GadbadHost.Json))!);
        Assert.Equal(Verdict.Bad, incident.Verdict);
        Assert.Equal([Outcome.Refused, Outcome.Passed], incident.Attempts.Select(a => a.Outcome));
    }
}

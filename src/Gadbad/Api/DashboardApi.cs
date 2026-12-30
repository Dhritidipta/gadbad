using Gadbad.Coping;
using Gadbad.Demo;
using Gadbad.Faults;
using Gadbad.Proxy;
using Gadbad.Storage;
using Gadbad.Tape;
using Gadbad.Traffic;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Gadbad.Api;

/// <summary>The API behind the dashboard. Tests and scripts can use it too.</summary>
public static class DashboardApi
{
    /// <summary>Every change must carry this header. Other websites can't send it here, so they can't change anything.</summary>
    public const string GuardHeader = "X-Gadbad-Client";

    private const int MaxSceneName = 60;

    public static void Map(IEndpointRouteBuilder routes, int port)
    {
        var api = routes.MapGroup("/api").RequireHost($"*:{port}").AddEndpointFilter(RequireGuardHeader);

        api.MapGet("/events", (EventStream events, CancellationToken cancellation) =>
            TypedResults.ServerSentEvents(events.Listen(cancellation)));

        api.MapGet("/state", ReadState);
        api.MapPut("/target", ChangeTarget);
        api.MapPut("/mode", (ModeChange change, SettingsStore settings) => settings.Update(s => s with { Mode = change.Mode }).Mode);
        api.MapPut("/faults", (FaultSwitch change, SettingsStore settings) => settings.Update(s => s with { FaultsOn = change.On }).FaultsOn);

        api.MapPut("/rules", ReplaceAllRules);
        api.MapPost("/rules", AddRule);
        api.MapPut("/rules/{id}", ReplaceRule);
        api.MapDelete("/rules/{id}", DeleteRule);
        api.MapPost("/rules/{id}/reset", ResetRule);
        api.MapPost("/scenes", KeepScene);
        api.MapPost("/scenes/{id}", PlayScene);
        api.MapDelete("/scenes/{id}", (string id, SettingsStore settings) =>
        {
            settings.Update(s => s with { Scenes = [.. s.Scenes.Where(scene => scene.Id != id)] });
        });

        api.MapGet("/traffic", (TrafficLog traffic) => traffic.All());
        api.MapDelete("/traffic", (TrafficLog traffic) => traffic.Clear());
        api.MapGet("/traffic/{id:long}", ReadExchange);
        api.MapPost("/traffic/{id:long}/resend", ResendAsync);

        api.MapGet("/coping", (TrafficLog traffic, TimeProvider clock) => CopingAnalyst.FindIncidents(traffic.All(), clock.GetUtcNow()));

        api.MapGet("/report", (TrafficLog traffic, SettingsStore settings, FaultPlanner planner, TimeProvider clock) =>
        {
            var hits = planner.Hits();
            return TypedResults.Text(
                CopingReport.Write(
                    CopingAnalyst.FindIncidents(traffic.All(), clock.GetUtcNow()),
                    settings.Current.Rules.Select(rule => new RuleUse(rule, hits.GetValueOrDefault(rule.Id)))),
                "text/markdown");
        });

        api.MapGet("/coverage", (TrafficLog traffic, TimeProvider clock) => CoverageMap.Draw(traffic.All(), clock.GetUtcNow()));

        api.MapDelete("/tape", (TapeRecorder tape, EventStream events) =>
        {
            tape.Clear();
            events.Publish("settings", new { });
        });

        api.MapPost("/sample", (SampleClients clients) => clients.Start());
        api.MapDelete("/sample", (SampleClients clients) => clients.Stop());
    }

    private static async ValueTask<object?> RequireGuardHeader(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        return HttpMethods.IsGet(request.Method) || request.Headers.ContainsKey(GuardHeader)
            ? await next(context)
            : TypedResults.Problem($"Send the header {GuardHeader} with every change.", statusCode: StatusCodes.Status403Forbidden);
    }

    private static StateView ReadState(SettingsStore settings, FaultPlanner planner, TapeRecorder tape, SampleClients clients, Addresses addresses)
    {
        var current = settings.Current;
        var hits = planner.Hits();
        return new StateView(
            addresses.Proxy,
            Display(current.Target),
            Display(current.Target) == addresses.Demo,
            addresses.Demo,
            current.Mode,
            current.FaultsOn,
            [.. current.Rules.Select(r => new RuleView(r, hits.GetValueOrDefault(r.Id)))],
            tape.Count,
            clients.IsRunning,
            [.. current.Scenes, .. Scenes.All]);
    }

    private static Results<Ok<string>, ValidationProblem> ChangeTarget(TargetChange change, SettingsStore settings, Addresses addresses)
    {
        if (!TargetAddress.TryParse(change.Url, addresses, out var target, out var problem))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = [problem] });
        }

        settings.Update(s => s with { Target = target });
        return TypedResults.Ok(Display(target));
    }

    /// <summary>Sets every rule at once. The dashboard uses it to undo, and test suites can use it to set up a case.</summary>
    private static Results<Ok<IReadOnlyList<FaultRule>>, ValidationProblem> ReplaceAllRules(List<FaultRule> rules, SettingsStore settings)
    {
        var tidy = rules.Select(r => r.Tidied() with { Id = r.Id.Length > 0 ? r.Id : NewId() }).ToList();
        if (tidy.Select(FaultRuleValidator.Validate).FirstOrDefault(e => e.Count > 0) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (tidy.DistinctBy(r => r.Id).Count() != tidy.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["Each rule needs its own id."] });
        }

        return TypedResults.Ok(settings.Update(s => s with { Rules = tidy }).Rules);
    }

    private static Results<Ok<FaultRule>, ValidationProblem> AddRule(FaultRule rule, SettingsStore settings)
    {
        rule = rule.Tidied() with { Id = NewId() };
        if (FaultRuleValidator.Validate(rule) is { Count: > 0 } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        settings.Update(s => s with { Rules = [.. s.Rules, rule] });
        return TypedResults.Ok(rule);
    }

    private static Results<Ok<FaultRule>, NotFound, ValidationProblem> ReplaceRule(string id, FaultRule rule, SettingsStore settings)
    {
        rule = rule.Tidied() with { Id = id };
        if (FaultRuleValidator.Validate(rule) is { Count: > 0 } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (settings.Current.Rules.All(r => r.Id != id))
        {
            return TypedResults.NotFound();
        }

        settings.Update(s => s with { Rules = [.. s.Rules.Select(r => r.Id == id ? rule : r)] });
        return TypedResults.Ok(rule);
    }

    private static void DeleteRule(string id, SettingsStore settings, FaultPlanner planner)
    {
        settings.Update(s => s with { Rules = [.. s.Rules.Where(r => r.Id != id)] });
        planner.ResetHits(id);
    }

    private static void ResetRule(string id, FaultPlanner planner, EventStream events)
    {
        planner.ResetHits(id);
        events.Publish("settings", new { });
    }

    /// <summary>Keeps the current rules under a name. A scene of the same name is replaced.</summary>
    private static Results<Ok<Scene>, ValidationProblem> KeepScene(NewScene request, SettingsStore settings)
    {
        var name = request.Name.Trim();
        var rules = settings.Current.Rules;
        if (name.Length is 0 or > MaxSceneName)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"Give the scene a name of up to {MaxSceneName} characters."] });
        }

        if (rules.Count == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rules"] = ["Add a fault first. A scene keeps the faults you have."] });
        }

        var scene = new Scene(NewId(), name, string.Join(", ", rules.Select(r => r.Name)), rules) { IsOwn = true };
        settings.Update(s => s with
        {
            Scenes = [.. s.Scenes.Where(old => !old.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), scene],
        });
        return TypedResults.Ok(scene);
    }

    /// <summary>A scene replaces the rules, so that what happens is what the scene describes.</summary>
    private static Results<Ok, NotFound> PlayScene(string id, SettingsStore settings, FaultPlanner planner)
    {
        if (settings.Current.Scenes.Concat(Scenes.All).FirstOrDefault(s => s.Id == id) is not { } scene)
        {
            return TypedResults.NotFound();
        }

        planner.ResetHits();
        settings.Update(s => s with { FaultsOn = true, Rules = WithIds(scene.Rules) });
        return TypedResults.Ok();
    }

    private static Results<Ok<ExchangeView>, NotFound> ReadExchange(long id, TrafficLog traffic, Addresses addresses)
    {
        if (traffic.Find(id) is not var (exchange, detail))
        {
            return TypedResults.NotFound();
        }

        var shown = detail with
        {
            RequestHeaders = HeaderRules.HideSecrets(detail.RequestHeaders),
            ResponseHeaders = HeaderRules.HideSecrets(detail.ResponseHeaders),
        };
        return TypedResults.Ok(new ExchangeView(exchange, shown, SnippetWriter.Write(exchange, detail, addresses.Proxy), CanResend(detail)));
    }

    private static async Task<Results<Accepted, NotFound, Conflict<string>>> ResendAsync(
        long id, TrafficLog traffic, Resender resender, CancellationToken cancellation)
    {
        if (traffic.Find(id) is not var (exchange, detail))
        {
            return TypedResults.NotFound();
        }

        if (!CanResend(detail))
        {
            return TypedResults.Conflict("Only part of this body was kept, so it can't be sent again.");
        }

        await resender.SendAsync(exchange, detail, cancellation);
        return TypedResults.Accepted((string?)null);
    }

    private static bool CanResend(ExchangeDetail detail) =>
        detail.RequestBody.Length == 0 || detail.RequestBody is { Text: not null, Truncated: false };

    public static IReadOnlyList<FaultRule> WithIds(IEnumerable<FaultRule> rules) => [.. rules.Select(r => r with { Id = NewId() })];

    private static string NewId() => Guid.NewGuid().ToString("N")[..8];

    private static string Display(Uri target) => target.ToString().TrimEnd('/');
}

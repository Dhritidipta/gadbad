using Gadbad.Faults;
using Gadbad.Storage;
using Gadbad.Traffic;

namespace Gadbad.Api;

/// <summary>The addresses that Gadbad listens on.</summary>
public sealed record Addresses(string Dashboard, string Proxy, string Demo);

public sealed record StateView(
    string ProxyUrl,
    string Target,
    bool IsDemo,
    string DemoUrl,
    ProxyMode Mode,
    bool FaultsOn,
    IReadOnlyList<RuleView> Rules,
    int TapeCount,
    bool SampleRunning,
    IReadOnlyList<Scene> Scenes);

public sealed record RuleView(FaultRule Rule, int Hits);

public sealed record ExchangeView(Exchange Exchange, ExchangeDetail Detail, Snippets Snippets, bool CanResend);

public sealed record TargetChange(string Url);

public sealed record ModeChange(ProxyMode Mode);

public sealed record FaultSwitch(bool On);

public sealed record NewScene(string Name);

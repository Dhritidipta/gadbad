using Gadbad.Api;
using Gadbad.Traffic;

namespace Gadbad.Tests;

public class SnippetWriterTests
{
    private static readonly Snippets Snippets = SnippetWriter.Write(
        new Exchange { Method = "POST", Path = "/orders", Query = "?a=1" },
        new ExchangeDetail
        {
            RequestHeaders =
            [
                KeyValuePair.Create("Content-Type", "application/json"),
                KeyValuePair.Create("Authorization", "Bearer secret-token"),
                KeyValuePair.Create("Host", "localhost:4200"),
            ],
            RequestBody = new CapturedBody("""{"note":"it's \"hot\""}""", 24, false),
        },
        "http://localhost:4200");

    private static Snippets Write(string method, string body) => SnippetWriter.Write(
        new Exchange { Method = method, Path = "/" },
        new ExchangeDetail { RequestBody = new CapturedBody(body, body.Length, false) },
        "http://localhost:4200");

    [Fact]
    public void Never_includes_secrets() =>
        Assert.DoesNotContain("secret-token", Snippets.Curl + Snippets.PowerShell + Snippets.CSharp, StringComparison.Ordinal);

    [Fact]
    public void Quotes_for_a_posix_shell() =>
        Assert.Contains("""--data-raw '{"note":"it'\''s \"hot\""}'""", Snippets.Curl, StringComparison.Ordinal);

    [Fact]
    public void Quotes_for_powershell() =>
        Assert.Contains("""-Body '{"note":"it''s \"hot\""}'""", Snippets.PowerShell, StringComparison.Ordinal);

    [Fact]
    public void A_curly_quote_cannot_end_a_powershell_string() =>
        Assert.Contains("-Body 'it\u2019\u2019s; calc'", Write("POST", "it\u2019s; calc").PowerShell, StringComparison.Ordinal);

    [Fact]
    public void An_odd_method_cannot_become_a_command()
    {
        var snippets = Write("X&calc&", "");
        Assert.StartsWith("curl -X 'X&calc&' ", snippets.Curl, StringComparison.Ordinal);
        Assert.StartsWith("Invoke-RestMethod -CustomMethod 'X&calc&' ", snippets.PowerShell, StringComparison.Ordinal);
    }

    [Fact]
    public void Quotes_for_csharp()
    {
        Assert.Contains("""""new StringContent(@"{""note"":""it's \""hot\""""}")""""", Snippets.CSharp, StringComparison.Ordinal);
        Assert.Contains("http://localhost:4200/orders?a=1", Snippets.CSharp, StringComparison.Ordinal);
    }
}

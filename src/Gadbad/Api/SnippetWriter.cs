using System.Text;
using System.Text.RegularExpressions;
using Gadbad.Proxy;
using Gadbad.Traffic;

namespace Gadbad.Api;

public sealed record Snippets(string Curl, string PowerShell, string CSharp);

/// <summary>Writes a captured request as code that sends it again. Secrets in headers are left out.</summary>
public static class SnippetWriter
{
    private static readonly string[] Automatic =
        ["Host", "Content-Length", "Connection", "Accept-Encoding", "User-Agent", "Origin", "Referer", "traceparent", "Transfer-Encoding"];

    public static Snippets Write(Exchange exchange, ExchangeDetail detail, string proxyUrl)
    {
        var url = proxyUrl + exchange.Path + exchange.Query;
        var body = detail.RequestBody.Truncated ? null : detail.RequestBody.Text;
        var headers = HeaderRules.HideSecrets(HeaderRules.Without(detail.RequestHeaders, Automatic))
            .Where(h => !h.Key.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new Snippets(
            Curl(exchange.Method, url, headers, body),
            PowerShell(exchange.Method, url, headers, body),
            CSharp(exchange.Method, url, headers, body));
    }

    /// <summary>HTTP allows characters such as <c>&amp;</c> in a method, and those mean something to a shell.</summary>
    private static bool IsPlain(string method) => method.All(char.IsAsciiLetter);

    private static string Curl(string method, string url, List<KeyValuePair<string, string>> headers, string? body)
    {
        var lines = new List<string> { $"curl -X {(IsPlain(method) ? method : Quote(method))} {Quote(url)}" };
        lines.AddRange(headers.Select(h => $"  -H {Quote($"{h.Key}: {h.Value}")}"));
        if (body is not null)
        {
            lines.Add($"  --data-raw {Quote(body)}");
        }

        return string.Join(" \\\n", lines);

        static string Quote(string text) => $"'{text.Replace("'", "'\\''")}'";
    }

    private static string PowerShell(string method, string url, List<KeyValuePair<string, string>> headers, string? body)
    {
        var script = new StringBuilder($"Invoke-RestMethod {(IsPlain(method) ? $"-Method {method}" : $"-CustomMethod {Quote(method)}")} -Uri {Quote(url)}");
        var others = headers.Where(h => h.Key != "Content-Type").ToList();
        if (others.Count > 0)
        {
            script.Append($" -Headers @{{ {string.Join("; ", others.Select(h => $"{Quote(h.Key)} = {Quote(h.Value)}"))} }}");
        }

        if (HeaderRules.Find(headers, "Content-Type") is { } contentType)
        {
            script.Append($" -ContentType {Quote(contentType)}");
        }

        if (body is not null)
        {
            script.Append($" -Body {Quote(body)}");
        }

        return script.ToString();

        // PowerShell also ends a string at a curly quote, so those are doubled too.
        static string Quote(string text) => $"'{Regex.Replace(text, "['\u2018-\u201B]", "$0$0")}'";
    }

    private static string CSharp(string method, string url, List<KeyValuePair<string, string>> headers, string? body)
    {
        var contentType = HeaderRules.Find(headers, "Content-Type");
        var code = new StringBuilder();
        code.AppendLine("using var http = new HttpClient();");
        code.AppendLine($"using var request = new HttpRequestMessage(HttpMethod.Parse(\"{method}\"), {Quote(url)});");

        foreach (var (name, value) in headers.Where(h => h.Key != "Content-Type"))
        {
            code.AppendLine($"request.Headers.TryAddWithoutValidation({Quote(name)}, {Quote(value)});");
        }

        if (body is not null)
        {
            code.AppendLine($"request.Content = new StringContent({Quote(body)});");
            if (contentType is not null)
            {
                code.AppendLine($"request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse({Quote(contentType)});");
            }
        }

        code.AppendLine("using var response = await http.SendAsync(request);");
        code.Append("Console.WriteLine(await response.Content.ReadAsStringAsync());");
        return code.ToString().ReplaceLineEndings("\n");

        // A verbatim string needs only its quotes doubled.
        static string Quote(string text) => $"@\"{text.Replace("\"", "\"\"")}\"";
    }
}

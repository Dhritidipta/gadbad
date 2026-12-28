using Gadbad.Tape;

namespace Gadbad.Proxy;

/// <summary>An answer on its way to the client, from the real API or from the tape.</summary>
public sealed class Answer : IDisposable
{
    private readonly IDisposable? _owner;

    private Answer(IDisposable? owner) => _owner = owner;

    public required int Status { get; init; }

    public required IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; }

    public required Stream Body { get; init; }

    public required long? Length { get; init; }

    public string? ContentType => HeaderRules.Find(Headers, "Content-Type");

    public bool IsCompressed => HeaderRules.Find(Headers, "Content-Encoding") is { } encoding && encoding != "identity";

    public static async Task<Answer> FromAsync(HttpResponseMessage response, CancellationToken cancellation) => new(response)
    {
        Status = (int)response.StatusCode,
        Headers = [.. HeaderRules.Flatten(response.Headers), .. HeaderRules.Flatten(response.Content.Headers)],
        Body = await response.Content.ReadAsStreamAsync(cancellation),
        Length = response.Content.Headers.ContentLength,
    };

    public static Answer From(TapeEntry entry) => new(null)
    {
        Status = entry.Status,
        Headers = entry.Headers,
        Body = new MemoryStream(entry.Body, writable: false),
        Length = entry.Body.Length,
    };

    public void Dispose()
    {
        Body.Dispose();
        _owner?.Dispose();
    }
}

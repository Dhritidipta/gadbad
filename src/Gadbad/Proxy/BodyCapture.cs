using System.Net.Http.Headers;
using System.Text;
using Gadbad.Traffic;

namespace Gadbad.Proxy;

/// <summary>Keeps a copy of a body as it streams past, up to a limit.</summary>
public sealed class BodyCapture(int limit)
{
    public const int PreviewBytes = 64 * 1024;

    private readonly MemoryStream _kept = new();

    public long Length { get; private set; }

    public bool Truncated => Length > _kept.Length;

    public void Add(ReadOnlySpan<byte> bytes)
    {
        Length += bytes.Length;
        var room = limit - (int)_kept.Length;
        _kept.Write(bytes[..Math.Min(room, bytes.Length)]);
    }

    public byte[] ToArray() => _kept.ToArray();

    public CapturedBody ToPreview(string? contentType, bool compressed) => Preview(_kept.ToArray(), Length, contentType, compressed);

    public static CapturedBody Preview(byte[] bytes, long length, string? contentType, bool compressed)
    {
        if (length == 0)
        {
            return CapturedBody.Empty;
        }

        if (compressed || !IsText(contentType))
        {
            return new CapturedBody(null, length, false);
        }

        var shown = Math.Min(bytes.Length, PreviewBytes);
        return new CapturedBody(Encoding.UTF8.GetString(bytes, 0, shown), length, shown < length);
    }

    public static bool IsJson(string? contentType) =>
        MediaType(contentType) is { } type && (type == "application/json" || type.EndsWith("+json", StringComparison.Ordinal));

    private static bool IsText(string? contentType) =>
        MediaType(contentType) is { } type
        && (type.StartsWith("text/", StringComparison.Ordinal)
            || IsJson(type)
            || type is "application/xml" or "application/javascript" or "application/x-www-form-urlencoded"
            || type.EndsWith("+xml", StringComparison.Ordinal));

    private static string? MediaType(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed) ? parsed.MediaType?.ToLowerInvariant() : null;
}

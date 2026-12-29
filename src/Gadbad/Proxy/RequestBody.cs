using System.Security.Cryptography;

namespace Gadbad.Proxy;

/// <summary>The body of a request, held in memory so that it can be hashed, shown, and sent on.</summary>
public sealed record RequestBody(byte[] Bytes, string Hash)
{
    public const long MaxBytes = 100 * 1024 * 1024;

    /// <summary>Enough of a hash to tell two bodies of one session apart. Empty for an empty body.</summary>
    public static string HashOf(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? "" : Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];

    public static async Task<RequestBody> ReadAsync(HttpRequest request, CancellationToken cancellation)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellation);
        var bytes = buffer.ToArray();
        return new RequestBody(bytes, HashOf(bytes));
    }
}

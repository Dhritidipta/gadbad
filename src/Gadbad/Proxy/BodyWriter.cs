namespace Gadbad.Proxy;

/// <summary>Copies an answer to the client, at a chosen speed and up to a chosen point.</summary>
public static class BodyWriter
{
    private const int DripsPerSecond = 10;

    /// <summary>Copies the body and returns true, or stops halfway and returns false when it is to be cut off.</summary>
    public static async Task<bool> CopyAsync(
        Stream source, Stream destination, long? length, int? bytesPerSecond, bool cutOff, BodyCapture capture, CancellationToken cancellation)
    {
        var chunk = new byte[bytesPerSecond is { } speed ? Math.Max(1, speed / DripsPerSecond) : 16 * 1024];
        var stopAt = cutOff ? length / 2 : null;
        long written = 0;

        while (true)
        {
            int read;
            try
            {
                read = await source.ReadAsync(chunk, cancellation);
            }
            catch (Exception error) when (error is IOException or HttpRequestException)
            {
                throw new ApiBrokeOffException(error);
            }

            if (read == 0)
            {
                return !cutOff;
            }

            // When the length is unknown, half of the first chunk stands in for half of the body.
            var stop = stopAt ?? (cutOff ? read / 2 : long.MaxValue);
            var count = (int)Math.Min(read, stop - written);
            await destination.WriteAsync(chunk.AsMemory(0, count), cancellation);
            await destination.FlushAsync(cancellation);
            capture.Add(chunk.AsSpan(0, count));
            written += count;

            if (written >= stop)
            {
                return false;
            }

            if (bytesPerSecond is not null)
            {
                await Task.Delay(1000 / DripsPerSecond, cancellation);
            }
        }
    }
}

/// <summary>The real API stopped in the middle of an answer.</summary>
public sealed class ApiBrokeOffException(Exception inner) : Exception("The API broke off its answer.", inner);

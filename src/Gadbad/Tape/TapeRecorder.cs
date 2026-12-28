using System.Diagnostics.CodeAnalysis;

namespace Gadbad.Tape;

/// <summary>One recorded answer from the real API.</summary>
public sealed record TapeEntry(
    string Method,
    string PathAndQuery,
    string BodyHash,
    int Status,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    byte[] Body,
    DateTimeOffset RecordedAt);

/// <summary>
/// Remembers the latest answer to each distinct request, so that work can go on while the real API is off.
/// </summary>
public sealed class TapeRecorder
{
    public const int MaxBodyBytes = 5 * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<(string, string, string), TapeEntry> _entries = [];

    public event Action? Changed;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public void Record(TapeEntry entry)
    {
        lock (_lock)
        {
            _entries[KeyOf(entry.Method, entry.PathAndQuery, entry.BodyHash)] = entry;
        }

        Changed?.Invoke();
    }

    public bool TryFind(string method, string pathAndQuery, string bodyHash, [NotNullWhen(true)] out TapeEntry? entry)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(KeyOf(method, pathAndQuery, bodyHash), out entry);
        }
    }

    public IReadOnlyList<TapeEntry> All()
    {
        lock (_lock)
        {
            return [.. _entries.Values];
        }
    }

    public void Load(IEnumerable<TapeEntry> entries)
    {
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                _entries[KeyOf(entry.Method, entry.PathAndQuery, entry.BodyHash)] = entry;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }

        Changed?.Invoke();
    }

    private static (string, string, string) KeyOf(string method, string pathAndQuery, string bodyHash) =>
        (method.ToUpperInvariant(), pathAndQuery, bodyHash);
}

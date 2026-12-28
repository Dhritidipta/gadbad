using Gadbad.Traffic;

namespace Gadbad.Storage;

/// <summary>Holds the current settings, and tells the dashboard and the disk when they change.</summary>
public sealed class SettingsStore(Settings initial, EventStream events)
{
    private readonly Lock _lock = new();

    public Settings Current { get; private set; } = initial;

    public event Action? Changed;

    public Settings Update(Func<Settings, Settings> change)
    {
        Settings updated;
        lock (_lock)
        {
            updated = Current = change(Current);
        }

        Changed?.Invoke();
        events.Publish("settings", new { });
        return updated;
    }
}

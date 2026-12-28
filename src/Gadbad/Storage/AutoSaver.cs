using Gadbad.Tape;

namespace Gadbad.Storage;

/// <summary>Saves changes shortly after they happen, and once more when the program stops.</summary>
public sealed class AutoSaver(DataFolder folder, SettingsStore settings, TapeRecorder tape) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private volatile bool _settingsChanged;
    private volatile bool _tapeChanged;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        settings.Changed += () => _settingsChanged = true;
        tape.Changed += () => _tapeChanged = true;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        SaveChanges();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                SaveChanges();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping. StopAsync saves what is left.
        }
    }

    private void SaveChanges()
    {
        if (_settingsChanged)
        {
            _settingsChanged = false;
            folder.SaveSettings(settings.Current);
        }

        if (_tapeChanged)
        {
            _tapeChanged = false;
            folder.SaveTape(tape.All());
        }
    }
}

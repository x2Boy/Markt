using Markt.PotPlayer;

/// <summary>
/// "Automatically when PotPlayer starts": a small helper that starts with Windows and does one thing. Every few seconds it asks "is
/// PotPlayer running and Markt not?" and, if so, starts Markt. It is the only way to react to PotPlayer starting however it was opened
/// without administrator rights: Windows has no per-user "when program X starts" hook. It does no work in between, shows nothing,
/// and quits when the Markt window switches the mode off.
/// </summary>
internal static class Watcher
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(60);

    public static int Run(string dataDir)
    {
        using var single = new Mutex(true, InstanceNames.Watcher, out var first);
        if (!first) return 0;                                              // one helper is enough

        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, InstanceNames.WatcherStop);
        var retryAt = DateTime.MinValue;

        // waiting for the stop signal is also the pause between two looks
        while (!stop.WaitOne(Look))
        {
            if (DateTime.UtcNow < retryAt) continue;
            if (!PotPlayerLocator.IsRunning() || MarktStarter.IsRunning()) continue;

            if (!MarktStarter.TryStart(dataDir))
                retryAt = DateTime.UtcNow + RetryAfterFailure;             // Markt cannot be started: do not try every 3 seconds
        }
        return 0;
    }
}

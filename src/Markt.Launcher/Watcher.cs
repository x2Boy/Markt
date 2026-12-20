using System.Diagnostics;
using Markt.PotPlayer;

/// <summary>
/// "Automatically when PotPlayer starts": a small helper that starts with Windows and does one thing. Every few seconds it asks "is
/// PotPlayer running and Markt not?" and, if so, starts Markt. It is the only way to react to PotPlayer starting however it was opened
/// without administrator rights: Windows has no per-user "when program X starts" hook. It does no work in between, shows nothing,
/// and quits when the Markt window switches the mode off.
///
/// One more thing, only occasionally: shortly after it starts (that is, after Windows starts) and then every 3 hours it starts
/// "MarktLauncher.exe --probe" as a separate process, which checks which way of reaching Trakt works on this network and saves the
/// answer. The check is never made while a video starts, so Markt does not wait for it, and because it is its own process that exits
/// when done, this helper does not grow.
/// </summary>
internal static class Watcher
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(3);
    private static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(20);    // the network is often not up yet right at logon
    private static readonly TimeSpan CheckAgainWhenOffline = TimeSpan.FromMinutes(1);
    private const int MaxOfflineRetries = 10;

    public static int Run(string dataDir)
    {
        using var single = new Mutex(true, InstanceNames.Watcher, out var first);
        if (!first) return 0;                                              // one helper is enough

        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, InstanceNames.WatcherStop);
        var retryAt = DateTime.MinValue;
        var nextCheck = DateTime.UtcNow + FirstCheckAfter;
        Process? check = null;
        var offlineRetries = 0;

        // waiting for the stop signal is also the pause between two looks
        while (!stop.WaitOne(Look))
        {
            if (check is { HasExited: true })
            {
                // nothing reached Trakt (the network was not up yet): look again in a minute, a few times, then wait the usual 3 hours
                if (check.ExitCode == ProbeRunner.NothingWorked && offlineRetries++ < MaxOfflineRetries) nextCheck = DateTime.UtcNow + CheckAgainWhenOffline;
                else offlineRetries = 0;
                check.Dispose();
                check = null;
            }
            if (check is null && DateTime.UtcNow >= nextCheck)
            {
                nextCheck = DateTime.UtcNow + CheckEvery;
                check = StartCheck();
            }

            if (DateTime.UtcNow < retryAt) continue;
            if (!PotPlayerLocator.IsRunning() || MarktStarter.IsRunning()) continue;

            if (!MarktStarter.TryStart(dataDir))
                retryAt = DateTime.UtcNow + RetryAfterFailure;             // Markt cannot be started: do not try every 3 seconds
        }
        check?.Dispose();
        return 0;
    }

    private static Process? StartCheck()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return null;
            return Process.Start(new ProcessStartInfo(exe, "--probe") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}

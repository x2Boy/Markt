using Markt.Trakt;

/// <summary>
/// "MarktLauncher.exe --probe": finds out which way of reaching Trakt works on this network and saves the answer in route.json, which Markt
/// reads when it starts. Exit code 0 = done (or nothing to do), 2 = nothing could reach Trakt (offline, so the caller may try again soon).
/// Only runs for the Automatic connection method; it sends nothing but a plain request for Trakt's web address.
/// </summary>
internal static class ProbeRunner
{
    public const int NothingWorked = 2;

    public static int Run()
    {
        using var single = new Mutex(true, @"Local\Markt.Probe", out var first);
        if (!first) return 0;                                              // a check is already running

        try
        {
            var settings = TraktSettings.Load();
            if (settings is null || !RouteService.IsAutomatic(settings)) return 0;
            var result = RouteService.RefreshAsync(settings).GetAwaiter().GetResult();
            return result.Route == TraktRoute.None ? NothingWorked : 0;
        }
        catch (Exception) { return 0; }                                    // a failed check is not worth a message box
    }
}

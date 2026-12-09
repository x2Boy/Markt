using Markt.PotPlayer;

namespace Markt.App;

/// <summary>
/// Only one Markt runs at a time. The first one holds a named mutex for its whole life; that is also how the launcher knows Markt is
/// already running. A second copy asks the first one to show its window and quits.
/// </summary>
internal static class SingleInstance
{
    public const string MutexName = InstanceNames.App;
    private const string ShowEventName = InstanceNames.AppShow;

    private static Mutex? _held;   // kept in a field: the mutex must live as long as the process

    /// <summary>True when this process is the first copy (and now owns the mutex).</summary>
    public static bool TryBecomeFirst()
    {
        _held = new Mutex(initiallyOwned: true, MutexName, out var first);
        return first;
    }

    /// <summary>
    /// This copy is quitting: let go of the mutex NOW, so a launcher that starts PotPlayer a moment later does not mistake it for a
    /// running Markt and skip starting a new one. (Closing the handle destroys the named mutex while nobody else holds it.)
    /// </summary>
    public static void Release()
    {
        try { _held?.Dispose(); }
        catch (Exception) { /* quitting anyway */ }
        _held = null;
    }

    /// <summary>A second copy: tell the first one to come to the front.</summary>
    public static void AskRunningCopyToShow()
    {
        try
        {
            using var show = EventWaitHandle.OpenExisting(ShowEventName);
            show.Set();
        }
        catch (Exception) { /* the first copy is still starting up; nothing more to do */ }
    }

    /// <summary>The first copy: run <paramref name="show"/> (on the UI thread) whenever a second copy asks.</summary>
    public static void ListenForShowRequests(Microsoft.UI.Dispatching.DispatcherQueue ui, Action show)
    {
        var requests = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (true)
            {
                requests.WaitOne();
                ui.TryEnqueue(() => show());
            }
        }) { IsBackground = true, Name = "Markt show requests" }.Start();
    }

    /// <summary>Writes where this copy runs from, so the launcher can find it during development (installed, they sit together).</summary>
    public static void RememberLocation()
    {
        try
        {
            var folder = Markt.Trakt.MarktPaths.AppDataDir;
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "app-path.txt"), Environment.ProcessPath ?? "");
        }
        catch (IOException) { }
    }
}

namespace Markt.PotPlayer;

/// <summary>Names of the system-wide objects Markt's programs use to find each other (all per Windows session, no admin needed).</summary>
public static class InstanceNames
{
    /// <summary>Held by the running Markt for as long as it lives. The launcher and the helper look for it.</summary>
    public const string App = @"Local\Markt.App";

    /// <summary>Set to ask the running Markt to show its window.</summary>
    public const string AppShow = @"Local\Markt.App.Show";

    /// <summary>Held by the running background helper ("automatically when PotPlayer starts" mode).</summary>
    public const string Watcher = @"Local\Markt.Watcher";

    /// <summary>Set to ask the background helper to quit.</summary>
    public const string WatcherStop = @"Local\Markt.Watcher.Stop";
}

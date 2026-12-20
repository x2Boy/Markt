namespace Markt.Core;

/// <summary>When closing Markt's window should keep Markt running in the notification area, and when it should simply quit.</summary>
public static class TrayRules
{
    /// <summary>
    /// Markt only needs to stay behind the window while it has work: always when "always on" is chosen, otherwise only while PotPlayer is
    /// running. Opened by hand with nothing playing (the launcher or the helper starts it again with the next video), closing the window
    /// ends it, so no idle icon stays in the tray.
    /// </summary>
    public static bool HideOnClose(bool closeToTray, string? startMode, bool potPlayerRunning) =>
        closeToTray && (StartModes.Normalize(startMode) == StartModes.Always || potPlayerRunning);
}

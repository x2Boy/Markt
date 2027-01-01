using System.Diagnostics;

namespace Markt.PotPlayer;

/// <summary>What happened when a video was asked to play.</summary>
public enum PlayStart
{
    /// <summary>PotPlayer was started (or told) to open it.</summary>
    Started,
    /// <summary>A local file that is not there any more (moved, renamed, or its drive is not connected).</summary>
    FileMissing,
    PotPlayerNotFound,
    /// <summary>Not a local file path and not a stream address Markt will pass on.</summary>
    NotPlayable,
    Failed,
}

/// <summary>
/// Opens a file or a stream in PotPlayer, the way the person opened it last time: a local file by its path, a stream by its full address
/// (query included, as PotPlayer had it). PotPlayer continues from its own remembered position when that is switched on in its settings.
/// </summary>
public static class PotPlayerPlayer
{
    // The same kinds of address Markt treats as streams when it identifies them.
    private static readonly string[] StreamSchemes = { "http", "https", "rtsp", "rtmp", "rtmps", "mms", "mmsh", "udp", "rtp", "ftp" };

    /// <summary>A Windows drive path or a network (UNC) path. Anything else (a switch such as /add, a relative name) is refused.</summary>
    public static bool IsLocalPath(string? p) =>
        p is { Length: > 2 } && ((char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/')) || p.StartsWith(@"\\", StringComparison.Ordinal));

    public static bool IsStreamAddress(string? p) =>
        !string.IsNullOrWhiteSpace(p) && Uri.TryCreate(p.Trim(), UriKind.Absolute, out var u) &&
        StreamSchemes.Contains(u.Scheme, StringComparer.OrdinalIgnoreCase) && u.Host.Length > 0;

    public static bool CanPlay(string? location) => IsLocalPath(location) || IsStreamAddress(location);

    /// <param name="potPlayerPath">The path the person chose in settings, or empty to find PotPlayer by itself.</param>
    /// <param name="fileExists">Only for tests.</param>
    /// <param name="find">Only for tests: finds PotPlayer's program file.</param>
    /// <param name="start">Only for tests: starts the program with the one argument; false when it could not be started.</param>
    public static PlayStart Play(string? location, string? potPlayerPath, Func<string, bool>? fileExists = null,
        Func<string?, string?>? find = null, Func<string, string, bool>? start = null)
    {
        if (!CanPlay(location)) return PlayStart.NotPlayable;
        var target = location!.Trim();
        if (IsLocalPath(target) && !(fileExists ?? File.Exists)(target)) return PlayStart.FileMissing;

        var exe = (find ?? (p => PotPlayerLocator.Find(string.IsNullOrWhiteSpace(p) ? null : p)))(potPlayerPath);
        if (exe is null) return PlayStart.PotPlayerNotFound;

        try { return (start ?? StartProcess)(exe, target) ? PlayStart.Started : PlayStart.Failed; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return PlayStart.Failed; }
    }

    private static bool StartProcess(string exe, string argument)
    {
        // No shell and one argument: the address or path can never be read as anything but what to play.
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        return process is not null;
    }
}

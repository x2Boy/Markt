namespace Markt.Identification;

/// <summary>User-configurable filters that decide whether a played file is even considered. All local.</summary>
public sealed record TrackingSettings
{
    /// <summary>Extensions that are tracked, e.g. ".mkv". One option per format in the UI.</summary>
    public IReadOnlySet<string> AllowedExtensions { get; init; } = DefaultExtensions();

    /// <summary>Shorter videos (clips, trailers, recordings) are ignored. Default 15 minutes.</summary>
    public TimeSpan MinimumDuration { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Online streams (http, rtsp, ...) are tracked only when this is on. Off by default.
    /// Streams skip the extension and watched-folder filters (they have no folder); the minimum duration still applies.</summary>
    public bool TrackStreams { get; init; }

    /// <summary>If not empty, only files inside these folders are tracked.</summary>
    public IReadOnlyList<string> WatchedFolders { get; init; } = Array.Empty<string>();

    public static IReadOnlySet<string> DefaultExtensions() =>
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".webm" };
}

public enum SkipReason
{
    None,                 // go ahead and identify
    NothingPlaying,
    StreamOrUrl,          // online streams are never identified or scrobbled
    UnsupportedExtension,
    DurationUnknown,      // player is still loading: try again in a moment
    TooShort,
    PathUnknown,          // watched folders are set but we could not find the file's folder
    OutsideWatchedFolders,
    IgnoredByUser         // the user said "not a movie or series" for this file
}

public static class TrackingPolicy
{
    public static SkipReason Evaluate(string? fileNameOrPath, TimeSpan duration, TrackingSettings settings)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath)) return SkipReason.NothingPlaying;
        var p = fileNameOrPath.Trim();

        var stream = StreamInfo.IsStream(p);
        if (stream && !settings.TrackStreams) return SkipReason.StreamOrUrl;

        if (!stream && !settings.AllowedExtensions.Contains(Path.GetExtension(p))) return SkipReason.UnsupportedExtension;
        if (duration <= TimeSpan.Zero) return SkipReason.DurationUnknown;
        if (duration < settings.MinimumDuration) return SkipReason.TooShort;

        if (!stream && settings.WatchedFolders.Count > 0)
        {
            if (!Path.IsPathRooted(p)) return SkipReason.PathUnknown;
            if (!settings.WatchedFolders.Any(f => IsInside(p, f))) return SkipReason.OutsideWatchedFolders;
        }
        return SkipReason.None;
    }

    private static bool IsInside(string file, string folder)
    {
        var f = Path.GetFullPath(file);
        var d = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return f.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }
}

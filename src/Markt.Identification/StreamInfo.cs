namespace Markt.Identification;

/// <summary>A stream URL split into a file name and "parent folders" so the normal parser can read it.</summary>
public sealed record StreamName(string FileName, IReadOnlyList<string> Folders);

public static class StreamInfo
{
    private static readonly string[] Prefixes = { "http:", "https:", "rtsp:", "rtmp:", "mms:", "udp:", "rtp:", "ftp:" };

    public static bool IsStream(string? pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return false;
        var p = pathOrUrl.Trim();
        return Prefixes.Any(x => p.StartsWith(x, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// "http://host/serial/Show/s02/Show.S02E01.mkv?md5=x" -> file "Show.S02E01.mkv", folders ["s02","Show","serial"].
    /// The query string (tokens, signatures) is dropped. The URL itself is never sent anywhere.
    /// </summary>
    public static StreamName? TryParse(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        var segs = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Uri.UnescapeDataString(s))
            .ToList();
        if (segs.Count == 0) return null;
        var folders = segs.Take(segs.Count - 1).Reverse().ToList();
        return new StreamName(segs[^1], folders);
    }
}

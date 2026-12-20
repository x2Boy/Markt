using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Markt.Trakt;

/// <summary>The way that is working to reach Trakt on this network right now (Automatic mode).</summary>
public enum TraktRoute
{
    /// <summary>Nothing worked (offline, or everything is blocked).</summary>
    None,
    /// <summary>A normal connection.</summary>
    Normal,
    /// <summary>A normal connection with the handshake sent in pieces.</summary>
    Split,
    /// <summary>Through the person's own Cloudflare relay.</summary>
    Relay,
}

/// <summary>What the last check found. <see cref="LastGood"/> is what was working before, kept for when the network is simply down.</summary>
public sealed record RouteRecord(TraktRoute Route, DateTimeOffset CheckedAt, long BootTime, string Fingerprint, string Detail, TraktRoute LastGood = TraktRoute.None);

/// <summary>
/// The answer of the last connection check, kept in %LOCALAPPDATA%\Markt\route.json so that starting Markt never has to ask the network
/// again: the check runs once after each start of Windows and then every few hours (see <see cref="RouteService"/>).
/// </summary>
public sealed class RouteCache(string? path = null, TimeProvider? time = null, Func<long>? bootTime = null)
{
    /// <summary>How long an answer is trusted. After that, or after a restart of Windows, the check runs again.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(3);
    /// <summary>"Nothing worked" is trusted only briefly: it usually just means the network was not up yet.</summary>
    public static readonly TimeSpan NoneMaxAge = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly string _path = path ?? Path.Combine(MarktPaths.AppDataDir, "route.json");
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Func<long> _boot = bootTime ?? CurrentBootTime;

    /// <summary>When Windows started, in unix seconds. Tolerant by design: only a different start of Windows matters.</summary>
    public static long CurrentBootTime() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Environment.TickCount64 / 1000;

    public RouteRecord? Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<RouteRecord>(File.ReadAllText(_path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Save(RouteRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, Pretty));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next start simply checks again */ }
    }

    public RouteRecord NewRecord(TraktRoute route, string fingerprint, string detail, TraktRoute? previousGood = null) =>
        new(route, _time.GetUtcNow(), _boot(), fingerprint, detail, route != TraktRoute.None ? route : previousGood ?? TraktRoute.None);

    /// <summary>True when this answer can still be used: same start of Windows, same settings, not too old.</summary>
    public bool IsFresh(RouteRecord r, string fingerprint)
    {
        if (r.Fingerprint != fingerprint) return false;
        if (Math.Abs(r.BootTime - _boot()) > 300) return false;                     // Windows was restarted since
        var age = _time.GetUtcNow() - r.CheckedAt;
        if (age < TimeSpan.Zero) return false;                                      // the clock was set back
        return age < (r.Route == TraktRoute.None ? NoneMaxAge : MaxAge);
    }

    /// <summary>Changes whenever the relay changes, so an answer about an old relay is never reused.</summary>
    public static string Fingerprint(string? relayUrl, bool hasRelayKey)
    {
        var text = (relayUrl ?? "").Trim().TrimEnd('/').ToLowerInvariant() + "|" + (hasRelayKey ? "key" : "");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}

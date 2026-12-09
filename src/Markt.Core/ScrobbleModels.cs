using Markt.Trakt;

namespace Markt.Core;

public enum SyncState { Idle, Active, Paused, Unavailable, NeedsSignIn }

public enum NoticeKind { SyncActive, WatchedRecorded, NotMarkedWatched, SyncUnavailable, SignInRequired, ItemRejected, LiveUpdateRejected }

/// <summary>What the UI needs to show a notification. Identification and synchronization are reported separately.</summary>
public sealed record CoordinatorNotice(NoticeKind Kind, MediaIdentity? Identity, string? Detail = null);

/// <summary>The confirmed Trakt item for the file being played.</summary>
public sealed record MediaIdentity(
    ScrobbleTarget Target, string Title, int? Year = null, int? Season = null, int? Episode = null, string? EpisodeTitle = null,
    int? ShowTraktId = null, int? TmdbId = null);

/// <summary>A finished item that Trakt did not receive (offline, rate limit, server error, signed out).</summary>
public sealed record PendingScrobble(MediaIdentity Identity, double ProgressPercent, DateTimeOffset EndedAt);

public sealed record ScrobbleSettings
{
    /// <summary>After a seek, wait this long without further seeks before telling Trakt the new position.</summary>
    public TimeSpan SeekSettle { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Skip guard: an item only counts as watched if at least this fraction of it was actually played (time that
    /// was already watched before a resume counts). Seeking to the end of an unwatched video does not mark it watched.
    /// </summary>
    public double MinPlayedFraction { get; init; } = 0.5;

    /// <summary>
    /// "Short looks": nothing is sent to Trakt until the video has really been played this long (zero = send at once). Everything the
    /// person sees (identified, syncing) is unchanged; only Trakt hears nothing, so a quick peek never reaches "continue watching".
    /// </summary>
    public TimeSpan MinPlayedBeforeSending { get; init; } = TimeSpan.Zero;
}

/// <summary>A video ended while it still had no identity (for example because Trakt could not be reached), with what was watched.</summary>
public sealed record EndedUnidentified(
    int SessionId, TimeSpan Duration, double ProgressPercent, double PlayedSeconds, bool Completed, DateTimeOffset At);

public interface IScrobbleSender
{
    Task<ScrobbleResult> SendAsync(ScrobbleAction action, ScrobbleTarget target, double progressPercent, CancellationToken ct);
}

public sealed class TraktScrobbleSender(TraktApiClient api) : IScrobbleSender
{
    public Task<ScrobbleResult> SendAsync(ScrobbleAction action, ScrobbleTarget target, double progressPercent, CancellationToken ct) =>
        api.ScrobbleAsync(action, target, progressPercent, ct);
}

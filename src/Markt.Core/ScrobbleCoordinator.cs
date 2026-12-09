using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>
/// Turns PotPlayer snapshots into Trakt scrobbles. Rules:
///  - Nothing is ever sent for media that has no confirmed identity.
///  - Progress always comes from PotPlayer's real position, never from a clock.
///  - Seeking is debounced: one update after the position settles, not one per seek.
///  - Trakt marks an item watched at 80%+; the skip guard stops a seek-to-the-end from doing that.
///  - Start/pause failures are never queued (a stale "now watching" is worthless). Only finished items are kept
///    as pending, and they are reconciled with Trakt before any retry (done by the host, see PendingScrobble).
/// No timers or I/O of its own: the host calls <see cref="OnSnapshotAsync"/> on every poll.
/// </summary>
public sealed class ScrobbleCoordinator(IScrobbleSender sender, ScrobbleSettings? settings = null, IPlayedLedger? ledger = null)
{
    public const double TraktWatchedPercent = 80;
    /// <summary>Trakt answers HTTP 422 and ignores a pause or stop below 1% (documented). Start has no such limit.</summary>
    public const double TraktMinSavedPercent = 1;

    private ScrobbleSettings _s = settings ?? new ScrobbleSettings();
    private readonly PlaybackMonitor _monitor = new();
    private readonly List<PendingScrobble> _pending = new();
    private Session? _session;
    private int _nextSessionId = 1;
    private PlayerSnapshot? _prev;
    private DateTimeOffset _prevAt;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SyncState State { get; private set; } = SyncState.Idle;
    /// <summary>Master switch ("pause synchronization"). While off, nothing is sent and nothing is queued.</summary>
    public bool SyncEnabled { get; set; } = true;
    public int? CurrentSessionId => _session?.Id;
    public MediaIdentity? CurrentIdentity => _session?.Identity;
    public IReadOnlyList<PendingScrobble> Pending => _pending;
    public event Action<CoordinatorNotice>? Notice;
    /// <summary>Raised when a finished item could not be sent and was added to <see cref="Pending"/> (the host should save it).</summary>
    public event Action? PendingChanged;
    /// <summary>
    /// Raised when a video ends that never got an identity (typically Trakt could not be reached while it played). The host can keep a note
    /// of it so the watch can be recorded later. Nothing is ever sent for it here.
    /// </summary>
    public event Action<EndedUnidentified>? EndedWithoutIdentity;

    private sealed class Session
    {
        public int Id;
        public MediaIdentity? Identity;
        public TimeSpan Duration;
        public TimeSpan Position;
        public double PlayedSeconds;
        public double ResumeCredit;
        public bool Paused;
        public DateTimeOffset? SeekSettleAt;
        public bool Rejected;
        public bool LiveUpdatesOff;
        public bool AnnouncedActive;
        /// <summary>The "short look" time has been played, so Trakt may hear about this video from now on.</summary>
        public bool GateOpen;
    }

    public async Task<IReadOnlyList<PlaybackEvent>> OnSnapshotAsync(PlayerSnapshot? snap, DateTimeOffset at, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await OnSnapshotCoreAsync(snap, at, ct); }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<PlaybackEvent>> OnSnapshotCoreAsync(PlayerSnapshot? snap, DateTimeOffset at, CancellationToken ct)
    {
        var events = _monitor.Observe(snap, at);

        // Played-time accounting: only normal forward progress counts, never a jump.
        if (_session is not null && snap is not null && _prev is { State: PlayState.Playing } && snap.State == PlayState.Playing
            && !events.Any(e => e is MediaChanged))
        {
            var delta = (snap.Position - _prev.Position).TotalSeconds;
            var wall = (at - _prevAt).TotalSeconds;
            if (delta > 0 && delta <= wall * 4 + 1) _session.PlayedSeconds += delta; // up to 4x playback speed
        }
        if (_session is not null && snap is not null && !events.Any(e => e is MediaChanged or PlaybackStopped or PlaybackCompleted))
        {
            _session.Position = snap.Position;
            if (snap.Duration > TimeSpan.Zero) _session.Duration = snap.Duration;
        }

        foreach (var e in events)
        {
            switch (e)
            {
                case PlaybackStarted st: BeginSession(st); break;
                case PlaybackPaused p: await OnPausedAsync(p, ct); break;
                case PlaybackResumed r: await OnResumedAsync(r, ct); break;
                case PlaybackSeeked: if (_session is not null) _session.SeekSettleAt = at + _s.SeekSettle; break;
                case PlaybackStopped x: await EndSessionAsync(x.Position, x.Duration, false, at, ct); break;
                case PlaybackCompleted c: await EndSessionAsync(c.Duration, c.Duration, true, at, ct); break;
                case PlayerClosed pc: await EndSessionAsync(pc.Position, pc.Duration, false, at, ct); break;
            }
        }

        await ReleaseGateAsync(ct);
        await FlushSeekAsync(at, ct);

        _prev = snap;
        _prevAt = at;
        return events;
    }

    /// <summary>Called by the host once identification of the current media has finished. Ignored if the media has changed since.</summary>
    public async Task<bool> SetIdentityAsync(int sessionId, MediaIdentity identity, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await SetIdentityCoreAsync(sessionId, identity, ct); }
        finally { _gate.Release(); }
    }

    private async Task<bool> SetIdentityCoreAsync(int sessionId, MediaIdentity identity, CancellationToken ct)
    {
        if (_session is null || _session.Id != sessionId) return false;
        _session.Identity = identity;
        if (!_session.Paused)
            await TrySendAsync(_session, ScrobbleAction.Start, Percent(_session.Position, _session.Duration), ct);
        return true;
    }

    /// <summary>Applies new settings to videos that are still to come (and the current one at its end).</summary>
    public void UpdateSettings(ScrobbleSettings settings) => _s = settings;

    /// <summary>Call after the user signs in again.</summary>
    public void NotifySignedIn()
    {
        if (State == SyncState.NeedsSignIn) State = _session is null ? SyncState.Idle : (_session.Paused ? SyncState.Paused : SyncState.Active);
    }

    public IReadOnlyList<PendingScrobble> TakePending()
    {
        var copy = _pending.ToList();
        _pending.Clear();
        return copy;
    }

    private void BeginSession(PlaybackStarted s)
    {
        _session = new Session
        {
            Id = _nextSessionId++,
            Duration = s.Duration,
            Position = s.Position,
            ResumeCredit = s.Position.TotalSeconds > 5 ? s.Position.TotalSeconds : 0, // PotPlayer resumes where you stopped
        };
    }

    /// <summary>
    /// "Short looks": has this video been played long enough for Trakt to hear about it? (A video shorter than four times the limit uses a
    /// quarter of its own length, so a short film can still pass.) Once it has, it stays open for the rest of the video.
    /// </summary>
    private bool GatePassed(Session s)
    {
        if (s.GateOpen) return true;
        var limit = _s.MinPlayedBeforeSending.TotalSeconds;
        if (limit <= 0) return s.GateOpen = true;
        if (s.Duration > TimeSpan.Zero) limit = Math.Min(limit, s.Duration.TotalSeconds * 0.25);
        return s.GateOpen = s.PlayedSeconds >= limit;
    }

    /// <summary>The moment the limit is reached, tell Trakt what is playing (the first "start" it hears).</summary>
    private async Task ReleaseGateAsync(CancellationToken ct)
    {
        if (_session is not { GateOpen: false } s) return;
        if (!GatePassed(s)) return;
        if (s.Identity is not null && !s.Paused)
            await TrySendAsync(s, ScrobbleAction.Start, Percent(s.Position, s.Duration), ct);
    }

    private async Task OnPausedAsync(PlaybackPaused p, CancellationToken ct)
    {
        if (_session is null) return;
        _session.Paused = true;
        await TrySendAsync(_session, ScrobbleAction.Pause, Percent(p.Position, p.Duration), ct);
    }

    private async Task OnResumedAsync(PlaybackResumed r, CancellationToken ct)
    {
        if (_session is null) return;
        _session.Paused = false;
        await TrySendAsync(_session, ScrobbleAction.Start, Percent(r.Position, r.Duration), ct);
    }

    private async Task FlushSeekAsync(DateTimeOffset at, CancellationToken ct)
    {
        if (_session is not { SeekSettleAt: { } due } s || at < due) return;
        s.SeekSettleAt = null;
        await TrySendAsync(s, s.Paused ? ScrobbleAction.Pause : ScrobbleAction.Start, Percent(s.Position, s.Duration), ct);
    }

    private async Task EndSessionAsync(TimeSpan position, TimeSpan duration, bool completed, DateTimeOffset at, CancellationToken ct)
    {
        var s = _session;
        _session = null;
        if (s is null) return;

        var dur = duration > TimeSpan.Zero ? duration : s.Duration;

        // What was really played of this item in earlier sessions (never what PotPlayer merely resumed at), and now including this one.
        var earlier = 0.0;
        if (s.Identity is not null && ledger is not null)
        {
            earlier = ledger.Get(s.Identity.Target);
            var total = earlier + s.PlayedSeconds;
            ledger.Set(s.Identity.Target, dur > TimeSpan.Zero ? Math.Min(total, dur.TotalSeconds) : total);
        }

        if (s.Identity is null)
        {
            // Nothing is ever sent for a video nobody could identify, but the host may want to remember it (see EndedWithoutIdentity).
            var shown = completed ? 100 : Percent(position, dur);
            EndedWithoutIdentity?.Invoke(new EndedUnidentified(s.Id, dur, shown, s.PlayedSeconds + s.ResumeCredit, completed, at));
        }

        if (!SyncEnabled || s.Identity is null)
        {
            if (State != SyncState.NeedsSignIn) State = SyncState.Idle;
            return; // unidentified media is never sent anywhere
        }

        if (!GatePassed(s))
        {
            // Only a look: Trakt never heard about this video, so it hears nothing now either (no "continue watching" entry).
            if (State != SyncState.NeedsSignIn) State = SyncState.Idle;
            return;
        }

        var progress = completed ? 100 : Percent(position, dur);

        // With a ledger, only time really played counts; PotPlayer resuming at the end after an earlier skip must not look like a watch.
        var played = s.PlayedSeconds + (ledger is null ? s.ResumeCredit : earlier);
        var needed = _s.MinPlayedFraction * dur.TotalSeconds;
        if (progress >= TraktWatchedPercent && dur > TimeSpan.Zero && played < needed)
        {
            progress = Math.Min(progress, TraktWatchedPercent - 0.1); // 79.9: saved as progress, not marked watched
            Raise(NoticeKind.NotMarkedWatched, s.Identity,
                $"Only {played / 60:0.#} of {dur.TotalMinutes:0.#} min were actually played (at least {needed / 60:0.#} min needed), " +
                "so it was not marked as watched.");
        }

        if (Math.Round(progress, 2) < TraktMinSavedPercent)
        {
            // Closed almost immediately: nothing worth saving, and Trakt would refuse it (422). The "watching now"
            // entry on Trakt simply times out by itself.
            if (State != SyncState.NeedsSignIn) State = SyncState.Idle;
            return;
        }

        var r = await TrySendAsync(s, ScrobbleAction.Stop, progress, ct);

        var retryable = r is null || r.Status is ScrobbleStatus.Unauthorized or ScrobbleStatus.RateLimited
                                     or ScrobbleStatus.ServerError or ScrobbleStatus.Error;
        if (retryable && !s.Rejected && progress >= TraktWatchedPercent)
        {
            _pending.Add(new PendingScrobble(s.Identity, progress, at));
            PendingChanged?.Invoke();
            ledger?.Clear(s.Identity.Target);
        }

        if (r is { Status: ScrobbleStatus.Ok } && (r.Action == "scrobble" || (r.Action is null && progress >= TraktWatchedPercent)))
        {
            ledger?.Clear(s.Identity.Target);    // watched: the next viewing starts counting from zero
            Raise(NoticeKind.WatchedRecorded, s.Identity, null);
        }
    }

    private async Task<ScrobbleResult?> TrySendAsync(Session s, ScrobbleAction action, double progress, CancellationToken ct)
    {
        if (!SyncEnabled || s.Identity is null || s.Rejected || State == SyncState.NeedsSignIn) return null;
        if (action != ScrobbleAction.Start && Math.Round(progress, 2) < TraktMinSavedPercent) return null; // would only get a 422
        if (s.LiveUpdatesOff && action != ScrobbleAction.Stop) return null; // only the final update is still worth trying
        if (action != ScrobbleAction.Stop && !GatePassed(s))
        {
            // A short look: show it exactly as if it were being sent, but hold it back from Trakt until it has been played long enough.
            SetState(action == ScrobbleAction.Pause ? SyncState.Paused : SyncState.Active, s);
            if (action == ScrobbleAction.Start && !s.AnnouncedActive)
            {
                s.AnnouncedActive = true;
                Raise(NoticeKind.SyncActive, s.Identity, null);
            }
            return null;
        }
        try
        {
            var r = await sender.SendAsync(action, s.Identity.Target, progress, ct);
            switch (r.Status)
            {
                case ScrobbleStatus.Ok:
                case ScrobbleStatus.Duplicate: // Trakt already has it: fine
                    SetState(action switch { ScrobbleAction.Start => SyncState.Active, ScrobbleAction.Pause => SyncState.Paused, _ => SyncState.Idle }, s);
                    if (action == ScrobbleAction.Start && !s.AnnouncedActive)
                    {
                        s.AnnouncedActive = true;
                        Raise(NoticeKind.SyncActive, s.Identity, null);
                    }
                    break;
                case ScrobbleStatus.Unauthorized:
                    SetState(SyncState.NeedsSignIn, s);
                    break;
                case ScrobbleStatus.NotFound:
                case ScrobbleStatus.Rejected:
                    if (action == ScrobbleAction.Stop)
                    {
                        s.Rejected = true; // the final update was refused: nothing more to try
                        Raise(NoticeKind.ItemRejected, s.Identity,
                            $"Trakt answered HTTP {r.HttpStatus} to the final update at {progress:0.#}%, so this video was not recorded.");
                    }
                    else
                    {
                        s.LiveUpdatesOff = true; // no more live updates for this video, but the final one is still tried
                        Raise(NoticeKind.LiveUpdateRejected, s.Identity,
                            $"Trakt answered HTTP {r.HttpStatus} to a '{action.ToString().ToLowerInvariant()}' update at {progress:0.#}%. " +
                            "Markt will still try to record the video when it ends.");
                    }
                    break;
                default:
                    SetState(SyncState.Unavailable, s);
                    break;
            }
            return r;
        }
        catch (Exception ex) when (ex is NotSignedInException or ReauthenticationRequiredException)
        {
            SetState(SyncState.NeedsSignIn, s);
            return null;
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or TraktApiException) && !ct.IsCancellationRequested)
        {
            SetState(SyncState.Unavailable, s);
            return null;
        }
    }

    private void SetState(SyncState next, Session s)
    {
        var changed = State != next;
        State = next;
        if (!changed) return;
        if (next == SyncState.Unavailable) Raise(NoticeKind.SyncUnavailable, s.Identity, null);
        else if (next == SyncState.NeedsSignIn) Raise(NoticeKind.SignInRequired, s.Identity, null);
    }

    private void Raise(NoticeKind kind, MediaIdentity? id, string? detail) => Notice?.Invoke(new CoordinatorNotice(kind, id, detail));

    private static double Percent(TimeSpan position, TimeSpan duration) =>
        duration > TimeSpan.Zero ? Math.Clamp(position.TotalSeconds / duration.TotalSeconds * 100, 0, 100) : 0;
}

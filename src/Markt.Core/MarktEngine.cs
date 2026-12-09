using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

public sealed record IdentificationReport(int SessionId, IdentificationOutcome Outcome);

/// <summary>
/// The whole pipeline for one PotPlayer lifetime: poll -> coordinator (events, scrobbling) and, for each newly
/// started file, identify it on a background task and hand the result to the coordinator. Returns when PotPlayer
/// has closed (or never appeared). Polls every second while playing and every two seconds otherwise.
/// Network trouble never crashes it: identification is retried, sends fail soft, and when Markt itself is asked to
/// quit mid-video the current video is closed out on Trakt like a closed player would be.
/// </summary>
public sealed class MarktEngine
{
    private readonly IPotPlayerSource player;
    private readonly ScrobbleCoordinator coordinator;
    private readonly IdentificationService identifier;
    private readonly TimeSpan? pollInterval;
    private PlayerSnapshot? _latest;
    private CancellationTokenSource? _sessionCts;
    // sessions whose identification could not reach Trakt: session id -> the window title to remember them by
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> _unreachable = new();

    public MarktEngine(IPotPlayerSource player, ScrobbleCoordinator coordinator, IdentificationService identifier, TimeSpan? pollInterval = null)
    {
        this.player = player;
        this.coordinator = coordinator;
        this.identifier = identifier;
        this.pollInterval = pollInterval;
        coordinator.EndedWithoutIdentity += OnEndedWithoutIdentity;
    }

    /// <summary>
    /// A video that ended without an identity BECAUSE Trakt could not be reached while it played (not because it was ignored or the person
    /// declined). The host decides whether it is worth keeping as an offline watch.
    /// </summary>
    public event Action<OfflineWatch>? EndedWhileUnreachable;

    private void OnEndedWithoutIdentity(EndedUnidentified e)
    {
        if (!_unreachable.TryRemove(e.SessionId, out var title)) return;
        EndedWhileUnreachable?.Invoke(new OfflineWatch(title, e.Duration.TotalSeconds, e.ProgressPercent, e.PlayedSeconds, e.At));
    }

    public event Action<string>? Log;
    public event Action<IdentificationReport>? Identification;
    /// <summary>Raised after every poll (also when PotPlayer is busy or gone), so a UI can follow position and state.</summary>
    public event Action<PollResult>? Polled;

    public async Task RunAsync(TimeSpan waitForPlayer, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var everSeen = false;
        var busyPolls = 0;

        while (!ct.IsCancellationRequested)
        {
            var poll = player.Poll();
            Polled?.Invoke(poll);

            // PotPlayer's window exists but is not answering (buffering a stream, loading, seeking). It is NOT closed:
            // keep waiting, and do not feed the coordinator anything.
            if (poll.Status == PollStatus.Busy)
            {
                everSeen = true;
                if (++busyPolls == 10) Log?.Invoke("PotPlayer is busy (buffering or loading). Waiting for it...");
                try { await Task.Delay(pollInterval ?? TimeSpan.FromSeconds(1), ct); }
                catch (OperationCanceledException) { break; }
                continue;
            }
            busyPolls = 0;

            var snap = poll.Snapshot;
            if (snap is not null) everSeen = true;
            _latest = snap;

            // Sends are never cancelled halfway (the HTTP client has its own timeout): a half-sent "stop" is worse than a slow one.
            var events = await coordinator.OnSnapshotAsync(snap, DateTimeOffset.UtcNow, CancellationToken.None);
            foreach (var e in events)
            {
                if (e is PlaybackStarted ps) StartIdentification(ps, ct);
                else if (e is PlaybackStopped or PlaybackCompleted or PlayerClosed) CancelIdentification();
            }

            if (snap is null && everSeen) break;                                   // PotPlayer closed
            if (!everSeen && DateTimeOffset.UtcNow - started > waitForPlayer)
            {
                Log?.Invoke("PotPlayer did not start in time; exiting.");
                break;
            }
            try { await Task.Delay(pollInterval ?? TimeSpan.FromMilliseconds(snap?.State == PlayState.Playing ? 1000 : 2000), ct); }
            catch (OperationCanceledException) { break; }
        }

        CancelIdentification();
        // If we are quitting while a video is still active, close it out (same as "player closed").
        await coordinator.OnSnapshotAsync(null, DateTimeOffset.UtcNow, CancellationToken.None);
    }

    private void StartIdentification(PlaybackStarted ps, CancellationToken appCt)
    {
        CancelIdentification();
        if (coordinator.CurrentSessionId is not { } sessionId) return;

        _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(appCt);
        var token = _sessionCts.Token;
        var title = ps.WindowTitle;
        var duration = ps.Duration;

        _ = Task.Run(async () =>
        {
            try { await IdentifyAndAttachAsync(sessionId, title, duration, token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log?.Invoke("Identification failed: " + ex.GetType().Name); } // never log details
        }, CancellationToken.None);
    }

    private async Task IdentifyAndAttachAsync(int sessionId, string? title, TimeSpan duration, CancellationToken ct)
    {
        IdentificationOutcome outcome;
        var networkRetries = 0;
        var durationRetries = 0;

        while (true)
        {
            try
            {
                outcome = await identifier.IdentifyAsync(title, duration, ct);
            }
            catch (Exception ex) when (IsNetworkProblem(ex, ct))
            {
                networkRetries++;
                if (title is not null) _unreachable[sessionId] = title;     // if the video ends like this it is kept as an offline watch
                if (networkRetries == 1 || networkRetries % 6 == 0)
                    Log?.Invoke("Cannot reach Trakt right now (network problem or blocked connection). Will keep trying every 30 seconds while you watch...");
                // No limit: when the connection comes back in the middle of the video, it is identified then and the rest is synced as usual.
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(10 * networkRetries, 30)), ct);
                var again = _latest;                       // the video may have moved on; use the latest title/duration
                if (again is not null) { title = again.WindowTitle; duration = again.Duration; }
                continue;
            }

            if (outcome is Skipped { Reason: Markt.Identification.SkipReason.DurationUnknown } && durationRetries++ < 5)
            {
                await Task.Delay(2000, ct); // the player is still loading the file
                var latest = _latest;
                if (latest is not null) { title = latest.WindowTitle; duration = latest.Duration; }
                continue;
            }
            break;
        }

        _unreachable.TryRemove(sessionId, out _);       // it was identified after all (or ignored): not an offline watch
        Identification?.Invoke(new IdentificationReport(sessionId, outcome));

        if (outcome is Identified id && !await coordinator.SetIdentityAsync(sessionId, id.Identity, ct))
            Log?.Invoke("The video changed before identification finished; result discarded.");
    }

    internal static bool IsNetworkProblem(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException
        || (ex is TaskCanceledException && !ct.IsCancellationRequested)          // a timeout, not a cancellation
        || (ex is TraktApiException t && (t.StatusCode == 429 || t.StatusCode >= 500));

    private void CancelIdentification()
    {
        var cts = _sessionCts;
        _sessionCts = null;
        cts?.Cancel();
        cts?.Dispose();
    }
}

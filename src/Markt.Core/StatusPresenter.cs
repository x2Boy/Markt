using Markt.Identification;
using Markt.PotPlayer;

namespace Markt.Core;

public enum TrayState { Gray, Yellow, Green, Red }   // idle/ignored, needs confirmation, identified+syncing, sync error

public enum NotificationKind { Identified, SyncProblem, NotIdentified, SignInRequired, Watched, NotMarkedWatched, Rejected, Info }

/// <summary>What a toast shows. The UI only has to draw it and let it disappear after <see cref="DisplaySeconds"/>.</summary>
public sealed record UserNotification(
    NotificationKind Kind, string Title, string? Subtitle, IReadOnlyList<string> Lines, int DisplaySeconds = 4,
    MediaIdentity? Identity = null)   // what it is about, so the popup can show its poster
{
    public string ToPlainText() => string.Join(Environment.NewLine,
        new[] { Title, Subtitle }.Where(s => !string.IsNullOrEmpty(s)).Concat(Lines)!);
}

/// <summary>Everything the dashboard window shows.</summary>
public sealed record DashboardState(
    string? Title, string? Subtitle, string Identification, double? Confidence,
    TimeSpan Position, TimeSpan Duration, SyncState Sync, DateTimeOffset? LastSuccessfulSync, MediaIdentity? Identity = null)
{
    public static DashboardState Idle { get; } =
        new(null, null, "Nothing is playing.", null, TimeSpan.Zero, TimeSpan.Zero, SyncState.Idle, null);
}

/// <summary>
/// Turns engine events into what the user sees: toasts, the tray icon colour and the dashboard. No UI code here, so the
/// rules from the spec are testable: one calm toast per video that shows identification and synchronization as two
/// separate facts; nothing on pause/resume; nothing for ignored content; a Trakt outage announced once, not repeatedly.
/// Thread-safe (identification and polling run on different threads); events are raised outside the lock.
/// </summary>
public sealed class StatusPresenter
{
    /// <summary>How long a successful identification waits for Trakt to answer before showing "connecting".</summary>
    public static readonly TimeSpan SyncWait = TimeSpan.FromSeconds(4);

    private readonly object _lock = new();
    private readonly List<Action> _outbox = new();
    private (MediaIdentity Identity, DateTimeOffset Since)? _awaiting;
    private MediaIdentity? _identity;
    private bool _outageAnnounced, _signInAnnounced, _confirmationPending;
    private DateTimeOffset? _lastSync;
    private SyncState _sync = SyncState.Idle;

    public DashboardState Dashboard { get; private set; } = DashboardState.Idle;
    public TrayState Tray { get; private set; } = TrayState.Gray;

    public event Action<UserNotification>? NotificationRaised;
    public event Action<DashboardState>? DashboardChanged;
    public event Action<TrayState>? TrayChanged;

    /// <summary>The host calls this while its "which one is it?" window is open (tray turns yellow).</summary>
    public void SetConfirmationPending(bool pending) => Run(() => { _confirmationPending = pending; RefreshTray(); });

    /// <summary>A notification that did not come from playback (for example "recorded an offline watch").</summary>
    public void Announce(UserNotification notification) => Run(() => Notify(notification));

    public void OnIdentification(IdentificationReport report, DateTimeOffset now) => Run(() =>
    {
        _confirmationPending = false;
        switch (report.Outcome)
        {
            case Identified id:
            {
                _identity = id.Identity;
                _awaiting = (id.Identity, now);
                var (title, sub) = Names(id.Identity);
                SetDashboard(Dashboard with { Title = title, Subtitle = sub, Identification = DescribeSource(id), Confidence = id.Confidence, Identity = id.Identity });
                break;
            }
            case Skipped s:
            {
                _identity = null;
                _awaiting = null;
                SetDashboard(Dashboard with { Title = null, Subtitle = null, Identification = "Ignored: " + Reason(s.Reason), Confidence = null, Identity = null });
                break; // ignored content never gets a toast
            }
            default:
            {
                _identity = null;
                _awaiting = null;
                SetDashboard(Dashboard with { Title = null, Subtitle = null, Confidence = null,
                    Identification = "Not identified. Nothing was sent to your Trakt watch history.", Identity = null });
                Notify(new UserNotification(NotificationKind.NotIdentified, "Unknown video", null,
                    new[] { "No matching movie or episode found.", "Nothing was sent to your Trakt watch history." }));
                break;
            }
        }
        RefreshTray();
    });

    public void OnNotice(CoordinatorNotice n, DateTimeOffset now) => Run(() =>
    {
        switch (n.Kind)
        {
            case NoticeKind.SyncActive:
            {
                _lastSync = now;
                _outageAnnounced = _signInAnnounced = false;
                if (_awaiting is { } a)
                {
                    _awaiting = null;
                    Notify(IdentifiedToast(a.Identity, a.Identity.Target is Markt.Trakt.EpisodeTarget ? "Scrobbling active" : "Trakt synchronization active", success: true));
                }
                break;
            }
            case NoticeKind.SyncUnavailable:
            {
                if (_awaiting is { } a)
                {
                    _awaiting = null;
                    _outageAnnounced = true;
                    Notify(IdentifiedToast(a.Identity, "⚠ Trakt connection unavailable", success: false));
                }
                else if (!_outageAnnounced)
                {
                    _outageAnnounced = true;
                    Notify(ProblemToast(NotificationKind.SyncProblem, "⚠ Trakt connection unavailable",
                        "Your video is not affected. Markt will keep trying."));
                }
                break;
            }
            case NoticeKind.SignInRequired:
            {
                if (_awaiting is { } a)
                {
                    _awaiting = null;
                    _signInAnnounced = true;
                    Notify(IdentifiedToast(a.Identity, "⚠ Trakt sign-in required", success: false));
                }
                else if (!_signInAnnounced)
                {
                    _signInAnnounced = true;
                    Notify(ProblemToast(NotificationKind.SignInRequired, "⚠ Trakt sign-in required", "Open Markt to sign in again."));
                }
                break;
            }
            case NoticeKind.WatchedRecorded when n.Identity is { } id:
            {
                _lastSync = now;
                var (title, sub) = Names(id);
                Notify(new UserNotification(NotificationKind.Watched, title, sub, new[] { "✓ Marked as watched on Trakt" }) with { Identity = id });
                break;
            }
            case NoticeKind.NotMarkedWatched when n.Identity is { } id:
            {
                var (title, sub) = Names(id);
                Notify(new UserNotification(NotificationKind.NotMarkedWatched, title, sub,
                    new[] { n.Detail ?? "Not marked as watched." }) with { Identity = id });
                break;
            }
            case NoticeKind.ItemRejected:
            {
                var (title, sub) = n.Identity is { } id ? Names(id) : ("Trakt", null);
                Notify(new UserNotification(NotificationKind.Rejected, title, sub,
                    new[] { n.Detail ?? "Trakt did not accept this video." }) with { Identity = n.Identity });
                break;
            }
            // LiveUpdateRejected and the rest: shown nowhere (no toast spam); the dashboard still shows the sync state.
        }
        RefreshTray();
    });

    /// <summary>Call after every poll. <paramref name="sync"/> is the coordinator's current state.</summary>
    public void OnPoll(PollResult poll, SyncState sync, DateTimeOffset now) => Run(() =>
    {
        _sync = sync;
        if (poll.Status == PollStatus.Closed)
        {
            Reset();
            return;
        }
        if (poll.Status == PollStatus.Ok && poll.Snapshot is { } s)
            SetDashboard(Dashboard with { Position = s.Position, Duration = s.Duration, Sync = sync, LastSuccessfulSync = _lastSync });
        else
            SetDashboard(Dashboard with { Sync = sync, LastSuccessfulSync = _lastSync });

        if (_awaiting is { } w && now - w.Since >= SyncWait)
        {
            _awaiting = null; // Trakt has not answered yet: say so once; a later success will not pop up a second toast
            Notify(IdentifiedToast(w.Identity, "… Connecting to Trakt", success: true));
        }
        RefreshTray();
    });

    // ---------- internals ----------
    private void Reset()
    {
        _identity = null;
        _awaiting = null;
        _outageAnnounced = _signInAnnounced = _confirmationPending = false;
        _sync = SyncState.Idle;
        SetDashboard(DashboardState.Idle with { LastSuccessfulSync = _lastSync });
        RefreshTray();
    }

    private void Run(Action body)
    {
        Action[] fire;
        lock (_lock)
        {
            body();
            fire = _outbox.ToArray();
            _outbox.Clear();
        }
        foreach (var a in fire) a();
    }

    private void Notify(UserNotification n) => _outbox.Add(() => NotificationRaised?.Invoke(n));

    private void SetDashboard(DashboardState d)
    {
        if (d == Dashboard) return;
        Dashboard = d;
        _outbox.Add(() => DashboardChanged?.Invoke(d));
    }

    private void RefreshTray()
    {
        var next =
            _confirmationPending ? TrayState.Yellow :
            _sync is SyncState.Unavailable or SyncState.NeedsSignIn ? TrayState.Red :
            _identity is not null && _sync is SyncState.Active or SyncState.Paused ? TrayState.Green :
            TrayState.Gray;
        if (next == Tray) return;
        Tray = next;
        _outbox.Add(() => TrayChanged?.Invoke(next));
    }

    private static (string Title, string? Subtitle) Names(MediaIdentity id) =>
        id is { Season: { } s, Episode: { } e }
            ? (id.Title, $"S{s:00}E{e:00}" + (string.IsNullOrEmpty(id.EpisodeTitle) ? "" : " – " + id.EpisodeTitle))
            : (id.Year is { } y ? $"{id.Title} ({y})" : id.Title, null);

    private static UserNotification IdentifiedToast(MediaIdentity id, string syncLine, bool success)
    {
        var (title, sub) = Names(id);
        return new UserNotification(NotificationKind.Identified, title, sub,
            new[] { success ? "✓ Successfully identified" : "✓ Identified successfully", syncLine }) with { Identity = id };
    }

    private static UserNotification ProblemToast(NotificationKind kind, string line, string detail) =>
        new(kind, "Trakt", null, new[] { line, detail });

    private static string DescribeSource(Identified i) => i.Source switch
    {
        "auto" => i.Confidence is { } c ? $"Identified automatically ({c:0}% match)" : "Identified automatically",
        "memory" => "Remembered from an earlier confirmation",
        "confirmed" => "Confirmed by you",
        "sequence" => "Next-episode guess, confirmed by you",
        _ => "Identified",
    };

    private static string Reason(SkipReason r) => r switch
    {
        SkipReason.TooShort => "shorter than your minimum length.",
        SkipReason.StreamOrUrl => "online streams are switched off.",
        SkipReason.UnsupportedExtension => "this file type is switched off.",
        SkipReason.OutsideWatchedFolders => "outside your watched folders.",
        SkipReason.PathUnknown => "its folder could not be determined.",
        SkipReason.IgnoredByUser => "you marked this file as not a movie or series.",
        _ => "not tracked.",
    };
}

using Markt.Identification;
using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

public static class MediaLabel
{
    public static string Of(MediaIdentity i) => i.Season is { } s && i.Episode is { } e
        ? $"{i.Title} S{s:00}E{e:00}{(string.IsNullOrEmpty(i.EpisodeTitle) ? "" : " - " + i.EpisodeTitle)}"
        : $"{i.Title}{(i.Year is { } y ? $" ({y})" : "")}";
}

public sealed record HostStartup(MarktHost? Host, string? Problem);
public sealed record HostProfile(string? Name, string? AvatarFile);

/// <summary>
/// Everything wired together for one PotPlayer lifetime, so that any front end (console, window, tray) only has to create it,
/// show <see cref="Presenter"/>, and call <see cref="RunAsync"/>, which returns when PotPlayer has closed.
/// </summary>
public sealed class MarktHost
{
    private readonly TraktApiClient _api;
    private readonly ProfileCache _profiles = new();
    private readonly ImageCache _images;
    private readonly HttpClient _imageHttp;
    private volatile TrackingSettings _tracking;
    private readonly MarktEngine _engine;
    private readonly ScrobbleCoordinator _coordinator;
    private readonly PendingManager _pending;
    private readonly string? _startupWarning;
    private readonly OfflineWatches _offline = new(new JsonOfflineStore());
    private readonly OfflineReconciler? _reconciler;
    private readonly ManualWatchService _manualWatch;

    public StatusPresenter Presenter { get; }
    public MarktSettings Settings { get; private set; }

    /// <summary>Picture loading; null while artwork is switched off.</summary>
    public ArtworkService? Artwork { get; private set; }

    /// <summary>Everything that was identified, for the History page.</summary>
    public HistoryStore History { get; } = new();

    /// <summary>Where each History item was last played from (for the Play button). Local only.</summary>
    public PlayLinkStore PlayLinks { get; } = new();

    private readonly IIdentityMemory _memory = new JsonIdentityMemory();

    /// <summary>Raised when pictures cannot be fetched, so the window can say so.</summary>
    public event Action<string>? ArtworkProblem;
    public event Action<string>? Log;

    /// <summary>The "pause synchronization" switch.</summary>
    public bool SyncEnabled
    {
        get => _coordinator.SyncEnabled;
        set => _coordinator.SyncEnabled = value;
    }

    /// <param name="offlineConfirm">Asks the person about videos watched offline; without it they are kept but never asked about.</param>
    public static async Task<HostStartup> StartAsync(MarktSettings settings, IPrompt prompt, CancellationToken ct = default,
        IOfflineConfirm? offlineConfirm = null)
    {
        var saved = TraktSettings.Load();
        if (saved is null) return new HostStartup(null, "Trakt is not set up yet. Open Connection, add your Client ID and press Connect.");

        // Automatic mode: the way to Trakt that works on this network was found by a short check after the start of Windows (and every few
        // hours since), so this normally just reads the answer. An "auto" proxy is looked up again, in case its port changed.
        string? connectionNote = null;
        TraktRoute? route = null;
        try
        {
            var resolved = await RouteService.ResolveAsync(saved, ct: ct);
            saved = resolved.Settings;
            route = resolved.Route;
            connectionNote = resolved.Note.Length > 0 ? resolved.Note : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* keep the saved settings */ }

        var options = saved.ToOptions(route);
        var http = TraktHttp.CreateClient(options);
        var tokens = new TraktTokenManager(new DpapiTokenStore(), new TraktAuthClient(http, options));
        var api = new TraktApiClient(http, tokens);

        string? warning = connectionNote;
        try { await tokens.GetAccessTokenAsync(ct); }
        catch (NotSignedInException) { return new HostStartup(null, "Not signed in to Trakt yet. Open Connection and press Connect."); }
        catch (ReauthenticationRequiredException) { return new HostStartup(null, "Your Trakt sign-in expired. Open Connection and press Connect to sign in again."); }
        catch (HttpRequestException) { warning = (connectionNote is null ? "" : connectionNote + ". ") + "Could not reach Trakt right now; continuing (it will retry when needed)."; }

        return new HostStartup(new MarktHost(api, options, settings, prompt, warning, offlineConfirm), null);
    }

    private MarktHost(TraktApiClient api, TraktOptions options, MarktSettings settings, IPrompt prompt, string? warning,
        IOfflineConfirm? offlineConfirm)
    {
        Settings = settings;
        _startupWarning = warning;
        _api = api;
        _imageHttp = new HttpClient(TraktHttp.CreateHandler(options)) { Timeout = TimeSpan.FromSeconds(20) };
        _images = new ImageCache(_imageHttp);
        var reported = new HashSet<string>();
        _images.Problem += reason =>
        {
            bool first;
            lock (reported) first = reported.Add(reason);
            if (!first) return;
            Log?.Invoke("Pictures: " + reason);
            ArtworkProblem?.Invoke(reason);
        };
        _ = Task.Run(_images.Prune);   // pictures older than 30 days go
        _tracking = settings.ToTracking();

        _coordinator = new ScrobbleCoordinator(new TraktScrobbleSender(api), settings.ToScrobble(), new JsonPlayedLedger());
        _pending = new PendingManager(new JsonPendingStore(), new TraktHistory(api));
        _coordinator.PendingChanged += () => { foreach (var p in _coordinator.TakePending()) _pending.Add(p); };

        Presenter = new StatusPresenter();
        var identifier = new IdentificationService(new TraktLookup(api), new RegistryFileLocator(), _memory,
            prompt, new SequenceMemory(), () => _tracking);
        _engine = new MarktEngine(new PotPlayerClient(), _coordinator, identifier);
        _manualWatch = new ManualWatchService(new TraktHistory(api), History);

        // Videos watched while Trakt could not be reached are noted (if the person wants that) and offered for recording later.
        _engine.EndedWhileUnreachable += watch =>
        {
            if (!Settings.TrackOffline) return;
            if (!OfflineRules.IsWorthKeeping(watch, Settings.MinPlayedFraction))
            {
                Log?.Invoke(OfflineRules.WhyNotKept(watch, Settings.MinPlayedFraction));
                return;
            }
            _offline.Add(watch);
            Log?.Invoke("Watched without a connection to Trakt; noted so it can be recorded later: " + watch.FileName);
        };
        if (offlineConfirm is not null)
        {
            _reconciler = new OfflineReconciler(_offline, identifier, offlineConfirm, _pending);
            _reconciler.Log += m => Log?.Invoke(m);
            _reconciler.Recorded += r =>
            {
                if (r.Outcome is RecoveryOutcome.Delivered or RecoveryOutcome.AlreadyOnTrakt)
                {
                    History.RecordWatched(r.Identity, "offline", r.At);
                    var (title, sub) = Names(r.Identity);
                    Presenter.Announce(new UserNotification(NotificationKind.Watched, title, sub,
                        new[] { "✓ Marked as watched on Trakt", "Recorded with the time you watched it." }) with { Identity = r.Identity });
                }
            };
        }

        _engine.Log += m => Log?.Invoke(m);
        _engine.Identification += rep =>
        {
            Log?.Invoke(Describe(rep.Outcome));
            if (rep.Outcome is Identified found)
            {
                var now = DateTimeOffset.UtcNow;
                if (found.Location is null) Log?.Invoke("Play button: PotPlayer did not tell Markt where this was played from, so it cannot be replayed from History: " + MediaLabel.Of(found.Identity));
                PlayLinks.Record(found.Identity, found.Location, now);          // first: the History page rebuilds the moment History changes, and its Play button must already know where
                History.RecordIdentified(found.Identity, found.Source, now);
            }
            Presenter.OnIdentification(rep, DateTimeOffset.UtcNow);
        };
        _coordinator.Notice += n =>
        {
            Log?.Invoke(Describe(n));
            if (n.Identity is { } who)
            {
                if (n.Kind == NoticeKind.WatchedRecorded) History.SetStatus(who, HistoryStatus.Watched);
                else if (n.Kind == NoticeKind.NotMarkedWatched && !History.Entries.Any(x => HistoryStatus.IsWatched(x.Status) && x.ToIdentity().Target == who.Target)) History.SetStatus(who, HistoryStatus.NotWatched);
            }
            Presenter.OnNotice(n, DateTimeOffset.UtcNow);
        };
        _engine.Polled += poll => Presenter.OnPoll(poll, _coordinator.State, DateTimeOffset.UtcNow);

        ConfigureArtwork();
    }

    /// <summary>Applies changed settings without a restart (tracking filters now, the played-fraction rule for the video in progress).</summary>
    public void UpdateSettings(MarktSettings settings)
    {
        Settings = settings;
        _tracking = settings.ToTracking();
        _coordinator.UpdateSettings(settings.ToScrobble());
        ConfigureArtwork();
    }

    /// <summary>(Re)builds picture loading from the settings. Pictures come from Trakt's own media addresses: no extra service or key.</summary>
    public void ConfigureArtwork()
    {
        if (!Settings.ShowArtwork) { Artwork = null; return; }
        var service = new ArtworkService(_images, (showId, ct) => _api.GetSeasonIdsAsync(showId, ct));
        service.Problem += m => { Log?.Invoke("Artwork: " + m); ArtworkProblem?.Invoke(m); };
        Artwork = service;
    }

    public void ClearImageCache() => _images.Clear();

    /// <summary>The History page's "Clear history": the list and the saved play locations go together.</summary>
    public void ClearHistory()
    {
        History.Clear();
        PlayLinks.Clear();
    }

    /// <summary>
    /// Where this History item can be played from: the place it was last played from, or (for items played before Markt kept that) a file or
    /// stream remembered by an earlier identification. Null when nothing is known.
    /// </summary>
    public string? PlayLocationFor(HistoryEntry entry)
    {
        if (PlayLinks.Get(entry.Kind, entry.TraktId) is { } known) return known;
        var target = entry.ToIdentity().Target;
        return _memory.All()
            .Where(kv => kv.Value.Identity is { } i && i.Target == target && PotPlayerPlayer.CanPlay(kv.Key))
            .OrderByDescending(kv => kv.Value.At ?? DateTimeOffset.MinValue)
            .Select(kv => kv.Key)
            .FirstOrDefault();
    }

    /// <summary>The History page's Play button: opens the item in PotPlayer (a stream as a stream), so it carries on where PotPlayer left it.</summary>
    public PlayStart Play(HistoryEntry entry)
    {
        var result = PotPlayerPlayer.Play(PlayLocationFor(entry), Settings.PotPlayerPath);
        Log?.Invoke(result switch   // the address itself is never logged: a stream address can hold an access token
        {
            PlayStart.Started => "Playing in PotPlayer (from History): " + MediaLabel.Of(entry.ToIdentity()),
            PlayStart.FileMissing => "Could not play: the file is not there any more: " + MediaLabel.Of(entry.ToIdentity()),
            PlayStart.PotPlayerNotFound => "Could not play: PotPlayer was not found.",
            PlayStart.NotPlayable => "Could not play: Markt does not know where this was played from: " + MediaLabel.Of(entry.ToIdentity()),
            _ => "Could not start PotPlayer.",
        });
        return result;
    }

    /// <summary>The History page's "Mark as watched": records the item on Trakt now and updates its History entry.</summary>
    public async Task<ManualWatchOutcome> MarkWatchedAsync(HistoryEntry entry, CancellationToken ct = default)
    {
        var outcome = await _manualWatch.MarkWatchedAsync(entry, ct);
        Log?.Invoke(outcome switch
        {
            ManualWatchOutcome.Recorded => "Marked as watched on Trakt (by you): " + MediaLabel.Of(entry.ToIdentity()),
            ManualWatchOutcome.Rejected => "Trakt did not accept: " + MediaLabel.Of(entry.ToIdentity()),
            ManualWatchOutcome.SignInNeeded => "Could not mark it as watched: Trakt sign-in required.",
            _ => "Could not mark it as watched: Trakt could not be reached.",
        });
        return outcome;
    }

    /// <summary>True once Trakt has been asked whether this History item is already watched.</summary>
    public bool IsWatchChecked(HistoryEntry entry) => _manualWatch.IsChecked(entry);

    /// <summary>Asks Trakt which History items are already watched (any device) and marks them; <paramref name="onChecked"/> runs after each item.</summary>
    public Task RefreshWatchedFromTraktAsync(Action onChecked, CancellationToken ct = default, Func<IReadOnlyList<HistoryEntry>>? shown = null) =>
        _manualWatch.RefreshAllWatchedAsync(shown ?? (() => History.Entries.Take(100).ToList()), perPass: 40, maxPasses: 4, onChecked, ct);

    /// <summary>The History page's "Watched" pressed again: takes the newest watch off Trakt.</summary>
    public async Task<ManualUnwatchResult> MarkNotWatchedAsync(HistoryEntry entry, CancellationToken ct = default)
    {
        var result = await _manualWatch.MarkNotWatchedAsync(entry, ct);
        Log?.Invoke(result.Outcome switch
        {
            ManualWatchOutcome.Recorded => (result.StillWatched ? "Took the latest watch off Trakt (older ones remain): " : "Marked as not watched on Trakt (by you): ") + MediaLabel.Of(entry.ToIdentity()),
            ManualWatchOutcome.Rejected => "Trakt did not accept: " + MediaLabel.Of(entry.ToIdentity()),
            ManualWatchOutcome.SignInNeeded => "Could not mark it as not watched: Trakt sign-in required.",
            _ => "Could not mark it as not watched: Trakt could not be reached.",
        });
        return result;
    }

    /// <summary>How many videos watched without a connection are waiting to be recorded.</summary>
    public int OfflineWatchCount => _offline.Count;

    /// <summary>Search Trakt by name while the person types (movies and shows, best match first). Empty on any problem.</summary>
    public async Task<IReadOnlyList<PromptCandidate>> SearchCandidatesAsync(string query, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length < 2) return Array.Empty<PromptCandidate>();
        try
        {
            var found = await _api.SearchAsync(query, SearchKinds.Both, 10, ct);
            return found.Select(c => new PromptCandidate(c, 0)).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TraktApiException or TaskCanceledException)
        {
            if (!ct.IsCancellationRequested) Log?.Invoke("Search failed: " + (ex.InnerException?.Message ?? ex.Message));
            return Array.Empty<PromptCandidate>();
        }
    }

    /// <summary>The list-size poster of an identified item (the file path, or null).</summary>
    public Task<string?> GetListPosterAsync(MediaIdentity identity, CancellationToken ct = default) =>
        Artwork is { } a ? a.GetListPosterAsync(identity, ct) : Task.FromResult<string?>(null);

    /// <summary>A small poster for a search result. <paramref name="type"/> is "movies" or "shows".</summary>
    public Task<string?> GetThumbPosterAsync(string type, int traktId, CancellationToken ct = default) =>
        Artwork is { } a ? a.GetThumbAsync(type, traktId, ct) : Task.FromResult<string?>(null);

    /// <summary>What was known about the account last time (name, and the picture if it is still saved): instant, no network.</summary>
    public HostProfile? CachedProfile()
    {
        if (_profiles.Load() is not { } snap) return null;
        var file = Settings.ShowArtwork && snap.AvatarUrl is { } url ? _images.TryGetCached(url) : null;
        return new HostProfile(snap.Name, file);
    }

    /// <summary>
    /// Asks Trakt for the name and picture (the picture is downloaded once and kept 30 days). Null when Trakt could not be reached
    /// right now, so the caller can try again later; the answer is saved for the next start.
    /// </summary>
    public async Task<HostProfile?> TryGetProfileAsync(CancellationToken ct = default)
    {
        try
        {
            var p = await _api.GetProfileAsync(ct);
            string? file = null;
            string? usedUrl = null;
            if (Settings.ShowArtwork)
            {
                var urls = new List<string>();
                if (p.UserId is { } userId) urls.Add(TraktMedia.Avatar(userId));   // Trakt's own address for avatars
                if (p.AvatarUrl is { } given) urls.Add(given);                     // otherwise whatever the API handed out
                foreach (var url in urls)
                {
                    file = await _images.GetFileAsync(url, ct);
                    if (file is not null) { usedUrl = url; break; }
                }
                if (file is null)
                    Log?.Invoke(urls.Count == 0
                        ? "Profile picture: Trakt gave neither a user id nor a picture address."
                        : "Profile picture: could not be downloaded from " + string.Join(", ", urls.Select(u => new Uri(u).Host).Distinct()) + ".");
            }
            _profiles.Save(p.Username, usedUrl ?? p.AvatarUrl);
            return new HostProfile(p.Username, file);
        }
        catch (Exception ex) when (ex is HttpRequestException or TraktApiException or NotSignedInException
                                       or ReauthenticationRequiredException or TaskCanceledException)
        {
            if (!ct.IsCancellationRequested) Log?.Invoke("Trakt profile: not reachable yet (" + (ex.InnerException?.Message ?? ex.Message) + ").");
            return null;
        }
    }

    /// <summary>Runs until PotPlayer has closed (or never started within <paramref name="waitForPlayer"/>).</summary>
    public async Task RunAsync(TimeSpan waitForPlayer, CancellationToken ct)
    {
        if (_startupWarning is not null) Log?.Invoke(_startupWarning);

        // Anything that could not be delivered earlier (offline, crash, restart): check Trakt and deliver, without blocking startup.
        var startupRecovery = _pending.Items.Count > 0 ? Task.Run(() => RecoverAndReportAsync(CancellationToken.None)) : Task.CompletedTask;

        // Offline watches are offered while PotPlayer runs; the loop ends with the engine.
        using var offlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var offlineLoop = _reconciler is null
            ? Task.CompletedTask
            : Task.Run(() => _reconciler.RunLoopAsync(() => Settings.TrackOffline, () => _coordinator.CurrentSessionId is not null, offlineCts.Token), CancellationToken.None);

        try { await _engine.RunAsync(waitForPlayer, ct); }
        catch (OperationCanceledException) { }
        offlineCts.Cancel();
        await offlineLoop;

        await startupRecovery;
        foreach (var p in _coordinator.TakePending()) _pending.Add(p);
        if (_pending.Items.Count > 0)
        {
            Log?.Invoke($"{_pending.Items.Count} finished item(s) still need to reach Trakt; trying once more...");
            using var last = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await RecoverAndReportAsync(last.Token);
            if (_pending.Items.Count > 0)
                Log?.Invoke($"{_pending.Items.Count} item(s) saved; Markt will deliver them the next time it runs.");
        }
    }

    private async Task RecoverAndReportAsync(CancellationToken ct)
    {
        var report = await _pending.RecoverAsync(ct);
        foreach (var item in report.Items)
            Log?.Invoke(item.Outcome switch
            {
                RecoveryOutcome.AlreadyOnTrakt => $"Already on Trakt, no duplicate added: {MediaLabel.Of(item.Item.Identity)}",
                RecoveryOutcome.Delivered => $"Delivered to Trakt with its original watch time: {MediaLabel.Of(item.Item.Identity)}",
                RecoveryOutcome.Dropped => $"Trakt would not accept it, so it was dropped: {MediaLabel.Of(item.Item.Identity)}",
                _ => $"Still waiting for Trakt: {MediaLabel.Of(item.Item.Identity)}",
            });
    }

    private static (string Title, string? Subtitle) Names(MediaIdentity id) =>
        id is { Season: { } s, Episode: { } e }
            ? (id.Title, $"S{s:00}E{e:00}" + (string.IsNullOrEmpty(id.EpisodeTitle) ? "" : " – " + id.EpisodeTitle))
            : (id.Year is { } y ? $"{id.Title} ({y})" : id.Title, null);

    private static string Describe(IdentificationOutcome o) => o switch
    {
        Identified { Source: "memory" } d => $"Identified (remembered): {MediaLabel.Of(d.Identity)}",
        Identified d => $"Identified: {MediaLabel.Of(d.Identity)}{(d.Confidence is { } c ? $" ({c:0}% match)" : "")} [{d.Source}]",
        Skipped s => $"Ignored this video ({s.Reason}). Nothing was sent.",
        Unidentified u => $"Not identified ({u.Reason}) Nothing was sent to your Trakt history.",
        _ => o.ToString() ?? "",
    };

    private static string Describe(CoordinatorNotice n) => n.Kind switch
    {
        NoticeKind.SyncActive => $"Trakt synchronization active: {(n.Identity is { } i ? MediaLabel.Of(i) : "")}",
        NoticeKind.WatchedRecorded => $"Marked as watched on Trakt: {(n.Identity is { } i ? MediaLabel.Of(i) : "")}",
        NoticeKind.NotMarkedWatched => n.Detail ?? "Not marked as watched.",
        NoticeKind.SyncUnavailable => "Trakt connection unavailable (identification is unaffected).",
        NoticeKind.SignInRequired => "Trakt sign-in required: open Connection and press Connect.",
        NoticeKind.ItemRejected => n.Detail ?? "Trakt did not accept this item.",
        NoticeKind.LiveUpdateRejected => n.Detail ?? "Trakt did not accept a live update.",
        _ => n.Kind.ToString(),
    };
}

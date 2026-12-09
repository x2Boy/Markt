using System.Text.Json;
using Markt.Trakt;

namespace Markt.Core;

public interface ITraktHistory
{
    Task<int> CountAsync(ScrobbleTarget target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
    Task<HistoryResult> AddAsync(ScrobbleTarget target, DateTimeOffset watchedAt, CancellationToken ct);

    /// <summary>Is the item already in the Trakt history (watched on any device)? Null when that could not be found out.</summary>
    Task<bool?> IsWatchedAsync(ScrobbleTarget target, CancellationToken ct) => Task.FromResult<bool?>(null);

    /// <summary>Takes the newest watch of the item off Trakt (the History page's "Watched" button pressed again).</summary>
    Task<UnwatchResult> RemoveLatestAsync(ScrobbleTarget target, CancellationToken ct) =>
        Task.FromResult(new UnwatchResult(ScrobbleStatus.Error));
}

public sealed class TraktHistory(TraktApiClient api) : ITraktHistory
{
    public Task<int> CountAsync(ScrobbleTarget target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        api.CountHistoryAsync(target, from, to, ct);

    public Task<HistoryResult> AddAsync(ScrobbleTarget target, DateTimeOffset watchedAt, CancellationToken ct) =>
        api.AddToHistoryAsync(target, watchedAt, ct);

    public Task<bool?> IsWatchedAsync(ScrobbleTarget target, CancellationToken ct) =>
        api.IsWatchedAsync(target, ct);

    public Task<UnwatchResult> RemoveLatestAsync(ScrobbleTarget target, CancellationToken ct) =>
        api.RemoveLatestFromHistoryAsync(target, ct);
}

public interface IPendingStore
{
    IReadOnlyList<PendingScrobble> Load();
    void Save(IReadOnlyList<PendingScrobble> items);
}

/// <summary>Finished-but-undelivered items, kept on disk so a crash, a restart or a long outage cannot lose them.
/// Contains Trakt ids and titles only: no file paths, no URLs, no tokens.</summary>
public sealed class JsonPendingStore : IPendingStore
{
    private sealed record Stored(string Kind, int TraktId, string? Title, int? Year, int? Season, int? Episode,
        string? EpisodeTitle, int? ShowTraktId, double ProgressPercent, DateTimeOffset EndedAt);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly string _path;

    public JsonPendingStore(string? path = null) => _path = path ?? Path.Combine(MarktPaths.AppDataDir, "pending.json");

    public IReadOnlyList<PendingScrobble> Load()
    {
        if (!File.Exists(_path)) return Array.Empty<PendingScrobble>();
        try
        {
            return (JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(_path)) ?? new())
                .Select(s =>
                {
                    ScrobbleTarget t = s.Kind == "episode" ? new EpisodeTarget(s.TraktId) : new MovieTarget(s.TraktId);
                    return new PendingScrobble(new MediaIdentity(t, s.Title ?? "", s.Year, s.Season, s.Episode, s.EpisodeTitle, s.ShowTraktId),
                        s.ProgressPercent, s.EndedAt);
                }).ToList();
        }
        catch (JsonException) { return Array.Empty<PendingScrobble>(); }
    }

    public void Save(IReadOnlyList<PendingScrobble> items)
    {
        var list = items.Select(p =>
        {
            var i = p.Identity;
            return new Stored(i.Target is EpisodeTarget ? "episode" : "movie",
                i.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)i.Target).TraktId,
                i.Title, i.Year, i.Season, i.Episode, i.EpisodeTitle, i.ShowTraktId, p.ProgressPercent, p.EndedAt);
        }).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Pretty));
        File.Move(tmp, _path, overwrite: true);
    }
}

public enum RecoveryOutcome { AlreadyOnTrakt, Delivered, Dropped, StillPending }
public sealed record RecoveryItem(PendingScrobble Item, RecoveryOutcome Outcome);

public sealed record RecoveryReport(IReadOnlyList<RecoveryItem> Items)
{
    public int Count(RecoveryOutcome o) => Items.Count(i => i.Outcome == o);
}

/// <summary>
/// Holds finished items that Trakt did not receive and delivers them later WITHOUT replaying stale events: for each item it
/// first asks Trakt whether the watch is already there (the earlier request may actually have arrived, or another app may
/// have recorded it) and only if not, adds it to the history with its original watch time. Stops at the first network
/// problem and keeps everything not yet delivered.
/// </summary>
public sealed class PendingManager
{
    private readonly IPendingStore _store;
    private readonly ITraktHistory _history;
    private readonly object _lock = new();
    private readonly List<PendingScrobble> _items;

    /// <summary>An existing history entry this close to the original watch time counts as "already recorded".</summary>
    public TimeSpan DuplicateWindow { get; init; } = TimeSpan.FromHours(12);

    public PendingManager(IPendingStore store, ITraktHistory history)
    {
        _store = store;
        _history = history;
        _items = store.Load().ToList();
    }

    public IReadOnlyList<PendingScrobble> Items { get { lock (_lock) return _items.ToList(); } }

    public void Add(PendingScrobble item)
    {
        lock (_lock)
        {
            _items.Add(item);
            _store.Save(_items.ToList());
        }
    }

    public async Task<RecoveryReport> RecoverAsync(CancellationToken ct)
    {
        var results = new List<RecoveryItem>();
        var networkDown = false;

        foreach (var p in Items)
        {
            if (networkDown) { results.Add(new RecoveryItem(p, RecoveryOutcome.StillPending)); continue; }
            try
            {
                var existing = await _history.CountAsync(p.Identity.Target, p.EndedAt - DuplicateWindow, p.EndedAt + DuplicateWindow, ct);
                if (existing > 0) { results.Add(new RecoveryItem(p, RecoveryOutcome.AlreadyOnTrakt)); continue; }

                var r = await _history.AddAsync(p.Identity.Target, p.EndedAt, ct);
                results.Add(new RecoveryItem(p, r.Status switch
                {
                    ScrobbleStatus.Ok => RecoveryOutcome.Delivered,
                    ScrobbleStatus.NotFound or ScrobbleStatus.Rejected => RecoveryOutcome.Dropped,   // Trakt will never accept it
                    _ => RecoveryOutcome.StillPending,
                }));
                if (r.Status is ScrobbleStatus.Unauthorized or ScrobbleStatus.RateLimited or ScrobbleStatus.ServerError or ScrobbleStatus.Error)
                    networkDown = true;
            }
            catch (TraktApiException t) when (t.StatusCode is 404 or 422)
            {
                results.Add(new RecoveryItem(p, RecoveryOutcome.Dropped));
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or TraktApiException
                                            or NotSignedInException or ReauthenticationRequiredException) && !ct.IsCancellationRequested)
            {
                results.Add(new RecoveryItem(p, RecoveryOutcome.StillPending));
                networkDown = true;
            }
        }

        lock (_lock)
        {
            foreach (var r in results.Where(r => r.Outcome != RecoveryOutcome.StillPending)) _items.Remove(r.Item);
            _store.Save(_items.ToList());
        }
        return new RecoveryReport(results);
    }
}

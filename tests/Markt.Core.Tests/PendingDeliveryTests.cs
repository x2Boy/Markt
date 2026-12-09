using Markt.Core;
using Markt.Trakt;
using Xunit;

public sealed class FakeHistory : ITraktHistory
{
    public int ExistingCount { get; set; }
    public Func<HistoryResult> AddResult { get; set; } = () => new HistoryResult(ScrobbleStatus.Ok, 1, 201);
    public Exception? ThrowOnCount { get; set; }
    public List<(ScrobbleTarget Target, DateTimeOffset From, DateTimeOffset To)> Queries { get; } = new();
    public List<(ScrobbleTarget Target, DateTimeOffset At)> Added { get; } = new();
    public List<ScrobbleTarget> Removed { get; } = new();
    public List<ScrobbleTarget> Asked { get; } = new();
    public Func<ScrobbleTarget, bool?> IsWatchedResult { get; set; } = _ => false;
    public Task<bool?> IsWatchedAsync(ScrobbleTarget target, CancellationToken ct)
    {
        Asked.Add(target);
        return Task.FromResult(IsWatchedResult(target));
    }
    public Func<UnwatchResult> RemoveResult { get; set; } = () => new UnwatchResult(ScrobbleStatus.Ok, false, 200);

    public Task<UnwatchResult> RemoveLatestAsync(ScrobbleTarget target, CancellationToken ct)
    {
        Removed.Add(target);
        return Task.FromResult(RemoveResult());
    }

    public Task<int> CountAsync(ScrobbleTarget target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        Queries.Add((target, from, to));
        if (ThrowOnCount is not null) throw ThrowOnCount;
        return Task.FromResult(ExistingCount);
    }

    public Task<HistoryResult> AddAsync(ScrobbleTarget target, DateTimeOffset watchedAt, CancellationToken ct)
    {
        Added.Add((target, watchedAt));
        return Task.FromResult(AddResult());
    }
}

public sealed class MemoryPendingStore(params PendingScrobble[] initial) : IPendingStore
{
    public List<PendingScrobble> Saved { get; private set; } = initial.ToList();
    public int Saves { get; private set; }
    public IReadOnlyList<PendingScrobble> Load() => Saved.ToList();
    public void Save(IReadOnlyList<PendingScrobble> items) { Saved = items.ToList(); Saves++; }
}

public class PendingDeliveryTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 17, 21, 30, 0, TimeSpan.Zero);

    private static PendingScrobble Ep(int episodeId = 777, DateTimeOffset? at = null) =>
        new(new MediaIdentity(new EpisodeTarget(episodeId), "Killing Eve", 2018, 3, 1, "Slowly Slowly Catchy Monkey", 126924), 100, at ?? T);

    [Fact]
    public async Task Missing_item_is_added_with_its_original_watch_time_after_checking_history()
    {
        var store = new MemoryPendingStore(Ep());
        var history = new FakeHistory();
        var m = new PendingManager(store, history);

        var report = await m.RecoverAsync(CancellationToken.None);

        Assert.Equal(RecoveryOutcome.Delivered, Assert.Single(report.Items).Outcome);
        Assert.Equal((new EpisodeTarget(777), T), Assert.Single(history.Added));
        var q = Assert.Single(history.Queries);                                   // it looked BEFORE adding
        Assert.Equal(T - TimeSpan.FromHours(12), q.From);
        Assert.Equal(T + TimeSpan.FromHours(12), q.To);
        Assert.Empty(m.Items);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task Item_already_on_trakt_is_not_added_again()
    {
        // e.g. the original "stop" actually arrived although the answer was lost, or another app recorded the watch
        var store = new MemoryPendingStore(Ep());
        var history = new FakeHistory { ExistingCount = 1 };
        var m = new PendingManager(store, history);

        var report = await m.RecoverAsync(CancellationToken.None);

        Assert.Equal(RecoveryOutcome.AlreadyOnTrakt, Assert.Single(report.Items).Outcome);
        Assert.Empty(history.Added);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task Network_failure_keeps_every_item_and_stops_trying()
    {
        var store = new MemoryPendingStore(Ep(1), Ep(2));
        var history = new FakeHistory { ThrowOnCount = new HttpRequestException("offline") };
        var m = new PendingManager(store, history);

        var report = await m.RecoverAsync(CancellationToken.None);

        Assert.All(report.Items, i => Assert.Equal(RecoveryOutcome.StillPending, i.Outcome));
        Assert.Equal(2, m.Items.Count);
        Assert.Equal(2, store.Saved.Count);
        Assert.Single(history.Queries);                                           // did not hammer a dead connection
    }

    [Fact]
    public async Task Server_trouble_keeps_the_item_for_next_time()
    {
        var store = new MemoryPendingStore(Ep());
        var history = new FakeHistory { AddResult = () => new HistoryResult(ScrobbleStatus.ServerError, 0, 503) };
        var m = new PendingManager(store, history);
        var report = await m.RecoverAsync(CancellationToken.None);
        Assert.Equal(RecoveryOutcome.StillPending, Assert.Single(report.Items).Outcome);
        Assert.Single(m.Items);
    }

    [Fact]
    public async Task Item_that_trakt_will_never_accept_is_dropped()
    {
        var store = new MemoryPendingStore(Ep());
        var history = new FakeHistory { AddResult = () => new HistoryResult(ScrobbleStatus.NotFound, 0, 200) };
        var m = new PendingManager(store, history);
        var report = await m.RecoverAsync(CancellationToken.None);
        Assert.Equal(RecoveryOutcome.Dropped, Assert.Single(report.Items).Outcome);
        Assert.Empty(m.Items);
    }

    [Fact]
    public async Task Signed_out_keeps_the_item()
    {
        var store = new MemoryPendingStore(Ep());
        var history = new FakeHistory { ThrowOnCount = new NotSignedInException() };
        var m = new PendingManager(store, history);
        var report = await m.RecoverAsync(CancellationToken.None);
        Assert.Equal(RecoveryOutcome.StillPending, Assert.Single(report.Items).Outcome);
        Assert.Single(m.Items);
    }

    [Fact]
    public void Added_items_are_saved_immediately()
    {
        var store = new MemoryPendingStore();
        var m = new PendingManager(store, new FakeHistory());
        m.Add(Ep());
        Assert.Single(store.Saved);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public void Items_survive_a_restart_through_the_json_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-pending-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var movie = new PendingScrobble(new MediaIdentity(new MovieTarget(157336), "Interstellar", 2014), 97.5, T);
            new PendingManager(new JsonPendingStore(path), new FakeHistory()).Add(Ep());
            new PendingManager(new JsonPendingStore(path), new FakeHistory()).Add(movie);

            var reloaded = new PendingManager(new JsonPendingStore(path), new FakeHistory()).Items;

            Assert.Equal(2, reloaded.Count);
            Assert.Equal(Ep(), reloaded[0]);
            Assert.Equal(movie, reloaded[1]);
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("http", text);                                  // no URLs
            Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

using Markt.Core;
using Markt.Trakt;
using Xunit;

public class ManualWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 6, 30, 0, TimeSpan.Zero);
    private static readonly MediaIdentity Movie = new(new MovieTarget(55), "The Odyssey", 2026);

    private static (HistoryStore Store, string Path) NewStore()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-history-" + Guid.NewGuid().ToString("N") + ".json");
        return (new HistoryStore(path), path);
    }

    [Fact]
    public async Task Marking_an_item_records_it_on_trakt_and_in_history()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var entry = store.Entries[0];
            var history = new FakeHistory();
            var service = new ManualWatchService(history, store, new FixedTime(Now));

            var outcome = await service.MarkWatchedAsync(entry, CancellationToken.None);

            Assert.Equal(ManualWatchOutcome.Recorded, outcome);
            Assert.Equal((new MovieTarget(55), Now), Assert.Single(history.Added));
            Assert.True(HistoryStatus.IsWatched(store.Entries[0].Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Marking_one_play_marks_every_play_of_the_same_item_and_later_plays_start_watched()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddDays(-2));
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var older = store.Entries.Single(e => e.At == Now.AddDays(-2));
            var service = new ManualWatchService(new FakeHistory(), store, new FixedTime(Now));

            await service.MarkWatchedAsync(older, CancellationToken.None);

            Assert.All(store.Entries, e => Assert.True(HistoryStatus.IsWatched(e.Status)));
            store.RecordIdentified(Movie, "memory", Now.AddMinutes(5));      // opened again later
            Assert.True(HistoryStatus.IsWatched(store.Entries[0].Status));
            Assert.True(store.IsWatched(store.Entries[0]));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Pressing_watched_again_takes_it_off_trakt_and_off_every_play()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddDays(-2));
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var history = new FakeHistory();
            var service = new ManualWatchService(history, store, new FixedTime(Now));
            await service.MarkWatchedAsync(store.Entries[0], CancellationToken.None);

            var result = await service.MarkNotWatchedAsync(store.Entries[0], CancellationToken.None);

            Assert.Equal(ManualWatchOutcome.Recorded, result.Outcome);
            Assert.Equal(new MovieTarget(55), Assert.Single(history.Removed));
            Assert.All(store.Entries, e => Assert.False(HistoryStatus.IsWatched(e.Status)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Items_already_watched_on_trakt_show_as_watched_after_the_check()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddHours(-2));
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));          // the same item twice: Trakt is asked once
            var history = new FakeHistory { IsWatchedResult = _ => true };
            var service = new ManualWatchService(history, store, new FixedTime(Now));
            Assert.False(service.IsChecked(store.Entries[0]));

            var steps = 0;
            await service.RefreshWatchedAsync(store.Entries, 40, () => steps++, CancellationToken.None);

            Assert.Single(history.Asked);
            Assert.Equal(1, steps);
            Assert.True(service.IsChecked(store.Entries[0]));
            Assert.All(store.Entries, e => Assert.True(HistoryStatus.IsWatched(e.Status)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task When_trakt_cannot_be_asked_the_button_still_gets_enabled_and_nothing_is_marked()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var history = new FakeHistory { IsWatchedResult = _ => null };
            var service = new ManualWatchService(history, store, new FixedTime(Now));

            await service.RefreshWatchedAsync(store.Entries, 40, () => { }, CancellationToken.None);

            Assert.True(service.IsChecked(store.Entries[0]));
            Assert.False(HistoryStatus.IsWatched(store.Entries[0].Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task An_older_watch_on_trakt_keeps_the_item_watched()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordWatched(Movie, "offline", Now.AddDays(-3));
            var history = new FakeHistory { RemoveResult = () => new UnwatchResult(ScrobbleStatus.Ok, StillWatched: true) };
            var service = new ManualWatchService(history, store, new FixedTime(Now));

            var result = await service.MarkNotWatchedAsync(store.Entries[0], CancellationToken.None);

            Assert.True(result.StillWatched);
            Assert.True(HistoryStatus.IsWatched(store.Entries[0].Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task A_refused_unwatch_changes_nothing()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordWatched(Movie, "offline", Now.AddDays(-3));
            var history = new FakeHistory { RemoveResult = () => new UnwatchResult(ScrobbleStatus.ServerError) };
            var service = new ManualWatchService(history, store, new FixedTime(Now));

            Assert.Equal(ManualWatchOutcome.Unreachable, (await service.MarkNotWatchedAsync(store.Entries[0], CancellationToken.None)).Outcome);
            Assert.True(HistoryStatus.IsWatched(store.Entries[0].Status));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(ScrobbleStatus.Unauthorized, ManualWatchOutcome.SignInNeeded)]
    [InlineData(ScrobbleStatus.NotFound, ManualWatchOutcome.Rejected)]
    [InlineData(ScrobbleStatus.Rejected, ManualWatchOutcome.Rejected)]
    [InlineData(ScrobbleStatus.ServerError, ManualWatchOutcome.Unreachable)]
    [InlineData(ScrobbleStatus.RateLimited, ManualWatchOutcome.Unreachable)]
    public async Task A_refusal_changes_nothing_and_says_why(ScrobbleStatus status, ManualWatchOutcome expected)
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var history = new FakeHistory { AddResult = () => new HistoryResult(status, 0, 500) };
            var service = new ManualWatchService(history, store, new FixedTime(Now));

            Assert.Equal(expected, await service.MarkWatchedAsync(store.Entries[0], CancellationToken.None));
            Assert.False(HistoryStatus.IsWatched(store.Entries[0].Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task No_connection_is_reported_not_thrown()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now.AddHours(-1));
            var history = new ThrowingHistory(new HttpRequestException("offline"));
            var service = new ManualWatchService(history, store, new FixedTime(Now));
            Assert.Equal(ManualWatchOutcome.Unreachable, await service.MarkWatchedAsync(store.Entries[0], CancellationToken.None));
        }
        finally { File.Delete(path); }
    }

    private sealed class ThrowingHistory(Exception ex) : ITraktHistory
    {
        public Task<int> CountAsync(ScrobbleTarget target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => throw ex;
        public Task<HistoryResult> AddAsync(ScrobbleTarget target, DateTimeOffset watchedAt, CancellationToken ct) => throw ex;
    }

    [Fact]
    public void An_offline_watch_goes_in_at_its_real_time_below_newer_entries()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now);
            store.RecordWatched(new MediaIdentity(new MovieTarget(9), "Older film", 2020), "offline", Now.AddDays(-1));

            Assert.Equal(new[] { "The Odyssey", "Older film" }, store.Entries.Select(e => e.Title).ToArray());
            Assert.True(HistoryStatus.IsWatched(store.Entries[1].Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Playing_the_same_movie_again_does_not_replace_an_older_entry_that_is_far_away_in_time()
    {
        var (store, path) = NewStore();
        try
        {
            store.RecordIdentified(Movie, "auto", Now);
            store.RecordWatched(Movie, "offline", Now.AddDays(-1));         // yesterday, offline

            Assert.Equal(2, store.Entries.Count);
        }
        finally { File.Delete(path); }
    }
}

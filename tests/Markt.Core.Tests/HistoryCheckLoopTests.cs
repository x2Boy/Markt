using Markt.Core;
using Markt.Trakt;
using Xunit;

/// <summary>
/// The History page asks Trakt which of its items are already watched. Whenever a pass finished it looked at the list again and went again
/// while anything was still unchecked. If an answer from Trakt could not be read (an error page instead of data, a cut connection of a kind
/// that was not expected) the item stayed "unchecked" for ever, so the page rebuilt itself and asked again, without pause, until the PC ran
/// out of memory. These tests keep every way of failing from leaving an item unchecked, and cap the number of passes.
/// </summary>
public class HistoryCheckLoopTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static (ManualWatchService Service, HistoryStore Store, FakeHistory Trakt, string Path) Make(int items)
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-loop-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new HistoryStore(path);
        for (var i = 1; i <= items; i++) store.RecordIdentified(new MediaIdentity(new MovieTarget(i), "Movie " + i, 2020), "auto", T.AddMinutes(i));
        var trakt = new FakeHistory();
        return (new ManualWatchService(trakt, store), store, trakt, path);
    }

    /// <summary>What the History page did after a pass: look again, and go again while anything is unchecked.</summary>
    private static async Task<int> PagePassesUntilQuiet(ManualWatchService service, HistoryStore store, int give = 50)
    {
        var passes = 0;
        while (store.Entries.Any(e => !service.IsChecked(e)) && passes < give)
        {
            passes++;
            try { await service.RefreshWatchedAsync(store.Entries, 40, () => { }, CancellationToken.None); }
            catch (Exception) { /* the page logged it and looked again */ }
        }
        return passes;
    }

    private static Exception[] Failures() => new Exception[]
    {
        new System.Text.Json.JsonException("<html>blocked</html>"),                  // an error page instead of Trakt's answer
        new InvalidOperationException("odd answer"),
        new IOException("connection closed while reading"),
        new System.Security.Authentication.AuthenticationException("handshake"),
        new HttpRequestException("no route"),
        new TraktApiException(500),
    };

    [Fact]
    public async Task An_answer_that_cannot_be_read_still_counts_as_checked_so_the_page_does_not_ask_again_and_again()
    {
        foreach (var failure in Failures())
        {
            var (service, store, trakt, path) = Make(5);
            try
            {
                trakt.IsWatchedResult = _ => throw failure;
                var passes = await PagePassesUntilQuiet(service, store);
                Assert.True(passes <= 2, $"{failure.GetType().Name}: the page went {passes} times and was still not done");
                Assert.All(store.Entries, e => Assert.True(service.IsChecked(e), failure.GetType().Name));
                Assert.True(trakt.Asked.Count <= 5, failure.GetType().Name);          // each item was asked about once, not over and over
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public async Task One_failing_item_does_not_stop_the_others_from_being_checked()
    {
        var (service, store, trakt, path) = Make(4);
        try
        {
            trakt.IsWatchedResult = t => t is MovieTarget { TraktId: 2 } ? throw new InvalidOperationException("bad") : t is MovieTarget { TraktId: 3 };
            await service.RefreshWatchedAsync(store.Entries, 40, () => { }, CancellationToken.None);
            Assert.All(store.Entries, e => Assert.True(service.IsChecked(e)));
            Assert.True(HistoryStatus.IsWatched(store.Entries.Single(e => e.TraktId == 3).Status));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task A_long_list_is_finished_in_a_few_passes_and_then_the_page_stops()
    {
        var (service, store, trakt, path) = Make(100);
        try
        {
            var passes = await PagePassesUntilQuiet(service, store);
            Assert.Equal(3, passes);                                            // 40 + 40 + 20
            Assert.Equal(100, trakt.Asked.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Check_all_stops_when_cancelled_and_does_not_report_a_finished_list()
    {
        var (service, store, _, path) = Make(10);
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var done = await service.RefreshAllWatchedAsync(() => store.Entries, 40, 5, () => { }, cts.Token);
            Assert.Equal(0, done);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Check_all_never_makes_more_passes_than_it_was_given()
    {
        var (service, store, trakt, path) = Make(100);
        try
        {
            var done = await service.RefreshAllWatchedAsync(() => store.Entries, 10, 3, () => { }, CancellationToken.None);
            Assert.Equal(30, done);
            Assert.Equal(30, trakt.Asked.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Check_all_stops_as_soon_as_a_pass_makes_no_progress()
    {
        var (service, store, trakt, path) = Make(5);
        try
        {
            var done = await service.RefreshAllWatchedAsync(() => store.Entries, 40, 100, () => { }, CancellationToken.None);
            Assert.Equal(5, done);
            var again = await service.RefreshAllWatchedAsync(() => store.Entries, 40, 100, () => { }, CancellationToken.None);
            Assert.Equal(0, again);
            Assert.Equal(5, trakt.Asked.Count);
        }
        finally { File.Delete(path); }
    }
}

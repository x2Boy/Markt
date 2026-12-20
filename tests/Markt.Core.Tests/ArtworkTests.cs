using System.Net;
using Markt.Core;
using Markt.Trakt;
using Xunit;

public sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Urls { get; } = new();
    public List<string?> Authorizations { get; } = new();
    public List<(string UserAgent, Uri? Referrer)> Seen { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Urls.Add(request.RequestUri!.AbsoluteUri);
        Authorizations.Add(request.Headers.Authorization?.ToString());
        Seen.Add((request.Headers.UserAgent.ToString(), request.Headers.Referrer));
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Bytes(params byte[] b) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(b) };
    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}

public abstract class TempFolderTest : IDisposable
{
    protected string Dir { get; } = Path.Combine(Path.GetTempPath(), "markt-test-" + Guid.NewGuid().ToString("N"));
    protected TempFolderTest() => Directory.CreateDirectory(Dir);
    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
}

public class ImageCacheTests : TempFolderTest
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private const string Url = "https://image.tmdb.org/t/p/w342/abc.jpg";

    private (ImageCache Cache, StubHandler Handler, TestClock Clock) Make(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var handler = new StubHandler(respond ?? (_ => StubHandler.Bytes(1, 2, 3)));
        var clock = new TestClock(T0);
        return (new ImageCache(new HttpClient(handler), Path.Combine(Dir, "img"), TimeSpan.FromDays(30), clock, retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero }), handler, clock);
    }

    [Fact]
    public async Task Downloads_once_and_then_serves_from_disk_until_it_is_30_days_old()
    {
        var (cache, handler, clock) = Make();

        var path = await cache.GetFileAsync(Url, CancellationToken.None);
        Assert.NotNull(path);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path!));
        File.SetLastWriteTimeUtc(path!, clock.Now.UtcDateTime);

        clock.Now = T0.AddDays(29);
        Assert.Equal(path, await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Single(handler.Urls);                                     // still the first download only

        clock.Now = T0.AddDays(31);
        await cache.GetFileAsync(Url, CancellationToken.None);
        Assert.Equal(2, handler.Urls.Count);                             // expired: fetched again
    }

    [Fact]
    public async Task A_failed_refresh_keeps_using_the_old_copy()
    {
        var fail = false;
        var (cache, _, clock) = Make(_ => fail ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : StubHandler.Bytes(9));
        var path = (await cache.GetFileAsync(Url, CancellationToken.None))!;
        File.SetLastWriteTimeUtc(path, clock.Now.UtcDateTime);

        clock.Now = T0.AddDays(40);
        fail = true;
        Assert.Equal(path, await cache.GetFileAsync(Url, CancellationToken.None));
    }

    [Fact]
    public async Task Nothing_to_show_when_the_download_fails_and_there_is_no_copy()
    {
        var (cache, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
    }

    [Fact]
    public async Task A_picture_that_does_not_exist_is_not_asked_for_again_straight_away()
    {
        var (cache, handler, clock) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Single(handler.Urls);

        clock.Now = T0.AddHours(7);                       // after the memory runs out it tries again
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Equal(2, handler.Urls.Count);
    }

    [Fact]
    public async Task Requests_identify_themselves_and_a_refusal_is_retried_once_as_if_linked_from_trakt()
    {
        var (cache, handler, _) = Make(r => r.Headers.Referrer is null
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) : StubHandler.Bytes(1, 2));

        Assert.NotNull(await cache.GetFileAsync("https://media.trakt.tv/users/1/avatar.webp?v=2", CancellationToken.None));

        Assert.Equal(2, handler.Seen.Count);
        Assert.Null(handler.Seen[0].Referrer);
        Assert.Equal("https://trakt.tv/", handler.Seen[1].Referrer!.ToString());
        Assert.All(handler.Seen, r => Assert.StartsWith("Markt/", r.UserAgent));
    }

    [Fact]
    public async Task A_refusal_is_reported_as_a_problem_but_a_missing_picture_is_not()
    {
        var (refused, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var problems = new List<string>();
        refused.Problem += problems.Add;
        Assert.Null(await refused.GetFileAsync("https://media.trakt.tv/a.webp", CancellationToken.None));
        Assert.Equal("HTTP 403 from media.trakt.tv", Assert.Single(problems));

        var (missing, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var none = new List<string>();
        missing.Problem += none.Add;
        Assert.Null(await missing.GetFileAsync("https://media.trakt.tv/b.webp", CancellationToken.None));
        Assert.Empty(none);
    }

    [Fact]
    public async Task A_network_failure_is_reported_with_its_reason()
    {
        var (cache, _, _) = Make(_ => throw new HttpRequestException("The SSL connection could not be established"));
        var problems = new List<string>();
        cache.Problem += problems.Add;
        Assert.Null(await cache.GetFileAsync("https://media.trakt.tv/c.webp", CancellationToken.None));
        Assert.Contains("media.trakt.tv", Assert.Single(problems));
        Assert.Contains("SSL connection", problems[0]);
    }

    [Fact]
    public async Task A_saved_picture_can_be_found_without_any_network()
    {
        var (cache, handler, _) = Make();
        Assert.Null(cache.TryGetCached(Url));
        var path = await cache.GetFileAsync(Url, CancellationToken.None);

        Assert.Equal(path, cache.TryGetCached(Url));
        Assert.Single(handler.Urls);                                  // looking it up did not download anything
        Assert.Null(cache.TryGetCached("http://insecure.example/a.jpg"));
    }

    [Fact]
    public async Task Only_https_addresses_are_downloaded()
    {
        var (cache, handler, _) = Make();
        Assert.Null(await cache.GetFileAsync("http://example.com/a.jpg", CancellationToken.None));
        Assert.Null(await cache.GetFileAsync("file:///C:/secret.jpg", CancellationToken.None));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task The_same_picture_requested_twice_at_once_is_downloaded_once()
    {
        var (cache, handler, _) = Make();
        var results = await Task.WhenAll(cache.GetFileAsync(Url, CancellationToken.None), cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Equal(results[0], results[1]);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Prune_removes_only_pictures_older_than_the_keep_time()
    {
        var (cache, _, clock) = Make();
        var fresh = (await cache.GetFileAsync("https://image.tmdb.org/t/p/w92/new.jpg", CancellationToken.None))!;
        var old = (await cache.GetFileAsync("https://image.tmdb.org/t/p/w92/old.jpg", CancellationToken.None))!;
        File.SetLastWriteTimeUtc(fresh, clock.Now.UtcDateTime);
        File.SetLastWriteTimeUtc(old, clock.Now.UtcDateTime.AddDays(-45));

        cache.Prune();

        Assert.True(File.Exists(fresh));
        Assert.False(File.Exists(old));
    }
}


public class ArtworkServiceTests : TempFolderTest
{
    private static readonly MediaIdentity Episode = new(new EpisodeTarget(2), "Killing Eve", 2018, 3, 1, "Slowly", ShowTraktId: 126924);
    private static readonly MediaIdentity Movie = new(new MovieTarget(102156), "Interstellar", 2014);

    private (ArtworkService Service, StubHandler Http, List<int> SeasonLookups) Make(
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null, Dictionary<int, int>? seasons = null)
    {
        var http = new StubHandler(respond ?? (_ => StubHandler.Bytes(7, 7, 7)));
        var cache = new ImageCache(new HttpClient(http), Path.Combine(Dir, "img"), retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });
        var lookups = new List<int>();
        var map = (IReadOnlyDictionary<int, int>)(seasons ?? new Dictionary<int, int> { [3] = 195302 });
        var service = new ArtworkService(cache, (show, _) => { lookups.Add(show); return Task.FromResult(map); }, Path.Combine(Dir, "seasons.json"), heroRetries: Array.Empty<TimeSpan>());
        return (service, http, lookups);
    }

    [Fact]
    public async Task A_season_shows_its_own_poster_soft_first_and_then_the_large_one()
    {
        var (s, http, lookups) = Make();
        var updates = new List<ArtworkUpdate>();

        await s.LoadHeroAsync(Episode, ArtworkKind.Poster, updates.Add, CancellationToken.None);

        Assert.Equal(new[] { ArtworkStage.Tiny, ArtworkStage.Sharp }, updates.Select(u => u.Stage).ToArray());
        Assert.Equal(new[]
        {
            "https://media.trakt.tv/seasons/195302/thumb/poster.webp",
            "https://media.trakt.tv/seasons/195302/large/poster.webp",
        }, http.Urls.ToArray());
        Assert.Equal(new[] { 126924 }, lookups.ToArray());
    }

    [Fact]
    public async Task A_movie_needs_no_lookup_at_all()
    {
        var (s, http, lookups) = Make();
        await s.LoadHeroAsync(Movie, ArtworkKind.Poster, _ => { }, CancellationToken.None);
        Assert.Empty(lookups);
        Assert.Contains("https://media.trakt.tv/movies/102156/large/poster.webp", http.Urls);
    }

    [Fact]
    public async Task A_second_look_and_a_restart_need_no_lookup_and_no_download()
    {
        var (first, http, lookups) = Make();
        await first.LoadHeroAsync(Episode, ArtworkKind.Poster, _ => { }, CancellationToken.None);
        var downloads = http.Urls.Count;

        var updates = new List<ArtworkUpdate>();
        await first.LoadHeroAsync(Episode, ArtworkKind.Poster, updates.Add, CancellationToken.None);
        Assert.Equal(2, updates.Count);
        Assert.Equal(downloads, http.Urls.Count);

        var (restarted, _, lookups2) = Make();      // a new service reading the same files
        await restarted.LoadHeroAsync(Episode, ArtworkKind.Poster, _ => { }, CancellationToken.None);
        Assert.Empty(lookups2);
        Assert.Single(lookups);
    }

    [Fact]
    public async Task A_season_without_its_own_poster_falls_back_to_the_shows()
    {
        var (s, http, _) = Make(r => r.RequestUri!.AbsolutePath.StartsWith("/seasons/")
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : StubHandler.Bytes(1));
        var updates = new List<ArtworkUpdate>();
        await s.LoadHeroAsync(Episode, ArtworkKind.Poster, updates.Add, CancellationToken.None);
        Assert.Contains("https://media.trakt.tv/shows/126924/large/poster.webp", http.Urls);
        Assert.Equal(ArtworkStage.Sharp, updates[^1].Stage);
    }

    [Fact]
    public async Task Large_falls_back_to_medium()
    {
        var (s, http, _) = Make(r => r.RequestUri!.AbsolutePath.Contains("/large/")
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : StubHandler.Bytes(1));
        var updates = new List<ArtworkUpdate>();
        await s.LoadHeroAsync(Movie, ArtworkKind.Poster, updates.Add, CancellationToken.None);
        Assert.Contains("https://media.trakt.tv/movies/102156/medium/poster.webp", http.Urls);
        Assert.Equal(ArtworkStage.Sharp, updates[^1].Stage);
    }

    [Fact]
    public async Task The_backdrop_choice_prefers_the_wide_picture_and_falls_back_to_the_poster()
    {
        var (s, http, _) = Make(r => r.RequestUri!.AbsolutePath.Contains("/fanart")
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : StubHandler.Bytes(1));
        await s.LoadHeroAsync(Episode, ArtworkKind.Backdrop, _ => { }, CancellationToken.None);
        Assert.Equal("https://media.trakt.tv/shows/126924/thumb/fanart.webp", http.Urls[0]);   // tried first
        Assert.Contains(http.Urls, u => u.Contains("/seasons/195302/") && u.Contains("poster"));
    }

    [Fact]
    public void Avatar_and_picture_addresses_follow_trakts_own_scheme()
    {
        Assert.Equal("https://media.trakt.tv/users/18208700/avatar.webp", TraktMedia.Avatar(18208700));
        Assert.Equal("https://media.trakt.tv/movies/102156/large/poster.webp", TraktMedia.Url("movies", 102156, "large", "poster"));
        Assert.Equal("https://media.trakt.tv/seasons/195302/large/poster.webp", TraktMedia.Url("seasons", 195302, "large", "poster"));
    }

    [Fact]
    public async Task Nothing_is_shown_and_nothing_breaks_when_no_picture_exists()
    {
        var (s, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var updates = new List<ArtworkUpdate>();
        await s.LoadHeroAsync(Episode, ArtworkKind.Poster, updates.Add, CancellationToken.None);
        Assert.Empty(updates);
    }

    [Fact]
    public async Task List_posters_use_small_sizes_and_search_results_are_addressed_by_trakt_id()
    {
        var (s, http, _) = Make();
        Assert.NotNull(await s.GetListPosterAsync(Episode, CancellationToken.None));
        Assert.NotNull(await s.GetThumbAsync("shows", 4, CancellationToken.None));
        Assert.Contains("https://media.trakt.tv/seasons/195302/thumb/poster.webp", http.Urls);
        Assert.Contains("https://media.trakt.tv/shows/4/thumb/poster.webp", http.Urls);
    }

    [Fact]
    public async Task The_big_poster_is_the_large_one_and_falls_back_to_medium_then_the_shows_poster()
    {
        var (s, http, _) = Make();
        Assert.NotNull(await s.GetLargePosterAsync(Episode, CancellationToken.None));
        Assert.Equal("https://media.trakt.tv/seasons/195302/large/poster.webp", http.Urls[0]);

        var (noLarge, http2, _) = Make(r => r.RequestUri!.AbsolutePath.Contains("/large/")
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : StubHandler.Bytes(1));
        Assert.NotNull(await noLarge.GetLargePosterAsync(Movie, CancellationToken.None));
        Assert.Contains("https://media.trakt.tv/movies/102156/medium/poster.webp", http2.Urls);

        // a movie nobody has downloaded before (the cache folder is shared inside one test)
        var (none, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Null(await none.GetLargePosterAsync(new MediaIdentity(new MovieTarget(999), "Unknown", 2000), CancellationToken.None));
    }

    [Fact]
    public async Task A_network_problem_is_reported_through_the_event_and_never_thrown()
    {
        var http = new StubHandler(_ => throw new HttpRequestException("offline"));
        var cache = new ImageCache(new HttpClient(http), Path.Combine(Dir, "img"), retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });
        var s = new ArtworkService(cache, (_, _) => throw new HttpRequestException("offline"), Path.Combine(Dir, "seasons.json"));
        string? problem = null;
        s.Problem += m => problem = m;
        await s.LoadHeroAsync(Episode, ArtworkKind.Poster, _ => { }, CancellationToken.None, Array.Empty<TimeSpan>());
        Assert.Equal("offline", problem);
    }

    [Fact]
    public async Task Cancelling_is_silent()
    {
        var (s, _, _) = Make();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        string? problem = null;
        s.Problem += m => problem = m;
        await s.LoadHeroAsync(Episode, ArtworkKind.Poster, _ => { }, cts.Token);
        Assert.Null(problem);
    }
}

public class HistoryStoreTests : TempFolderTest
{
    private static readonly DateTimeOffset T = new(2026, 11, 23, 20, 0, 0, TimeSpan.Zero);
    private static readonly MediaIdentity Ep = new(new EpisodeTarget(777), "Killing Eve", 2018, 3, 1, "Slowly", 126924);
    private static readonly MediaIdentity Mv = new(new MovieTarget(102156), "Interstellar", 2014);

    private HistoryStore Make() => new(Path.Combine(Dir, "history.json"));

    [Fact]
    public void Newest_first_and_survives_a_restart()
    {
        var h = Make();
        h.RecordIdentified(Mv, "confirmed", T);
        h.RecordIdentified(Ep, "auto", T.AddHours(1));

        var again = Make().Entries;
        Assert.Equal(new[] { "Killing Eve", "Interstellar" }, again.Select(e => e.Title).ToArray());
        Assert.Equal(Ep, again[0].ToIdentity());
        Assert.Equal(Mv, again[1].ToIdentity());
    }

    [Fact]
    public void The_same_thing_within_ten_minutes_only_refreshes_its_time()
    {
        var h = Make();
        h.RecordIdentified(Ep, "auto", T);
        h.RecordIdentified(Ep, "memory", T.AddMinutes(5));
        var e = Assert.Single(h.Entries);
        Assert.Equal(T.AddMinutes(5), e.At);

        h.RecordIdentified(Ep, "memory", T.AddHours(3));      // a later viewing is a new entry
        Assert.Equal(2, h.Entries.Count);
    }

    [Fact]
    public void Status_is_updated_on_the_newest_matching_entry_and_the_change_is_announced()
    {
        var h = Make();
        var changes = 0;
        h.Changed += () => changes++;
        h.RecordIdentified(Ep, "auto", T);
        h.SetStatus(Ep, "Marked as watched");
        Assert.Equal("Marked as watched", h.Entries[0].Status);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void It_keeps_only_the_latest_500_and_can_be_cleared()
    {
        var h = Make();
        for (var i = 0; i < HistoryStore.MaxEntries + 20; i++)
            h.RecordIdentified(new MediaIdentity(new MovieTarget(i + 1), "Movie " + i, 2000), "auto", T.AddHours(i));
        Assert.Equal(HistoryStore.MaxEntries, h.Entries.Count);
        Assert.Equal("Movie " + (HistoryStore.MaxEntries + 19), h.Entries[0].Title);

        h.Clear();
        Assert.Empty(Make().Entries);
    }

    [Fact]
    public void Nothing_private_is_stored()
    {
        var h = Make();
        h.RecordIdentified(Ep, "auto", T);
        var text = File.ReadAllText(Path.Combine(Dir, "history.json"));
        Assert.DoesNotContain("\\", text);                     // no path separators
        Assert.DoesNotContain("http", text);
    }
}

public class ProfileCacheTests : TempFolderTest
{
    [Fact]
    public void The_last_known_name_and_picture_address_survive_a_restart()
    {
        var path = Path.Combine(Dir, "profile.json");
        Assert.Null(new ProfileCache(path).Load());

        new ProfileCache(path).Save("elio", "https://media.trakt.tv/users/1/avatar.webp?v=2");

        var loaded = new ProfileCache(path).Load();
        Assert.Equal(new ProfileSnapshot("elio", "https://media.trakt.tv/users/1/avatar.webp?v=2"), loaded);
    }

    [Fact]
    public void A_damaged_file_is_ignored_and_a_blank_name_is_not_saved()
    {
        var path = Path.Combine(Dir, "profile.json");
        File.WriteAllText(path, "{ not json");
        Assert.Null(new ProfileCache(path).Load());

        new ProfileCache(path).Save("  ", null);
        Assert.Null(new ProfileCache(path).Load());
    }
}

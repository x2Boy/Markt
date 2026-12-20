using System.Net;
using System.Text;
using Markt.Identification.Matching;
using Markt.Trakt;
using Xunit;

public class DeviceFlowTests
{
    private const string CodeJson =
        """{"device_code":"dc","user_code":"ABCD1234","verification_url":"https://auth.trakt.tv/activate","expires_in":600,"interval":5}""";

    [Fact]
    public async Task Polls_until_approved_and_sends_only_client_id_and_code()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, CodeJson);
        rig.Handler.Enqueue(HttpStatusCode.BadRequest);
        rig.Handler.Enqueue(HttpStatusCode.BadRequest);
        rig.Handler.Enqueue(HttpStatusCode.OK, rig.TokenJson("AT", "RT"));

        var delays = new List<TimeSpan>();
        string? shown = null;
        var token = await rig.Auth.AuthorizeAsync(c => { shown = c.UserCode; return Task.CompletedTask; },
            (t, _) => { delays.Add(t); return Task.CompletedTask; });

        Assert.Equal("ABCD1234", shown);
        Assert.Equal("AT", token.AccessToken);
        Assert.Equal("RT", token.RefreshToken);
        Assert.Equal(3, delays.Count);

        var r = rig.Handler.Requests;
        Assert.StartsWith("https://auth.trakt.tv/oauth/device/code", r[0].Url);
        Assert.Equal(new[] { "client_id" }, r[0].BodyProperties());
        Assert.Equal(new[] { "client_id", "code" }, r[1].BodyProperties());
        Assert.All(r, x => Assert.Null(x.Authorization));
    }

    [Fact]
    public async Task Slow_down_increases_the_polling_interval()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, CodeJson);
        rig.Handler.Enqueue((HttpStatusCode)429);
        rig.Handler.Enqueue(HttpStatusCode.OK, rig.TokenJson("AT", "RT"));
        var delays = new List<TimeSpan>();
        await rig.Auth.AuthorizeAsync(_ => Task.CompletedTask, (t, _) => { delays.Add(t); return Task.CompletedTask; });
        Assert.Equal(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) }, delays);
    }

    [Theory]
    [InlineData(418, DevicePollStatus.Denied)]
    [InlineData(410, DevicePollStatus.Expired)]
    [InlineData(404, DevicePollStatus.InvalidCode)]
    [InlineData(409, DevicePollStatus.AlreadyUsed)]
    public async Task Failure_statuses_end_the_sign_in(int status, DevicePollStatus expected)
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, CodeJson);
        rig.Handler.Enqueue((HttpStatusCode)status);
        var ex = await Assert.ThrowsAsync<TraktAuthException>(() =>
            rig.Auth.AuthorizeAsync(_ => Task.CompletedTask, (_, _) => Task.CompletedTask));
        Assert.Equal(expected, ex.Status);
    }
}

public class SearchTests
{
    private const string SearchJson = """
        [{"type":"movie","score":99,"movie":{"title":"Interstellar","year":2014,"runtime":169,
          "ids":{"trakt":157336,"slug":"interstellar-2014","imdb":"tt0816692","tmdb":157336}}},
         {"type":"show","score":10,"show":{"title":"Interstellar Show","year":2020,"runtime":30,"ids":{"trakt":1}}}]
        """;

    [Fact]
    public async Task Search_sends_only_the_title_and_no_account_token_and_maps_results()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.OK, SearchJson);

        var c = await rig.Api.SearchAsync("Interstellar");

        var req = Assert.Single(rig.Handler.Requests);
        Assert.Equal("https://api.trakt.tv/search/movie,show?query=Interstellar&extended=full&limit=10", req.Url);
        Assert.Null(req.Authorization);       // a public lookup: not linked to your account
        Assert.Equal("client123", req.ApiKey);

        Assert.Equal(2, c.Count);
        Assert.Equal(CandidateKind.Movie, c[0].Kind);
        Assert.Equal(("Interstellar", 2014, 169, "tt0816692", 157336), (c[0].Title, c[0].Year, c[0].RuntimeMinutes, c[0].ImdbId, c[0].TraktId));
        Assert.Equal(CandidateKind.Show, c[1].Kind);
    }

    [Theory]
    [InlineData("Spider-Man: Homecoming")]
    [InlineData("Tom & Jerry")]
    [InlineData("Am\u00e9lie")]
    [InlineData("50/50")]
    [InlineData("What? Why=Not #1")]
    public async Task Titles_with_special_characters_arrive_intact_and_cannot_inject_parameters(string title)
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, "[]");
        await rig.Api.SearchAsync(title, SearchKinds.Movies);

        var url = rig.Handler.Requests[0].Url;
        Assert.DoesNotContain(" ", url);                                           // nothing raw on the wire
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        Assert.Equal(new[] { "extended", "limit", "query" }, query.AllKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(title, query["query"]);                                       // decodes back to the exact title
    }

    [Fact]
    public async Task Episode_lookup_returns_title_and_id_without_token()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, """{"season":3,"number":1,"title":"Slowly Slowly Catchy Monkey","runtime":43,"ids":{"trakt":777}}""");
        var e = await rig.Api.GetEpisodeAsync(42, 3, 1);
        Assert.Equal(new EpisodeInfo(777, 3, 1, "Slowly Slowly Catchy Monkey", 43), e);
        Assert.Equal("https://api.trakt.tv/shows/42/seasons/3/episodes/1?extended=full", rig.Handler.Requests[0].Url);
        Assert.Null(rig.Handler.Requests[0].Authorization);
    }

    [Fact]
    public async Task Missing_episode_returns_null()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.NotFound);
        Assert.Null(await rig.Api.GetEpisodeAsync(42, 9, 9));
    }

    [Fact]
    public async Task Rate_limit_on_search_surfaces_retry_after()
    {
        var rig = new Rig();
        rig.Handler.Enqueue((HttpStatusCode)429, "{}", retryAfterSeconds: 30);
        var ex = await Assert.ThrowsAsync<TraktApiException>(() => rig.Api.SearchAsync("x"));
        Assert.Equal(429, ex.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), ex.RetryAfter);
    }
}

public class ScrobbleTests
{
    [Fact]
    public async Task Movie_scrobble_body_contains_only_an_id_and_progress()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"action":"start","progress":12.5}""");

        var r = await rig.Api.ScrobbleAsync(ScrobbleAction.Start, new MovieTarget(42), 12.5);

        Assert.Equal(ScrobbleStatus.Ok, r.Status);
        Assert.Equal("start", r.Action);
        var req = Assert.Single(rig.Handler.Requests);
        Assert.Equal("https://api.trakt.tv/scrobble/start", req.Url);
        Assert.Equal("Bearer AT", req.Authorization);
        Assert.Equal(new[] { "movie", "progress" }, req.BodyProperties()); // no file name, path, URL or title
        Assert.Contains("\"trakt\":42", req.Body);
    }

    [Fact]
    public async Task Episode_scrobble_body_contains_only_an_id_and_progress()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"action":"scrobble","progress":99}""");
        var r = await rig.Api.ScrobbleAsync(ScrobbleAction.Stop, new EpisodeTarget(777), 99.123);
        Assert.Equal("scrobble", r.Action);
        Assert.Equal("https://api.trakt.tv/scrobble/stop", rig.Handler.Requests[0].Url);
        Assert.Equal(new[] { "episode", "progress" }, rig.Handler.Requests[0].BodyProperties());
        Assert.Contains("\"progress\":99.12", rig.Handler.Requests[0].Body);
    }

    [Fact]
    public async Task Progress_is_clamped()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created);
        await rig.Api.ScrobbleAsync(ScrobbleAction.Pause, new MovieTarget(1), 250);
        Assert.Contains("\"progress\":100", rig.Handler.Requests[0].Body);
    }

    [Theory]
    [InlineData(409, ScrobbleStatus.Duplicate)]
    [InlineData(404, ScrobbleStatus.NotFound)]
    [InlineData(422, ScrobbleStatus.Rejected)]
    [InlineData(503, ScrobbleStatus.ServerError)]
    public async Task Status_codes_are_mapped(int http, ScrobbleStatus expected)
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue((HttpStatusCode)http);
        var r = await rig.Api.ScrobbleAsync(ScrobbleAction.Stop, new MovieTarget(1), 90);
        Assert.Equal(expected, r.Status);
        Assert.Equal(http, r.HttpStatus);
    }

    [Fact]
    public async Task Rate_limit_carries_retry_after()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue((HttpStatusCode)429, "{}", retryAfterSeconds: 30);
        var r = await rig.Api.ScrobbleAsync(ScrobbleAction.Start, new MovieTarget(1), 1);
        Assert.Equal(ScrobbleStatus.RateLimited, r.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), r.RetryAfter);
    }

    [Fact]
    public async Task Unauthorized_triggers_one_refresh_and_a_retry()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Unauthorized);
        rig.Handler.Enqueue(HttpStatusCode.OK, rig.TokenJson("AT2", "RT2"));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"action":"start"}""");

        var r = await rig.Api.ScrobbleAsync(ScrobbleAction.Start, new MovieTarget(1), 1);

        Assert.Equal(ScrobbleStatus.Ok, r.Status);
        Assert.Equal(3, rig.Handler.Requests.Count);
        Assert.Equal("Bearer AT", rig.Handler.Requests[0].Authorization);
        Assert.StartsWith("https://auth.trakt.tv/oauth/token", rig.Handler.Requests[1].Url);
        Assert.Equal("Bearer AT2", rig.Handler.Requests[2].Authorization);
        Assert.Equal("RT2", rig.Store.Token!.RefreshToken);
    }

    [Fact]
    public async Task Not_signed_in_never_sends_anything()
    {
        var rig = new Rig();
        await Assert.ThrowsAsync<NotSignedInException>(() => rig.Api.ScrobbleAsync(ScrobbleAction.Start, new MovieTarget(1), 1));
        Assert.Empty(rig.Handler.Requests);
    }
}

public class TokenManagerTests
{
    [Fact]
    public async Task Fresh_token_is_used_without_any_network_call()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        Assert.Equal("AT", await rig.Tokens.GetAccessTokenAsync());
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task Token_close_to_expiry_is_refreshed_and_the_rotated_pair_is_saved()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(1));
        rig.Handler.Enqueue(HttpStatusCode.OK, rig.TokenJson("AT2", "RT2"));

        Assert.Equal("AT2", await rig.Tokens.GetAccessTokenAsync());

        var req = rig.Handler.Requests[0];
        Assert.Equal(new[] { "client_id", "grant_type", "redirect_uri", "refresh_token" }, req.BodyProperties());
        Assert.DoesNotContain("client_secret", req.Body);
        Assert.Equal("RT2", rig.Store.Token!.RefreshToken);
    }

    [Fact]
    public async Task Network_failure_while_token_is_still_valid_keeps_working()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(1));
        rig.Handler.EnqueueThrow(new HttpRequestException("offline"));
        Assert.Equal("AT", await rig.Tokens.GetAccessTokenAsync());
    }

    [Fact]
    public async Task Rejected_refresh_token_on_an_expired_token_requires_sign_in()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromMinutes(-5));
        rig.Handler.Enqueue(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(() => rig.Tokens.GetAccessTokenAsync());
    }
}

public class StorageTests
{
    [Fact]
    public async Task Dpapi_store_round_trips_and_never_writes_plain_text()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-test-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var store = new DpapiTokenStore(path);
            var token = new TraktToken("SECRET-ACCESS-TOKEN", "SECRET-REFRESH-TOKEN", new DateTimeOffset(2026, 11, 14, 0, 0, 0, TimeSpan.Zero));
            await store.SaveAsync(token);

            var onDisk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
            Assert.DoesNotContain("SECRET-ACCESS-TOKEN", onDisk);
            Assert.DoesNotContain("SECRET-REFRESH-TOKEN", onDisk);
            Assert.Equal(token, await store.LoadAsync());

            await store.DeleteAsync();
            Assert.Null(await store.LoadAsync());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Http_endpoints_must_be_https()
    {
        var bad = new TraktOptions("x") { ApiBase = new Uri("http://api.trakt.tv/") };
        Assert.Throws<ArgumentException>(() => TraktHttp.CreateClient(bad));
    }
}

public class RelayAndProxyTests
{
    private static TraktOptions Relay() => new("client123")
    {
        ApiBase = new Uri("https://relay.example.workers.dev/api/"),
        AuthBase = new Uri("https://relay.example.workers.dev/auth/"),
        RelayKey = "relay-secret",
    };

    [Fact]
    public async Task Search_and_login_go_through_the_relay_and_carry_its_key()
    {
        var rig = new Rig(Relay());
        rig.Handler.Enqueue(HttpStatusCode.OK, "[]");
        await rig.Api.SearchAsync("Dune");
        Assert.StartsWith("https://relay.example.workers.dev/api/search/movie,show?query=Dune", rig.Handler.Requests[0].Url);
        Assert.Equal("relay-secret", rig.Handler.Requests[0].RelayKey);

        rig.Handler.Enqueue(HttpStatusCode.OK,
            """{"device_code":"d","user_code":"U","verification_url":"https://auth.trakt.tv/activate","expires_in":600,"interval":5}""");
        await rig.Auth.RequestDeviceCodeAsync();
        Assert.StartsWith("https://relay.example.workers.dev/auth/oauth/device/code", rig.Handler.Requests[1].Url);
        Assert.Equal("relay-secret", rig.Handler.Requests[1].RelayKey);
    }

    [Fact]
    public async Task Direct_mode_never_sends_a_relay_header()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, "[]");
        await rig.Api.SearchAsync("Dune");
        Assert.Null(rig.Handler.Requests[0].RelayKey);
    }

    [Fact]
    public void Relay_key_is_refused_when_the_target_is_trakt_itself() =>
        Assert.Throws<ArgumentException>(() => TraktHttp.CreateClient(new TraktOptions("x") { RelayKey = "k" }));

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("ftp://example.com", false)]
    [InlineData("not a url", false)]
    public void Proxy_urls_are_validated(string url, bool ok)
    {
        var o = new TraktOptions("x") { ProxyUrl = url };
        if (ok) TraktHttp.CreateClient(o).Dispose();
        else Assert.Throws<ArgumentException>(() => TraktHttp.CreateClient(o));
    }

    [Fact]
    public void Settings_translate_into_options()
    {
        Assert.Equal("socks5://127.0.0.1:1080", new TraktSettings("id", null, "socks5://127.0.0.1:1080").ToOptions().ProxyUrl);
        var relay = new TraktSettings("id", RelayUrl: "https://r.example/") { UseRelay = true }.ToOptions();
        Assert.Equal("https://r.example/api/", relay.ApiBase.ToString());
        Assert.Equal("https://r.example/auth/", relay.AuthBase.ToString());
    }
}

public class HistoryTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 17, 21, 30, 5, 123, TimeSpan.Zero);

    [Fact]
    public async Task Counting_history_asks_for_a_time_window_with_the_account_token()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.OK, """[{"id":1,"watched_at":"2026-11-17T21:30:00.000Z","action":"scrobble","type":"episode"}]""");

        var n = await rig.Api.CountHistoryAsync(new EpisodeTarget(777), T.AddHours(-12), T.AddHours(12));

        Assert.Equal(1, n);
        var req = Assert.Single(rig.Handler.Requests);
        Assert.Equal("Bearer AT", req.Authorization);
        Assert.StartsWith("https://api.trakt.tv/sync/history/episodes/777?", req.Url);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(req.Url).Query);
        Assert.Equal("2026-11-17T09:30:05.123Z", q["start_at"]);
        Assert.Equal("2026-11-18T09:30:05.123Z", q["end_at"]);
    }

    [Fact]
    public async Task Adding_history_sends_only_an_id_and_the_original_watch_time()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"added":{"movies":0,"episodes":1},"not_found":{"movies":[],"episodes":[]}}""");

        var r = await rig.Api.AddToHistoryAsync(new EpisodeTarget(777), T);

        Assert.Equal(ScrobbleStatus.Ok, r.Status);
        Assert.Equal(1, r.Added);
        var req = Assert.Single(rig.Handler.Requests);
        Assert.Equal("https://api.trakt.tv/sync/history", req.Url);
        Assert.Equal(new[] { "episodes" }, req.BodyProperties());
        Assert.Contains("\"watched_at\":\"2026-11-17T21:30:05.123Z\"", req.Body);
        Assert.Contains("\"trakt\":777", req.Body);
    }

    [Fact]
    public async Task Movies_use_the_movies_list()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"added":{"movies":1,"episodes":0}}""");
        await rig.Api.AddToHistoryAsync(new MovieTarget(42), T);
        Assert.Equal(new[] { "movies" }, rig.Handler.Requests[0].BodyProperties());
    }

    [Fact]
    public async Task Nothing_added_means_trakt_does_not_know_the_item()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.Created, """{"added":{"movies":0,"episodes":0},"not_found":{"episodes":[{"ids":{"trakt":999}}]}}""");
        Assert.Equal(ScrobbleStatus.NotFound, (await rig.Api.AddToHistoryAsync(new EpisodeTarget(999), T)).Status);
    }

    [Theory]
    [InlineData(401, ScrobbleStatus.Unauthorized)]
    [InlineData(422, ScrobbleStatus.Rejected)]
    [InlineData(429, ScrobbleStatus.RateLimited)]
    [InlineData(503, ScrobbleStatus.ServerError)]
    public async Task Failure_codes_are_mapped(int http, ScrobbleStatus expected)
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue((HttpStatusCode)http);
        if (http == 401)
        {
            rig.Handler.Enqueue(HttpStatusCode.OK, rig.TokenJson("AT2", "RT2")); // the automatic token refresh...
            rig.Handler.Enqueue((HttpStatusCode)401);                            // ...and the retried request is refused too
        }
        var r = await rig.Api.AddToHistoryAsync(new MovieTarget(1), T);
        Assert.Equal(expected, r.Status);
    }
}

public class ProfileAndIdsTests
{
    [Fact]
    public async Task Profile_gives_the_user_name_and_avatar_address()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.OK, """{"user":{"username":"elio","images":{"avatar":{"full":"https://secure.gravatar.com/avatar/abc"}}}}""");
        var p = await rig.Api.GetProfileAsync();
        Assert.Equal(new TraktProfile("elio", "https://secure.gravatar.com/avatar/abc"), p);
        Assert.Equal("https://api.trakt.tv/users/settings", rig.Handler.Requests[0].Url);
    }

    [Fact]
    public async Task Profile_without_an_avatar_is_fine()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.OK, """{"user":{"username":"elio"}}""");
        Assert.Null((await rig.Api.GetProfileAsync()).AvatarUrl);
    }

    [Theory]
    [InlineData(true, "movies")]
    [InlineData(false, "shows")]
    public async Task Tmdb_id_lookup_is_public_and_asks_for_the_right_kind(bool movie, string path)
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK, """{"title":"X","ids":{"trakt":5,"tmdb":95557}}""");
        Assert.Equal(95557, await rig.Api.GetTmdbIdAsync(movie, 5));
        var req = rig.Handler.Requests[0];
        Assert.Equal($"https://api.trakt.tv/{path}/5", req.Url);
        Assert.Null(req.Authorization);
    }

    [Fact]
    public async Task Unknown_item_gives_no_tmdb_id()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.NotFound);
        Assert.Null(await rig.Api.GetTmdbIdAsync(false, 5));
    }
}

public class SeasonAndAvatarTests
{
    [Fact]
    public async Task Season_ids_map_each_season_number_to_its_own_trakt_id_without_a_token()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.OK,
            """[{"number":0,"ids":{"trakt":1}},{"number":3,"ids":{"trakt":195302}},{"number":2,"ids":{"trakt":195301}}]""");
        var map = await rig.Api.GetSeasonIdsAsync(126924);
        Assert.Equal(195302, map[3]);
        Assert.Equal(3, map.Count);
        Assert.Equal("https://api.trakt.tv/shows/126924/seasons", rig.Handler.Requests[0].Url);
        Assert.Null(rig.Handler.Requests[0].Authorization);
    }

    [Fact]
    public async Task Unknown_show_gives_no_seasons()
    {
        var rig = new Rig();
        rig.Handler.Enqueue(HttpStatusCode.NotFound);
        Assert.Empty(await rig.Api.GetSeasonIdsAsync(1));
    }

    [Fact]
    public async Task Profile_carries_the_user_id_used_for_the_avatar_address()
    {
        var rig = new Rig();
        rig.SignInWithTokenValidFor(TimeSpan.FromHours(20));
        rig.Handler.Enqueue(HttpStatusCode.OK, """{"user":{"username":"elio","ids":{"slug":"elio","trakt":18208700}}}""");
        var p = await rig.Api.GetProfileAsync();
        Assert.Equal(18208700, p.UserId);
    }
}


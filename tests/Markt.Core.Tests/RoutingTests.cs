using System.Net;
using System.Net.Sockets;
using Markt.Core;
using Markt.Trakt;
using Xunit;

public class ProxyEndpointTests
{
    [Theory]
    [InlineData(ProxyKind.Socks5, "127.0.0.1", 10810, "socks5://127.0.0.1:10810")]
    [InlineData(ProxyKind.Http, "localhost", 8080, "http://localhost:8080")]
    [InlineData(ProxyKind.Https, "p.example", 443, "https://p.example:443")]
    [InlineData(ProxyKind.Socks4, "127.0.0.1", 1080, "socks4a://127.0.0.1:1080")]
    [InlineData(ProxyKind.Socks5, "::1", 1080, "socks5://[::1]:1080")]
    public void Build_writes_the_address_dotnet_needs(ProxyKind kind, string host, int port, string expected) =>
        Assert.Equal(expected, ProxyEndpoint.Build(kind, host, port));

    [Fact]
    public void Auto_and_an_empty_host_have_no_address_yet()
    {
        Assert.Null(ProxyEndpoint.Build(ProxyKind.Auto, "127.0.0.1", 1080));
        Assert.Null(ProxyEndpoint.Build(ProxyKind.Http, "  ", 1080));
    }

    [Theory]
    [InlineData("127.0.0.1:10810", null, "127.0.0.1", 10810)]
    [InlineData("socks5://127.0.0.1:10810", ProxyKind.Socks5, "127.0.0.1", 10810)]
    [InlineData("http://localhost", ProxyKind.Http, "localhost", 1080)]
    [InlineData("[::1]:1080", null, "::1", 1080)]
    [InlineData("localhost", null, "localhost", 1080)]
    public void TryParse_reads_what_a_person_may_type(string text, ProxyKind? kind, string host, int port)
    {
        var a = ProxyEndpoint.TryParse(text);
        Assert.NotNull(a);
        Assert.Equal(kind, a!.Kind);
        Assert.Equal(host, a.Host);
        Assert.Equal(port, a.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://x:1")]
    [InlineData("a b:1")]
    [InlineData("user@host:1")]
    public void TryParse_refuses_nonsense(string text) => Assert.Null(ProxyEndpoint.TryParse(text));

    [Theory]
    [InlineData("127.0.0.1", "1080", false)]
    [InlineData("", "1080", true)]
    [InlineData("socks5://127.0.0.1", "1080", true)]
    [InlineData("127.0.0.1", "0", true)]
    [InlineData("127.0.0.1", "70000", true)]
    [InlineData("127.0.0.1", "abc", true)]
    public void Validate_checks_host_and_port_separately(string host, string port, bool bad) =>
        Assert.Equal(bad, ProxyEndpoint.Validate(ProxyKind.Socks5, host, port) is not null);

    [Fact]
    public void Auto_needs_no_host_or_port() => Assert.Null(ProxyEndpoint.Validate(ProxyKind.Auto, "", ""));

    [Fact]
    public void Names_round_trip_and_unknown_is_socks5()
    {
        foreach (var k in Enum.GetValues<ProxyKind>()) Assert.Equal(k, ProxyEndpoint.FromName(ProxyEndpoint.Name(k)));
        Assert.Equal(ProxyKind.Socks5, ProxyEndpoint.FromName(null));
    }
}

public class ProxyDetectorTests
{
    private static (TcpListener L, int Port) Listen(Func<NetworkStream, Task> serve)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(async () => { try { using (c) await serve(c.GetStream()); } catch { } });
            }
        });
        return (l, ((IPEndPoint)l.LocalEndpoint).Port);
    }

    [Fact]
    public async Task Finds_a_local_socks5_proxy_by_its_handshake()
    {
        var (l, port) = Listen(async s =>
        {
            var buf = new byte[3];
            await s.ReadExactlyAsync(buf);
            await s.WriteAsync(new byte[] { 5, 0 });
        });
        using var _ = new Stopper(l);
        var found = await ProxyDetector.DetectAsync(_ => null, new[] { port }, timeout: TimeSpan.FromSeconds(2));
        Assert.NotNull(found);
        Assert.Equal(ProxyKind.Socks5, found!.Kind);
        Assert.Equal(port, found.Port);
        Assert.Equal($"socks5://127.0.0.1:{port}", found.Url);
    }

    [Fact]
    public async Task Something_that_is_not_a_proxy_is_not_reported()
    {
        var (l, port) = Listen(async s => await s.WriteAsync("hello\r\n"u8.ToArray()));
        using var _ = new Stopper(l);
        Assert.Null(await ProxyDetector.DetectAsync(_ => null, new[] { port }, timeout: TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task A_closed_port_is_skipped()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Assert.Null(await ProxyDetector.DetectAsync(_ => null, new[] { port }, timeout: TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task The_windows_proxy_comes_first()
    {
        var found = await ProxyDetector.DetectAsync(_ => new Uri("http://10.1.2.3:3128"), new[] { 1 }, timeout: TimeSpan.FromMilliseconds(200));
        Assert.NotNull(found);
        Assert.Equal(ProxyKind.Http, found!.Kind);
        Assert.Equal("10.1.2.3", found.Host);
        Assert.Equal(3128, found.Port);
    }

    private sealed class Stopper(TcpListener l) : IDisposable { public void Dispose() => l.Stop(); }
}

public class RouteCacheTests : TempFolderTest
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private RouteCache Make(TestClock clock, long boot = 1000) => new(Path.Combine(Dir, "route.json"), clock, () => boot);

    [Fact]
    public void An_answer_is_saved_and_read_back()
    {
        var c = Make(new TestClock(T0));
        c.Save(c.NewRecord(TraktRoute.Split, "fp", "d"));
        var r = c.Load();
        Assert.NotNull(r);
        Assert.Equal(TraktRoute.Split, r!.Route);
        Assert.Equal(TraktRoute.Split, r.LastGood);
    }

    [Fact]
    public void An_answer_is_fresh_for_three_hours_in_the_same_boot()
    {
        var clock = new TestClock(T0);
        var c = Make(clock);
        var r = c.NewRecord(TraktRoute.Normal, "fp", "");
        Assert.True(c.IsFresh(r, "fp"));
        clock.Now = T0.AddHours(2.9);
        Assert.True(c.IsFresh(r, "fp"));
        clock.Now = T0.AddHours(3.1);
        Assert.False(c.IsFresh(r, "fp"));
    }

    [Fact]
    public void A_new_windows_start_or_other_relay_settings_make_it_stale()
    {
        var clock = new TestClock(T0);
        var r = Make(clock, 1000).NewRecord(TraktRoute.Normal, "fp", "");
        Assert.False(Make(clock, 9000).IsFresh(r, "fp"));
        Assert.False(Make(clock, 1000).IsFresh(r, "other"));
    }

    [Fact]
    public void Nothing_worked_is_only_trusted_for_a_minute_and_keeps_the_last_good_way()
    {
        var clock = new TestClock(T0);
        var c = Make(clock);
        var r = c.NewRecord(TraktRoute.None, "fp", "", TraktRoute.Relay);
        Assert.Equal(TraktRoute.Relay, r.LastGood);
        clock.Now = T0.AddSeconds(30);
        Assert.True(c.IsFresh(r, "fp"));
        clock.Now = T0.AddMinutes(2);
        Assert.False(c.IsFresh(r, "fp"));
    }

    [Fact]
    public void A_damaged_file_is_ignored()
    {
        File.WriteAllText(Path.Combine(Dir, "route.json"), "{ not json");
        Assert.Null(Make(new TestClock(T0)).Load());
    }

    [Fact]
    public void The_fingerprint_changes_with_the_relay_but_not_with_a_trailing_slash()
    {
        Assert.Equal(RouteCache.Fingerprint("https://r.example", true), RouteCache.Fingerprint("https://R.example/", true));
        Assert.NotEqual(RouteCache.Fingerprint("https://r.example", true), RouteCache.Fingerprint("https://s.example", true));
        Assert.NotEqual(RouteCache.Fingerprint("https://r.example", true), RouteCache.Fingerprint("https://r.example", false));
    }
}

public class RouteProbeTests : TempFolderTest
{
    private static StubHandler Answers(HttpStatusCode code) => new(_ => new HttpResponseMessage(code));
    private sealed class Cut : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("connection reset");
    }

    private static readonly TimeSpan Fast = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task A_normal_connection_wins_even_when_the_others_work_too()
    {
        var r = await RouteProbe.RunAsync("https://r.example", "k", new ProbeHandlers(Answers(HttpStatusCode.Forbidden), Answers(HttpStatusCode.OK), Answers(HttpStatusCode.OK)), Fast);
        Assert.Equal(TraktRoute.Normal, r.Route);   // Trakt's root answers 403 on a working line: any answer counts
    }

    [Fact]
    public async Task Split_is_next_when_normal_is_cut()
    {
        var r = await RouteProbe.RunAsync("https://r.example", "k", new ProbeHandlers(new Cut(), Answers(HttpStatusCode.Forbidden), Answers(HttpStatusCode.OK)), Fast);
        Assert.Equal(TraktRoute.Split, r.Route);
    }

    [Fact]
    public async Task The_relay_is_the_last_try_and_is_pinged_with_the_key()
    {
        var relay = Answers(HttpStatusCode.OK);
        var r = await RouteProbe.RunAsync("https://r.example/", "secret", new ProbeHandlers(new Cut(), new Cut(), relay), Fast);
        Assert.Equal(TraktRoute.Relay, r.Route);
        Assert.Equal("https://r.example/ping", Assert.Single(relay.Urls));
    }

    [Fact]
    public async Task A_relay_that_refuses_the_key_is_not_used()
    {
        var r = await RouteProbe.RunAsync("https://r.example", "wrong", new ProbeHandlers(new Cut(), new Cut(), Answers(HttpStatusCode.Forbidden)), Fast);
        Assert.Equal(TraktRoute.None, r.Route);
        Assert.Contains("refused the key", r.Describe());
    }

    [Fact]
    public async Task Without_a_relay_nothing_extra_is_tried()
    {
        var relay = Answers(HttpStatusCode.OK);
        var r = await RouteProbe.RunAsync(null, null, new ProbeHandlers(new Cut(), new Cut(), relay), Fast);
        Assert.Equal(TraktRoute.None, r.Route);
        Assert.Empty(relay.Urls);
    }

    [Fact]
    public async Task Resolve_uses_the_saved_answer_without_asking_the_network()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
        var cache = new RouteCache(Path.Combine(Dir, "route.json"), clock, () => 1000);
        var s = new TraktSettings("id") { BypassAuto = true };
        cache.Save(cache.NewRecord(TraktRoute.Split, RouteCache.Fingerprint(null, false), ""));
        var spy = Answers(HttpStatusCode.OK);
        var resolved = await RouteService.ResolveAsync(s, cache, relayKey: null, handlers: new ProbeHandlers(spy, spy, spy));
        Assert.Equal(TraktRoute.Split, resolved.Route);
        Assert.Empty(spy.Urls);
    }

    [Fact]
    public async Task Resolve_checks_when_the_saved_answer_is_old_and_saves_the_result()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
        var cache = new RouteCache(Path.Combine(Dir, "route.json"), clock, () => 1000);
        var s = new TraktSettings("id") { BypassAuto = true };
        cache.Save(cache.NewRecord(TraktRoute.Normal, RouteCache.Fingerprint(null, false), ""));
        clock.Now = clock.Now.AddHours(4);
        var resolved = await RouteService.ResolveAsync(s, cache, relayKey: null,
            handlers: new ProbeHandlers(new Cut(), Answers(HttpStatusCode.Forbidden), null));
        Assert.Equal(TraktRoute.Split, resolved.Route);
        Assert.Equal(TraktRoute.Split, cache.Load()!.Route);
    }

    [Fact]
    public async Task A_proxy_or_fixed_mode_never_checks()
    {
        var spy = Answers(HttpStatusCode.OK);
        var s = new TraktSettings("id", ProxyUrl: "socks5://127.0.0.1:1080") { ProxyType = "socks5" };
        var resolved = await RouteService.ResolveAsync(s, new RouteCache(Path.Combine(Dir, "r.json")), handlers: new ProbeHandlers(spy, spy, spy));
        Assert.Null(resolved.Route);
        Assert.Empty(spy.Urls);
    }
}

public class RelayMediaHandlerTests
{
    [Fact]
    public async Task Posters_go_through_the_relay_with_the_key_and_other_hosts_are_left_alone()
    {
        var inner = new StubHandler(_ => StubHandler.Bytes(1));
        var seenKeys = new List<string?>();
        var keyed = new StubHandler(r => { seenKeys.Add(r.Headers.TryGetValues("X-Relay-Key", out var v) ? v.Single() : null); return StubHandler.Bytes(1); });
        using var http = new HttpClient(new RelayMediaHandler(keyed, new Uri("https://r.example/"), "secret"));

        await http.GetAsync("https://media.trakt.tv/images/posters/1.jpg?x=1");
        await http.GetAsync("https://image.tmdb.org/t/p/w342/a.jpg");

        Assert.Equal("https://r.example/media/images/posters/1.jpg?x=1", keyed.Urls[0]);
        Assert.Equal("https://image.tmdb.org/t/p/w342/a.jpg", keyed.Urls[1]);
        Assert.Equal(new string?[] { "secret", null }, seenKeys);
        Assert.Empty(inner.Urls);
    }
}

public class RelayConnectionRulesTests
{
    private static readonly string Id = new('a', 64);

    [Fact]
    public void Relay_mode_needs_an_https_address_and_a_key()
    {
        Assert.NotNull(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Relay)));
        Assert.NotNull(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Relay) { RelayUrl = "http://r.example", RelayKey = "k" }));
        Assert.NotNull(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Relay) { RelayUrl = "https://api.trakt.tv", RelayKey = "k" }));
        Assert.NotNull(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Relay) { RelayUrl = "https://r.example" }));
        Assert.Null(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Relay) { RelayUrl = "https://r.example", RelayKey = "k" }));
    }

    [Fact]
    public void The_relay_survives_switching_to_other_modes_and_back()
    {
        var withRelay = ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, NetworkMode.Relay) { RelayUrl = "https://r.example/" });
        Assert.True(withRelay.UseRelay);
        Assert.Equal("https://r.example", withRelay.RelayUrl);

        var auto = ConnectionRules.ApplyTo(withRelay, new ConnectionSettings(Id, NetworkMode.Automatic));
        Assert.False(auto.UseRelay);
        Assert.Equal("https://r.example", auto.RelayUrl);       // kept, so Automatic can use it as the last try
        Assert.Equal(NetworkMode.Automatic, ConnectionRules.From(auto).Mode);

        var back = ConnectionRules.ApplyTo(auto, new ConnectionSettings(Id, NetworkMode.Relay));
        Assert.Equal(NetworkMode.Relay, ConnectionRules.From(back).Mode);
        Assert.Equal("https://r.example", ConnectionRules.From(back).RelayUrl);
    }

    [Fact]
    public void An_emptied_relay_box_clears_the_relay()
    {
        var saved = new TraktSettings(Id, RelayUrl: "https://r.example");
        Assert.Null(ConnectionRules.ApplyTo(saved, new ConnectionSettings(Id, NetworkMode.Automatic) { RelayUrl = "" }).RelayUrl);
    }

    [Fact]
    public void A_typed_proxy_is_remembered_after_switching_to_Automatic_and_back()
    {
        var proxy = ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, NetworkMode.Proxy, "http://127.0.0.1:10810")
            { ProxyKind = ProxyKind.Http, ProxyHost = "127.0.0.1", ProxyPort = 10810 });
        Assert.Equal("http://127.0.0.1:10810", proxy.ProxyUrl);

        // The page keeps showing the boxes it loaded, so choosing Automatic sends them along unchanged.
        var auto = ConnectionRules.ApplyTo(proxy, ConnectionRules.From(proxy) with { Mode = NetworkMode.Automatic, ProxyUrl = null });
        Assert.Null(auto.ProxyUrl);
        var shown = ConnectionRules.From(auto);
        Assert.Equal(NetworkMode.Automatic, shown.Mode);
        Assert.Equal(ProxyKind.Http, shown.ProxyKind);
        Assert.Equal("127.0.0.1", shown.ProxyHost);
        Assert.Equal(10810, shown.ProxyPort);
    }

    [Fact]
    public void The_proxy_boxes_start_with_the_defaults()
    {
        var shown = ConnectionRules.From(new TraktSettings(Id));
        Assert.Equal("127.0.0.1", shown.ProxyHost);
        Assert.Equal(1080, shown.ProxyPort);
        Assert.Equal(ProxyKind.Socks5, shown.ProxyKind);
    }

    [Fact]
    public void An_older_settings_file_with_only_a_proxy_address_fills_the_boxes()
    {
        var shown = ConnectionRules.From(new TraktSettings(Id, ProxyUrl: "socks5://10.0.0.2:9050"));
        Assert.Equal(NetworkMode.Proxy, shown.Mode);
        Assert.Equal("10.0.0.2", shown.ProxyHost);
        Assert.Equal(9050, shown.ProxyPort);
    }

    [Fact]
    public void Auto_detect_is_remembered_as_auto_with_the_found_address()
    {
        var s = ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, NetworkMode.Proxy, "socks5://127.0.0.1:7890") { ProxyKind = ProxyKind.Auto });
        Assert.Equal("auto", s.ProxyType);
        Assert.Equal("socks5://127.0.0.1:7890", s.ProxyUrl);
        Assert.Equal(ProxyKind.Auto, ConnectionRules.From(s).ProxyKind);
    }
}

public class TrayRulesTests
{
    [Theory]
    [InlineData(true, "always", false, true)]    // Always-on keeps the tray even with nothing playing
    [InlineData(true, "launcher", false, false)] // opened by hand, nothing playing: closing quits
    [InlineData(true, "watch", false, false)]
    [InlineData(true, "launcher", true, true)]   // PotPlayer is running: keep syncing from the tray
    [InlineData(false, "always", true, false)]   // the tray option is off
    public void Closing_hides_only_when_there_is_a_reason(bool closeToTray, string mode, bool playing, bool expected) =>
        Assert.Equal(expected, TrayRules.HideOnClose(closeToTray, mode, playing));
}

public class PosterRetryTests : TempFolderTest
{
    private const string Url = "https://image.tmdb.org/t/p/w342/abc.jpg";

    [Fact]
    public async Task A_failed_download_is_not_remembered_so_the_next_look_works()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls <= 3 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : StubHandler.Bytes(1, 2));
        var cache = new ImageCache(new HttpClient(handler), Path.Combine(Dir, "img"), retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });

        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));     // three tries, all refused
        Assert.NotNull(await cache.GetFileAsync(Url, CancellationToken.None));  // asked again at once, not 6 hours later
    }

    [Fact]
    public async Task A_busy_server_is_retried_inside_one_call()
    {
        var calls = 0;
        var handler = new StubHandler(_ => ++calls == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : StubHandler.Bytes(9));
        var cache = new ImageCache(new HttpClient(handler), Path.Combine(Dir, "img"), retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });
        Assert.NotNull(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_missing_picture_is_remembered_briefly()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var cache = new ImageCache(new HttpClient(handler), Path.Combine(Dir, "img"), TimeSpan.FromDays(30), clock, new[] { TimeSpan.Zero });
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Single(handler.Urls);
        clock.Now = clock.Now.AddMinutes(11);
        await cache.GetFileAsync(Url, CancellationToken.None);
        Assert.Equal(2, handler.Urls.Count);
    }

    [Fact]
    public async Task A_refusal_is_not_retried_but_reported()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var cache = new ImageCache(new HttpClient(handler), Path.Combine(Dir, "img"), retryWaits: new[] { TimeSpan.Zero, TimeSpan.Zero });
        string? problem = null;
        cache.Problem += p => problem = p;
        Assert.Null(await cache.GetFileAsync(Url, CancellationToken.None));
        Assert.Single(handler.Urls);
        Assert.Contains("400", problem);
    }
}

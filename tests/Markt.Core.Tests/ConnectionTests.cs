using System.Net;
using Markt.Core;
using Markt.Trakt;
using Xunit;

public class ConnectionRulesTests
{
    private static readonly string Id = new('a', 64);

    [Theory]
    [InlineData(NetworkMode.Automatic, false, true, null)]
    [InlineData(NetworkMode.AlwaysSplit, true, false, null)]
    [InlineData(NetworkMode.Off, false, false, null)]
    [InlineData(NetworkMode.Proxy, false, false, "socks5://127.0.0.1:1080")]
    public void Every_mode_maps_to_the_saved_settings_and_back(NetworkMode mode, bool split, bool auto, string? proxy)
    {
        var saved = ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, mode, proxy));

        Assert.Equal(split, saved.BypassSni);
        Assert.Equal(auto, saved.BypassAuto);
        Assert.Equal(proxy, saved.ProxyUrl);
        Assert.Equal(new ConnectionSettings(Id, mode, proxy), ConnectionRules.From(saved));
    }

    [Fact]
    public void Existing_settings_the_page_does_not_edit_are_kept()
    {
        var existing = new TraktSettings("old", RedirectUri: "urn:custom", RelayUrl: "https://relay.example", ProxyUrl: "http://p:1");
        var saved = ConnectionRules.ApplyTo(existing, new ConnectionSettings(Id, NetworkMode.Off));

        Assert.Equal(Id, saved.ClientId);
        Assert.Equal("urn:custom", saved.RedirectUri);
        Assert.Equal("https://relay.example", saved.RelayUrl);
        Assert.Null(saved.ProxyUrl);                                   // leaving proxy mode clears the proxy
    }

    [Fact]
    public void A_proxy_address_is_ignored_unless_proxy_mode_is_chosen_so_modes_never_clash()
    {
        var saved = ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, NetworkMode.Automatic, "socks5://x:1"));
        Assert.Null(saved.ProxyUrl);
        TraktHttp.CreateClient(saved.ToOptions()).Dispose();            // throws if a proxy and the handshake workaround were combined
    }

    [Fact]
    public void The_default_saved_by_older_versions_is_shown_as_always_split()
    {
        Assert.Equal(NetworkMode.AlwaysSplit, ConnectionRules.From(new TraktSettings(Id)).Mode);
    }

    [Theory]
    [InlineData("", "Enter your Trakt Client ID")]
    [InlineData("   ", "Enter your Trakt Client ID")]
    [InlineData("abc", "does not look like a Client ID")]
    [InlineData("has a space inside 1234567890", "does not look like a Client ID")]
    public void A_missing_or_impossible_client_id_is_explained(string id, string expected)
    {
        Assert.Contains(expected, ConnectionRules.Validate(new ConnectionSettings(id)));
    }

    [Theory]
    [InlineData("  aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  ")]   // surrounding spaces are trimmed
    [InlineData("E1B2C3D4E5F60718293A4B5C6D7E8F90E1B2C3D4E5F60718293A4B5C6D7E8F90")]      // upper case is fine
    [InlineData("trakt_cid_3f9a1c5e-7b2d-4c68-9e01-a5d4b8c7f213")]                         // other id formats are not rejected
    public void Any_plausible_client_id_format_is_accepted(string id)
    {
        Assert.Null(ConnectionRules.Validate(new ConnectionSettings(id)));
    }

    [Theory]
    [InlineData(NetworkMode.Automatic)]
    [InlineData(NetworkMode.AlwaysSplit)]
    [InlineData(NetworkMode.Off)]
    [InlineData(NetworkMode.Proxy)]
    public void Settings_survive_being_saved_and_loaded_in_every_mode(NetworkMode mode)
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-conn-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var proxy = mode == NetworkMode.Proxy ? "socks5://127.0.0.1:1080" : null;
            ConnectionRules.ApplyTo(null, new ConnectionSettings(Id, mode, proxy)).Save(path);

            var loaded = TraktSettings.Load(path)!;
            Assert.Equal(new ConnectionSettings(Id, mode, proxy), ConnectionRules.From(loaded));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Theory]
    [InlineData("", "proxy address")]
    [InlineData("localhost:1080", "must start with")]
    [InlineData("ftp://host:21", "must start with")]
    public void A_proxy_must_be_a_supported_address(string proxy, string expected)
    {
        Assert.Contains(expected, ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Proxy, proxy)));
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("socks4a://proxy:9")]
    public void Supported_proxy_addresses_are_accepted(string proxy)
    {
        Assert.Null(ConnectionRules.Validate(new ConnectionSettings(Id, NetworkMode.Proxy, proxy)));
    }
}

internal sealed class ConnTestTokenStore(TraktToken? token = null) : ITokenStore
{
    public TraktToken? Token { get; private set; } = token;
    public Task<TraktToken?> LoadAsync(CancellationToken ct = default) => Task.FromResult(Token);
    public Task SaveAsync(TraktToken t, CancellationToken ct = default) { Token = t; return Task.CompletedTask; }
    public Task DeleteAsync(CancellationToken ct = default) { Token = null; return Task.CompletedTask; }
}

public class ConnectionServiceTests
{
    private static readonly TraktSettings Settings = new(new string('b', 64), BypassSni: false);
    private static readonly TraktToken Valid = new("access", "refresh", DateTimeOffset.UtcNow.AddDays(60));

    private static HttpResponseMessage PublicOk(HttpRequestMessage r) =>
        r.RequestUri!.AbsolutePath.StartsWith("/shows/1") ? new HttpResponseMessage(HttpStatusCode.NotFound)
                                                          : StubHandler.Json("""{"user":{"username":"elio"}}""");

    [Fact]
    public async Task Reachable_and_signed_in_names_the_account()
    {
        var r = await ConnectionService.TestAsync(Settings, CancellationToken.None, new ConnTestTokenStore(Valid), new StubHandler(PublicOk));
        Assert.True(r.Ok);
        Assert.Contains("Signed in as elio", r.Message);
    }

    [Fact]
    public async Task Reachable_but_not_signed_in_says_to_press_connect()
    {
        var r = await ConnectionService.TestAsync(Settings, CancellationToken.None, new ConnTestTokenStore(), new StubHandler(PublicOk));
        Assert.True(r.Ok);
        Assert.Contains("not signed in", r.Message);
        Assert.Contains("Connect", r.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_refused_client_id_is_reported_as_such(HttpStatusCode status)
    {
        var r = await ConnectionService.TestAsync(Settings, CancellationToken.None, new ConnTestTokenStore(),
            new StubHandler(_ => new HttpResponseMessage(status)));
        Assert.False(r.Ok);
        Assert.Contains("refused the Client ID", r.Message);
    }

    [Fact]
    public async Task A_cut_connection_names_the_reason_and_suggests_another_method()
    {
        var r = await ConnectionService.TestAsync(Settings, CancellationToken.None, new ConnTestTokenStore(),
            new StubHandler(_ => throw new HttpRequestException("outer", new IOException("connection was reset"))));
        Assert.False(r.Ok);
        Assert.Contains("connection was reset", r.Message);
        Assert.Contains("another connection method", r.Message);
    }

    [Fact]
    public async Task A_server_error_is_not_blamed_on_the_client_id()
    {
        var r = await ConnectionService.TestAsync(Settings, CancellationToken.None, new ConnTestTokenStore(),
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)));
        Assert.False(r.Ok);
        Assert.Contains("502", r.Message);
        Assert.DoesNotContain("Client ID", r.Message);
    }

    [Fact]
    public async Task Sign_out_deletes_the_local_token_even_when_trakt_cannot_be_reached()
    {
        var store = new ConnTestTokenStore(Valid);
        await ConnectionService.SignOutAsync(Settings, CancellationToken.None, store,
            new StubHandler(_ => throw new HttpRequestException("offline")));
        Assert.Null(store.Token);
    }

    [Fact]
    public async Task Sign_out_revokes_at_trakt_when_it_can()
    {
        var store = new ConnTestTokenStore(Valid);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await ConnectionService.SignOutAsync(Settings, CancellationToken.None, store, handler);
        Assert.Null(store.Token);
        Assert.Contains(handler.Urls, u => u.Contains("revoke"));
    }

    [Fact]
    public async Task Automatic_reports_that_a_normal_connection_works_and_does_not_try_splitting()
    {
        var split = new StubHandler(PublicOk);
        var r = await ConnectionService.TestAutomaticAsync(Settings, CancellationToken.None, new ConnTestTokenStore(Valid), new StubHandler(PublicOk), split);
        Assert.True(r.Ok);
        Assert.Contains("normal connection works", r.Message);
        Assert.Empty(split.Urls);
    }

    [Fact]
    public async Task Automatic_reports_that_splitting_is_needed_when_the_normal_connection_is_cut()
    {
        var cut = new StubHandler(_ => throw new HttpRequestException("x", new IOException("connection was reset")));
        var r = await ConnectionService.TestAutomaticAsync(Settings, CancellationToken.None, new ConnTestTokenStore(Valid), cut, new StubHandler(PublicOk));
        Assert.True(r.Ok);
        Assert.Contains("cut on this network", r.Message);
        Assert.Contains("pieces works", r.Message);
    }

    [Fact]
    public async Task Automatic_does_not_try_splitting_when_the_problem_is_not_the_network()
    {
        var split = new StubHandler(PublicOk);
        var refused = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var r = await ConnectionService.TestAutomaticAsync(Settings, CancellationToken.None, new ConnTestTokenStore(), refused, split);
        Assert.False(r.Ok);
        Assert.Contains("refused the Client ID", r.Message);
        Assert.Empty(split.Urls);
    }

    [Fact]
    public async Task Automatic_gives_up_with_the_reason_when_both_ways_are_cut()
    {
        var cut = () => new StubHandler(_ => throw new HttpRequestException("x", new IOException("connection was reset")));
        var r = await ConnectionService.TestAutomaticAsync(Settings, CancellationToken.None, new ConnTestTokenStore(), cut(), cut());
        Assert.False(r.Ok);
        Assert.Contains("connection was reset", r.Message);
    }
}

using Markt.Trakt;

namespace Markt.Core;

/// <summary>How Markt reaches Trakt. Some networks cut the secure connection to Trakt by site name; the options work around that.</summary>
public enum NetworkMode
{
    /// <summary>Normal connection first, then the handshake sent in pieces, then your own relay if you set one up. The way that works is
    /// found by a short check once after each start of Windows and then every few hours, never while a video starts. Best default.</summary>
    Automatic,
    /// <summary>Always send the handshake in pieces.</summary>
    AlwaysSplit,
    /// <summary>A plain, normal connection.</summary>
    Off,
    /// <summary>Everything through a proxy you run (cannot be combined with the handshake workaround).</summary>
    Proxy,
    /// <summary>Everything through your own Cloudflare Worker (docs/RELAY.md).</summary>
    Relay,
}

/// <summary>What the Connection page edits. The proxy and relay values are kept even while another method is chosen, so they are never typed twice.</summary>
public sealed record ConnectionSettings(string ClientId, NetworkMode Mode = NetworkMode.Automatic, string? ProxyUrl = null)
{
    /// <summary>The type, host and port boxes of the proxy row. <see cref="ProxyUrl"/> is the single address built from them (or found, for Auto).</summary>
    public ProxyKind ProxyKind { get; init; } = ProxyKind.Socks5;
    public string ProxyHost { get; init; } = ProxyEndpoint.DefaultHost;
    public int ProxyPort { get; init; } = ProxyEndpoint.DefaultPort;

    /// <summary>Your Worker's address. Null = the page did not say (the saved one is kept); empty = cleared.</summary>
    public string? RelayUrl { get; init; }
    /// <summary>The relay key as typed on the page. It is kept encrypted, apart from the other settings, never in settings.json.</summary>
    public string? RelayKey { get; init; }
}

public sealed record ConnectionTest(bool Ok, string Message, bool NetworkProblem = false, TraktRoute? Route = null);

/// <summary>Pure rules for the Connection page: how the choices map onto the saved Trakt settings, and what is acceptable.</summary>
public static class ConnectionRules
{
    private static readonly string[] ProxySchemes = { "http", "https", "socks4", "socks4a", "socks5" };

    public static ConnectionSettings From(TraktSettings s)
    {
        var proxy = string.IsNullOrWhiteSpace(s.ProxyUrl) ? null : s.ProxyUrl;
        var relay = string.IsNullOrWhiteSpace(s.RelayUrl) ? null : s.RelayUrl;
        var mode = s.UseRelay && relay is not null ? NetworkMode.Relay
                 : proxy is not null ? NetworkMode.Proxy
                 : s.BypassAuto ? NetworkMode.Automatic
                 : s.BypassSni ? NetworkMode.AlwaysSplit
                 : NetworkMode.Off;

        // The proxy boxes: what was entered last, else what the proxy address says, else the defaults (127.0.0.1, port 1080).
        var parsed = ProxyEndpoint.TryParse(proxy);
        var kind = s.ProxyType is not null ? ProxyEndpoint.FromName(s.ProxyType) : parsed?.Kind ?? ProxyKind.Socks5;
        var host = !string.IsNullOrWhiteSpace(s.ProxyHost) ? s.ProxyHost! : parsed?.Host ?? ProxyEndpoint.DefaultHost;
        var port = s.ProxyPort ?? parsed?.Port ?? ProxyEndpoint.DefaultPort;
        return new ConnectionSettings(s.ClientId, mode, proxy) { ProxyKind = kind, ProxyHost = host, ProxyPort = port, RelayUrl = relay };
    }

    /// <summary>The saved settings with the page's choices applied. Anything the page does not edit (redirect address) is kept.</summary>
    public static TraktSettings ApplyTo(TraktSettings? existing, ConnectionSettings c)
    {
        var clientId = c.ClientId.Trim();

        string? proxyUrl = null;
        if (c.Mode == NetworkMode.Proxy)
            proxyUrl = !string.IsNullOrWhiteSpace(c.ProxyUrl) ? c.ProxyUrl.Trim() : ProxyEndpoint.Build(c.ProxyKind, c.ProxyHost, c.ProxyPort);

        // What to remember for next time. A typed address in proxy mode wins over the boxes (they agree on the page).
        var parsed = c.Mode == NetworkMode.Proxy ? ProxyEndpoint.TryParse(proxyUrl) : null;
        var kind = c.ProxyKind == ProxyKind.Auto ? ProxyKind.Auto : parsed?.Kind ?? c.ProxyKind;
        var host = parsed is not null && c.ProxyKind != ProxyKind.Auto ? parsed.Host : c.ProxyHost;
        var port = parsed is not null && c.ProxyKind != ProxyKind.Auto ? parsed.Port : c.ProxyPort;

        var relay = c.RelayUrl is null ? existing?.RelayUrl : string.IsNullOrWhiteSpace(c.RelayUrl) ? null : c.RelayUrl.Trim().TrimEnd('/');

        return (existing ?? new TraktSettings(clientId)) with
        {
            ClientId = clientId,
            ProxyUrl = proxyUrl,
            ProxyType = ProxyEndpoint.Name(kind),
            ProxyHost = host,
            ProxyPort = port,
            RelayUrl = relay,
            UseRelay = c.Mode == NetworkMode.Relay,
            BypassAuto = c.Mode == NetworkMode.Automatic,
            BypassSni = c.Mode == NetworkMode.AlwaysSplit,
        };
    }

    /// <summary>True when the proxy type is Auto: the page has to look for the proxy before it can test or save.</summary>
    public static bool NeedsProxyDetection(ConnectionSettings c) => c.Mode == NetworkMode.Proxy && c.ProxyKind == ProxyKind.Auto;

    /// <summary>Null when the choices are fine; otherwise what is wrong, in plain words.</summary>
    public static string? Validate(ConnectionSettings c)
    {
        var id = c.ClientId.Trim();
        if (id.Length == 0) return "Enter your Trakt Client ID first.";
        // Only reject what cannot possibly be a Client ID. Trakt's id format has changed before, so do not insist on a pattern.
        if (id.Length < 16 || id.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
            return "That does not look like a Client ID (too short, or it contains spaces). Copy it from your Trakt app page.";

        if (c.Mode == NetworkMode.Proxy && c.ProxyKind != ProxyKind.Auto)
        {
            if (string.IsNullOrWhiteSpace(c.ProxyUrl)) return "Enter the proxy address, for example 127.0.0.1 and the port 1080.";
            if (!Uri.TryCreate(c.ProxyUrl.Trim(), UriKind.Absolute, out var u) || !ProxySchemes.Contains(u.Scheme))
                return "The proxy address must start with http://, https://, socks4://, socks4a:// or socks5://.";
        }

        if (c.Mode == NetworkMode.Relay)
        {
            var relay = c.RelayUrl?.Trim();
            if (string.IsNullOrEmpty(relay)) return "Enter the address of your Cloudflare relay, for example https://markt-relay.yourname.workers.dev.";
            if (!Uri.TryCreate(relay, UriKind.Absolute, out var r) || r.Scheme != Uri.UriSchemeHttps)
                return "The relay address must start with https://.";
            if (r.Host.Equals("trakt.tv", StringComparison.OrdinalIgnoreCase) || r.Host.EndsWith(".trakt.tv", StringComparison.OrdinalIgnoreCase))
                return "That is Trakt itself, not your relay.";
            if (string.IsNullOrWhiteSpace(c.RelayKey))
                return "Enter the relay key: the same secret you gave your Worker as RELAY_KEY.";
        }
        return null;
    }
}

/// <summary>Sign in, sign out and test the connection, for the Connection page. Only the Client ID ever leaves this PC at sign-in.</summary>
public static class ConnectionService
{
    /// <summary>The options for a real connection: in Automatic mode with the way that works here (from the last check), so signing in
    /// also works on a network where only the relay gets through. Tests pass a handler and skip this.</summary>
    private static async Task<TraktOptions> OptionsAsync(TraktSettings settings, HttpMessageHandler? handler, CancellationToken ct)
    {
        if (handler is not null) return settings.ToOptions();
        var resolved = await RouteService.ResolveAsync(settings, ct: ct);
        return resolved.Settings.ToOptions(resolved.Route);
    }

    /// <summary>Device sign-in: <paramref name="showCode"/> gets the code to show, then this waits until the person approves it.</summary>
    public static async Task<TraktToken> SignInAsync(TraktSettings settings, Func<DeviceCodeInfo, Task> showCode,
        CancellationToken ct, ITokenStore? store = null, HttpMessageHandler? handler = null)
    {
        var options = await OptionsAsync(settings, handler, ct);
        using var http = TraktHttp.CreateClient(options, handler);
        var token = await new TraktAuthClient(http, options).AuthorizeAsync(showCode, ct: ct);
        await (store ?? new DpapiTokenStore()).SaveAsync(token, ct);
        return token;
    }

    /// <summary>Revokes the token at Trakt if it can be reached, and always deletes the local copy.</summary>
    public static async Task SignOutAsync(TraktSettings? settings, CancellationToken ct,
        ITokenStore? store = null, HttpMessageHandler? handler = null)
    {
        store ??= new DpapiTokenStore();
        var token = await store.LoadAsync(ct);
        if (token is not null && settings is not null)
        {
            try
            {
                var options = await OptionsAsync(settings, handler, ct);
                using var http = TraktHttp.CreateClient(options, handler);
                await new TraktAuthClient(http, options).RevokeAsync(token.AccessToken, ct);
            }
            catch (Exception ex) when (ex is TraktApiException or HttpRequestException or TaskCanceledException or ArgumentException) { }
        }
        await store.DeleteAsync(ct);
    }

    /// <summary>
    /// Reaches Trakt with these settings and says what happened in plain words. In Automatic mode it tries a normal connection, then the
    /// split handshake, then your relay (if you set one up), says which one works on this network and remembers it for the next start.
    /// </summary>
    public static Task<ConnectionTest> TestAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store = null, HttpMessageHandler? handler = null, string? relayKey = null) =>
        handler is null && ConnectionRules.From(settings).Mode == NetworkMode.Automatic
            ? TestAutomaticAsync(settings, ct, store, null, null, null, relayKey, new RouteCache())
            : RunOnceAsync(settings, ct, store, handler, relayKey);

    /// <summary>Automatic mode: normal first, then split, then the relay. The handlers and the cache are only for tests (no cache = nothing is saved).</summary>
    public static async Task<ConnectionTest> TestAutomaticAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store, HttpMessageHandler? plainHandler, HttpMessageHandler? splitHandler,
        HttpMessageHandler? relayHandler = null, string? relayKey = null, RouteCache? cache = null)
    {
        var key = relayKey ?? (plainHandler is null ? SecretStore.Load("relay-key") : null);
        void Remember(TraktRoute route, string how)
        {
            if (cache is null) return;
            var previous = cache.Load();
            var before = previous is null ? (TraktRoute?)null : previous.Route != TraktRoute.None ? previous.Route : previous.LastGood;
            cache.Save(cache.NewRecord(route, RouteCache.Fingerprint(settings.RelayUrl, RouteService.HasRelay(settings, key)), how, before));
        }

        var plain = await RunOnceAsync(settings with { BypassAuto = false, BypassSni = false, UseRelay = false }, ct, store, plainHandler, key);
        if (plain.Ok)
        {
            Remember(TraktRoute.Normal, "Test button");
            return plain with { Message = plain.Message + " A normal connection works here, so Automatic uses it.", Route = TraktRoute.Normal };
        }
        if (!plain.NetworkProblem) return plain;                 // not a network cut (for example a refused Client ID): splitting would not help

        var split = await RunOnceAsync(settings with { BypassAuto = false, BypassSni = true, UseRelay = false }, ct, store, splitHandler, key);
        if (split.Ok)
        {
            Remember(TraktRoute.Split, "Test button");
            return split with { Message = "A normal connection to Trakt is cut on this network, but sending the handshake in pieces works. " +
                                          split.Message + " Automatic switches to that when needed.", Route = TraktRoute.Split };
        }
        if (!split.NetworkProblem) return split;

        if (!RouteService.HasRelay(settings, key))
        {
            Remember(TraktRoute.None, "Test button");
            return split with { Message = split.Message + " If this keeps happening, you can run your own relay on Cloudflare: choose \"Use my Cloudflare relay\" for the instructions." };
        }

        var relay = await RunOnceAsync(settings with { BypassAuto = false, BypassSni = false, UseRelay = true }, ct, store, relayHandler, key);
        if (relay.Ok)
        {
            Remember(TraktRoute.Relay, "Test button");
            return relay with { Message = "Neither a normal connection nor the split handshake gets through on this network, but your own Cloudflare relay does. " +
                                          relay.Message + " Automatic uses it when the other two fail.", Route = TraktRoute.Relay };
        }
        Remember(TraktRoute.None, "Test button");
        return split with { Message = split.Message + " Your relay did not work either: " + relay.Message };
    }

    private static async Task<ConnectionTest> RunOnceAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store, HttpMessageHandler? handler, string? relayKey = null)
    {
        try
        {
            var options = settings.ToOptions(null, relayKey);
            using var http = TraktHttp.CreateClient(options, handler);
            var tokens = new TraktTokenManager(store ?? new DpapiTokenStore(), new TraktAuthClient(http, options));
            var api = new TraktApiClient(http, tokens);

            await api.GetTmdbIdAsync(isMovie: false, 1, ct);   // a public lookup: proves the network path and the Client ID
            try
            {
                var name = await api.GetUserNameAsync(ct);
                return new ConnectionTest(true, name is null ? "Trakt is reachable and you are signed in." : $"Trakt is reachable. Signed in as {name}.");
            }
            catch (NotSignedInException)
            {
                return new ConnectionTest(true, "Trakt is reachable and the Client ID is accepted. You are not signed in yet: press Connect.");
            }
            catch (ReauthenticationRequiredException)
            {
                return new ConnectionTest(false, "Trakt is reachable, but your sign-in has expired. Press Connect to sign in again.");
            }
        }
        catch (TraktApiException ex) when (ex.StatusCode is 401 or 403)
        {
            return new ConnectionTest(false, $"Trakt refused the Client ID (HTTP {ex.StatusCode}). Check that it is the Client ID of your own Trakt app.");
        }
        catch (TraktApiException ex)
        {
            return new ConnectionTest(false, $"Trakt answered with an error (HTTP {ex.StatusCode}). Try again in a minute.");
        }
        catch (ArgumentException ex)
        {
            return new ConnectionTest(false, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return new ConnectionTest(false, "Could not connect to Trakt: " + (ex.InnerException?.Message ?? ex.Message) +
                " Try another connection method.", NetworkProblem: true);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ConnectionTest(false, "Trakt did not answer in time. Check your internet connection or try another connection method.", NetworkProblem: true);
        }
    }
}

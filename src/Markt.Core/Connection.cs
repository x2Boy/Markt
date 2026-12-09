using Markt.Trakt;

namespace Markt.Core;

/// <summary>How Markt reaches Trakt. Some networks cut the secure connection to Trakt by site name; the options work around that.</summary>
public enum NetworkMode
{
    /// <summary>Normal connection first; the handshake is sent in pieces only if the normal one is cut. Best default.</summary>
    Automatic,
    /// <summary>Always send the handshake in pieces.</summary>
    AlwaysSplit,
    /// <summary>A plain, normal connection.</summary>
    Off,
    /// <summary>Everything through a proxy you run (cannot be combined with the handshake workaround).</summary>
    Proxy,
}

/// <summary>What the Connection page edits.</summary>
public sealed record ConnectionSettings(string ClientId, NetworkMode Mode = NetworkMode.Automatic, string? ProxyUrl = null);

public sealed record ConnectionTest(bool Ok, string Message, bool NetworkProblem = false);

/// <summary>Pure rules for the Connection page: how the choices map onto the saved Trakt settings, and what is acceptable.</summary>
public static class ConnectionRules
{
    private static readonly string[] ProxySchemes = { "http", "https", "socks4", "socks4a", "socks5" };

    public static ConnectionSettings From(TraktSettings s)
    {
        var proxy = string.IsNullOrWhiteSpace(s.ProxyUrl) ? null : s.ProxyUrl;
        var mode = proxy is not null ? NetworkMode.Proxy
                 : s.BypassAuto ? NetworkMode.Automatic
                 : s.BypassSni ? NetworkMode.AlwaysSplit
                 : NetworkMode.Off;
        return new ConnectionSettings(s.ClientId, mode, proxy);
    }

    /// <summary>The saved settings with the page's choices applied. Anything the page does not edit (redirect address, relay) is kept.</summary>
    public static TraktSettings ApplyTo(TraktSettings? existing, ConnectionSettings c)
    {
        var clientId = c.ClientId.Trim();
        return (existing ?? new TraktSettings(clientId)) with
        {
            ClientId = clientId,
            ProxyUrl = c.Mode == NetworkMode.Proxy ? c.ProxyUrl?.Trim() : null,
            BypassAuto = c.Mode == NetworkMode.Automatic,
            BypassSni = c.Mode == NetworkMode.AlwaysSplit,
        };
    }

    /// <summary>Null when the choices are fine; otherwise what is wrong, in plain words.</summary>
    public static string? Validate(ConnectionSettings c)
    {
        var id = c.ClientId.Trim();
        if (id.Length == 0) return "Enter your Trakt Client ID first.";
        // Only reject what cannot possibly be a Client ID. Trakt's id format has changed before, so do not insist on a pattern.
        if (id.Length < 16 || id.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
            return "That does not look like a Client ID (too short, or it contains spaces). Copy it from your Trakt app page.";

        if (c.Mode == NetworkMode.Proxy)
        {
            if (string.IsNullOrWhiteSpace(c.ProxyUrl)) return "Enter the proxy address, for example socks5://127.0.0.1:1080.";
            if (!Uri.TryCreate(c.ProxyUrl.Trim(), UriKind.Absolute, out var u) || !ProxySchemes.Contains(u.Scheme))
                return "The proxy address must start with http://, https://, socks4://, socks4a:// or socks5://.";
        }
        return null;
    }
}

/// <summary>Sign in, sign out and test the connection, for the Connection page. Only the Client ID ever leaves this PC at sign-in.</summary>
public static class ConnectionService
{
    /// <summary>Device sign-in: <paramref name="showCode"/> gets the code to show, then this waits until the person approves it.</summary>
    public static async Task<TraktToken> SignInAsync(TraktSettings settings, Func<DeviceCodeInfo, Task> showCode,
        CancellationToken ct, ITokenStore? store = null, HttpMessageHandler? handler = null)
    {
        var options = settings.ToOptions();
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
                var options = settings.ToOptions();
                using var http = TraktHttp.CreateClient(options, handler);
                await new TraktAuthClient(http, options).RevokeAsync(token.AccessToken, ct);
            }
            catch (Exception ex) when (ex is TraktApiException or HttpRequestException or TaskCanceledException or ArgumentException) { }
        }
        await store.DeleteAsync(ct);
    }

    /// <summary>
    /// Reaches Trakt with these settings and says what happened in plain words. In Automatic mode it tries a normal connection and,
    /// if that is cut, the split handshake, and says which one works on this network.
    /// </summary>
    public static Task<ConnectionTest> TestAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store = null, HttpMessageHandler? handler = null) =>
        handler is null && ConnectionRules.From(settings).Mode == NetworkMode.Automatic
            ? TestAutomaticAsync(settings, ct, store, null, null)
            : RunOnceAsync(settings, ct, store, handler);

    /// <summary>Automatic mode: normal first, then split. The handlers are only for tests.</summary>
    public static async Task<ConnectionTest> TestAutomaticAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store, HttpMessageHandler? plainHandler, HttpMessageHandler? splitHandler)
    {
        var plain = await RunOnceAsync(settings with { BypassAuto = false, BypassSni = false }, ct, store, plainHandler);
        if (plain.Ok) return plain with { Message = plain.Message + " A normal connection works here, so Automatic uses it." };
        if (!plain.NetworkProblem) return plain;                 // not a network cut (for example a refused Client ID): splitting would not help

        var split = await RunOnceAsync(settings with { BypassAuto = false, BypassSni = true }, ct, store, splitHandler);
        return split.Ok
            ? split with { Message = "A normal connection to Trakt is cut on this network, but sending the handshake in pieces works. " +
                                     split.Message + " Automatic switches to that when needed." }
            : split;
    }

    private static async Task<ConnectionTest> RunOnceAsync(TraktSettings settings, CancellationToken ct,
        ITokenStore? store, HttpMessageHandler? handler)
    {
        try
        {
            var options = settings.ToOptions();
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

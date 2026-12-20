using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace Markt.Trakt;

/// <summary>Per-user Trakt app settings. The Client ID is public (not a secret); there is no client secret.</summary>
public sealed record TraktOptions(string ClientId)
{
    /// <summary>Repeated on token refresh; should match the redirect URI entered on the Trakt app form.</summary>
    public string RedirectUri { get; init; } = "urn:ietf:wg:oauth:2.0:oob";
    public Uri ApiBase { get; init; } = new("https://api.trakt.tv/");
    public Uri AuthBase { get; init; } = new("https://auth.trakt.tv/");
    public string UserAgent { get; init; } = "Markt/0.3";

    /// <summary>Optional proxy for all Trakt traffic, e.g. "socks5://127.0.0.1:1080" or "http://127.0.0.1:8080".
    /// Used instead of the system proxy. Cannot be combined with handshake splitting.</summary>
    public string? ProxyUrl { get; init; }

    /// <summary>Always send the TLS handshake in small pieces (see <see cref="SniSplittingStream"/>).</summary>
    public bool BypassSniFilter { get; init; }

    /// <summary>Automatic mode: normal connection first, split handshake only if the normal one is cut
    /// (see <see cref="AutoSplitHandler"/>). Takes precedence over <see cref="BypassSniFilter"/>.</summary>
    public bool BypassAuto { get; init; }

    /// <summary>Secret shared with YOUR OWN relay (docs/RELAY.md). Only allowed together with relay base URLs:
    /// it is never sent to trakt.tv itself.</summary>
    public string? RelayKey { get; init; }

    /// <summary>The address of YOUR relay (for example https://markt.you.workers.dev/), when one is in use. Pictures from media.trakt.tv are then
    /// fetched through it as well (see <see cref="RelayMediaHandler"/>).</summary>
    public Uri? RelayBase { get; init; }
}

public static class TraktHttp
{
    private static readonly string[] ProxySchemes = { "http", "https", "socks4", "socks4a", "socks5" };

    /// <summary>One HttpClient for the whole app. HTTPS only. Pass a handler in tests.</summary>
    public static HttpClient CreateClient(TraktOptions o, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(o.ClientId)) throw new ArgumentException("Client ID is required.", nameof(o));
        if (o.ApiBase.Scheme != Uri.UriSchemeHttps || o.AuthBase.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Trakt endpoints must use HTTPS.", nameof(o));
        if (o.RelayKey is not null && (IsTrakt(o.ApiBase) || IsTrakt(o.AuthBase)))
            throw new ArgumentException("A relay key must never be sent to trakt.tv itself.", nameof(o));
        if (!string.IsNullOrWhiteSpace(o.ProxyUrl) &&
            !(Uri.TryCreate(o.ProxyUrl, UriKind.Absolute, out var p) && ProxySchemes.Contains(p.Scheme)))
            throw new ArgumentException("Proxy must be http://, https://, socks4://, socks4a:// or socks5://.", nameof(o));
        if ((o.BypassSniFilter || o.BypassAuto) && !string.IsNullOrWhiteSpace(o.ProxyUrl))
            throw new ArgumentException("Handshake splitting cannot be combined with a proxy.", nameof(o));

        var http = new HttpClient(handler ?? CreateHandler(o))
        {
            BaseAddress = o.ApiBase,
            Timeout = TimeSpan.FromSeconds(20),
        };
        http.DefaultRequestHeaders.Add("trakt-api-version", "2");
        http.DefaultRequestHeaders.Add("trakt-api-key", o.ClientId);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Markt", "0.3"));
        if (o.RelayKey is not null) http.DefaultRequestHeaders.Add("X-Relay-Key", o.RelayKey);
        return http;
    }

    private static bool IsTrakt(Uri u) => u.Host.Equals("trakt.tv", StringComparison.OrdinalIgnoreCase)
                                          || u.Host.EndsWith(".trakt.tv", StringComparison.OrdinalIgnoreCase);

    /// <summary>The same network path as Trakt traffic (proxy / handshake splitting), for other services such as artwork.</summary>
    public static HttpMessageHandler CreateHandler(TraktOptions o)
    {
        var handler = CreateRoadHandler(o);
        // Through a relay the pictures take the relay too (media.trakt.tv is usually blocked together with api.trakt.tv).
        return o.RelayBase is not null && o.RelayKey is not null ? new RelayMediaHandler(handler, o.RelayBase, o.RelayKey) : handler;
    }

    private static HttpMessageHandler CreateRoadHandler(TraktOptions o)
    {
        if (!string.IsNullOrWhiteSpace(o.ProxyUrl))
        {
            var h = NewPlain();
            h.Proxy = new WebProxy(new Uri(o.ProxyUrl));
            h.UseProxy = true;
            return h;
        }
        if (o.BypassAuto) return new AutoSplitHandler(NewPlain(), NewSplitting());
        if (o.BypassSniFilter) return NewSplitting();
        return NewPlain();
    }

    /// <summary>A normal connection (for the connection check).</summary>
    public static HttpMessageHandler CreatePlainHandler() => NewPlain();

    /// <summary>A connection that sends the handshake in pieces (for the connection check).</summary>
    public static HttpMessageHandler CreateSplitHandler() => NewSplitting();

    // Pooled connections are dropped after two minutes, so one that died while the network was off or changed (Wi-Fi off and on,
    // a laptop that slept) is never reused; the next request opens a fresh one.
    private static SocketsHttpHandler NewPlain() => new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    };

    private static SocketsHttpHandler NewSplitting()
    {
        var h = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
        h.ConnectCallback = async (ctx, ct) =>
        {
            var host = ctx.DnsEndPoint.Host;
            var addresses = (await Dns.GetHostAddressesAsync(host, ct))
                .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1);
            Exception? last = null;
            foreach (var a in addresses)
            {
                var sock = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    await sock.ConnectAsync(new IPEndPoint(a, ctx.DnsEndPoint.Port), timeout.Token);
                    return new SniSplittingStream(new NetworkStream(sock, ownsSocket: true), host);
                }
                catch (Exception ex) when ((ex is SocketException or OperationCanceledException) && !ct.IsCancellationRequested)
                {
                    sock.Dispose();
                    last = ex;
                }
            }
            throw new HttpRequestException("Could not connect to " + host + ".", last);
        };
        return h;
    }
}

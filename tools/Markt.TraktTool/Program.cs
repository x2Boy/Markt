using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Markt.Identification;
using Markt.Identification.Matching;
using Markt.Trakt;

// Manual test tool for the Trakt side of Markt. Prints exactly what is sent to Trakt.
//   setup | login | whoami | refresh | identify <file name or stream URL> [--minutes N] | logout
return await RunAsync(args);

static async Task<int> RunAsync(string[] args)
{
    var cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
    try
    {
        switch (cmd)
        {
            case "setup": return Setup();
            case "login": return await LoginAsync();
            case "whoami": return await WhoAmIAsync();
            case "profile": return await ProfileAsync();
            case "picture": return await PictureAsync(args);
            case "refresh": return await RefreshAsync();
            case "identify": return await IdentifyAsync(args);
            case "logout": return await LogoutAsync();
            case "diagnose": return await DiagnoseAsync();
            case "set-proxy": return SetProxy(args);
            case "set-relay": return SetRelay(args);
            case "set-bypass": return SetBypass(args);
            case "probe": return await ProbeAsync(args);
            default: Help(); return 0;
        }
    }
    catch (NotSignedInException) { Console.WriteLine("Not signed in. Run: login"); return 1; }
    catch (ReauthenticationRequiredException) { Console.WriteLine("Your Trakt sign-in expired. Run: login"); return 1; }
    catch (TraktAuthException e) { Console.WriteLine(e.Message); return 1; }
    catch (TraktApiException e) { Console.WriteLine($"{e.Message}{(e.RetryAfter is { } r ? $" Retry after {r.TotalSeconds:0}s." : "")}"); return 1; }
    catch (HttpRequestException) { Console.WriteLine("Could not reach Trakt (network problem)."); return 1; }
}

static void Help() => Console.WriteLine("""
    Markt Trakt tool
      setup                      save your Trakt app's Client ID
      login                      sign in with a device code (approve it at trakt.tv)
      whoami                     show which Trakt account is connected
      profile                    show the user id and picture address Trakt gives for your account
      picture [https address]    test downloading a picture (default: your profile picture) with different request headers
      refresh                    force a token refresh (tests token rotation)
      identify <name> [--minutes N]
                                 parse a file name (or stream URL), search Trakt, score the matches
      logout                     revoke the token and delete it from this PC
      diagnose                   find out WHY Trakt is unreachable (DNS, address block, handshake block, refusal)
      set-proxy <url|none>       send Trakt traffic through a proxy, e.g. socks5://127.0.0.1:1080
      set-bypass on|off|auto     send the secure handshake in pieces: always (on), never (off), or only when the normal one is cut (auto)
      probe <host>               test one host name with a normal and a split handshake
      set-relay <url> <key>|none use your own relay (docs\RELAY.md); the key is stored encrypted
    """);

static (TraktOptions Options, HttpClient Http, DpapiTokenStore Store, TraktAuthClient Auth, TraktTokenManager Tokens, TraktApiClient Api)? Create()
{
    var s = TraktSettings.Load();
    if (s is null) { Console.WriteLine("Run setup first."); return null; }
    var o = s.ToOptions();
    var http = TraktHttp.CreateClient(o);
    var store = new DpapiTokenStore();
    var auth = new TraktAuthClient(http, o);
    var tokens = new TraktTokenManager(store, auth);
    return (o, http, store, auth, tokens, new TraktApiClient(http, tokens));
}

static int Setup()
{
    Console.WriteLine("Create your Trakt app at https://developer.trakt.tv (see docs\\TRAKT-SETUP.md), then paste its Client ID.");
    Console.Write("Client ID: ");
    var id = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(id)) { Console.WriteLine("Nothing entered."); return 1; }
    Console.Write("Redirect URI exactly as entered on the app form (Enter = urn:ietf:wg:oauth:2.0:oob): ");
    var redirect = Console.ReadLine()?.Trim();
    new TraktSettings(id, string.IsNullOrEmpty(redirect) ? null : redirect).Save();
    Console.WriteLine($"Saved to {MarktPaths.SettingsPath} (the Client ID is not a secret; there is no client secret).");
    return 0;
}

static async Task<int> LoginAsync()
{
    if (Create() is not { } c) return 1;
    Console.WriteLine("Sending to auth.trakt.tv: your app's Client ID only.");
    var token = await c.Auth.AuthorizeAsync(code =>
    {
        Console.WriteLine();
        Console.WriteLine($"  1. Open  {code.VerificationUrl}");
        Console.WriteLine($"  2. Sign in as the account that OWNS your Trakt app");
        Console.WriteLine($"  3. Enter the code:  {code.UserCode}");
        Console.WriteLine($"Waiting (the code is valid for {code.ExpiresIn.TotalMinutes:0} minutes)...");
        return Task.CompletedTask;
    });
    await c.Store.SaveAsync(token);
    Console.WriteLine($"Signed in. Token saved encrypted to {MarktPaths.TokenPath}");
    Console.WriteLine($"Token is valid until {token.ExpiresAt.LocalDateTime:g}; Markt refreshes it automatically.");
    return 0;
}

static async Task<int> WhoAmIAsync()
{
    if (Create() is not { } c) return 1;
    Console.WriteLine($"Connected as: {await c.Api.GetUserNameAsync() ?? "(unknown)"}");
    return 0;
}

static async Task<int> ProfileAsync()
{
    if (Create() is not { } c) return 1;
    var p = await c.Api.GetProfileAsync();
    Console.WriteLine($"User name:                    {p.Username ?? "(not provided)"}");
    Console.WriteLine($"Trakt user id:                {p.UserId?.ToString() ?? "(not provided)"}");
    Console.WriteLine($"Picture address from the API: {p.AvatarUrl ?? "(not provided)"}");
    if (p.UserId is { } id) Console.WriteLine($"Trakt-style picture address:  https://media.trakt.tv/users/{id}/avatar.webp");
    return 0;
}

static async Task<int> PictureAsync(string[] args)
{
    if (Create() is not { } c) return 1;
    var url = args.Length > 1 ? args[1] : (await c.Api.GetProfileAsync()).AvatarUrl;
    if (url is null) { Console.WriteLine("No address to test. Pass one: picture <https address>"); return 1; }
    Console.WriteLine($"Testing {url}");
    Console.WriteLine("(same network path as Trakt: handshake splitting / proxy as configured)");

    using var http = new HttpClient(TraktHttp.CreateHandler(c.Options)) { Timeout = TimeSpan.FromSeconds(20) };
    var variants = new (string Name, Action<HttpRequestMessage> Setup)[]
    {
        ("no extra headers", _ => { }),
        ("User-Agent", r => r.Headers.UserAgent.ParseAdd("Markt/0.8.1")),
        ("User-Agent + Accept (image)", r => { r.Headers.UserAgent.ParseAdd("Markt/0.8.1"); r.Headers.Accept.ParseAdd("image/webp,image/*;q=0.8,*/*;q=0.5"); }),
        ("User-Agent + Referer trakt.tv", r => { r.Headers.UserAgent.ParseAdd("Markt/0.8.1"); r.Headers.Referrer = new Uri("https://trakt.tv/"); }),
        ("browser-like", r =>
        {
            r.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
            r.Headers.Accept.ParseAdd("image/webp,image/*;q=0.8");
            r.Headers.Referrer = new Uri("https://trakt.tv/");
        }),
    };
    foreach (var (name, setup) in variants)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            setup(req);
            using var resp = await http.SendAsync(req);
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            Console.WriteLine($"  {name,-32} -> HTTP {(int)resp.StatusCode}, {bytes.Length} bytes, {resp.Content.Headers.ContentType}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {name,-32} -> {ex.GetType().Name}: {ex.InnerException?.Message ?? ex.Message}");
        }
    }
    return 0;
}

static async Task<int> RefreshAsync()
{
    if (Create() is not { } c) return 1;
    await c.Tokens.GetAccessTokenAsync(forceRefresh: true);
    var t = await c.Store.LoadAsync();
    Console.WriteLine($"Refreshed. New token valid until {t!.ExpiresAt.LocalDateTime:g}.");
    return 0;
}

static async Task<int> LogoutAsync()
{
    if (Create() is not { } c) return 1;
    var t = await c.Store.LoadAsync();
    if (t is not null)
    {
        try { await c.Auth.RevokeAsync(t.AccessToken); Console.WriteLine("Token revoked at Trakt."); }
        catch (Exception e) when (e is TraktApiException or HttpRequestException) { Console.WriteLine("Could not reach Trakt to revoke; deleting the local token anyway."); }
    }
    await c.Store.DeleteAsync();
    Console.WriteLine("Local token deleted.");
    return 0;
}

static async Task<int> IdentifyAsync(string[] args)
{
    if (args.Length < 2) { Console.WriteLine("Usage: identify <file name or stream URL> [--minutes N]"); return 1; }
    if (Create() is not { } c) return 1;

    var input = args[1];
    TimeSpan? duration = null;
    var mi = Array.IndexOf(args, "--minutes");
    if (mi >= 0 && mi + 1 < args.Length && double.TryParse(args[mi + 1], System.Globalization.CultureInfo.InvariantCulture, out var mins))
        duration = TimeSpan.FromMinutes(mins);

    var file = input;
    IReadOnlyList<string>? folders = null;
    if (StreamInfo.IsStream(input) && StreamInfo.TryParse(input) is { } sn) { file = sn.FileName; folders = sn.Folders; }

    var p = FilenameParser.Parse(file, folders);
    Console.WriteLine($"Parsed locally: kind={p.Kind} title='{p.Title}' year={p.Year?.ToString() ?? "-"} " +
                      $"season={p.Season?.ToString() ?? "-"} episodes=[{string.Join(",", p.Episodes)}] generic={p.TitleIsGeneric}");

    if (p.TitleIsGeneric || p.Title.Length == 0)
    {
        Console.WriteLine("No usable title in the name. NOTHING was sent to Trakt. Markt would now ask you to search manually.");
        return 0;
    }

    var kinds = p.Kind == MediaKind.Episode ? SearchKinds.Shows : SearchKinds.Both;
    Console.WriteLine($"Sending to api.trakt.tv: search for '{p.Title}' (no file name, folder, URL or account token).");
    var candidates = (await c.Api.SearchAsync(p.Title, kinds)).ToList();

    if (p.AlternateTitles.Count > 0 && !candidates.Any(x => MatchEngine.TitleSimilarity(p.Title, x.Title) >= 0.85))
    {
        foreach (var alt in p.AlternateTitles)
        {
            Console.WriteLine($"Sending to api.trakt.tv: search for '{alt}'.");
            candidates.AddRange(await c.Api.SearchAsync(alt, kinds));
        }
    }
    candidates = candidates.DistinctBy(x => (x.Kind, x.TraktId)).ToList();

    var result = MatchEngine.Evaluate(new Evidence(p, duration), candidates);
    Console.WriteLine();
    Console.WriteLine($"Decision: {result.Decision}  ({result.Reason})");
    foreach (var s in result.Ranked.Take(5))
        Console.WriteLine($"  {s.Confidence,5:0.0}%  {s.Candidate.Kind,-5} {s.Candidate.Title} ({s.Candidate.Year}) runtime={s.Candidate.RuntimeMinutes}m  trakt={s.Candidate.TraktId}");

    if (result.Best is { Candidate: { Kind: CandidateKind.Show, TraktId: { } showId } } && p is { Season: { } season, Episodes.Count: > 0 })
    {
        Console.WriteLine($"Sending to api.trakt.tv: episode lookup (show id {showId}, S{season:00}E{p.Episodes[0]:00}).");
        var ep = await c.Api.GetEpisodeAsync(showId, season, p.Episodes[0]);
        Console.WriteLine(ep is null ? "Episode not found on Trakt." : $"Episode: S{ep.Season:00}E{ep.Number:00} - {ep.Title} ({ep.RuntimeMinutes}m)");
    }
    return 0;
}

static int SetProxy(string[] args)
{
    if (args.Length < 2) { Console.WriteLine("Usage: set-proxy <http://host:port | socks5://host:port | none>"); return 1; }
    var saved = TraktSettings.Load();
    if (saved is null) { Console.WriteLine("Run setup first."); return 1; }
    var value = args[1].Equals("none", StringComparison.OrdinalIgnoreCase) ? null : args[1];
    try { TraktHttp.CreateClient(new TraktOptions("x") { ProxyUrl = value }).Dispose(); }
    catch (ArgumentException e) { Console.WriteLine(e.Message); return 1; }
    (saved with { ProxyUrl = value }).Save();
    Console.WriteLine(value is null ? "Proxy cleared." : $"Trakt traffic will now go through {value}.");
    return 0;
}

static int SetRelay(string[] args)
{
    var saved = TraktSettings.Load();
    if (saved is null) { Console.WriteLine("Run setup first."); return 1; }
    if (args.Length >= 2 && args[1].Equals("none", StringComparison.OrdinalIgnoreCase))
    {
        (saved with { RelayUrl = null, UseRelay = false }).Save();
        SecretStore.Delete("relay-key");
        Console.WriteLine("Relay cleared; Markt talks to Trakt directly again.");
        return 0;
    }
    if (args.Length < 3 || !Uri.TryCreate(args[1], UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
    {
        Console.WriteLine("Usage: set-relay <https://your-relay-address> <key>   (or: set-relay none)");
        return 1;
    }
    if (u.Host.EndsWith("trakt.tv", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("That is Trakt itself, not a relay."); return 1; }
    SecretStore.Save("relay-key", args[2]);
    (saved with { RelayUrl = args[1].TrimEnd('/'), UseRelay = true }).Save();
    Console.WriteLine($"Using your relay at {u.Host}. Your Trakt sign-in token will pass through it, so only use a relay you run yourself.");
    return 0;
}

static async Task<int> DiagnoseAsync()
{
    Console.WriteLine("Connectivity check. Nothing about your files or your account is sent.");
    Console.WriteLine("It asks your normal DNS and Cloudflare's public DNS (cloudflare-dns.com) where Trakt's servers are,");
    Console.WriteLine("then tries to connect. Please run it WITHOUT your VPN.\n");

    foreach (var host in new[] { "api.trakt.tv", "auth.trakt.tv" })
        await DiagnoseHostAsync(host);

    var saved = TraktSettings.Load();
    if (saved is { RelayUrl: { Length: > 0 } relay })
    {
        Console.WriteLine($"--- your relay ({new Uri(relay).Host}) ---");
        var r = await HttpsAsync(new Uri(relay.TrimEnd('/') + "/api/"), null, null);
        Console.WriteLine($"HTTPS: {r.Summary}  (a 403 here is normal: it means the relay is alive and wants its key)");
    }
    if (saved is { ProxyUrl: { Length: > 0 } proxy })
    {
        Console.WriteLine($"--- via your proxy ({proxy}) ---");
        var r = await HttpsAsync(new Uri("https://api.trakt.tv/"), null, proxy);
        Console.WriteLine($"HTTPS to api.trakt.tv: {r.Summary}");
    }
    return 0;
}

static async Task DiagnoseHostAsync(string host)
{
    Console.WriteLine($"--- {host} ---");
    IPAddress[] system = Array.Empty<IPAddress>();
    try
    {
        system = (await Dns.GetHostAddressesAsync(host)).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
        Console.WriteLine($"Your DNS says:            {string.Join(", ", system.Select(a => a.ToString()))}");
    }
    catch (SocketException e) { Console.WriteLine($"Your DNS could not resolve it ({e.SocketErrorCode})."); }
    if (system.Any(IsPrivate)) Console.WriteLine("  ! Your DNS returned a private/fake address: DNS filtering is likely.");

    var doh = await ResolveViaDohAsync(host);
    Console.WriteLine(doh.Length > 0 ? $"Cloudflare DNS says:      {string.Join(", ", doh.Select(a => a.ToString()))}"
                                     : "Cloudflare DNS:           no answer (it may be blocked too)");

    if (system.Length > 0) Console.WriteLine($"TCP connect to {system[0]}:443: {await TcpAsync(system[0])}");

    var uri = new Uri($"https://{host}/");
    var direct = await HttpsAsync(uri, null, null);
    Console.WriteLine($"HTTPS via your DNS:       {direct.Summary}");
    HttpsResult? viaDoh = null;
    if (doh.Length > 0)
    {
        viaDoh = await HttpsAsync(uri, doh[0], null);
        Console.WriteLine($"HTTPS via Cloudflare DNS: {viaDoh.Summary}");
    }
    HttpsResult? split = null;
    if (!direct.Ok)
    {
        split = await HttpsAsync(uri, null, null, fragment: true);
        Console.WriteLine($"HTTPS, handshake in pieces: {split.Summary}");
    }
    Console.WriteLine("Verdict: " + Verdict(direct, viaDoh, split) + "\n");
}

static string Verdict(HttpsResult direct, HttpsResult? viaDoh, HttpsResult? split)
{
    if (direct.Ok) return "Reachable directly. Trakt works from this connection right now.";
    if (viaDoh is { Ok: true }) return "Only your DNS is wrong; Trakt itself is reachable. Markt can fix this with encrypted DNS (no VPN, no relay).";
    if (split is { Ok: true }) return "Your network cuts the normal secure handshake, but a handshake sent in pieces gets through. Markt can do that by itself: run  set-bypass on  (no VPN, no proxy, no relay).";
    if (direct.Kind is "reset" or "tls") return "The secure handshake is cut (filtering by site name) and sending it in pieces did not help. Needs a proxy or your own relay (docs\\RELAY.md).";
    if (direct.Kind == "timeout") return "Packets to Trakt's servers get no answer: typical of an address-level block. Needs a proxy or your own relay (docs\\RELAY.md).";
    return "Could not reach Trakt and the reason is unclear: send me this output.";
}

static bool IsPrivate(IPAddress a)
{
    var b = a.GetAddressBytes();
    return b[0] is 10 or 127 or 0
        || (b[0] == 172 && b[1] is >= 16 and <= 31)
        || (b[0] == 192 && b[1] == 168)
        || (b[0] == 169 && b[1] == 254)
        || (b[0] == 100 && b[1] is >= 64 and <= 127);
}

static async Task<IPAddress[]> ResolveViaDohAsync(string host)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    using var req = new HttpRequestMessage(HttpMethod.Get, $"https://cloudflare-dns.com/dns-query?name={host}&type=A");
    req.Headers.Accept.ParseAdd("application/dns-json");
    try
    {
        using var resp = await http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return Array.Empty<IPAddress>();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("Answer", out var answers)) return Array.Empty<IPAddress>();
        return answers.EnumerateArray()
            .Where(a => a.GetProperty("type").GetInt32() == 1)
            .Select(a => IPAddress.Parse(a.GetProperty("data").GetString()!))
            .ToArray();
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException)
    {
        return Array.Empty<IPAddress>();
    }
}

static async Task<string> TcpAsync(IPAddress ip)
{
    using var sock = new Socket(SocketType.Stream, ProtocolType.Tcp);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    try { await sock.ConnectAsync(new IPEndPoint(ip, 443), cts.Token); return "connected"; }
    catch (OperationCanceledException) { return "timed out (no answer)"; }
    catch (SocketException e) { return e.SocketErrorCode.ToString(); }
}

// ip != null: connect to that address (name lookup skipped). fragment: send the TLS handshake in pieces.
static async Task<HttpsResult> HttpsAsync(Uri uri, IPAddress? ip, string? proxy, bool fragment = false)
{
    var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8) };
    if (proxy is not null)
    {
        handler.Proxy = new WebProxy(new Uri(proxy));
        handler.UseProxy = true;
    }
    else if (ip is not null || fragment)
    {
        handler.ConnectCallback = async (ctx, ct) =>
        {
            var target = ip ?? (await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct)).First(a => a.AddressFamily == AddressFamily.InterNetwork);
            var sock = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await sock.ConnectAsync(new IPEndPoint(target, ctx.DnsEndPoint.Port), ct);
                Stream stream = new NetworkStream(sock, ownsSocket: true);
                return fragment ? new SniSplittingStream(stream, ctx.DnsEndPoint.Host) : stream;
            }
            catch { sock.Dispose(); throw; }
        };
    }
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    try
    {
        using var resp = await http.GetAsync(uri);
        var cf = resp.Headers.Contains("CF-RAY") ? ", answered by Cloudflare" : "";
        // Any HTTP answer proves the connection works. (A bare request to Trakt's root address gets a 403 even normally.)
        return new HttpsResult(true, "ok", $"HTTP {(int)resp.StatusCode}{cf} (reachable; a 403 on the bare address is normal)");
    }
    catch (TaskCanceledException) { return new HttpsResult(false, "timeout", "timed out"); }
    catch (HttpRequestException ex)
    {
        var inner = ex.InnerException;
        if (inner is AuthenticationException) return new HttpsResult(false, "tls", "secure handshake failed (connection tampered with or blocked)");
        var socket = inner as SocketException ?? (inner as IOException)?.InnerException as SocketException;
        if (socket is not null)
            return socket.SocketErrorCode switch
            {
                SocketError.ConnectionReset => new HttpsResult(false, "reset", "connection was reset (typical of filtering)"),
                SocketError.TimedOut => new HttpsResult(false, "timeout", "timed out"),
                SocketError.ConnectionRefused => new HttpsResult(false, "refused-conn", "connection refused"),
                _ => new HttpsResult(false, "other", $"network error ({socket.SocketErrorCode})"),
            };
        return new HttpsResult(false, "other", $"failed ({ex.GetType().Name})");
    }
}

static int SetBypass(string[] args)
{
    var mode = args.Length > 1 ? args[1].ToLowerInvariant() : "";
    if (mode is not ("on" or "off" or "auto")) { Console.WriteLine("Usage: set-bypass on|off|auto"); return 1; }
    var saved = TraktSettings.Load();
    if (saved is null) { Console.WriteLine("Run setup first."); return 1; }
    if (mode != "off" && saved.ProxyUrl is { Length: > 0 }) { Console.WriteLine("Clear the proxy first (set-proxy none): they cannot be combined."); return 1; }

    (saved with { BypassSni = mode == "on", BypassAuto = mode == "auto" }).Save();
    Console.WriteLine(mode switch
    {
        "on" => "Markt will always send the secure handshake to Trakt in pieces. Run 'whoami' to check that it works.",
        "auto" => "Markt will try a normal connection first and switch to the split handshake only if the normal one is cut. " +
                  "(Slower on the first request of each run on a filtered network.)",
        _ => "Back to normal handshakes.",
    });
    return 0;
}

static async Task<int> ProbeAsync(string[] args)
{
    if (args.Length < 2 || Uri.CheckHostName(args[1]) == UriHostNameType.Unknown)
    {
        Console.WriteLine("Usage: probe <host name>   e.g. probe api.trakt.tv");
        return 1;
    }
    var uri = new Uri($"https://{args[1]}/");
    Console.WriteLine($"Normal handshake: {(await HttpsAsync(uri, null, null)).Summary}");
    Console.WriteLine($"Split handshake:  {(await HttpsAsync(uri, null, null, fragment: true)).Summary}");
    return 0;
}

internal sealed record HttpsResult(bool Ok, string Kind, string Summary);

using System.Diagnostics;

namespace Markt.Trakt;

public sealed record ProbeAttempt(TraktRoute Route, bool Ok, long Milliseconds, string Detail);

/// <summary>What the check found. <see cref="Route"/> is the preferred way that works, or <see cref="TraktRoute.None"/>.</summary>
public sealed record ProbeResult(TraktRoute Route, IReadOnlyList<ProbeAttempt> Attempts)
{
    public string Describe() => string.Join("; ", Attempts.Select(a =>
        $"{a.Route.ToString().ToLowerInvariant()}: {(a.Ok ? "works" : "no")} ({a.Milliseconds} ms{(a.Detail.Length > 0 ? ", " + a.Detail : "")})"));
}

/// <summary>Handlers for tests. Null means the real ones.</summary>
public sealed record ProbeHandlers(HttpMessageHandler? Plain = null, HttpMessageHandler? Split = null, HttpMessageHandler? Relay = null);

/// <summary>
/// Finds out which way of reaching Trakt works on this network: a normal connection, the split handshake, or the person's own relay.
/// All the ways are tried at the same moment, so the check takes as long as the slowest failure that matters (a cut connection fails at
/// once), and the answer is the first one in the order normal, split, relay that works: the relay is last because everything passes
/// through it. It asks for nothing but the Trakt web address (or the relay's /ping); no account data is sent.
/// </summary>
public static class RouteProbe
{
    public static readonly Uri TraktUrl = new("https://api.trakt.tv/");
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(6);

    public static async Task<ProbeResult> RunAsync(string? relayUrl, string? relayKey, ProbeHandlers? handlers = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var wait = timeout ?? AttemptTimeout;
        var owned = new List<IDisposable>();
        HttpMessageHandler Real(Func<HttpMessageHandler> make) { var h = make(); owned.Add(h); return h; }
        var plain = handlers?.Plain ?? Real(TraktHttp.CreatePlainHandler);
        var split = handlers?.Split ?? Real(TraktHttp.CreateSplitHandler);

        using var stopRest = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = stopRest.Token;
        var tasks = new List<Task<ProbeAttempt>>
        {
            ProbeOneAsync(TraktRoute.Normal, plain, TraktUrl, null, wait, token),
            ProbeOneAsync(TraktRoute.Split, split, TraktUrl, null, wait, token),
        };
        if (!string.IsNullOrWhiteSpace(relayUrl) && !string.IsNullOrEmpty(relayKey) && Uri.TryCreate(relayUrl.TrimEnd('/') + "/ping", UriKind.Absolute, out var ping))
            tasks.Add(ProbeOneAsync(TraktRoute.Relay, handlers?.Relay ?? plain, ping, relayKey, wait, token));

        var attempts = new List<ProbeAttempt>();
        var chosen = TraktRoute.None;
        foreach (var task in tasks)                                       // in order of preference; later ones keep running meanwhile
        {
            var a = await task;
            attempts.Add(a);
            if (a.Ok) { chosen = a.Route; break; }
        }

        stopRest.Cancel();                                                // the better one is known: stop the rest
        try { await Task.WhenAll(tasks); } catch (Exception) { /* every task reports its own failure */ }
        foreach (var d in owned) d.Dispose();
        return new ProbeResult(chosen, attempts);
    }

    private static async Task<ProbeAttempt> ProbeOneAsync(TraktRoute route, HttpMessageHandler handler, Uri url, string? key,
        TimeSpan wait, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Markt-connection-check");
            if (key is not null) request.Headers.Add("X-Relay-Key", key);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(wait);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);

            if (route != TraktRoute.Relay)                                // Trakt's root address answers 403 on a working line: any answer counts
                return new ProbeAttempt(route, true, clock.ElapsedMilliseconds, "");
            return response.IsSuccessStatusCode
                ? new ProbeAttempt(route, true, clock.ElapsedMilliseconds, "")
                : new ProbeAttempt(route, false, clock.ElapsedMilliseconds,
                    (int)response.StatusCode == 403 ? "the relay refused the key" : $"the relay answered HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException)
        {
            return new ProbeAttempt(route, false, clock.ElapsedMilliseconds, ct.IsCancellationRequested ? "stopped" : "no answer in time");
        }
        catch (Exception ex)
        {
            return new ProbeAttempt(route, false, clock.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }
}

public sealed record ResolvedConnection(TraktSettings Settings, TraktRoute? Route, string Note);

/// <summary>
/// Automatic mode, as used by Markt, the launcher's check and the Test button: reads the last answer when it is still good (same start of
/// Windows, under three hours old), checks again when it is not, and keeps the answer for the next start.
/// </summary>
public static class RouteService
{
    /// <summary>True when the saved settings mean "Automatic": split-when-needed, no proxy, no always-on relay.</summary>
    public static bool IsAutomatic(TraktSettings s) => s.BypassAuto && string.IsNullOrWhiteSpace(s.ProxyUrl) && !s.UseRelay;

    public static bool HasRelay(TraktSettings s, string? key) => !string.IsNullOrWhiteSpace(s.RelayUrl) && !string.IsNullOrEmpty(key);

    /// <summary>Checks now (whatever the cache says) and saves the answer.</summary>
    public static async Task<ProbeResult> RefreshAsync(TraktSettings s, string? relayKey = null, RouteCache? cache = null,
        ProbeHandlers? handlers = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        cache ??= new RouteCache();
        var key = relayKey ?? SecretStore.Load("relay-key");
        var useRelay = HasRelay(s, key);
        var result = await RouteProbe.RunAsync(useRelay ? s.RelayUrl : null, key, handlers, timeout, ct);
        if (ct.IsCancellationRequested) return result;

        var previous = cache.Load();
        var before = previous is null ? (TraktRoute?)null : previous.Route != TraktRoute.None ? previous.Route : previous.LastGood;
        cache.Save(cache.NewRecord(result.Route, RouteCache.Fingerprint(s.RelayUrl, useRelay), result.Describe(), before));
        return result;
    }

    /// <summary>The settings Markt should use right now, and the way to Trakt when the mode is Automatic.</summary>
    public static async Task<ResolvedConnection> ResolveAsync(TraktSettings s, RouteCache? cache = null, string? relayKey = null,
        ProbeHandlers? handlers = null, TimeSpan? budget = null, CancellationToken ct = default)
    {
        // "Auto" proxy: look for the one that is active now, so a changed port does not need a visit to the settings.
        if (!string.IsNullOrWhiteSpace(s.ProxyUrl) && ProxyEndpoint.FromName(s.ProxyType) == ProxyKind.Auto)
        {
            var found = await ProxyDetector.DetectAsync(ct: ct);
            return found is null
                ? new ResolvedConnection(s, null, "Proxy: none found right now, using the last one (" + s.ProxyUrl + ")")
                : new ResolvedConnection(s with { ProxyUrl = found.Url }, null, "Proxy: " + found.Source);
        }
        if (!IsAutomatic(s)) return new ResolvedConnection(s, null, "");

        cache ??= new RouteCache();
        var key = relayKey ?? SecretStore.Load("relay-key");
        var fingerprint = RouteCache.Fingerprint(s.RelayUrl, HasRelay(s, key));
        var record = cache.Load();
        if (record is not null && cache.IsFresh(record, fingerprint))
            return new ResolvedConnection(s, Usable(record), "Connection: " + Name(Usable(record)) + " (from the last check)");

        // Stale or missing: check now, but never keep Markt waiting long. With an older answer to fall back on the wait is short.
        var fallback = record is null ? TraktRoute.None : Usable(record);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(budget ?? (fallback == TraktRoute.None ? TimeSpan.FromSeconds(9) : TimeSpan.FromSeconds(4)));
        try
        {
            var result = await RefreshAsync(s, key, cache, handlers, ct: limit.Token);
            var route = result.Route != TraktRoute.None ? result.Route : fallback != TraktRoute.None ? fallback : TraktRoute.Normal;
            return new ResolvedConnection(s, route, "Connection: " + Name(route) + (result.Route == TraktRoute.None ? " (nothing answered just now)" : " (checked now)"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var route = fallback != TraktRoute.None ? fallback : TraktRoute.Normal;
            return new ResolvedConnection(s, route, "Connection: " + Name(route) + " (the check took too long)");
        }
    }

    private static TraktRoute Usable(RouteRecord r) =>
        r.Route != TraktRoute.None ? r.Route : r.LastGood != TraktRoute.None ? r.LastGood : TraktRoute.Normal;

    public static string Name(TraktRoute r) => r switch
    {
        TraktRoute.Split => "split handshake",
        TraktRoute.Relay => "your relay",
        TraktRoute.Normal => "normal",
        _ => "none",
    };

    /// <summary>Keeps the answer fresh while Markt stays open all the time ("always on"): one check every <paramref name="every"/>.</summary>
    public static async Task RunPeriodicAsync(Func<TraktSettings?> settings, TimeSpan every, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (settings() is { } s && IsAutomatic(s)) await RefreshAsync(s, ct: ct);
            }
        }
        catch (OperationCanceledException) { }
    }
}

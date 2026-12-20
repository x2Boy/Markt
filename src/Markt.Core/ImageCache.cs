using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>
/// Downloaded pictures (posters, your profile picture) kept on disk for 30 days, so a picture is downloaded once and then
/// reused. HTTPS only. If a download fails, an older copy is used rather than nothing. Stored under %LOCALAPPDATA%\Markt\cache.
/// </summary>
public sealed class ImageCache
{
    private static readonly string[] KnownExtensions = { ".jpg", ".jpeg", ".png", ".webp" };

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly TimeSpan _maxAge;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _misses = new();   // pictures that do not exist (404): do not ask again for a while
    private readonly IReadOnlyList<TimeSpan> _retryWaits;
    // A picture that is "not there" may only not be made yet (a new episode), so this is short. A failed download (timeout, busy server,
    // blocked for a moment) is NEVER remembered: the next look tries again, which is what a late poster needs.
    private static readonly TimeSpan MissMemory = TimeSpan.FromMinutes(10);
    /// <summary>One try, then these waits before each further try: three tries in all, for a download that fails for a moment.</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryWaits = new[] { TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(2) };
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Why a download failed (for example "HTTP 403 from media.trakt.tv"). A picture that simply does not exist (404) is not a problem.</summary>
    public event Action<string>? Problem;

    public ImageCache(HttpClient http, string? folder = null, TimeSpan? maxAge = null, TimeProvider? time = null,
        IReadOnlyList<TimeSpan>? retryWaits = null)
    {
        _http = http;
        _retryWaits = retryWaits ?? DefaultRetryWaits;
        _folder = folder ?? Path.Combine(MarktPaths.AppDataDir, "cache", "images");
        _maxAge = maxAge ?? TimeSpan.FromDays(30);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The local file for this picture (downloading it if there is no fresh copy), or null if it cannot be had.</summary>
    public async Task<string?> GetFileAsync(string url, CancellationToken ct)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

        var path = PathFor(url);
        var gate = _locks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (IsFresh(path)) return path;
            if (!File.Exists(path) && _misses.TryGetValue(url, out var missedAt) && _time.GetUtcNow() - missedAt < MissMemory) return null;
            string? lastProblem = null;
            for (var attempt = 0; attempt <= _retryWaits.Count; attempt++)
            {
                if (attempt > 0) await Task.Delay(_retryWaits[attempt - 1], ct);
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(AttemptTimeout);            // a stuck connection must not hold the poster for 20 seconds

                    var resp = await FetchAsync(url, withReferer: false, limit.Token);
                    if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                    {
                        // Some picture servers refuse requests that do not look like they come from their own site: try once as if
                        // the picture were linked from trakt.tv.
                        resp.Dispose();
                        resp = await FetchAsync(url, withReferer: true, limit.Token);
                    }
                    using var done = resp;
                    if (resp.IsSuccessStatusCode)
                    {
                        var bytes = await resp.Content.ReadAsByteArrayAsync(limit.Token);
                        if (bytes.Length == 0) return File.Exists(path) ? path : null;

                        Directory.CreateDirectory(_folder);
                        var tmp = path + ".tmp";
                        await File.WriteAllBytesAsync(tmp, bytes, ct);
                        File.Move(tmp, path, overwrite: true);
                        return path;
                    }

                    if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    {
                        _misses[url] = _time.GetUtcNow();         // not made yet, or never will be: not a problem, and no point retrying now
                        return File.Exists(path) ? path : null;
                    }

                    lastProblem = $"HTTP {(int)resp.StatusCode} from {new Uri(url).Host}";
                    var busy = (int)resp.StatusCode >= 500 || resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
                    if (!busy) break;                              // a refusal will not change in two seconds; a busy server may
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
                {
                    lastProblem = $"{ex.GetType().Name} for {new Uri(url).Host}: {ex.InnerException?.Message ?? ex.Message}";
                }
            }
            if (lastProblem is not null) Problem?.Invoke(lastProblem);
            return File.Exists(path) ? path : null;                // an old copy is better than none
        }
        finally { gate.Release(); }
    }

    private async Task<HttpResponseMessage> FetchAsync(string url, bool withReferer, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Markt/0.8.1");
        req.Headers.Accept.ParseAdd("image/webp,image/*;q=0.8,*/*;q=0.5");
        if (withReferer) req.Headers.Referrer = new Uri("https://trakt.tv/");
        return await _http.SendAsync(req, ct);
    }

    /// <summary>The saved file for this picture if there is one (even an old one), without any network. For showing something at once.</summary>
    public string? TryGetCached(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        var path = PathFor(url);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Deletes pictures older than the keep time.</summary>
    public void Prune()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var f in Directory.EnumerateFiles(_folder))
        {
            try { if (_time.GetUtcNow() - File.GetLastWriteTimeUtc(f) > _maxAge) File.Delete(f); }
            catch (IOException) { }
        }
    }

    public void Clear()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var f in Directory.EnumerateFiles(_folder))
        {
            try { File.Delete(f); } catch (IOException) { }
        }
    }

    private bool IsFresh(string path) => File.Exists(path) && _time.GetUtcNow() - File.GetLastWriteTimeUtc(path) < _maxAge;

    private string PathFor(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32].ToLowerInvariant();
        var ext = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Path.GetExtension(u.AbsolutePath).ToLowerInvariant() : "";
        return Path.Combine(_folder, hash + (KnownExtensions.Contains(ext) ? ext : ".img"));
    }
}

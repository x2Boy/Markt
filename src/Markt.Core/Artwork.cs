using System.Text.Json;
using Markt.Identification.Matching;
using Markt.Trakt;

namespace Markt.Core;

public enum ArtworkStage { Tiny, Sharp }          // tiny = small and soft (shown at once), sharp = the large picture fading in over it
public enum ArtworkKind { Poster, Backdrop }
public sealed record ArtworkUpdate(ArtworkStage Stage, string FilePath);

/// <summary>
/// Trakt's own apps build every picture address from a Trakt id: https://media.trakt.tv/{type}/{id}/{size}/{slot}.webp
/// (types: movies, shows, seasons, users; slots: poster, fanart, avatar; sizes: thumb, medium, large). No extra service or key.
/// This is the unofficial but used-by-Trakt scheme: it can change, so every lookup has a fallback and a failure just means no picture.
/// </summary>
public static class TraktMedia
{
    public const string Host = "https://media.trakt.tv";
    public static string Url(string type, long id, string size, string slot) => $"{Host}/{type}/{id}/{size}/{slot}.webp";
    public static string Avatar(long userId) => $"{Host}/users/{userId}/avatar.webp";
}

/// <summary>
/// Finds and downloads the picture for what is playing. Reports a small soft version first and the large one a moment later
/// so the window can crossfade (soft, then sharp) instead of showing a blank space. Everything is cached for 30 days, so a show
/// you have seen before appears at once with no network. A season uses its own poster, falling back to the show's.
/// </summary>
public sealed class ArtworkService
{
    private sealed record Target(string Type, long Id, string Slot);
    private sealed record SeasonEntry(int ShowId, Dictionary<int, int> Seasons, DateTimeOffset At);

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private readonly ImageCache _cache;
    private readonly Func<int, CancellationToken, Task<IReadOnlyDictionary<int, int>>> _seasonIds;
    private readonly string _indexPath;
    private readonly TimeProvider _time;
    private readonly TimeSpan _maxAge;
    private readonly IReadOnlyList<TimeSpan> _heroRetries;
    private readonly Dictionary<int, SeasonEntry> _seasons = new();
    private readonly object _lock = new();

    public event Action<string>? Problem;

    public ArtworkService(ImageCache cache, Func<int, CancellationToken, Task<IReadOnlyDictionary<int, int>>> seasonIds,
        string? indexPath = null, TimeProvider? time = null, TimeSpan? maxAge = null, IReadOnlyList<TimeSpan>? heroRetries = null)
    {
        _cache = cache;
        _heroRetries = heroRetries ?? DefaultHeroRetries;
        _seasonIds = seasonIds;
        _indexPath = indexPath ?? Path.Combine(MarktPaths.AppDataDir, "cache", "season-index.json");
        _time = time ?? TimeProvider.System;
        _maxAge = maxAge ?? TimeSpan.FromDays(30);
        LoadIndex();
    }

    /// <summary>When a picture could not be had, the dashboard asks again after these waits (a busy server, a slow first connection).</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultHeroRetries =
        new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

    /// <summary>
    /// The big picture behind the "now playing" card: soft first, sharp after. If the large picture cannot be had (the network is slow,
    /// or busy for a moment) it keeps asking in the background, a few times over about two minutes, for as long as <paramref name="ct"/>
    /// is not cancelled, so a poster that arrives late still appears by itself.
    /// </summary>
    public async Task LoadHeroAsync(MediaIdentity id, ArtworkKind kind, Action<ArtworkUpdate> report, CancellationToken ct,
        IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        var delays = retryDelays ?? _heroRetries;
        var tinyShown = false;
        void Once(ArtworkUpdate u)
        {
            if (u.Stage == ArtworkStage.Tiny) { if (tinyShown) return; tinyShown = true; }
            report(u);
        }

        for (var attempt = 0; ; attempt++)
        {
            if (await TryLoadHeroAsync(id, kind, Once, ct)) return;
            if (attempt >= delays.Count) return;
            try { await Task.Delay(delays[attempt], ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>True when the large picture was reported, or there is nothing to load for this item.</summary>
    private async Task<bool> TryLoadHeroAsync(MediaIdentity id, ArtworkKind kind, Action<ArtworkUpdate> report, CancellationToken ct)
    {
        try
        {
            var targets = await TargetsAsync(id, kind, ct);
            if (targets.Count == 0) return true;

            var tinyAt = -1;
            for (var i = 0; i < targets.Count && tinyAt < 0; i++)
            {
                if (await _cache.GetFileAsync(Url(targets[i], "thumb"), ct) is { } tiny)
                {
                    report(new ArtworkUpdate(ArtworkStage.Tiny, tiny));
                    tinyAt = i;
                }
            }

            for (var i = Math.Max(0, tinyAt); i < targets.Count; i++)
            {
                foreach (var size in new[] { "large", "medium" })
                {
                    if (await _cache.GetFileAsync(Url(targets[i], size), ct) is { } sharp)
                    {
                        report(new ArtworkUpdate(ArtworkStage.Sharp, sharp));
                        return true;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Problem?.Invoke(ex is HttpRequestException ? ex.Message : "The picture lookup failed.");
        }
        return false;
    }

    /// <summary>A small poster for lists (history). A season's own poster for episodes.</summary>
    public async Task<string?> GetListPosterAsync(MediaIdentity id, CancellationToken ct)
    {
        try
        {
            foreach (var t in await TargetsAsync(id, ArtworkKind.Poster, ct))
                foreach (var size in new[] { "thumb", "medium" })
                    if (await _cache.GetFileAsync(Url(t, size), ct) is { } file) return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        return null;
    }

    /// <summary>The big poster for the History pop-up (large, else medium). Null when none can be had.</summary>
    public async Task<string?> GetLargePosterAsync(MediaIdentity id, CancellationToken ct)
    {
        try
        {
            foreach (var t in await TargetsAsync(id, ArtworkKind.Poster, ct))
                foreach (var size in new[] { "large", "medium" })
                    if (await _cache.GetFileAsync(Url(t, size), ct) is { } file) return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        return null;
    }

    /// <summary>A small poster for a movie or show in a list of search results. <paramref name="type"/> is "movies" or "shows".</summary>
    public async Task<string?> GetThumbAsync(string type, int traktId, CancellationToken ct)
    {
        foreach (var size in new[] { "thumb", "medium" })
        {
            try { if (await _cache.GetFileAsync(TraktMedia.Url(type, traktId, size, "poster"), ct) is { } file) return file; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        }
        return null;
    }

    private static string Url(Target t, string size) => TraktMedia.Url(t.Type, t.Id, size, t.Slot);

    private async Task<List<Target>> TargetsAsync(MediaIdentity id, ArtworkKind kind, CancellationToken ct)
    {
        var list = new List<Target>();
        switch (id.Target)
        {
            case MovieTarget m:
                if (kind == ArtworkKind.Backdrop) list.Add(new Target("movies", m.TraktId, "fanart"));
                list.Add(new Target("movies", m.TraktId, "poster"));
                break;
            case EpisodeTarget when id.ShowTraktId is { } show:
                if (kind == ArtworkKind.Backdrop) list.Add(new Target("shows", show, "fanart"));
                if (id.Season is { } season && await SeasonIdAsync(show, season, ct) is { } seasonId)
                    list.Add(new Target("seasons", seasonId, "poster"));
                list.Add(new Target("shows", show, "poster"));   // a season without a poster of its own uses the show's
                break;
        }
        return list;
    }

    private async Task<int?> SeasonIdAsync(int showId, int season, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_seasons.TryGetValue(showId, out var e) && _time.GetUtcNow() - e.At < _maxAge)
                return e.Seasons.TryGetValue(season, out var cached) ? cached : null;
        }

        var map = await _seasonIds(showId, ct);
        Store(showId, map);
        return map.TryGetValue(season, out var id) ? id : null;
    }

    private void Store(int showId, IReadOnlyDictionary<int, int> map)
    {
        lock (_lock)
        {
            _seasons[showId] = new SeasonEntry(showId, new Dictionary<int, int>(map), _time.GetUtcNow());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
                var tmp = _indexPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_seasons.Values.ToList(), Pretty));
                File.Move(tmp, _indexPath, overwrite: true);
            }
            catch (IOException) { /* the in-memory copy still works for this run */ }
        }
    }

    private void LoadIndex()
    {
        if (!File.Exists(_indexPath)) return;
        try
        {
            foreach (var e in JsonSerializer.Deserialize<List<SeasonEntry>>(File.ReadAllText(_indexPath)) ?? new()) _seasons[e.ShowId] = e;
        }
        catch (JsonException) { }
    }
}

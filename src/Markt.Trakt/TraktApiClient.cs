using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Markt.Identification.Matching;

namespace Markt.Trakt;

[Flags] public enum SearchKinds { Movies = 1, Shows = 2, Both = 3 }
public enum ScrobbleAction { Start, Pause, Stop }
public abstract record ScrobbleTarget;
public sealed record MovieTarget(int TraktId) : ScrobbleTarget;
public sealed record EpisodeTarget(int EpisodeTraktId) : ScrobbleTarget;
public enum ScrobbleStatus { Ok, Duplicate, NotFound, Unauthorized, Rejected, RateLimited, ServerError, Error }
public sealed record ScrobbleResult(ScrobbleStatus Status, string? Action = null, double? Progress = null, TimeSpan? RetryAfter = null, int HttpStatus = 0);
public sealed record TraktProfile(string? Username, string? AvatarUrl, int? UserId = null);
public sealed record HistoryResult(ScrobbleStatus Status, int Added = 0, int HttpStatus = 0);
/// <summary>The outcome of taking the latest watch of an item off Trakt: <see cref="StillWatched"/> is true when older watches remain.</summary>
public sealed record UnwatchResult(ScrobbleStatus Status, bool StillWatched = false, int HttpStatus = 0);
public sealed record EpisodeInfo(int TraktId, int Season, int Number, string? Title, int? RuntimeMinutes);

/// <summary>
/// What leaves the PC, by call:
///  - SearchAsync / GetEpisodeAsync: public data lookups, sent WITHOUT any account token. Only the search title
///    (or a Trakt id + season/episode number) is transmitted.
///  - ScrobbleAsync: only a Trakt id and a progress percentage, with your account token.
/// File names, folders, paths, URLs and subtitles are never part of any request.
/// </summary>
public sealed class TraktApiClient(HttpClient http, TraktTokenManager? tokens)
{
    public async Task<IReadOnlyList<Candidate>> SearchAsync(
        string query, SearchKinds kinds = SearchKinds.Both, int limit = 10, CancellationToken ct = default)
    {
        var types = kinds switch { SearchKinds.Movies => "movie", SearchKinds.Shows => "show", _ => "movie,show" };
        var url = $"search/{types}?query={Uri.EscapeDataString(query)}&extended=full&limit={limit}";

        using var resp = await SendAsync(HttpMethod.Get, url, null, authenticated: false, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);

        var items = await resp.Content.ReadFromJsonAsync<List<SearchItemDto>>(Json.Options, ct) ?? new();
        var list = new List<Candidate>();
        foreach (var it in items)
        {
            if (it.Type == "movie" && it.Movie is { Title: not null } m)
                list.Add(new Candidate(CandidateKind.Movie, m.Title, m.Year, m.Runtime,
                    ImdbId: m.Ids?.Imdb, TmdbId: m.Ids?.Tmdb, TraktId: m.Ids?.Trakt));
            else if (it.Type == "show" && it.Show is { Title: not null } s)
                list.Add(new Candidate(CandidateKind.Show, s.Title, s.Year, s.Runtime,
                    ImdbId: s.Ids?.Imdb, TmdbId: s.Ids?.Tmdb, TraktId: s.Ids?.Trakt));
        }
        return list;
    }

    public async Task<EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct = default)
    {
        var url = $"shows/{showTraktId}/seasons/{season}/episodes/{number}?extended=full";
        using var resp = await SendAsync(HttpMethod.Get, url, null, authenticated: false, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);

        var e = await resp.Content.ReadFromJsonAsync<EpisodeDto>(Json.Options, ct);
        return e?.Ids?.Trakt is { } id ? new EpisodeInfo(id, season, number, e.Title, e.Runtime) : null;
    }

    /// <summary>Returns the account's user name (used to show "connected as ..."). Requires sign-in.</summary>
    public async Task<string?> GetUserNameAsync(CancellationToken ct = default)
    {
        using var resp = await SendAsync(HttpMethod.Get, "users/settings", null, authenticated: true, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
        var s = await resp.Content.ReadFromJsonAsync<SettingsDto>(Json.Options, ct);
        return s?.User?.Username;
    }

    /// <summary>User name and avatar address (Trakt serves no other images). Requires sign-in.</summary>
    public async Task<TraktProfile> GetProfileAsync(CancellationToken ct = default)
    {
        using var resp = await SendAsync(HttpMethod.Get, "users/settings", null, authenticated: true, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
        var s = await resp.Content.ReadFromJsonAsync<SettingsDto>(Json.Options, ct);
        return new TraktProfile(s?.User?.Username, s?.User?.Images?.Avatar?.Full, s?.User?.Ids?.Trakt);
    }

    /// <summary>Season number -> the season's own Trakt id (season posters are addressed by it). Public lookup, no account token.</summary>
    public async Task<IReadOnlyDictionary<int, int>> GetSeasonIdsAsync(int showTraktId, CancellationToken ct = default)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"shows/{showTraktId}/seasons", null, authenticated: false, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return new Dictionary<int, int>();
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
        var seasons = await resp.Content.ReadFromJsonAsync<List<SeasonDto>>(Json.Options, ct) ?? new();
        return seasons.Where(x => x.Number is not null && x.Ids?.Trakt is not null)
                      .GroupBy(x => x.Number!.Value)
                      .ToDictionary(g => g.Key, g => g.First().Ids!.Trakt!.Value);
    }

    /// <summary>The TMDB id of a movie or show (needed to look up posters). Public lookup, no account token.</summary>
    public async Task<int?> GetTmdbIdAsync(bool isMovie, int traktId, CancellationToken ct = default)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"{(isMovie ? "movies" : "shows")}/{traktId}", null, authenticated: false, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
        var m = await resp.Content.ReadFromJsonAsync<MediaDto>(Json.Options, ct);
        return m?.Ids?.Tmdb;
    }

    public async Task<ScrobbleResult> ScrobbleAsync(
        ScrobbleAction action, ScrobbleTarget target, double progressPercent, CancellationToken ct = default)
    {
        var progress = Math.Round(Math.Clamp(progressPercent, 0, 100), 2);
        object body = target switch
        {
            MovieTarget m => new { movie = new { ids = new { trakt = m.TraktId } }, progress },
            EpisodeTarget e => new { episode = new { ids = new { trakt = e.EpisodeTraktId } }, progress },
            _ => throw new ArgumentException("Unknown scrobble target.", nameof(target)),
        };
        var path = action switch
        {
            ScrobbleAction.Start => "scrobble/start",
            ScrobbleAction.Pause => "scrobble/pause",
            _ => "scrobble/stop",
        };

        using var resp = await SendAsync(HttpMethod.Post, path, body, authenticated: true, ct);
        var code = (int)resp.StatusCode;
        if (code is 200 or 201)
        {
            ScrobbleResponseDto? dto = null;
            try { dto = await resp.Content.ReadFromJsonAsync<ScrobbleResponseDto>(Json.Options, ct); }
            catch (JsonException) { /* body is informational only */ }
            return new ScrobbleResult(ScrobbleStatus.Ok, dto?.Action, dto?.Progress, HttpStatus: code);
        }
        return code switch
        {
            409 => new ScrobbleResult(ScrobbleStatus.Duplicate, HttpStatus: code),
            404 => new ScrobbleResult(ScrobbleStatus.NotFound, HttpStatus: code),
            401 => new ScrobbleResult(ScrobbleStatus.Unauthorized, HttpStatus: code),
            422 => new ScrobbleResult(ScrobbleStatus.Rejected, HttpStatus: code),
            429 => new ScrobbleResult(ScrobbleStatus.RateLimited, RetryAfter: resp.Headers.RetryAfter?.Delta, HttpStatus: code),
            >= 500 => new ScrobbleResult(ScrobbleStatus.ServerError, HttpStatus: code),
            _ => new ScrobbleResult(ScrobbleStatus.Error, HttpStatus: code),
        };
    }

    /// <summary>How many history entries Trakt already has for this item between two times. Requires sign-in.</summary>
    public async Task<int> CountHistoryAsync(ScrobbleTarget target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var (type, id) = target switch
        {
            MovieTarget m => ("movies", m.TraktId),
            EpisodeTarget e => ("episodes", e.EpisodeTraktId),
            _ => throw new ArgumentException("Unknown target.", nameof(target)),
        };
        var url = $"sync/history/{type}/{id}?start_at={Uri.EscapeDataString(Iso(from))}&end_at={Uri.EscapeDataString(Iso(to))}&limit=10";
        using var resp = await SendAsync(HttpMethod.Get, url, null, authenticated: true, ct);
        if (!resp.IsSuccessStatusCode) throw new TraktApiException((int)resp.StatusCode, resp.Headers.RetryAfter?.Delta);
        var items = await resp.Content.ReadFromJsonAsync<List<HistoryItemDto>>(Json.Options, ct);
        return items?.Count ?? 0;
    }

    /// <summary>Records a finished watch with its ORIGINAL time (a late scrobble cannot be backdated; history can).</summary>
    public async Task<HistoryResult> AddToHistoryAsync(ScrobbleTarget target, DateTimeOffset watchedAt, CancellationToken ct = default)
    {
        object body = target switch
        {
            MovieTarget m => new { movies = new[] { new { watched_at = Iso(watchedAt), ids = new { trakt = m.TraktId } } } },
            EpisodeTarget e => new { episodes = new[] { new { watched_at = Iso(watchedAt), ids = new { trakt = e.EpisodeTraktId } } } },
            _ => throw new ArgumentException("Unknown target.", nameof(target)),
        };

        using var resp = await SendAsync(HttpMethod.Post, "sync/history", body, authenticated: true, ct);
        var code = (int)resp.StatusCode;
        if (code is 200 or 201)
        {
            HistoryAddResponseDto? dto = null;
            try { dto = await resp.Content.ReadFromJsonAsync<HistoryAddResponseDto>(Json.Options, ct); }
            catch (JsonException) { }
            var added = (dto?.Added?.Movies ?? 0) + (dto?.Added?.Episodes ?? 0);
            return added > 0 ? new HistoryResult(ScrobbleStatus.Ok, added, code) : new HistoryResult(ScrobbleStatus.NotFound, 0, code);
        }
        return code switch
        {
            401 => new HistoryResult(ScrobbleStatus.Unauthorized, 0, code),
            404 or 422 => new HistoryResult(ScrobbleStatus.Rejected, 0, code),
            429 => new HistoryResult(ScrobbleStatus.RateLimited, 0, code),
            >= 500 => new HistoryResult(ScrobbleStatus.ServerError, 0, code),
            _ => new HistoryResult(ScrobbleStatus.Error, 0, code),
        };
    }

    /// <summary>Takes the NEWEST watch of this item off the Trakt history (older ones stay), then says whether any remain.</summary>
    public async Task<UnwatchResult> RemoveLatestFromHistoryAsync(ScrobbleTarget target, CancellationToken ct = default)
    {
        var (type, id) = target switch
        {
            MovieTarget m => ("movies", m.TraktId),
            EpisodeTarget e => ("episodes", e.EpisodeTraktId),
            _ => throw new ArgumentException("Unknown target.", nameof(target)),
        };
        var url = $"sync/history/{type}/{id}?limit=1";

        using (var list = await SendAsync(HttpMethod.Get, url, null, authenticated: true, ct))
        {
            if (!list.IsSuccessStatusCode) return new UnwatchResult(Fail((int)list.StatusCode), false, (int)list.StatusCode);
            var items = await list.Content.ReadFromJsonAsync<List<HistoryItemDto>>(Json.Options, ct);
            if (items is null || items.Count == 0 || items[0].Id is not { } playId)
                return new UnwatchResult(ScrobbleStatus.Ok, false, 200);       // nothing there: it is already not watched

            using var removed = await SendAsync(HttpMethod.Post, "sync/history/remove", new { ids = new[] { playId } }, authenticated: true, ct);
            if (!removed.IsSuccessStatusCode) return new UnwatchResult(Fail((int)removed.StatusCode), true, (int)removed.StatusCode);
        }

        using var again = await SendAsync(HttpMethod.Get, url, null, authenticated: true, ct);
        var left = again.IsSuccessStatusCode
            ? (await again.Content.ReadFromJsonAsync<List<HistoryItemDto>>(Json.Options, ct))?.Count ?? 0
            : 0;
        return new UnwatchResult(ScrobbleStatus.Ok, left > 0, 200);
    }

    /// <summary>Is this item in the Trakt history at all (watched on any device)? Null when Trakt could not be asked.</summary>
    public async Task<bool?> IsWatchedAsync(ScrobbleTarget target, CancellationToken ct = default)
    {
        var (type, id) = target switch
        {
            MovieTarget m => ("movies", m.TraktId),
            EpisodeTarget e => ("episodes", e.EpisodeTraktId),
            _ => throw new ArgumentException("Unknown target.", nameof(target)),
        };
        using var response = await SendAsync(HttpMethod.Get, $"sync/history/{type}/{id}?limit=1", null, authenticated: true, ct);
        if (!response.IsSuccessStatusCode) return null;
        var items = await response.Content.ReadFromJsonAsync<List<HistoryItemDto>>(Json.Options, ct);
        return items is { Count: > 0 };
    }

    private static ScrobbleStatus Fail(int code) => code switch
    {
        401 => ScrobbleStatus.Unauthorized,
        404 or 422 => ScrobbleStatus.Rejected,
        429 => ScrobbleStatus.RateLimited,
        >= 500 => ScrobbleStatus.ServerError,
        _ => ScrobbleStatus.Error,
    };

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    // On a 401 the token is force-refreshed once and the request repeated.
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string relativeUrl, object? body, bool authenticated, CancellationToken ct)
    {
        if (authenticated && tokens is null) throw new NotSignedInException();

        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, relativeUrl);
            if (body is not null) req.Content = JsonContent.Create(body, body.GetType(), null, Json.Options);
            if (authenticated)
            {
                var token = await tokens!.GetAccessTokenAsync(ct, forceRefresh: attempt == 1);
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }

            var resp = await http.SendAsync(req, ct);
            if (authenticated && resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                resp.Dispose();
                continue;
            }
            return resp;
        }
    }
}

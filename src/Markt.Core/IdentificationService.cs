using Markt.Identification;
using Markt.Identification.Matching;
using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

/// <summary>
/// Decides what the playing file is. Order: user filters -> remembered answer -> local parsing -> Trakt search
/// (title only) -> scoring -> automatic accept, or ask the user. Nothing is sent to Trakt for a file that the
/// filters skip or whose name has no usable title; the user can always search by hand or ignore the file.
/// </summary>
public sealed class IdentificationService(
    ITraktLookup trakt, IFileLocator locator, IIdentityMemory memory, IPrompt prompt,
    SequenceMemory sequences, Func<TrackingSettings> settings, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private bool _seeded;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Show, int Season, int Episode), EpisodeInfo?> _episodeCache = new();

    /// <param name="remember">
    /// False when the caller wants to confirm the answer with the person first (an offline watch): nothing is written to the memory of
    /// identified files; the caller calls <see cref="Remember"/> once the person agreed.
    /// </param>
    /// <param name="promptOverride">Where the "which video is this?" question goes instead of the usual popup (the offline review window).</param>
    public async Task<IdentificationOutcome> IdentifyAsync(string? windowTitle, TimeSpan duration, CancellationToken ct, bool remember = true, IPrompt? promptOverride = null)
    {
        EnsureSeeded();
        var name = PotPlayerTitle.Strip(windowTitle);
        if (name.Length == 0) return new Skipped(SkipReason.NothingPlaying);

        var paths = locator.Candidates(windowTitle);
        var location = paths.Count == 1 ? paths[0] : null; // full path or stream URL; null if unknown/ambiguous
        // Only for the History Play button: when several remembered addresses share this name (typical for streams called
        // "master.m3u8" or "index.m3u8") the most recent one is the best guess. It is never used to identify anything.
        var playLocation = location ?? paths.FirstOrDefault();

        var skip = TrackingPolicy.Evaluate(location ?? name, duration, settings());
        if (skip != SkipReason.None) return new Skipped(skip);

        // Memory key: the full path; for streams the URL without its query (tokens/signatures change every time).
        var key = KeyFor(name, location);
        var known = memory.Get(key);
        if (known is { Ignored: true }) return new Skipped(SkipReason.IgnoredByUser);
        if (known?.Identity is { } remembered) return new Identified(remembered, null, "memory", playLocation);

        // ---- local parsing (nothing leaves the PC) ----
        var fileName = name;
        IReadOnlyList<string>? folders = null;
        var folderKey = "";
        if (location is not null)
        {
            if (StreamInfo.IsStream(location))
            {
                if (StreamInfo.TryParse(location) is { } sn)
                {
                    fileName = sn.FileName;
                    folders = sn.Folders.Take(2).ToList();
                    folderKey = StreamFolderKey(location);
                }
            }
            else
            {
                folders = ParentFolderNames(location, 2);
                folderKey = Path.GetDirectoryName(location) ?? "";
            }
        }
        var parsed = FilenameParser.Parse(fileName, folders);

        // ---- search + score ----
        IReadOnlyList<PromptCandidate> ranked = Array.Empty<PromptCandidate>();
        var reason = "The file name has no usable title.";
        if (!parsed.TitleIsGeneric && parsed.Title.Length > 0)
        {
            var candidates = await SearchWithAlternatesAsync(parsed, ct);
            candidates = await UseEpisodeRuntimesAsync(parsed, candidates, ct);
            var result = MatchEngine.Evaluate(new Evidence(parsed, duration), candidates);
            ranked = result.Ranked.Take(5).Select(r => new PromptCandidate(r.Candidate, r.Confidence)).ToList();
            reason = result.Reason;

            if (result is { Decision: MatchDecision.AutoAccept, Best: { } best })
            {
                var r = await ResolveAsync(best.Candidate, parsed.Season, parsed.Episodes.Count > 0 ? parsed.Episodes[0] : null, ct);
                if (r is not null) return Finish(key, folderKey, r, best.Confidence, "auto", remember, playLocation);
                reason = "The episode was not found on Trakt.";
            }
        }

        // ---- ask the user ----
        var suggestion = parsed.Episodes.Count == 0 && folderKey.Length > 0
            ? sequences.SuggestNext(folderKey, _time.GetUtcNow())?.Primary
            : null;

        for (var round = 0; round < 4; round++)
        {
            var request = new ConfirmationRequest(name, parsed.TitleIsGeneric ? null : parsed.Title, ranked, suggestion,
                parsed.Season, parsed.Episodes.Count > 0 ? parsed.Episodes[0] : null, reason);

            switch (await (promptOverride ?? prompt).AskAsync(request, ct))
            {
                case ChoseSuggestion cs when ShowIdOf(cs.Episode) is { } showId:
                {
                    var info = await GetEpisodeCachedAsync(showId, cs.Episode.Season, cs.Episode.Episode, ct);
                    if (info is not null)
                    {
                        var identity = new MediaIdentity(new EpisodeTarget(info.TraktId), cs.Episode.ShowTitle, null,
                            info.Season, info.Number, info.Title, showId, cs.Episode.TmdbId);
                        return Finish(key, folderKey, new Resolved(identity, cs.Episode), null, "sequence", remember, playLocation);
                    }
                    suggestion = null;
                    reason = "That episode was not found on Trakt.";
                    break;
                }
                case ChoseCandidate cc:
                {
                    var r = await ResolveAsync(cc.Candidate, cc.Season ?? parsed.Season, cc.Episode ?? (parsed.Episodes.Count > 0 ? parsed.Episodes[0] : null), ct);
                    if (r is not null) return Finish(key, folderKey, r, null, "confirmed", remember, playLocation);
                    reason = "Season and episode are needed (and must exist on Trakt).";
                    break;
                }
                case SearchAgain sa when !string.IsNullOrWhiteSpace(sa.Query):
                {
                    var found = await trakt.SearchAsync(sa.Query.Trim(), SearchKinds.Both, ct);
                    ranked = found.Select(c => new PromptCandidate(c, 0)).ToList();
                    reason = ranked.Count == 0 ? "Nothing found for that search." : "Results for your search.";
                    break;
                }
                case Declined:
                    return new Skipped(SkipReason.IgnoredByUser);          // "not this one" for one offline watch: nothing is remembered
                case IgnoreFile:
                    memory.Set(key, new MemoryEntry(null, true, _time.GetUtcNow()));
                    return new Skipped(SkipReason.IgnoredByUser);
                default:
                    return new Unidentified("No selection was made.");
            }
        }
        return new Unidentified("Too many attempts.");
    }

    private sealed record Resolved(MediaIdentity Identity, EpisodeRef? Episode);

    private async Task<Resolved?> ResolveAsync(Candidate c, int? season, int? episode, CancellationToken ct)
    {
        if (c is { Kind: CandidateKind.Movie, TraktId: { } movieId })
            return new Resolved(new MediaIdentity(new MovieTarget(movieId), c.Title, c.Year, TmdbId: c.TmdbId), null);

        if (c is { Kind: CandidateKind.Show, TraktId: { } showId } && season is { } s && episode is { } e)
        {
            var info = await GetEpisodeCachedAsync(showId, s, e, ct);
            if (info is null) return null;
            var identity = new MediaIdentity(new EpisodeTarget(info.TraktId), c.Title, c.Year, s, e, info.Title, showId, c.TmdbId);
            return new Resolved(identity, new EpisodeRef($"trakt:{showId}", c.Title, s, e, c.TmdbId));
        }
        return null;
    }

    private IdentificationOutcome Finish(string key, string folderKey, Resolved r, double? confidence, string source, bool remember, string? location = null)
    {
        if (remember)
        {
            memory.Set(key, new MemoryEntry(r.Identity, false, _time.GetUtcNow()));
            if (r.Episode is not null && folderKey.Length > 0)
                sequences.Remember(folderKey, r.Episode, _time.GetUtcNow());
        }
        return new Identified(r.Identity, confidence, source, location);
    }

    /// <summary>The key a file is remembered under: its full path, or for a stream its address without the query (tokens change every time).</summary>
    private static string KeyFor(string name, string? location) =>
        location is null ? name : StreamInfo.IsStream(location) ? StripQuery(location) : location;

    /// <summary>Remembers that this file is that item (what <see cref="IdentifyAsync"/> does by itself unless told not to).</summary>
    public void Remember(string? windowTitle, MediaIdentity identity)
    {
        var name = PotPlayerTitle.Strip(windowTitle);
        if (name.Length == 0) return;
        var paths = locator.Candidates(windowTitle);
        memory.Set(KeyFor(name, paths.Count == 1 ? paths[0] : null), new MemoryEntry(identity, false, _time.GetUtcNow()));
    }

    private async Task<IReadOnlyList<Candidate>> SearchWithAlternatesAsync(ParsedMedia p, CancellationToken ct)
    {
        var kinds = p.Kind == MediaKind.Episode ? SearchKinds.Shows : SearchKinds.Both;
        var list = (await trakt.SearchAsync(p.Title, kinds, ct)).ToList();
        if (p.AlternateTitles.Count > 0 && !list.Any(c => MatchEngine.TitleSimilarity(p.Title, c.Title) >= 0.85))
            foreach (var alt in p.AlternateTitles)
                list.AddRange(await trakt.SearchAsync(alt, kinds, ct));
        return list.DistinctBy(c => (c.Kind, c.TraktId)).ToList();
    }

    /// <summary>After a restart, rebuild "last confirmed episode per folder" from the saved identifications.</summary>
    private void EnsureSeeded()
    {
        if (_seeded) return;
        _seeded = true;
        var episodes = memory.All()
            .Where(kv => kv.Value.At is not null && kv.Value.Identity is { ShowTraktId: not null, Season: not null, Episode: not null })
            .OrderBy(kv => kv.Value.At);
        foreach (var kv in episodes)
        {
            var i = kv.Value.Identity!;
            var folderKey = StreamInfo.IsStream(kv.Key) ? StreamFolderKey(kv.Key) : Path.GetDirectoryName(kv.Key) ?? "";
            if (folderKey.Length == 0) continue;
            sequences.Remember(folderKey, new EpisodeRef($"trakt:{i.ShowTraktId}", i.Title, i.Season!.Value, i.Episode!.Value, i.TmdbId), kv.Value.At!.Value);
        }
    }

    private static string StripQuery(string url)
    {
        var q = url.IndexOf('?');
        return q >= 0 ? url[..q] : url;
    }

    private async Task<EpisodeInfo?> GetEpisodeCachedAsync(int showId, int season, int episode, CancellationToken ct)
    {
        if (_episodeCache.TryGetValue((showId, season, episode), out var cached)) return cached;
        var info = await trakt.GetEpisodeAsync(showId, season, episode, ct);
        _episodeCache[(showId, season, episode)] = info;
        return info;
    }

    /// <summary>
    /// A show's search result carries ONE typical runtime, but episodes differ (a streaming season can run 30 min while the
    /// show says 22). For episode files, compare the file's length with the real episode's runtime instead.
    /// </summary>
    private async Task<IReadOnlyList<Candidate>> UseEpisodeRuntimesAsync(ParsedMedia p, IReadOnlyList<Candidate> list, CancellationToken ct)
    {
        if (p.Season is not { } season || p.Episodes.Count == 0) return list;
        var refined = new List<Candidate>(list.Count);
        var looked = 0;
        foreach (var c in list)
        {
            if (c is { Kind: CandidateKind.Show, TraktId: { } id } && looked < 3)
            {
                looked++;
                var ep = await GetEpisodeCachedAsync(id, season, p.Episodes[0], ct);
                if (ep?.RuntimeMinutes is > 0 and var runtime)
                {
                    refined.Add(c with { RuntimeMinutes = runtime });
                    continue;
                }
            }
            refined.Add(c);
        }
        return refined;
    }

    private static int? ShowIdOf(EpisodeRef e) =>
        e.ShowKey.StartsWith("trakt:", StringComparison.Ordinal) && int.TryParse(e.ShowKey.AsSpan(6), out var id) ? id : null;

    private static IReadOnlyList<string> ParentFolderNames(string path, int depth)
    {
        var names = new List<string>();
        var dir = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir) && names.Count < depth)
        {
            var n = Path.GetFileName(dir);
            if (!string.IsNullOrEmpty(n)) names.Add(n);
            dir = Path.GetDirectoryName(dir);
        }
        return names;
    }

    private static string StreamFolderKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var p = u.AbsolutePath;
        return u.Host + p[..(p.LastIndexOf('/') + 1)];
    }
}

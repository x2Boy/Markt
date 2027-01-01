using System.Text.Json;
using Markt.Identification;
using Markt.Identification.Matching;
using Markt.PotPlayer;
using Markt.Trakt;

namespace Markt.Core;

public interface ITraktLookup
{
    Task<IReadOnlyList<Candidate>> SearchAsync(string query, SearchKinds kinds, CancellationToken ct);
    Task<EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct);
}

public sealed class TraktLookup(TraktApiClient api) : ITraktLookup
{
    public Task<IReadOnlyList<Candidate>> SearchAsync(string query, SearchKinds kinds, CancellationToken ct) =>
        api.SearchAsync(query, kinds, 10, ct);

    public Task<EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct) =>
        api.GetEpisodeAsync(showTraktId, season, number, ct);
}

/// <summary>Finds the full path (or stream URL) of the playing file from PotPlayer's own remembered-files list.</summary>
public interface IFileLocator { IReadOnlyList<string> Candidates(string? windowTitle); }

public sealed class RegistryFileLocator : IFileLocator
{
    public IReadOnlyList<string> Candidates(string? windowTitle) =>
        RememberedFiles.Candidates(RememberedFiles.ReadAll(), windowTitle);
}

public sealed record MemoryEntry(MediaIdentity? Identity, bool Ignored, DateTimeOffset? At = null);

/// <summary>Confirmed file -> Trakt associations (and "ignore this file" decisions). Local only.</summary>
public interface IIdentityMemory
{
    MemoryEntry? Get(string key);
    void Set(string key, MemoryEntry entry);
    IReadOnlyList<KeyValuePair<string, MemoryEntry>> All();
}

public sealed class InMemoryIdentityMemory : IIdentityMemory
{
    private readonly Dictionary<string, MemoryEntry> _map = new(StringComparer.OrdinalIgnoreCase);
    public MemoryEntry? Get(string key) => _map.GetValueOrDefault(key);
    public void Set(string key, MemoryEntry entry) => _map[key] = entry;
    public IReadOnlyList<KeyValuePair<string, MemoryEntry>> All() => _map.ToList();
}

public sealed class JsonIdentityMemory : IIdentityMemory
{
    private sealed record Stored(string Key, bool Ignored, string? Kind, int TraktId, string? Title, int? Year,
        int? Season, int? Episode, string? EpisodeTitle, int? ShowTraktId, DateTimeOffset? At, int? TmdbId = null);

    private readonly string _path;
    private readonly Dictionary<string, MemoryEntry> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public JsonIdentityMemory(string? path = null)
    {
        _path = path ?? Path.Combine(MarktPaths.AppDataDir, "identities.json");
        Load();
    }

    public MemoryEntry? Get(string key) { lock (_lock) return _map.GetValueOrDefault(key); }

    public void Set(string key, MemoryEntry entry)
    {
        lock (_lock) { _map[key] = entry; Save(); }
    }

    public IReadOnlyList<KeyValuePair<string, MemoryEntry>> All() { lock (_lock) return _map.ToList(); }

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            foreach (var s in JsonSerializer.Deserialize<List<Stored>>(File.ReadAllText(_path)) ?? new())
            {
                if (s.Ignored) { _map[s.Key] = new MemoryEntry(null, true, s.At); continue; }
                ScrobbleTarget target = s.Kind == "episode" ? new EpisodeTarget(s.TraktId) : new MovieTarget(s.TraktId);
                _map[s.Key] = new MemoryEntry(new MediaIdentity(target, s.Title ?? "", s.Year, s.Season, s.Episode, s.EpisodeTitle, s.ShowTraktId, s.TmdbId), false, s.At);
            }
        }
        catch (JsonException) { /* a damaged file just means "nothing remembered yet" */ }
    }

    private void Save()
    {
        var list = _map.Select(kv =>
        {
            var i = kv.Value.Identity;
            return i is null
                ? new Stored(kv.Key, true, null, 0, null, null, null, null, null, null, kv.Value.At)
                : new Stored(kv.Key, false, i.Target is EpisodeTarget ? "episode" : "movie",
                    i.Target is EpisodeTarget e ? e.EpisodeTraktId : ((MovieTarget)i.Target).TraktId,
                    i.Title, i.Year, i.Season, i.Episode, i.EpisodeTitle, i.ShowTraktId, kv.Value.At, i.TmdbId);
        }).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Pretty));
        File.Move(tmp, _path, overwrite: true);
    }
}

// ---- asking the user ----
public sealed record PromptCandidate(Candidate Candidate, double Confidence);

public sealed record ConfirmationRequest(
    string FileName, string? ParsedTitle, IReadOnlyList<PromptCandidate> Candidates, EpisodeRef? Suggestion,
    int? ParsedSeason, int? ParsedEpisode, string Reason);

public abstract record PromptResult;
public sealed record ChoseCandidate(Candidate Candidate, int? Season, int? Episode) : PromptResult;
public sealed record ChoseSuggestion(EpisodeRef Episode) : PromptResult;
public sealed record SearchAgain(string Query) : PromptResult;
public sealed record IgnoreFile : PromptResult;
/// <summary>An offline watch was turned down: it is dropped, and the file itself is not ignored for the future.</summary>
public sealed record Declined : PromptResult;
public sealed record Cancelled : PromptResult;

public interface IPrompt { Task<PromptResult> AskAsync(ConfirmationRequest request, CancellationToken ct); }

public abstract record IdentificationOutcome;
/// <summary><paramref name="Location"/> is the full path or the full stream address (query included) of what was playing, when it is known.
/// It is only used by the History page's Play button and never sent anywhere.</summary>
public sealed record Identified(MediaIdentity Identity, double? Confidence, string Source, string? Location = null) : IdentificationOutcome;
public sealed record Skipped(SkipReason Reason) : IdentificationOutcome;
public sealed record Unidentified(string Reason) : IdentificationOutcome;

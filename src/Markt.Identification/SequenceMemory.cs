namespace Markt.Identification;

public sealed record EpisodeRef(string ShowKey, string ShowTitle, int Season, int Episode, int? TmdbId = null);

/// <summary>Primary guess = next episode of the same season. Alternate = first episode of next season.</summary>
public sealed record SequenceSuggestion(EpisodeRef Primary, EpisodeRef Alternate);

/// <summary>
/// Remembers the last confirmed episode per folder and proposes the next one for an unidentified file in the
/// same folder. A suggestion is only ever a pre-selected option in the confirmation prompt: it is never
/// accepted automatically.
/// </summary>
public sealed class SequenceMemory
{
    private readonly Dictionary<string, (EpisodeRef Episode, DateTimeOffset At)> _byFolder =
        new(StringComparer.OrdinalIgnoreCase);

    public static string FolderKey(string filePath) => Path.GetDirectoryName(filePath) ?? "";

    public void Remember(string folderKey, EpisodeRef episode, DateTimeOffset at)
    {
        if (folderKey.Length == 0) return;
        _byFolder[folderKey] = (episode, at);
    }

    public SequenceSuggestion? SuggestNext(string folderKey, DateTimeOffset now, TimeSpan? maxAge = null)
    {
        if (!_byFolder.TryGetValue(folderKey, out var last)) return null;
        if (now - last.At > (maxAge ?? TimeSpan.FromDays(14))) return null;
        var e = last.Episode;
        return new SequenceSuggestion(
            e with { Episode = e.Episode + 1 },
            e with { Season = e.Season + 1, Episode = 1 });
    }
}

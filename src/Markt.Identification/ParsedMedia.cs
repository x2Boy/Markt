namespace Markt.Identification;

public enum MediaKind { Unknown, Movie, Episode }

public sealed record ReleaseInfo(string? Resolution, string? Source, string? Codec, string? Edition);

/// <summary>Everything we could read from a file name (and optionally its parent folders). Local only.</summary>
public sealed record ParsedMedia(
    MediaKind Kind,
    string Title,
    int? Year,
    int? Season,
    IReadOnlyList<int> Episodes,
    string? ImdbId,
    int? TmdbId,
    ReleaseInfo Release,
    bool TitleIsGeneric,
    IReadOnlyList<string> AlternateTitles,
    string? FolderTitle,
    int? FolderYear,
    int? FolderSeason);

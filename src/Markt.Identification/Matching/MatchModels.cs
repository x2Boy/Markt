namespace Markt.Identification.Matching;

public enum CandidateKind { Movie, Show }

/// <summary>One result from a Trakt (or TMDB) search.</summary>
public sealed record Candidate(
    CandidateKind Kind,
    string Title,
    int? Year,
    int? RuntimeMinutes,
    string? ImdbId = null,
    int? TmdbId = null,
    int? TraktId = null,
    IReadOnlyList<string>? AlternateTitles = null);

/// <summary>Local clues about the playing file. Missing clues are simply left null (never counted against a candidate).</summary>
public sealed record Evidence(
    ParsedMedia Parsed,
    TimeSpan? Duration = null,
    string? EmbeddedTitle = null,
    int? EmbeddedYear = null);

public sealed record MatchThresholds(double AutoAccept = 90, double Confirm = 70, double MinMargin = 10);

public enum MatchDecision { AutoAccept, NeedsConfirmation, Reject }

public sealed record ScoredCandidate(
    Candidate Candidate,
    double Confidence,
    bool IdMatch,
    IReadOnlyDictionary<string, double> Parts);

public sealed record MatchResult(MatchDecision Decision, IReadOnlyList<ScoredCandidate> Ranked, string Reason)
{
    public ScoredCandidate? Best => Ranked.Count > 0 ? Ranked[0] : null;
}

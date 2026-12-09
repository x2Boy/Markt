namespace Markt.Identification.Matching;

/// <summary>
/// Weighted candidate scoring. Evidence that is not available is left out of BOTH the numerator and the
/// denominator, so it never counts against a candidate. Safety rules on top of the raw score:
///  - Runtime alone can never identify anything (needs a title; auto-accept also needs a non-runtime corroborator).
///  - A candidate scoring 90+ is only auto-accepted if it beats the runner-up by MinMargin points.
///  - A TV show candidate without a known episode number always needs confirmation.
/// Thresholds are starting values to be tuned against real data. Subtitle evidence (weight 10) arrives in Phase 5.
/// </summary>
public static class MatchEngine
{
    private static readonly Dictionary<string, double> Weights = new()
    {
        ["title"] = 30, ["year"] = 20, ["runtime"] = 15, ["embedded"] = 15, ["folder"] = 10,
    };

    public static MatchResult Evaluate(Evidence ev, IReadOnlyList<Candidate> candidates, MatchThresholds? thresholds = null)
    {
        var t = thresholds ?? new MatchThresholds();

        var eligible = candidates
            .Where(c => !(ev.Parsed.Kind == MediaKind.Episode && c.Kind != CandidateKind.Show))
            .ToList();
        if (eligible.Count == 0)
            return new MatchResult(MatchDecision.Reject, Array.Empty<ScoredCandidate>(), "No candidates of the right type.");

        var ranked = eligible.Select(c => Score(ev, c, t, eligible)).OrderByDescending(s => s.Confidence).ToList();
        var best = ranked[0];
        var second = ranked.Count > 1 ? ranked[1] : null;

        if (best.Confidence < t.Confirm)
            return new MatchResult(MatchDecision.Reject, ranked, "No candidate is close enough.");

        if (best.Confidence >= t.AutoAccept)
        {
            if (second is not null && best.Confidence - second.Confidence < t.MinMargin)
                return new MatchResult(MatchDecision.NeedsConfirmation, ranked, "Two candidates are too close to call.");
            return new MatchResult(MatchDecision.AutoAccept, ranked, "Confident and clearly ahead of the alternatives.");
        }
        return new MatchResult(MatchDecision.NeedsConfirmation, ranked, "Not certain enough to accept automatically.");
    }

    private static ScoredCandidate Score(Evidence ev, Candidate c, MatchThresholds t, IReadOnlyList<Candidate> pool)
    {
        var p = ev.Parsed;
        var parts = new Dictionary<string, double>();
        var candTitles = new List<string> { c.Title };
        if (c.AlternateTitles is not null) candTitles.AddRange(c.AlternateTitles);

        double BestVs(string q) => candTitles.Max(ct => TitleSimilarity(q, ct));

        var idMatch = (p.ImdbId is not null && string.Equals(p.ImdbId, c.ImdbId, StringComparison.OrdinalIgnoreCase))
                      || (p.TmdbId is not null && p.TmdbId == c.TmdbId);

        // Title from the file name. The "title + year" alternate covers titles like "Wonder Woman 1984".
        double titleSim = 0;
        var yearWasPartOfTitle = false;
        if (!p.TitleIsGeneric && p.Title.Length > 0)
        {
            var prim = BestVs(p.Title);
            var alt = p.AlternateTitles.Count > 0 ? p.AlternateTitles.Max(BestVs) : 0;
            yearWasPartOfTitle = alt > prim + 1e-9;
            titleSim = Math.Max(prim, alt);
            parts["title"] = titleSim;
        }

        var year = yearWasPartOfTitle ? ev.EmbeddedYear : (p.Year ?? ev.EmbeddedYear);
        if (year is { } y && c.Year is { } cy) parts["year"] = YearScore(y, cy);

        if (ev.Duration is { } d && d > TimeSpan.Zero && c.RuntimeMinutes is { } rm && rm > 0)
            parts["runtime"] = RuntimeScore(d.TotalMinutes, rm, p.Release.Edition is not null);

        double embeddedSim = 0;
        if (!string.IsNullOrWhiteSpace(ev.EmbeddedTitle))
        {
            embeddedSim = BestVs(ev.EmbeddedTitle);
            parts["embedded"] = embeddedSim;
        }

        if (p.FolderTitle is not null)
        {
            var fs = BestVs(p.FolderTitle);
            if (p.FolderYear is { } fy && c.Year is { } cy2) fs = (fs + YearScore(fy, cy2)) / 2;
            // Folders are unreliable ("Misc", "New folder", a user name): a folder that agrees helps,
            // one that does not is simply ignored rather than counted against the candidate.
            if (fs >= 0.5) parts["folder"] = fs;
        }

        double num = 0, den = 0;
        foreach (var kv in parts) { num += Weights[kv.Key] * kv.Value; den += Weights[kv.Key]; }
        var conf = den == 0 ? 0 : 100 * num / den;

        var titleOrEmbedded = Math.Max(titleSim, embeddedSim);
        if (idMatch) conf = 100;
        else if (titleOrEmbedded < 0.5) conf = Math.Min(conf, 60); // runtime/year alone never identifies a movie

        var strongTitle = titleOrEmbedded >= 0.85;
        // An exact title that no other candidate comes close to is enough on its own (typical for TV episodes:
        // "Killing.Eve.S03E01" has no year). Remakes and same-name shows fail this test and must be corroborated.
        var uniqueExact = titleOrEmbedded >= 0.999
            && !pool.Any(o => !ReferenceEquals(o, c) && TitleStrength(ev, o) >= 0.85);
        var corroborated = idMatch || uniqueExact
            || (parts.TryGetValue("year", out var ys) && ys >= 0.7)
            || (parts.TryGetValue("folder", out var fo) && fo >= 0.7)
            || (parts.ContainsKey("title") && parts.TryGetValue("embedded", out var em) && em >= 0.7);

        if (!idMatch && conf >= t.AutoAccept && !(strongTitle && corroborated))
            conf = Math.Min(conf, t.AutoAccept - 1);

        if (c.Kind == CandidateKind.Show && p.Episodes.Count == 0)
            conf = Math.Min(conf, t.AutoAccept - 1); // we still have to pick the episode

        return new ScoredCandidate(c, Math.Round(conf, 1), idMatch, parts);
    }

    private static double TitleStrength(Evidence ev, Candidate c)
    {
        var titles = new List<string> { c.Title };
        if (c.AlternateTitles is not null) titles.AddRange(c.AlternateTitles);
        double Best(string q) => titles.Max(ct => TitleSimilarity(q, ct));

        var p = ev.Parsed;
        double s = 0;
        if (!p.TitleIsGeneric && p.Title.Length > 0)
        {
            s = Best(p.Title);
            if (p.AlternateTitles.Count > 0) s = Math.Max(s, p.AlternateTitles.Max(Best));
        }
        if (!string.IsNullOrWhiteSpace(ev.EmbeddedTitle)) s = Math.Max(s, Best(ev.EmbeddedTitle));
        return s;
    }

    internal static double YearScore(int a, int b) => Math.Abs(a - b) switch { 0 => 1.0, 1 => 0.7, 2 => 0.3, _ => 0.0 };

    internal static double RuntimeScore(double actualMinutes, double expectedMinutes, bool extendedEdition)
    {
        var rel = (actualMinutes - expectedMinutes) / expectedMinutes;
        var abs = Math.Abs(rel);
        if (extendedEdition && rel > 0 && rel <= 0.35) return abs <= 0.03 ? 1.0 : 0.8;
        if (abs <= 0.03) return 1.0;
        if (abs <= 0.08) return 0.8;
        if (abs <= 0.15) return 0.5;
        if (abs <= 0.30) return 0.2;
        return 0.0;
    }

    public static double TitleSimilarity(string a, string b)
    {
        var na = StripThe(TitleNormalizer.Normalize(a));
        var nb = StripThe(TitleNormalizer.Normalize(b));
        if (na.Length == 0 || nb.Length == 0) return 0;
        if (na == nb || na.Replace(" ", "") == nb.Replace(" ", "")) return 1.0;

        var (shorter, longer) = na.Length <= nb.Length ? (na, nb) : (nb, na);
        if (longer.StartsWith(shorter + " ", StringComparison.Ordinal)) return 0.75; // "dune" vs "dune part two"

        var dist = Levenshtein(na, nb);
        return Math.Max(0, 1.0 - (double)dist / Math.Max(na.Length, nb.Length));
    }

    private static string StripThe(string s) => s.StartsWith("the ", StringComparison.Ordinal) ? s[4..] : s;

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}

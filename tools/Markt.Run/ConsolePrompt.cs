using Markt.Core;

/// <summary>Temporary text UI for "which one is it?". The real window replaces this.</summary>
public sealed class ConsolePrompt(Action<bool>? onOpenChanged = null) : IPrompt
{
    private static readonly object Gate = new();

    public Task<PromptResult> AskAsync(ConfirmationRequest r, CancellationToken ct) =>
        Task.Run<PromptResult>(() =>
        {
            lock (Gate)
            {
                onOpenChanged?.Invoke(true);   // cleared by the presenter when identification ends, so no flicker between prompts
                return Ask(r);
            }
        }, CancellationToken.None);

    private static PromptResult Ask(ConfirmationRequest r)
    {
        Console.WriteLine();
        Console.WriteLine("? Markt needs your help to identify this video.");
        Console.WriteLine($"  File:   {r.FileName}");
        Console.WriteLine($"  Reason: {r.Reason}");
        for (var i = 0; i < r.Candidates.Count; i++)
        {
            var c = r.Candidates[i];
            var conf = c.Confidence > 0 ? $"{c.Confidence:0}%" : "  -";
            Console.WriteLine($"  [{i + 1}] {c.Candidate.Title} ({c.Candidate.Year}) {c.Candidate.Kind}  {conf}");
        }
        if (r.Suggestion is { } s) Console.WriteLine($"  [n] Next episode guess: {s.ShowTitle} S{s.Season:00}E{s.Episode:00}");
        Console.WriteLine("  [s] Search by name   [i] Ignore this file (not a movie/series)   [x] Not now");
        Console.Write("  Your choice: ");

        var raw = Console.ReadLine()?.Trim() ?? "";
        var line = raw.ToLowerInvariant();
        if (string.IsNullOrEmpty(line) || line == "x") return new Cancelled();
        if (line == "i") return new IgnoreFile();
        if (line == "n" && r.Suggestion is { } sug) return new ChoseSuggestion(sug);
        if (line == "s")
        {
            Console.Write("  Search for: ");
            return new SearchAgain(Console.ReadLine() ?? "");
        }
        if (int.TryParse(line, out var n) && n >= 1 && n <= r.Candidates.Count)
        {
            var cand = r.Candidates[n - 1].Candidate;
            int? season = r.ParsedSeason, episode = r.ParsedEpisode;
            if (cand.Kind == Markt.Identification.Matching.CandidateKind.Show && (season is null || episode is null))
            {
                Console.Write("  Season number: ");
                season = int.TryParse(Console.ReadLine(), out var sn) ? sn : null;
                Console.Write("  Episode number: ");
                episode = int.TryParse(Console.ReadLine(), out var en) ? en : null;
            }
            return new ChoseCandidate(cand, season, episode);
        }
        if (raw.Length >= 2) return new SearchAgain(raw); // typed a title: treat it as a search
        return new Cancelled();
    }
}

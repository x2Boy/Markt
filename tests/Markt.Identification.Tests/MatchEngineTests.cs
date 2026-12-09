using Markt.Identification;
using Markt.Identification.Matching;
using Xunit;

public class MatchEngineTests
{
    private static Candidate Movie(string title, int year, int runtime, string? imdb = null, int traktId = 0) =>
        new(CandidateKind.Movie, title, year, runtime, ImdbId: imdb, TraktId: traktId);

    private static Evidence Ev(string file, double? minutes = null, string[]? folders = null,
        string? embeddedTitle = null, int? embeddedYear = null) =>
        new(FilenameParser.Parse(file, folders),
            minutes is null ? null : TimeSpan.FromMinutes(minutes.Value), embeddedTitle, embeddedYear);

    [Fact]
    public void Clear_match_is_accepted()
    {
        var r = MatchEngine.Evaluate(Ev("Interstellar.2014.1080p.BluRay.mkv", 169), new[]
        {
            Movie("Interstellar", 2014, 169),
            Movie("Interstellar Wars", 2016, 90),
        });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
        Assert.Equal("Interstellar", r.Best!.Candidate.Title);
    }

    [Fact]
    public void Missing_evidence_is_not_negative_evidence()
    {
        // No year, no runtime; the folder agrees, so it is still accepted.
        var r = MatchEngine.Evaluate(Ev("Interstellar.mkv", null, new[] { "Interstellar (2014)" }),
            new[] { Movie("Interstellar", 2014, 169) });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
        Assert.Equal(100, r.Best!.Confidence);
    }

    [Fact]
    public void Remake_without_year_needs_confirmation_but_runtime_ranks_the_right_one_first()
    {
        var r = MatchEngine.Evaluate(Ev("Dune.1080p.BluRay.mkv", 155), new[]
        {
            Movie("Dune", 1984, 137),
            Movie("Dune", 2021, 155),
        });
        Assert.Equal(MatchDecision.NeedsConfirmation, r.Decision); // runtime is never enough on its own
        Assert.Equal(2021, r.Best!.Candidate.Year);
    }

    [Fact]
    public void Remake_with_year_in_name_is_accepted()
    {
        var r = MatchEngine.Evaluate(Ev("Dune.2021.1080p.mkv", 155), new[]
        {
            Movie("Dune", 1984, 137),
            Movie("Dune", 2021, 155),
        });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
        Assert.Equal(2021, r.Best!.Candidate.Year);
    }

    [Fact]
    public void Two_equally_good_candidates_are_ambiguous()
    {
        var r = MatchEngine.Evaluate(Ev("Interstellar.2014.mkv", 169), new[]
        {
            Movie("Interstellar", 2014, 169, traktId: 1),
            Movie("Interstellar", 2014, 169, traktId: 2),
        });
        Assert.Equal(MatchDecision.NeedsConfirmation, r.Decision);
    }

    [Fact]
    public void Generic_name_with_only_a_runtime_is_rejected()
    {
        var r = MatchEngine.Evaluate(Ev("movie_final_02.mp4", 169), new[] { Movie("Interstellar", 2014, 169) });
        Assert.Equal(MatchDecision.Reject, r.Decision);
    }

    [Fact]
    public void Generic_name_with_consistent_embedded_metadata_is_accepted()
    {
        var r = MatchEngine.Evaluate(Ev("movie_final_02.mp4", 169, null, "Interstellar", 2014),
            new[] { Movie("Interstellar", 2014, 169) });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
    }

    [Fact]
    public void Imdb_id_in_filename_wins_over_a_bad_title()
    {
        var r = MatchEngine.Evaluate(Ev("Whatever.tt0816692.mkv"),
            new[] { Movie("Interstellar", 2014, 169, imdb: "tt0816692") });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
    }

    [Fact]
    public void Episode_file_never_matches_a_movie()
    {
        var r = MatchEngine.Evaluate(Ev("Killing.Eve.S03E01.mkv", 42), new[] { Movie("Killing Eve", 2018, 42) });
        Assert.Equal(MatchDecision.Reject, r.Decision);
    }

    [Fact]
    public void Episode_file_matches_the_show()
    {
        var show = new Candidate(CandidateKind.Show, "Killing Eve", 2018, 43);
        var r = MatchEngine.Evaluate(Ev("Killing.Eve.S03E01.1080p.BluRay.mp4", 42.6), new[] { show });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
    }

    [Fact]
    public void Same_name_shows_are_not_guessed()
    {
        // "The Office" exists as a US and a UK show; S01E01 alone cannot tell them apart.
        var us = new Candidate(CandidateKind.Show, "The Office", 2005, 22, TraktId: 1);
        var uk = new Candidate(CandidateKind.Show, "The Office", 2001, 30, TraktId: 2);
        var r = MatchEngine.Evaluate(Ev("The.Office.S01E01.720p.mkv", 22), new[] { us, uk });
        Assert.Equal(MatchDecision.NeedsConfirmation, r.Decision);
        Assert.Equal(2005, r.Best!.Candidate.Year);
    }

    [Fact]
    public void Unrelated_folder_name_is_ignored_not_penalized()
    {
        var show = new Candidate(CandidateKind.Show, "Killing Eve", 2018, 43);
        var r = MatchEngine.Evaluate(Ev("Killing.Eve.S03E01.mp4", 42.6, new[] { "Misc" }), new[] { show });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
        Assert.DoesNotContain("folder", r.Best!.Parts.Keys);
    }

    [Fact]
    public void Show_without_episode_number_always_asks()
    {
        var show = new Candidate(CandidateKind.Show, "Doctor Who", 2005, 45);
        var r = MatchEngine.Evaluate(Ev("Doctor.Who.2005.1080p.mkv", 45), new[] { show });
        Assert.Equal(MatchDecision.NeedsConfirmation, r.Decision);
    }

    [Fact]
    public void Year_that_is_part_of_the_title_is_handled()
    {
        // "Wonder Woman 1984" is a 2020 film: the 1984 in the name is not a release year.
        var r = MatchEngine.Evaluate(Ev("Wonder.Woman.1984.1080p.mkv", 151, new[] { "Wonder Woman 1984 (2020)" }),
            new[] { Movie("Wonder Woman 1984", 2020, 151) });
        Assert.Equal(MatchDecision.AutoAccept, r.Decision);
    }

    [Fact]
    public void Extended_edition_tolerates_a_longer_runtime()
    {
        var movie = new[] { Movie("Some Movie", 2001, 178) };
        var ext = MatchEngine.Evaluate(Ev("Some.Movie.2001.Extended.Edition.mkv", 228), movie);
        var plain = MatchEngine.Evaluate(Ev("Some.Movie.2001.mkv", 228), movie);
        Assert.True(ext.Best!.Parts["runtime"] > plain.Best!.Parts["runtime"]);
    }

    [Fact]
    public void Nothing_close_is_rejected()
    {
        var r = MatchEngine.Evaluate(Ev("Totally.Different.Name.2010.mkv", 100), new[] { Movie("Interstellar", 2014, 169) });
        Assert.Equal(MatchDecision.Reject, r.Decision);
    }

    [Theory]
    [InlineData("Spider-Man: Homecoming", "Spider Man Homecoming", 1.0)]
    [InlineData("The Matrix", "Matrix", 1.0)]
    [InlineData("Dune", "Dune Part Two", 0.75)]
    public void Title_similarity(string a, string b, double expected) =>
        Assert.Equal(expected, MatchEngine.TitleSimilarity(a, b), 3);
}

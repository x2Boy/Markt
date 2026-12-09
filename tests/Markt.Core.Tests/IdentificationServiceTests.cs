using Markt.Core;
using Markt.Identification;
using Markt.Identification.Matching;
using Markt.Trakt;
using Xunit;

public sealed class FakeLookup : ITraktLookup
{
    public Dictionary<string, List<Candidate>> Results { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<(int, int, int), EpisodeInfo> Episodes { get; } = new();
    public List<(string Query, SearchKinds Kinds)> Searches { get; } = new();

    public Task<IReadOnlyList<Candidate>> SearchAsync(string query, SearchKinds kinds, CancellationToken ct)
    {
        Searches.Add((query, kinds));
        return Task.FromResult<IReadOnlyList<Candidate>>(Results.TryGetValue(query, out var l) ? l : new List<Candidate>());
    }

    public Task<EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct) =>
        Task.FromResult(Episodes.TryGetValue((showTraktId, season, number), out var e) ? e : null);
}

public sealed class FakeLocator : IFileLocator
{
    public List<string> Paths { get; set; } = new();
    public IReadOnlyList<string> Candidates(string? windowTitle) => Paths;
}

public sealed class FakePrompt : IPrompt
{
    private readonly Queue<Func<ConfirmationRequest, PromptResult>> _answers = new();
    public List<ConfirmationRequest> Requests { get; } = new();
    public void Answer(Func<ConfirmationRequest, PromptResult> a) => _answers.Enqueue(a);
    public void Answer(PromptResult r) => _answers.Enqueue(_ => r);

    public Task<PromptResult> AskAsync(ConfirmationRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue()(request) : new Cancelled());
    }
}

public sealed class Harness
{
    public FakeLookup Lookup { get; } = new();
    public FakeLocator Locator { get; } = new();
    public InMemoryIdentityMemory Memory { get; } = new();
    public FakePrompt Prompt { get; } = new();
    public SequenceMemory Sequences { get; } = new();
    public TrackingSettings Settings { get; set; } = new();
    public IdentificationService Service { get; }

    public Harness() => Service = new IdentificationService(Lookup, Locator, Memory, Prompt, Sequences, () => Settings);

    public Task<IdentificationOutcome> Identify(string path, string fileTitle, double minutes = 42)
    {
        Locator.Paths = new List<string> { path };
        return Service.IdentifyAsync(fileTitle + " - PotPlayer", TimeSpan.FromMinutes(minutes), CancellationToken.None);
    }

    public static Candidate KillingEve { get; } = new(CandidateKind.Show, "Killing Eve", 2018, 43, TraktId: 126924);
    public void SeedKillingEve()
    {
        Lookup.Results["Killing Eve"] = new List<Candidate> { KillingEve };
        Lookup.Episodes[(126924, 3, 1)] = new EpisodeInfo(777, 3, 1, "Slowly Slowly Catchy Monkey", 42);
        Lookup.Episodes[(126924, 3, 2)] = new EpisodeInfo(778, 3, 2, "Meetings Have Biscuits", 42);
    }
}

public class IdentificationServiceTests
{
    private const string Ep1Path = @"D:\TV\Killing Eve\Season 03\Killing.Eve.S03E01.1080p.BluRay.mp4";

    [Fact]
    public async Task Clear_episode_is_identified_automatically_and_only_the_title_is_searched()
    {
        var h = new Harness();
        h.SeedKillingEve();

        var o = await h.Identify(Ep1Path, "Killing.Eve.S03E01.1080p.BluRay.mp4");

        var id = Assert.IsType<Identified>(o);
        Assert.Equal(new EpisodeTarget(777), id.Identity.Target);
        Assert.Equal(126924, id.Identity.ShowTraktId);
        Assert.Equal("auto", id.Source);
        Assert.Empty(h.Prompt.Requests);
        Assert.Equal(new[] { ("Killing Eve", SearchKinds.Shows) }, h.Lookup.Searches.ToArray());
        Assert.NotNull(h.Memory.Get(Ep1Path)?.Identity);
    }

    [Fact]
    public async Task Episode_length_is_compared_with_the_episode_not_the_shows_typical_runtime()
    {
        // Real log: Arrested Development S04 episodes run ~31 min but the show's typical runtime is 22, which dropped a correct
        // match to 67% and made Markt ask every time.
        var h = new Harness();
        h.Lookup.Results["Arrested Development"] = new List<Candidate>
            { new(CandidateKind.Show, "Arrested Development", 2003, 22, TraktId: 4) };
        h.Lookup.Episodes[(4, 4, 7)] = new EpisodeInfo(900, 4, 7, "Colony Collapse", 31);

        var o = await h.Identify(@"D:\TV\Arrested.Development.S04E07.720p.WEB-DL.x264.275MB.Pahe.mkv",
            "Arrested.Development.S04E07.720p.WEB-DL.x264.275MB.Pahe.mkv", minutes: 31.2);

        var id = Assert.IsType<Identified>(o);
        Assert.Equal("auto", id.Source);
        Assert.Equal(new EpisodeTarget(900), id.Identity.Target);
        Assert.Empty(h.Prompt.Requests);
    }

    [Fact]
    public async Task The_identity_carries_the_tmdb_id_so_a_poster_can_be_found()
    {
        var h = new Harness();
        h.Lookup.Results["Killing Eve"] = new List<Candidate> { new(CandidateKind.Show, "Killing Eve", 2018, 43, TmdbId: 95557, TraktId: 126924) };
        h.Lookup.Episodes[(126924, 3, 1)] = new EpisodeInfo(777, 3, 1, "Slowly Slowly Catchy Monkey", 42);

        var o = await h.Identify(Ep1PathForArtwork, "Killing.Eve.S03E01.1080p.BluRay.mp4");
        Assert.Equal(95557, Assert.IsType<Identified>(o).Identity.TmdbId);

        // and it survives being saved and reloaded (an older save without it simply has none)
        var path = Path.Combine(Path.GetTempPath(), "markt-id-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var mem = new JsonIdentityMemory(path);
            mem.Set("k", new MemoryEntry(((Identified)o).Identity, false, DateTimeOffset.UtcNow));
            Assert.Equal(95557, new JsonIdentityMemory(path).Get("k")!.Identity!.TmdbId);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private const string Ep1PathForArtwork = @"D:\TV\Killing Eve\Season 03\Killing.Eve.S03E01.1080p.BluRay.mp4";

    [Fact]
    public async Task Second_play_of_the_same_file_uses_memory_and_does_not_search_again()
    {
        var h = new Harness();
        h.SeedKillingEve();
        await h.Identify(Ep1Path, "Killing.Eve.S03E01.1080p.BluRay.mp4");
        var o = await h.Identify(Ep1Path, "Killing.Eve.S03E01.1080p.BluRay.mp4");
        Assert.Equal("memory", Assert.IsType<Identified>(o).Source);
        Assert.Single(h.Lookup.Searches);
    }

    [Fact]
    public async Task Generic_name_asks_the_user_and_searches_only_what_the_user_types()
    {
        var h = new Harness();
        h.Lookup.Results["Interstellar"] = new List<Candidate> { new(CandidateKind.Movie, "Interstellar", 2014, 169, TraktId: 157336) };
        h.Prompt.Answer(new SearchAgain("Interstellar"));
        h.Prompt.Answer(r => new ChoseCandidate(r.Candidates[0].Candidate, null, null));

        var o = await h.Identify(@"D:\Clips\movie_final_02.mp4", "movie_final_02.mp4", 169);

        var id = Assert.IsType<Identified>(o);
        Assert.Equal(new MovieTarget(157336), id.Identity.Target);
        Assert.Equal("confirmed", id.Source);
        Assert.Equal(new[] { ("Interstellar", SearchKinds.Both) }, h.Lookup.Searches.ToArray()); // nothing searched for the junk name
        Assert.Equal(2, h.Prompt.Requests.Count);
        Assert.Null(h.Prompt.Requests[0].ParsedTitle);
        Assert.Empty(h.Prompt.Requests[0].Candidates);
    }

    [Fact]
    public async Task Next_episode_is_suggested_for_an_unidentifiable_file_in_the_same_folder()
    {
        var h = new Harness();
        h.SeedKillingEve();
        // folder "KE" does not resemble the show; it must not stop the first file from being accepted
        Assert.IsType<Identified>(await h.Identify(@"D:\TV\KE\Killing.Eve.S03E01.1080p.mp4", "Killing.Eve.S03E01.1080p.mp4"));

        h.Prompt.Answer(r => new ChoseSuggestion(r.Suggestion!));
        var o = await h.Identify(@"D:\TV\KE\24254.mp4", "24254.mp4");

        var id = Assert.IsType<Identified>(o);
        Assert.Equal(new EpisodeTarget(778), id.Identity.Target);
        Assert.Equal((3, 2), (id.Identity.Season, id.Identity.Episode));
        var req = Assert.Single(h.Prompt.Requests);
        Assert.Equal(2, req.Suggestion!.Episode);
        Assert.Equal("trakt:126924", req.Suggestion.ShowKey);
        Assert.Equal("sequence", id.Source);
    }

    [Fact]
    public async Task Next_episode_suggestion_survives_a_restart()
    {
        var h = new Harness();
        h.SeedKillingEve();
        Assert.IsType<Identified>(await h.Identify(@"D:\TV\KE\Killing.Eve.S03E01.1080p.mp4", "Killing.Eve.S03E01.1080p.mp4"));

        // a brand-new service (new run of the program) that only shares the saved identifications
        var restarted = new IdentificationService(h.Lookup, h.Locator, h.Memory, h.Prompt, new SequenceMemory(), () => h.Settings);
        h.Prompt.Answer(r => new ChoseSuggestion(r.Suggestion!));
        h.Locator.Paths = new List<string> { @"D:\TV\KE\24254.mp4" };
        var o = await restarted.IdentifyAsync("24254.mp4 - PotPlayer", TimeSpan.FromMinutes(42), CancellationToken.None);

        Assert.Equal(new EpisodeTarget(778), Assert.IsType<Identified>(o).Identity.Target);
        Assert.Equal(2, Assert.Single(h.Prompt.Requests).Suggestion!.Episode);
    }

    [Fact]
    public async Task Ignoring_a_file_is_remembered_and_never_asked_again()
    {
        var h = new Harness();
        h.Prompt.Answer(new IgnoreFile());
        var first = await h.Identify(@"D:\Clips\video_01.mp4", "video_01.mp4", 30);
        Assert.Equal(SkipReason.IgnoredByUser, Assert.IsType<Skipped>(first).Reason);

        var second = await h.Identify(@"D:\Clips\video_01.mp4", "video_01.mp4", 30);
        Assert.Equal(SkipReason.IgnoredByUser, Assert.IsType<Skipped>(second).Reason);
        Assert.Single(h.Prompt.Requests);
        Assert.Empty(h.Lookup.Searches);
    }

    [Fact]
    public async Task Short_videos_are_skipped_without_searching_or_asking()
    {
        var h = new Harness();
        h.SeedKillingEve();
        var o = await h.Identify(Ep1Path, "Killing.Eve.S03E01.1080p.BluRay.mp4", minutes: 3);
        Assert.Equal(SkipReason.TooShort, Assert.IsType<Skipped>(o).Reason);
        Assert.Empty(h.Lookup.Searches);
        Assert.Empty(h.Prompt.Requests);
    }

    [Fact]
    public async Task Streams_are_off_by_default_and_work_when_enabled_without_storing_the_token()
    {
        const string url = "http://host.example/serial/Killing.Eve/s03/Killing.Eve.S03E01.720p.mkv?md5=SECRET&expires=1";
        var h = new Harness();
        h.SeedKillingEve();

        var off = await h.Identify(url, "Killing.Eve.S03E01.720p.mkv");
        Assert.Equal(SkipReason.StreamOrUrl, Assert.IsType<Skipped>(off).Reason);
        Assert.Empty(h.Lookup.Searches);

        h.Settings = new TrackingSettings { TrackStreams = true };
        var on = await h.Identify(url, "Killing.Eve.S03E01.720p.mkv");
        Assert.IsType<Identified>(on);
        Assert.Equal(new[] { ("Killing Eve", SearchKinds.Shows) }, h.Lookup.Searches.ToArray());
        Assert.NotNull(h.Memory.Get("http://host.example/serial/Killing.Eve/s03/Killing.Eve.S03E01.720p.mkv"));
        Assert.Null(h.Memory.Get(url));
    }

    [Fact]
    public async Task Remake_is_put_to_the_user_with_the_best_guess_first()
    {
        var h = new Harness();
        h.Lookup.Results["Dune"] = new List<Candidate>
        {
            new(CandidateKind.Movie, "Dune", 1984, 137, TraktId: 1),
            new(CandidateKind.Movie, "Dune", 2021, 155, TraktId: 2),
        };
        h.Prompt.Answer(r => new ChoseCandidate(r.Candidates[0].Candidate, null, null));

        var o = await h.Identify(@"D:\Movies\Dune.1080p.BluRay.mkv", "Dune.1080p.BluRay.mkv", 155);

        var req = Assert.Single(h.Prompt.Requests);
        Assert.Equal(2021, req.Candidates[0].Candidate.Year);
        Assert.Equal(new MovieTarget(2), Assert.IsType<Identified>(o).Identity.Target);
    }

    [Fact]
    public async Task Cancelling_leaves_the_file_unidentified_and_remembers_nothing()
    {
        var h = new Harness();
        var o = await h.Identify(@"D:\Movies\Unknown.Thing.2019.mkv", "Unknown.Thing.2019.mkv", 100);
        Assert.IsType<Unidentified>(o);
        Assert.Null(h.Memory.Get(@"D:\Movies\Unknown.Thing.2019.mkv"));
        Assert.Single(h.Prompt.Requests);
    }

    [Fact]
    public async Task A_show_chosen_without_an_episode_number_asks_again()
    {
        var h = new Harness();
        var show = new Candidate(CandidateKind.Show, "Doctor Who", 2005, 45, TraktId: 5);
        h.Lookup.Results["Doctor Who"] = new List<Candidate> { show };
        h.Lookup.Episodes[(5, 1, 3)] = new EpisodeInfo(500, 1, 3, "Ep", 45);
        h.Prompt.Answer(new ChoseCandidate(show, null, null));
        h.Prompt.Answer(new ChoseCandidate(show, 1, 3));

        var o = await h.Identify(@"D:\TV\Doctor.Who.2005.1080p.mkv", "Doctor.Who.2005.1080p.mkv", 45);

        Assert.Equal(new EpisodeTarget(500), Assert.IsType<Identified>(o).Identity.Target);
        Assert.Equal(2, h.Prompt.Requests.Count);
        Assert.Contains("Season and episode", h.Prompt.Requests[1].Reason);
    }
}

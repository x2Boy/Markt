using Markt.Core;
using Markt.Identification;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

public sealed class FakeSource(params PollResult[] script) : IPotPlayerSource
{
    private readonly Queue<PollResult> _queue = new(script);
    public int Polls { get; private set; }

    public PollResult Poll()
    {
        Polls++;
        return _queue.Count > 0 ? _queue.Dequeue() : new PollResult(PollStatus.Closed); // after the script the player is gone
    }
}

public class MarktEngineTests
{
    private static PollResult Ok(double seconds) => new(PollStatus.Ok, new PlayerSnapshot(
        1, 100, PlayState.Playing, TimeSpan.FromSeconds(seconds), TimeSpan.FromMinutes(40), "Show.S01E01.mkv - PotPlayer"));
    private static PollResult Busy() => new(PollStatus.Busy);

    private static (MarktEngine Engine, List<string> Log) Build(FakeSource source)
    {
        var coordinator = new ScrobbleCoordinator(new FakeSender());
        var identifier = new IdentificationService(new FakeLookup(), new FakeLocator(), new InMemoryIdentityMemory(),
            new FakePrompt(), new SequenceMemory(), () => new TrackingSettings());
        var engine = new MarktEngine(source, coordinator, identifier, pollInterval: TimeSpan.FromMilliseconds(1));
        var log = new List<string>();
        engine.Log += log.Add;
        return (engine, log);
    }

    [Fact]
    public async Task A_window_that_stops_answering_is_not_treated_as_closed()
    {
        // Regression: seeking in a stream that is still buffering made PotPlayer unresponsive and Markt quit.
        var script = new List<PollResult> { Ok(0), Ok(1) };
        script.AddRange(Enumerable.Repeat(Busy(), 20));
        script.AddRange(new[] { Ok(30), Ok(31) });
        var source = new FakeSource(script.ToArray());
        var (engine, log) = Build(source);

        await engine.RunAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(script.Count + 1, source.Polls);     // it kept polling through every busy answer, then saw "closed"
        Assert.Contains(log, l => l.Contains("busy"));
        Assert.DoesNotContain(log, l => l.Contains("did not start"));
    }

    [Fact]
    public async Task Closing_the_player_ends_the_engine()
    {
        var source = new FakeSource(Ok(0), Ok(1));
        var (engine, _) = Build(source);
        await engine.RunAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(3, source.Polls);
    }

    [Fact]
    public async Task A_player_that_never_starts_ends_the_engine_after_the_wait()
    {
        var source = new FakeSource();
        var (engine, log) = Build(source);
        await engine.RunAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None);
        Assert.Contains(log, l => l.Contains("did not start"));
    }

    [Fact]
    public async Task Cancelling_ends_the_engine_without_an_error()
    {
        var source = new FakeSource(Enumerable.Repeat(Ok(5), 100000).ToArray());
        var (engine, _) = Build(source);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await engine.RunAsync(TimeSpan.FromSeconds(5), cts.Token);
        Assert.True(source.Polls > 0);
    }

    private sealed class OfflineLookup : ITraktLookup
    {
        public Task<IReadOnlyList<Markt.Identification.Matching.Candidate>> SearchAsync(string query, Markt.Trakt.SearchKinds kinds, CancellationToken ct) =>
            throw new HttpRequestException("no connection");
        public Task<Markt.Trakt.EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct) =>
            throw new HttpRequestException("no connection");
    }

    [Fact]
    public async Task A_video_watched_while_trakt_cannot_be_reached_is_reported_as_an_offline_watch_when_it_ends()
    {
        var coordinator = new ScrobbleCoordinator(new FakeSender());
        var identifier = new IdentificationService(new OfflineLookup(), new FakeLocator(), new InMemoryIdentityMemory(),
            new FakePrompt(), new SequenceMemory(), () => new TrackingSettings());
        var engine = new MarktEngine(new FakeSource(Ok(0), Ok(1), Ok(2), Ok(3)), coordinator, identifier, pollInterval: TimeSpan.FromMilliseconds(30));
        var offline = new List<OfflineWatch>();
        engine.EndedWhileUnreachable += offline.Add;

        await engine.RunAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        var watch = Assert.Single(offline);
        Assert.Equal("Show.S01E01.mkv - PotPlayer", watch.WindowTitle);
        Assert.Equal(40 * 60, watch.DurationSeconds);
    }

    [Fact]
    public async Task A_video_that_was_identified_is_never_reported_as_an_offline_watch()
    {
        var lookup = new FakeLookup();
        lookup.Results["Show"] = new List<Markt.Identification.Matching.Candidate> { new(Markt.Identification.Matching.CandidateKind.Show, "Show", 2020, 40, TraktId: 5) };
        lookup.Episodes[(5, 1, 1)] = new Markt.Trakt.EpisodeInfo(500, 1, 1, "Pilot", 40);
        var coordinator = new ScrobbleCoordinator(new FakeSender());
        var identifier = new IdentificationService(lookup, new FakeLocator(), new InMemoryIdentityMemory(),
            new FakePrompt(), new SequenceMemory(), () => new TrackingSettings());
        var engine = new MarktEngine(new FakeSource(Ok(0), Ok(1), Ok(2), Ok(3)), coordinator, identifier, pollInterval: TimeSpan.FromMilliseconds(30));
        var offline = new List<OfflineWatch>();
        engine.EndedWhileUnreachable += offline.Add;

        await engine.RunAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Empty(offline);
    }
}

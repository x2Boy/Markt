using Markt.Core;
using Markt.Identification;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

public class UniqueHistoryTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static MediaIdentity Ep(int id, int e) => new(new EpisodeTarget(id), "The Devil's Hour", 2022, 3, e, "x", 9);
    private static MediaIdentity Movie(int id) => new(new MovieTarget(id), "Movie", 2020);

    private static HistoryStore Store(out string path)
    {
        path = Path.Combine(Path.GetTempPath(), "markt-hist-" + Guid.NewGuid().ToString("N") + ".json");
        return new HistoryStore(path);
    }

    [Fact]
    public void Every_play_is_listed_by_default()
    {
        var s = Store(out var path);
        try
        {
            s.RecordIdentified(Ep(3, 3), "auto", T);
            s.RecordIdentified(Ep(4, 4), "auto", T.AddHours(1));
            s.RecordIdentified(Ep(3, 3), "memory", T.AddHours(2));
            var items = HistoryStore.Items(s.Entries, unique: false);
            Assert.Equal(3, items.Count);
            Assert.All(items, i => Assert.Equal(1, i.Plays));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Unique_lists_each_item_once_at_the_position_of_its_latest_play()
    {
        var s = Store(out var path);
        try
        {
            s.RecordIdentified(Ep(3, 3), "auto", T);                 // S03E03 first
            s.RecordIdentified(Ep(4, 4), "auto", T.AddHours(1));     // S03E04
            s.RecordIdentified(Ep(3, 3), "memory", T.AddHours(2));   // S03E03 again: moves to the top
            s.RecordIdentified(Movie(7), "auto", T.AddHours(3));
            s.RecordIdentified(Ep(3, 3), "memory", T.AddHours(4));

            var items = HistoryStore.Items(s.Entries, unique: true);

            Assert.Equal(new[] { 3, 7, 4 }.Select(i => i), items.Select(i => i.Entry.TraktId));
            Assert.Equal(T.AddHours(4), items[0].Entry.At);
            Assert.Equal(3, items[0].Plays);
            Assert.Equal(1, items[1].Plays);
            Assert.Equal(1, items[2].Plays);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_movie_and_an_episode_with_the_same_number_are_different_items()
    {
        var s = Store(out var path);
        try
        {
            s.RecordIdentified(Ep(5, 1), "auto", T);
            s.RecordIdentified(Movie(5), "auto", T.AddHours(1));
            Assert.Equal(2, HistoryStore.Items(s.Entries, unique: true).Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Switching_the_view_loses_nothing()
    {
        var s = Store(out var path);
        try
        {
            s.RecordIdentified(Ep(3, 3), "auto", T);
            s.RecordIdentified(Ep(3, 3), "memory", T.AddHours(2));
            Assert.Single(HistoryStore.Items(s.Entries, unique: true));
            Assert.Equal(2, HistoryStore.Items(s.Entries, unique: false).Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_option_is_off_by_default() => Assert.False(new MarktSettings().UniqueHistory);
}

public class PlayLinkStoreTests : TempFolderTest
{
    private static readonly MediaIdentity Ep = new(new EpisodeTarget(42), "Show", 2020, 1, 2, "x", 9);
    private static readonly DateTimeOffset T = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_latest_location_of_an_item_wins_and_survives_a_restart()
    {
        var file = Path.Combine(Dir, "playlinks.json");
        var a = new PlayLinkStore(file);
        a.Record(Ep, @"D:\TV\old.mkv", T);
        a.Record(Ep, "https://host/show/s01e02.mkv?token=abc", T.AddHours(1));

        var b = new PlayLinkStore(file);
        Assert.Equal("https://host/show/s01e02.mkv?token=abc", b.Get("episode", 42));   // the query is kept: a stream needs it
        Assert.Null(b.Get("movie", 42));
    }

    [Fact]
    public void An_unknown_location_is_not_recorded_and_clear_forgets_everything()
    {
        var s = new PlayLinkStore(Path.Combine(Dir, "p.json"));
        s.Record(Ep, null, T);
        s.Record(Ep, "  ", T);
        Assert.Null(s.Get("episode", 42));
        s.Record(Ep, @"D:\a.mkv", T);
        s.Clear();
        Assert.Null(new PlayLinkStore(Path.Combine(Dir, "p.json")).Get("episode", 42));
    }

    [Fact]
    public void Only_the_newest_entries_are_kept()
    {
        var s = new PlayLinkStore(Path.Combine(Dir, "p.json"));
        for (var i = 1; i <= PlayLinkStore.MaxEntries + 5; i++)
            s.Record(new MediaIdentity(new MovieTarget(i), "m", null), @"D:\m" + i + ".mkv", T.AddMinutes(i));
        Assert.Null(s.Get("movie", 1));
        Assert.NotNull(s.Get("movie", PlayLinkStore.MaxEntries + 5));
    }
}

public class PotPlayerPlayerTests
{
    private static (PlayStart Result, List<(string Exe, string Arg)> Started) Run(string? location, bool fileExists = true, string? exe = @"C:\P\PotPlayerMini64.exe", bool startOk = true)
    {
        var started = new List<(string, string)>();
        var r = PotPlayerPlayer.Play(location, null, _ => fileExists, _ => exe, (e, a) => { started.Add((e, a)); return startOk; });
        return (r, started);
    }

    [Theory]
    [InlineData(@"D:\TV\Show.S01E01.mkv")]
    [InlineData(@"\\nas\video\Show.S01E01.mkv")]
    [InlineData("https://host/a/Show.S01E01.mkv?md5=x&expires=1")]
    [InlineData("http://192.168.1.5:8096/Videos/1/stream.mkv")]
    public void A_file_or_a_stream_is_started_with_exactly_that_address(string location)
    {
        var (result, started) = Run(location);
        Assert.Equal(PlayStart.Started, result);
        Assert.Equal((@"C:\P\PotPlayerMini64.exe", location), Assert.Single(started));
    }

    [Fact]
    public void No_location_is_refused() => Assert.Equal(PlayStart.NotPlayable, Run(null).Result);

    [Theory]
    [InlineData("")]
    [InlineData("/add")]                 // a PotPlayer switch must never be passed on
    [InlineData("show.mkv")]
    [InlineData("file:///C:/x.mkv")]
    [InlineData("javascript:alert(1)")]
    public void Anything_else_is_refused(string? location)
    {
        var (result, started) = Run(location);
        Assert.Equal(PlayStart.NotPlayable, result);
        Assert.Empty(started);
    }

    [Fact]
    public void A_missing_local_file_is_reported_and_nothing_is_started()
    {
        var (result, started) = Run(@"D:\gone.mkv", fileExists: false);
        Assert.Equal(PlayStart.FileMissing, result);
        Assert.Empty(started);
    }

    [Fact]
    public void A_stream_is_not_checked_on_disk()
    {
        var (result, _) = Run("https://host/x.mkv", fileExists: false);
        Assert.Equal(PlayStart.Started, result);
    }

    [Fact]
    public void Without_potplayer_or_when_it_cannot_start_the_answer_says_so()
    {
        Assert.Equal(PlayStart.PotPlayerNotFound, Run(@"D:\a.mkv", exe: null).Result);
        Assert.Equal(PlayStart.Failed, Run(@"D:\a.mkv", startOk: false).Result);
    }
}

public class IdentifiedLocationTests
{
    [Fact]
    public async Task The_outcome_carries_where_the_video_was_played_from()
    {
        var h = new Harness();
        h.SeedKillingEve();
        const string path = @"D:\TV\Killing Eve\Season 03\Killing.Eve.S03E01.1080p.BluRay.mp4";
        var first = Assert.IsType<Identified>(await h.Identify(path, "Killing.Eve.S03E01.1080p.BluRay.mp4"));
        Assert.Equal(path, first.Location);

        var again = Assert.IsType<Identified>(await h.Identify(path, "Killing.Eve.S03E01.1080p.BluRay.mp4"));
        Assert.Equal("memory", again.Source);
        Assert.Equal(path, again.Location);
    }

    [Fact]
    public async Task A_stream_keeps_its_full_address_including_the_query()
    {
        var h = new Harness();
        h.SeedKillingEve();
        h.Settings = new TrackingSettings { TrackStreams = true };
        const string url = "https://host/tv/Killing.Eve/Killing.Eve.S03E01.1080p.mkv?md5=abc&expires=99";
        var o = Assert.IsType<Identified>(await h.Identify(url, "Killing.Eve.S03E01.1080p.mkv"));
        Assert.Equal(url, o.Location);
    }

    [Fact]
    public async Task Several_streams_with_the_same_name_still_give_the_play_button_an_address()
    {
        // Streams called "master.m3u8" etc.: PotPlayer remembers several addresses for one window title. Markt must not
        // identify from a guess, but the Play button gets the most recent address (the first one the locator lists).
        var h = new Harness();
        h.SeedKillingEve();
        h.Settings = new TrackingSettings { TrackStreams = true };
        h.Locator.Paths = new List<string>
        {
            "https://host/tv/Killing.Eve/Killing.Eve.S03E01.1080p.mkv?t=new",
            "https://other/x/Killing.Eve.S03E01.1080p.mkv?t=old",
        };
        var o = await h.Service.IdentifyAsync("Killing.Eve.S03E01.1080p.mkv - PotPlayer", TimeSpan.FromMinutes(42), CancellationToken.None);
        var id = Assert.IsType<Identified>(o);
        Assert.Equal("https://host/tv/Killing.Eve/Killing.Eve.S03E01.1080p.mkv?t=new", id.Location);
    }
}

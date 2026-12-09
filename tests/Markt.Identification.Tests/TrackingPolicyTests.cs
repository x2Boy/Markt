using Markt.Identification;
using Xunit;

public class TrackingPolicyTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(42);
    private static TrackingSettings Defaults => new();

    [Fact] public void Normal_episode_is_tracked() =>
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate(@"D:\TV\Show.S01E01.mkv", Long, Defaults));

    [Fact] public void Short_clip_is_skipped() =>
        Assert.Equal(SkipReason.TooShort, TrackingPolicy.Evaluate(@"D:\a.mp4", TimeSpan.FromMinutes(3), Defaults));

    [Fact] public void Minimum_duration_is_configurable() =>
        Assert.Equal(SkipReason.None,
            TrackingPolicy.Evaluate(@"D:\a.mp4", TimeSpan.FromMinutes(3), new TrackingSettings { MinimumDuration = TimeSpan.FromMinutes(1) }));

    [Fact] public void Unknown_duration_means_wait() =>
        Assert.Equal(SkipReason.DurationUnknown, TrackingPolicy.Evaluate(@"D:\a.mkv", TimeSpan.Zero, Defaults));

    [Fact] public void Extension_not_enabled_is_skipped()
    {
        var s = new TrackingSettings { AllowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mkv" } };
        Assert.Equal(SkipReason.UnsupportedExtension, TrackingPolicy.Evaluate(@"D:\a.mp4", Long, s));
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate(@"D:\a.MKV", Long, s));
    }

    [Theory]
    [InlineData("https://example.com/video.mp4")]
    [InlineData("rtsp://camera/stream.mkv")]
    public void Streams_are_never_tracked(string url) =>
        Assert.Equal(SkipReason.StreamOrUrl, TrackingPolicy.Evaluate(url, Long, Defaults));

    [Fact] public void Audio_and_images_are_skipped()
    {
        Assert.Equal(SkipReason.UnsupportedExtension, TrackingPolicy.Evaluate(@"D:\song.mp3", Long, Defaults));
        Assert.Equal(SkipReason.UnsupportedExtension, TrackingPolicy.Evaluate(@"D:\pic.jpg", Long, Defaults));
    }

    [Fact] public void Nothing_playing() =>
        Assert.Equal(SkipReason.NothingPlaying, TrackingPolicy.Evaluate(null, Long, Defaults));

    [Fact] public void Watched_folders_limit_tracking()
    {
        var s = new TrackingSettings { WatchedFolders = new[] { @"D:\Movies", @"E:\Series" } };
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate(@"D:\Movies\Sci-Fi\a.mkv", Long, s));
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate(@"e:\series\a.mkv", Long, s));
        Assert.Equal(SkipReason.OutsideWatchedFolders, TrackingPolicy.Evaluate(@"D:\Downloads\a.mkv", Long, s));
        Assert.Equal(SkipReason.OutsideWatchedFolders, TrackingPolicy.Evaluate(@"D:\MoviesOld\a.mkv", Long, s)); // not a prefix match
    }

    [Fact] public void Watched_folders_with_unknown_path_do_not_track() =>
        Assert.Equal(SkipReason.PathUnknown,
            TrackingPolicy.Evaluate("a.mkv", Long, new TrackingSettings { WatchedFolders = new[] { @"D:\Movies" } }));

    [Fact] public void Streams_can_be_enabled()
    {
        var on = new TrackingSettings { TrackStreams = true };
        const string url = "http://host.example/serial/Show/s01/Show.S01E01.mkv?md5=abc&expires=1";
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate(url, Long, on));
        Assert.Equal(SkipReason.TooShort, TrackingPolicy.Evaluate(url, TimeSpan.FromMinutes(2), on));
        Assert.Equal(SkipReason.DurationUnknown, TrackingPolicy.Evaluate(url, TimeSpan.Zero, on));
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate("https://host.example/watch.php?id=7", Long, on)); // no extension needed
    }

    [Fact] public void Enabled_streams_ignore_watched_folders()
    {
        var s = new TrackingSettings { TrackStreams = true, WatchedFolders = new[] { @"D:\Movies" } };
        Assert.Equal(SkipReason.None, TrackingPolicy.Evaluate("https://host.example/a/Movie.2014.mkv", Long, s));
        Assert.Equal(SkipReason.OutsideWatchedFolders, TrackingPolicy.Evaluate(@"D:\Other\a.mkv", Long, s));
    }
}

using Markt.Core;
using Markt.Identification;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

public class StatusPresenterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 19, 20, 0, 0, TimeSpan.Zero);

    private static readonly MediaIdentity Movie = new(new MovieTarget(1), "Interstellar", 2014);
    private static readonly MediaIdentity Episode = new(new EpisodeTarget(2), "Breaking Bad", 2008, 1, 3, "...And the Bag's in the River", 99);

    private readonly StatusPresenter _p = new();
    private readonly List<UserNotification> _toasts = new();
    private readonly List<TrayState> _tray = new();

    public StatusPresenterTests()
    {
        _p.NotificationRaised += _toasts.Add;
        _p.TrayChanged += _tray.Add;
    }

    private static IdentificationReport Identified(MediaIdentity i, string source = "auto", double? conf = 100) =>
        new(1, new Markt.Core.Identified(i, conf, source));

    private static NoticeKindHolder N(NoticeKind k, MediaIdentity? i = null, string? d = null) => new(new CoordinatorNotice(k, i, d));
    private sealed record NoticeKindHolder(CoordinatorNotice Notice);

    private static PollResult Playing(double sec = 5) => new(PollStatus.Ok, new PlayerSnapshot(
        1, 100, PlayState.Playing, TimeSpan.FromSeconds(sec), TimeSpan.FromMinutes(40), "x.mkv - PotPlayer"));

    [Fact]
    public void Movie_gets_one_toast_that_shows_identification_and_sync_separately()
    {
        _p.OnIdentification(Identified(Movie), T0);
        Assert.Empty(_toasts);                                         // waits for Trakt's answer: one calm toast, not two
        _p.OnNotice(N(NoticeKind.SyncActive, Movie).Notice, T0.AddSeconds(1));

        var t = Assert.Single(_toasts);
        Assert.Equal("Interstellar (2014)", t.Title);
        Assert.Null(t.Subtitle);
        Assert.Equal(new[] { "✓ Successfully identified", "Trakt synchronization active" }, t.Lines);
        Assert.Equal(4, t.DisplaySeconds);
        Assert.Equal(Movie, t.Identity);                               // the popup uses this to show the poster
    }

    [Fact]
    public void Episode_toast_shows_the_episode_line_and_scrobbling()
    {
        _p.OnIdentification(Identified(Episode), T0);
        _p.OnNotice(N(NoticeKind.SyncActive, Episode).Notice, T0);
        var t = Assert.Single(_toasts);
        Assert.Equal("Breaking Bad", t.Title);
        Assert.Equal("S01E03 – ...And the Bag's in the River", t.Subtitle);
        Assert.Equal(new[] { "✓ Successfully identified", "Scrobbling active" }, t.Lines);
    }

    [Fact]
    public void Trakt_outage_after_identification_is_reported_next_to_the_identification()
    {
        _p.OnIdentification(Identified(Movie), T0);
        _p.OnNotice(N(NoticeKind.SyncUnavailable).Notice, T0.AddSeconds(1));
        var t = Assert.Single(_toasts);
        Assert.Equal(new[] { "✓ Identified successfully", "⚠ Trakt connection unavailable" }, t.Lines);
        Assert.Equal("Interstellar (2014)", t.Title);
    }

    [Fact]
    public void Failed_identification_says_nothing_was_sent()
    {
        _p.OnIdentification(new IdentificationReport(1, new Unidentified("x")), T0);
        var t = Assert.Single(_toasts);
        Assert.Equal("Unknown video", t.Title);
        Assert.Equal(new[] { "No matching movie or episode found.", "Nothing was sent to your Trakt watch history." }, t.Lines);
    }

    [Fact]
    public void Ignored_content_never_gets_a_toast()
    {
        foreach (var reason in new[] { SkipReason.TooShort, SkipReason.StreamOrUrl, SkipReason.UnsupportedExtension, SkipReason.IgnoredByUser })
            _p.OnIdentification(new IdentificationReport(1, new Skipped(reason)), T0);
        Assert.Empty(_toasts);
        Assert.StartsWith("Ignored:", _p.Dashboard.Identification);
    }

    [Fact]
    public void Polling_through_pause_and_resume_makes_no_noise()
    {
        _p.OnIdentification(Identified(Movie), T0);
        _p.OnNotice(N(NoticeKind.SyncActive).Notice, T0);
        _toasts.Clear();
        for (var i = 0; i < 20; i++) _p.OnPoll(Playing(i), SyncState.Active, T0.AddSeconds(i));
        for (var i = 0; i < 5; i++) _p.OnPoll(Playing(20), SyncState.Paused, T0.AddSeconds(20 + i));
        _p.OnPoll(Playing(25), SyncState.Active, T0.AddSeconds(26));
        Assert.Empty(_toasts);
    }

    [Fact]
    public void If_trakt_is_slow_the_toast_says_connecting_once_and_a_late_success_adds_nothing()
    {
        _p.OnIdentification(Identified(Movie), T0);
        _p.OnPoll(Playing(), SyncState.Idle, T0.AddSeconds(2));
        Assert.Empty(_toasts);
        _p.OnPoll(Playing(), SyncState.Idle, T0.AddSeconds(5));
        Assert.Equal("… Connecting to Trakt", Assert.Single(_toasts).Lines[1]);

        _p.OnNotice(N(NoticeKind.SyncActive).Notice, T0.AddSeconds(9));
        Assert.Single(_toasts);
    }

    [Fact]
    public void An_outage_is_announced_once_until_it_recovers()
    {
        _p.OnNotice(N(NoticeKind.SyncUnavailable).Notice, T0);
        _p.OnNotice(N(NoticeKind.SyncUnavailable).Notice, T0.AddMinutes(1));
        Assert.Single(_toasts);

        _p.OnNotice(N(NoticeKind.SyncActive).Notice, T0.AddMinutes(2));      // recovered
        _p.OnNotice(N(NoticeKind.SyncUnavailable).Notice, T0.AddMinutes(30)); // a new outage
        Assert.Equal(2, _toasts.Count);
    }

    [Fact]
    public void Tray_follows_the_state()
    {
        Assert.Equal(TrayState.Gray, _p.Tray);

        _p.SetConfirmationPending(true);
        Assert.Equal(TrayState.Yellow, _p.Tray);

        _p.OnIdentification(Identified(Movie), T0);                          // the prompt is answered
        _p.OnPoll(Playing(), SyncState.Active, T0.AddSeconds(1));
        Assert.Equal(TrayState.Green, _p.Tray);

        _p.OnPoll(Playing(), SyncState.Unavailable, T0.AddSeconds(2));
        Assert.Equal(TrayState.Red, _p.Tray);

        _p.OnPoll(new PollResult(PollStatus.Closed), SyncState.Idle, T0.AddSeconds(3));
        Assert.Equal(TrayState.Gray, _p.Tray);
        // grey in between: the prompt was answered but Trakt has not confirmed yet
        Assert.Equal(new[] { TrayState.Yellow, TrayState.Gray, TrayState.Green, TrayState.Red, TrayState.Gray }, _tray);
    }

    [Fact]
    public void Ignored_video_keeps_the_tray_grey()
    {
        _p.OnIdentification(new IdentificationReport(1, new Skipped(SkipReason.TooShort)), T0);
        _p.OnPoll(Playing(), SyncState.Idle, T0.AddSeconds(1));
        Assert.Equal(TrayState.Gray, _p.Tray);
    }

    [Fact]
    public void Watched_and_skipped_results_get_a_toast_but_live_update_trouble_does_not()
    {
        _p.OnNotice(N(NoticeKind.WatchedRecorded, Episode).Notice, T0);
        Assert.Equal(new[] { "✓ Marked as watched on Trakt" }, _toasts[0].Lines);

        _p.OnNotice(N(NoticeKind.NotMarkedWatched, Movie, "Only 6 of 31 min were actually played.").Notice, T0);
        Assert.Equal("Only 6 of 31 min were actually played.", _toasts[1].Lines[0]);

        _p.OnNotice(N(NoticeKind.LiveUpdateRejected, Movie, "HTTP 422 ...").Notice, T0);
        Assert.Equal(2, _toasts.Count);
    }

    [Fact]
    public void Dashboard_describes_the_identification_and_follows_the_player()
    {
        _p.OnIdentification(Identified(Episode, "auto", 100), T0);
        Assert.Equal("Breaking Bad", _p.Dashboard.Title);
        Assert.Equal("Identified automatically (100% match)", _p.Dashboard.Identification);
        Assert.Equal(Episode, _p.Dashboard.Identity);                 // the window loads artwork for this
        Assert.Equal(100, _p.Dashboard.Confidence);

        _p.OnNotice(N(NoticeKind.SyncActive).Notice, T0.AddSeconds(1));
        _p.OnPoll(Playing(125), SyncState.Active, T0.AddSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(125), _p.Dashboard.Position);
        Assert.Equal(TimeSpan.FromMinutes(40), _p.Dashboard.Duration);
        Assert.Equal(SyncState.Active, _p.Dashboard.Sync);
        Assert.Equal(T0.AddSeconds(1), _p.Dashboard.LastSuccessfulSync);

        _p.OnPoll(new PollResult(PollStatus.Closed), SyncState.Idle, T0.AddSeconds(3));
        Assert.Null(_p.Dashboard.Identity);
        Assert.Null(_p.Dashboard.Title);
        Assert.Equal(T0.AddSeconds(1), _p.Dashboard.LastSuccessfulSync);   // remembered after the player closes
    }

    [Theory]
    [InlineData("memory", "Remembered from an earlier confirmation")]
    [InlineData("confirmed", "Confirmed by you")]
    [InlineData("sequence", "Next-episode guess, confirmed by you")]
    public void Dashboard_explains_where_the_identification_came_from(string source, string expected)
    {
        _p.OnIdentification(Identified(Movie, source, null), T0);
        Assert.Equal(expected, _p.Dashboard.Identification);
    }

    [Fact]
    public void Toasts_render_as_plain_text_for_the_console_and_logs()
    {
        _p.OnIdentification(Identified(Episode), T0);
        _p.OnNotice(N(NoticeKind.SyncActive).Notice, T0);
        var text = _toasts[0].ToPlainText().Replace("\r\n", "\n");
        Assert.Equal("Breaking Bad\nS01E03 – ...And the Bag's in the River\n✓ Successfully identified\nScrobbling active", text);
    }
}

public class MarktSettingsTests
{
    [Fact]
    public void Defaults_match_the_agreed_behaviour()
    {
        var s = new MarktSettings();
        Assert.Equal(15, s.MinimumMinutes);
        Assert.True(s.TrackStreams);
        Assert.Equal(0.8, s.MinPlayedFraction);
        Assert.Empty(s.WatchedFolders);
        Assert.Contains(".mkv", s.Extensions);
        Assert.Contains(".mp4", s.Extensions);
        Assert.Equal(IdentifyModes.Popup, s.IdentifyMode);             // a small search popup is the default
        Assert.True(s.CloseToTray);

        var t = s.ToTracking();
        Assert.Equal(TimeSpan.FromMinutes(15), t.MinimumDuration);
        Assert.True(t.AllowedExtensions.Contains(".MKV"));         // case-insensitive
    }

    [Fact]
    public void Settings_survive_a_save_and_load_and_a_missing_file_gives_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonSettingsStore(path);
            Assert.Equal(new MarktSettings().MinimumMinutes, store.Load().MinimumMinutes);

            store.Save(new MarktSettings { MinimumMinutes = 25, TrackStreams = true, WatchedFolders = new[] { @"D:\Movies" }, Extensions = new[] { ".mkv" } });
            var back = store.Load();
            Assert.Equal(25, back.MinimumMinutes);
            Assert.True(back.TrackStreams);
            Assert.Equal(new[] { @"D:\Movies" }, back.WatchedFolders.ToArray());
            Assert.Equal(new[] { ".mkv" }, back.Extensions.ToArray());
            Assert.False(back.ToTracking().AllowedExtensions.Contains(".mp4"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void A_damaged_file_falls_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ this is not json");
            Assert.Equal(15, new JsonSettingsStore(path).Load().MinimumMinutes);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}

public class IdentifyModesTests
{
    [Theory]
    [InlineData("popup", "popup")]
    [InlineData("notify", "notify")]
    [InlineData(null, "popup")]
    [InlineData("", "popup")]
    [InlineData("window", "popup")]       // an unknown or edited value falls back to the default
    public void Unknown_values_mean_the_default(string? stored, string expected) =>
        Assert.Equal(expected, IdentifyModes.Normalize(stored));
}

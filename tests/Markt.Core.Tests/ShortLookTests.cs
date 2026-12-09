using Markt.Core;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

/// <summary>"Short looks": a video opened only to see whether you like it must not reach Trakt's "continue watching" list.</summary>
public class ShortLookTests
{
    private static Sim Look(double minutes = 5) =>
        new(new ScrobbleSettings { MinPlayedBeforeSending = TimeSpan.FromMinutes(minutes) });

    [Fact]
    public async Task Nothing_reaches_trakt_while_the_video_has_been_played_less_than_the_limit()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0);
        Assert.True(await sim.Identify());
        await sim.Watch(0, 240);                       // four minutes
        await sim.Tick(PlayState.Paused, 240);
        await sim.Tick(PlayState.Playing, 240);
        await sim.Close();

        Assert.Empty(sim.Sender.Calls);                // no start, no pause, no stop: nothing in "continue watching"
        Assert.Empty(sim.C.Pending);
        Assert.Equal(SyncState.Idle, sim.C.State);
    }

    [Fact]
    public async Task Everything_the_person_sees_is_unchanged_while_it_is_held_back()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();

        Assert.Equal(SyncState.Active, sim.C.State);                                   // the dashboard still says syncing
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.SyncActive);            // and the notification still comes
        Assert.Empty(sim.Sender.Calls);
    }

    [Fact]
    public async Task The_first_start_is_sent_when_the_limit_is_reached_and_the_rest_is_normal()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();

        await sim.Watch(0, 290);
        Assert.Empty(sim.Sender.Calls);
        await sim.Watch(290, 330);
        var start = Assert.Single(sim.Sender.Calls);
        Assert.Equal(ScrobbleAction.Start, start.Action);
        Assert.True(start.Progress > 10 && start.Progress < 15);                       // where the video is NOW, not where it started

        await sim.Watch(330, 2000);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Equal(ScrobbleAction.Stop, sim.Sender.Calls[^1].Action);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.WatchedRecorded);
    }

    [Fact]
    public async Task Jumping_around_does_not_count_as_playing()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 900);        // a jump of fifteen minutes in one step
        await sim.Tick(PlayState.Playing, 1800);
        await sim.Tick(PlayState.Playing, 2300);
        await sim.Close();

        Assert.Empty(sim.Sender.Calls);
    }

    [Fact]
    public async Task A_video_that_is_identified_late_is_sent_at_once_if_the_limit_has_passed()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Watch(0, 400);                       // identification took a long time (slow network)
        Assert.Empty(sim.Sender.Calls);

        await sim.Identify();
        Assert.Equal(ScrobbleAction.Start, Assert.Single(sim.Sender.Calls).Action);
    }

    [Fact]
    public async Task A_short_film_is_not_held_back_longer_than_a_quarter_of_its_length()
    {
        var sim = Look();
        await sim.Tick(PlayState.Playing, 0, dur: 600);   // ten minutes: a quarter is 150 s, less than the five-minute limit
        await sim.Identify();
        for (var p = 60; p <= 180; p += 60) await sim.Tick(PlayState.Playing, p, 600, seconds: 60);
        Assert.Contains(sim.Sender.Calls, c => c.Action == ScrobbleAction.Start);
    }

    [Fact]
    public async Task With_the_option_off_the_behaviour_is_exactly_as_before()
    {
        var sim = new Sim(new MarktSettings { IgnoreShortLooks = false }.ToScrobble());
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        Assert.Equal(ScrobbleAction.Start, Assert.Single(sim.Sender.Calls).Action);
    }

    [Fact]
    public void It_is_off_by_default_and_never_shorter_than_one_minute_when_on()
    {
        Assert.Equal(TimeSpan.Zero, new MarktSettings().ToScrobble().MinPlayedBeforeSending);             // off by default
        Assert.Equal(TimeSpan.FromMinutes(1), new MarktSettings { IgnoreShortLooks = true, ShortLookMinutes = 0 }.ToScrobble().MinPlayedBeforeSending);
        Assert.Equal(TimeSpan.FromMinutes(5), new MarktSettings { IgnoreShortLooks = true }.ToScrobble().MinPlayedBeforeSending);
    }

    [Fact]
    public async Task A_video_that_ends_without_an_identity_is_reported_with_what_was_watched()
    {
        var sim = new Sim();
        EndedUnidentified? ended = null;
        sim.C.EndedWithoutIdentity += e => ended = e;

        await sim.Tick(PlayState.Playing, 0);
        await sim.Watch(0, 2200);
        await sim.Tick(PlayState.Stopped, 0);

        Assert.NotNull(ended);
        Assert.Empty(sim.Sender.Calls);
        Assert.True(ended!.PlayedSeconds > 2000);
        Assert.True(ended.ProgressPercent > 80);
        Assert.False(ended.Completed);
    }
}

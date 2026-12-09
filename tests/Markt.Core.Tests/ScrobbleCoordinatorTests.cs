using Markt.Core;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

public sealed class FakeSender : IScrobbleSender
{
    public record Call(ScrobbleAction Action, ScrobbleTarget Target, double Progress);
    public List<Call> Calls { get; } = new();
    public Func<ScrobbleAction, double, ScrobbleResult>? Responder { get; set; }
    public Func<ScrobbleAction, ScrobbleResult> Respond { get; set; } = a => new ScrobbleResult(ScrobbleStatus.Ok, a == ScrobbleAction.Stop ? "scrobble" : a.ToString().ToLowerInvariant());

    public Task<ScrobbleResult> SendAsync(ScrobbleAction action, ScrobbleTarget target, double progress, CancellationToken ct)
    {
        Calls.Add(new Call(action, target, progress));
        return Task.FromResult(Responder is null ? Respond(action) : Responder(action, progress));
    }
}

public sealed class Sim
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 20, 0, 0, TimeSpan.Zero);
    public const double Dur = 2400; // 40 minutes
    public FakeSender Sender { get; } = new();
    public ScrobbleCoordinator C { get; }
    public List<CoordinatorNotice> Notices { get; } = new();
    public DateTimeOffset Now { get; private set; } = T0;
    public MediaIdentity Ident { get; } = new(new EpisodeTarget(777), "Killing Eve", 2018, 3, 1, "Slowly Slowly Catchy Monkey");

    public Sim(ScrobbleSettings? s = null, IPlayedLedger? ledger = null)
    {
        C = new ScrobbleCoordinator(Sender, s, ledger);
        C.Notice += Notices.Add;
    }

    public Task Tick(PlayState st, double pos, double dur = Dur, string title = "Show.S01E01.mkv - PotPlayer", double seconds = 1)
    {
        Now = Now.AddSeconds(seconds);
        return C.OnSnapshotAsync(new PlayerSnapshot(1, 100, st, TimeSpan.FromSeconds(pos), TimeSpan.FromSeconds(dur), title), Now);
    }

    public Task Close(double seconds = 1)
    {
        Now = Now.AddSeconds(seconds);
        return C.OnSnapshotAsync(null, Now);
    }

    /// <summary>Plays normally from one position to another in 60 s steps.</summary>
    public async Task Watch(double from, double to, string title = "Show.S01E01.mkv - PotPlayer")
    {
        for (var p = from + 60; p < to; p += 60) await Tick(PlayState.Playing, p, Dur, title, 60);
        await Tick(PlayState.Playing, to, Dur, title, Math.Max(1, to - Math.Floor((to - from - 1) / 60) * 60 - from));
    }

    public Task<bool> Identify() => C.SetIdentityAsync(C.CurrentSessionId!.Value, Ident);
}

public class ScrobbleCoordinatorTests
{
    [Fact]
    public async Task Unidentified_media_never_sends_anything()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Watch(0, 600);
        await sim.Tick(PlayState.Paused, 600);
        await sim.Tick(PlayState.Playing, 600);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Empty(sim.Sender.Calls);
        Assert.Empty(sim.C.Pending);
    }

    [Fact]
    public async Task Start_pause_resume_stop_follow_the_real_position()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        Assert.True(await sim.Identify());
        Assert.Equal(ScrobbleAction.Start, sim.Sender.Calls[0].Action);
        Assert.Equal(0, sim.Sender.Calls[0].Progress);
        Assert.Equal(SyncState.Active, sim.C.State);

        await sim.Watch(0, 1200); // 50%
        await sim.Tick(PlayState.Paused, 1200);
        Assert.Equal(ScrobbleAction.Pause, sim.Sender.Calls[^1].Action);
        Assert.Equal(50, sim.Sender.Calls[^1].Progress, 1);
        Assert.Equal(SyncState.Paused, sim.C.State);

        await sim.Tick(PlayState.Playing, 1200, seconds: 300); // long pause must not move progress
        Assert.Equal(ScrobbleAction.Start, sim.Sender.Calls[^1].Action);
        Assert.Equal(50, sim.Sender.Calls[^1].Progress, 1);

        await sim.Watch(1200, 2398);
        await sim.Tick(PlayState.Stopped, 0);
        var stop = sim.Sender.Calls[^1];
        Assert.Equal(ScrobbleAction.Stop, stop.Action);
        Assert.Equal(100, stop.Progress);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.WatchedRecorded);
        Assert.Equal(SyncState.Idle, sim.C.State);
        Assert.Empty(sim.C.Pending);
    }

    [Fact]
    public async Task Seek_burst_produces_a_single_update_after_it_settles()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 1);
        var before = sim.Sender.Calls.Count;

        await sim.Tick(PlayState.Playing, 600);   // seek
        await sim.Tick(PlayState.Playing, 900);   // seek again
        await sim.Tick(PlayState.Playing, 1200);  // and again
        await sim.Tick(PlayState.Playing, 1201);
        Assert.Equal(before, sim.Sender.Calls.Count); // still debouncing

        await sim.Tick(PlayState.Playing, 1202);
        await sim.Tick(PlayState.Playing, 1203);
        await sim.Tick(PlayState.Playing, 1204);
        Assert.Equal(before + 1, sim.Sender.Calls.Count);
        Assert.Equal(ScrobbleAction.Start, sim.Sender.Calls[^1].Action);
        Assert.InRange(sim.Sender.Calls[^1].Progress, 50, 51); // ~1203 s of 2400
    }

    [Fact]
    public async Task Seeking_to_the_end_does_not_mark_an_unwatched_video_as_watched()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 1);
        await sim.Tick(PlayState.Playing, 2395); // jump to the end
        await sim.Tick(PlayState.Playing, 2396);
        await sim.Tick(PlayState.Playing, 2397);
        await sim.Tick(PlayState.Stopped, 0);

        var stop = sim.Sender.Calls[^1];
        Assert.Equal(ScrobbleAction.Stop, stop.Action);
        Assert.True(stop.Progress < ScrobbleCoordinator.TraktWatchedPercent);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.NotMarkedWatched && n.Detail!.Contains("min"));
    }

    [Fact]
    public async Task Changing_the_played_fraction_takes_effect_without_a_restart()
    {
        var sim = new Sim();
        sim.C.UpdateSettings(new ScrobbleSettings { MinPlayedFraction = 0 });   // guard switched off in the settings page
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 1);
        await sim.Tick(PlayState.Playing, 2395);   // jump to the end
        await sim.Tick(PlayState.Playing, 2396);
        await sim.Tick(PlayState.Playing, 2397);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Equal(100, sim.Sender.Calls[^1].Progress);
        Assert.DoesNotContain(sim.Notices, n => n.Kind == NoticeKind.NotMarkedWatched);
    }

    [Fact]
    public async Task Resuming_where_you_stopped_counts_as_already_watched()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 1500); // PotPlayer resumed at 62%
        await sim.Identify();
        await sim.Watch(1500, 2397);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Equal(100, sim.Sender.Calls[^1].Progress);
        Assert.DoesNotContain(sim.Notices, n => n.Kind == NoticeKind.NotMarkedWatched);
    }

    /// <summary>Answers like Trakt: a stop at 80% or more is a scrobble (a watch), below that it only saves the position.</summary>
    private static void TraktLike(Sim sim)
    {
        sim.Sender.Respond = _ => new ScrobbleResult(ScrobbleStatus.Ok, "pause");
        sim.Sender.Responder = (a, p) => new ScrobbleResult(ScrobbleStatus.Ok, a == ScrobbleAction.Stop && p >= 80 ? "scrobble" : a == ScrobbleAction.Stop ? "pause" : a.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task Skipping_to_the_end_twice_is_never_a_watch_when_the_player_resumes_at_the_end()
    {
        var sim = new Sim(ledger: new InMemoryPlayedLedger());
        TraktLike(sim);
        await sim.Tick(PlayState.Playing, 1);
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 2395);   // jump to the end, then close
        await sim.Close();
        Assert.True(!sim.Notices.Any(n => n.Kind == NoticeKind.WatchedRecorded), "first");

        sim.Notices.Clear();
        await sim.Tick(PlayState.Playing, 2395);   // next day PotPlayer resumes at the end
        await sim.Identify();
        await sim.Tick(PlayState.Playing, 2396);
        await sim.Close();
        Assert.True(!sim.Notices.Any(n => n.Kind == NoticeKind.WatchedRecorded), "second");
    }

    [Fact]
    public async Task Time_really_played_in_two_viewings_adds_up_to_a_watch()
    {
        var sim = new Sim(ledger: new InMemoryPlayedLedger());
        TraktLike(sim);
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 1500);                  // 62% really played, then closed
        await sim.Close();
        sim.Notices.Clear();

        await sim.Tick(PlayState.Playing, 1500);   // resumed there
        await sim.Identify();
        await sim.Watch(1500, 2397);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.WatchedRecorded);
    }

    [Fact]
    public async Task Closing_the_player_midway_saves_the_position_once()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 720);
        await sim.Close();
        var stops = sim.Sender.Calls.Where(c => c.Action == ScrobbleAction.Stop).ToList();
        Assert.Single(stops);
        Assert.Equal(30, stops[0].Progress, 1);
        Assert.Empty(sim.C.Pending);       // not finished: no reason to queue it
        Assert.Equal(SyncState.Idle, sim.C.State);
    }

    [Fact]
    public async Task Closing_before_one_percent_sends_no_stop_because_trakt_would_answer_422()
    {
        // Real log: "Trakt answered HTTP 422 to the final update at 0.7%". Trakt documents: below 1% a pause/stop is refused.
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 20);                 // 20 s of 40 min = 0.83%
        await sim.Close();

        Assert.DoesNotContain(sim.Sender.Calls, c => c.Action == ScrobbleAction.Stop);
        Assert.DoesNotContain(sim.Notices, n => n.Kind == NoticeKind.ItemRejected);
        Assert.Equal(SyncState.Idle, sim.C.State);
        Assert.Empty(sim.C.Pending);
    }

    [Fact]
    public async Task A_pause_before_one_percent_is_not_sent_but_start_is_always_allowed()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();                    // Start at 0%: allowed
        Assert.Equal(ScrobbleAction.Start, Assert.Single(sim.Sender.Calls).Action);
        await sim.Tick(PlayState.Paused, 10);    // 0.4%: Trakt would refuse
        Assert.Single(sim.Sender.Calls);
        await sim.Tick(PlayState.Playing, 10);   // resume = Start: sent
        Assert.Equal(ScrobbleAction.Start, sim.Sender.Calls[^1].Action);
        Assert.Equal(2, sim.Sender.Calls.Count);
    }

    [Fact]
    public async Task Failed_start_is_not_queued_and_recovers_on_the_next_success()
    {
        var sim = new Sim();
        sim.Sender.Respond = _ => new ScrobbleResult(ScrobbleStatus.ServerError);
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        Assert.Equal(SyncState.Unavailable, sim.C.State);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.SyncUnavailable);
        Assert.Empty(sim.C.Pending);

        sim.Sender.Respond = a => new ScrobbleResult(ScrobbleStatus.Ok, "start");
        await sim.Watch(0, 600);
        await sim.Tick(PlayState.Paused, 600);
        Assert.Equal(SyncState.Paused, sim.C.State);
    }

    [Fact]
    public async Task Finished_item_that_could_not_be_sent_is_kept_as_pending()
    {
        var sim = new Sim();
        var changes = 0;
        sim.C.PendingChanged += () => changes++;
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 2398);
        sim.Sender.Respond = _ => throw new HttpRequestException("offline");
        await sim.Tick(PlayState.Stopped, 0);

        var p = Assert.Single(sim.C.Pending);
        Assert.Equal(1, changes);                       // the host is told so it can save it
        Assert.Equal(100, p.ProgressPercent);
        Assert.Equal("Killing Eve", p.Identity.Title);
        Assert.Equal(SyncState.Unavailable, sim.C.State);
        Assert.Single(sim.C.TakePending());
        Assert.Empty(sim.C.Pending);
    }

    [Fact]
    public async Task Duplicate_answer_from_trakt_is_not_an_error()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 2398);
        sim.Sender.Respond = _ => new ScrobbleResult(ScrobbleStatus.Duplicate);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Empty(sim.C.Pending);
        Assert.Equal(SyncState.Idle, sim.C.State);
    }

    [Fact]
    public async Task Signed_out_stops_sending_and_keeps_finished_items()
    {
        var sim = new Sim();
        sim.Sender.Respond = _ => throw new NotSignedInException();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        Assert.Equal(SyncState.NeedsSignIn, sim.C.State);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.SignInRequired);

        var calls = sim.Sender.Calls.Count;
        await sim.Watch(0, 600);
        await sim.Tick(PlayState.Paused, 600);
        Assert.Equal(calls, sim.Sender.Calls.Count); // no more attempts while signed out

        await sim.Tick(PlayState.Playing, 600);
        await sim.Watch(600, 2398);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Single(sim.C.Pending);

        sim.C.NotifySignedIn();
        Assert.Equal(SyncState.Idle, sim.C.State);
    }

    [Fact]
    public async Task Rejected_live_updates_stop_but_the_final_update_is_still_tried()
    {
        var sim = new Sim();
        sim.Sender.Respond = _ => new ScrobbleResult(ScrobbleStatus.NotFound, HttpStatus: 404);
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.LiveUpdateRejected && n.Detail!.Contains("404"));

        var calls = sim.Sender.Calls.Count;
        await sim.Watch(0, 600);
        await sim.Tick(PlayState.Paused, 600);
        Assert.Equal(calls, sim.Sender.Calls.Count); // no more live updates for this video

        await sim.Tick(PlayState.Playing, 600);
        await sim.Watch(600, 2398);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Equal(calls + 1, sim.Sender.Calls.Count);
        Assert.Equal(ScrobbleAction.Stop, sim.Sender.Calls[^1].Action);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.ItemRejected && n.Detail!.Contains("404"));
        Assert.Empty(sim.C.Pending); // refused for good: not worth queuing
    }

    [Fact]
    public async Task A_rejected_live_update_does_not_stop_the_video_from_being_marked_watched()
    {
        var sim = new Sim();
        sim.Sender.Respond = a => a == ScrobbleAction.Stop
            ? new ScrobbleResult(ScrobbleStatus.Ok, "scrobble", HttpStatus: 201)
            : new ScrobbleResult(ScrobbleStatus.Rejected, HttpStatus: 422);
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 2398);
        await sim.Tick(PlayState.Stopped, 0);

        Assert.Equal(ScrobbleAction.Stop, sim.Sender.Calls[^1].Action);
        Assert.Equal(100, sim.Sender.Calls[^1].Progress);
        Assert.Contains(sim.Notices, n => n.Kind == NoticeKind.WatchedRecorded);
    }

    [Fact]
    public async Task Auto_advance_completes_the_first_episode_and_starts_a_fresh_unidentified_session()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0, title: "Show.S01E01.mkv - PotPlayer");
        var firstId = sim.C.CurrentSessionId!.Value;
        await sim.Identify();
        await sim.Watch(0, 2398, "Show.S01E01.mkv - PotPlayer");
        sim.Sender.Calls.Clear();

        await sim.Tick(PlayState.Playing, 0, dur: 1500, title: "Show.S01E02.mkv - PotPlayer", seconds: 2);
        Assert.Equal(ScrobbleAction.Stop, Assert.Single(sim.Sender.Calls).Action);
        Assert.Equal(100, sim.Sender.Calls[0].Progress);

        Assert.NotEqual(firstId, sim.C.CurrentSessionId);
        Assert.False(await sim.C.SetIdentityAsync(firstId, sim.Ident)); // late answer for the old file is ignored
        await sim.Tick(PlayState.Playing, 5, dur: 1500, title: "Show.S01E02.mkv - PotPlayer");
        Assert.Single(sim.Sender.Calls);                                 // new file is still unidentified: nothing sent
    }

    [Fact]
    public async Task Identity_for_a_finished_session_is_ignored()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        var id = sim.C.CurrentSessionId!.Value;
        await sim.Tick(PlayState.Stopped, 0);
        Assert.False(await sim.C.SetIdentityAsync(id, sim.Ident));
        Assert.Empty(sim.Sender.Calls);
    }

    [Fact]
    public async Task Master_switch_off_sends_and_queues_nothing()
    {
        var sim = new Sim { };
        sim.C.SyncEnabled = false;
        await sim.Tick(PlayState.Playing, 0);
        await sim.Identify();
        await sim.Watch(0, 2398);
        await sim.Tick(PlayState.Stopped, 0);
        Assert.Empty(sim.Sender.Calls);
        Assert.Empty(sim.C.Pending);
    }

    [Fact]
    public async Task Identification_arriving_later_starts_the_scrobble_at_the_current_position()
    {
        var sim = new Sim();
        await sim.Tick(PlayState.Playing, 0);
        await sim.Watch(0, 300); // identification took a while
        await sim.Identify();
        var call = Assert.Single(sim.Sender.Calls);
        Assert.Equal(ScrobbleAction.Start, call.Action);
        Assert.Equal(12.5, call.Progress, 1);
    }
}

using Markt.PotPlayer;
using Xunit;

public class PlaybackMonitorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static PlayerSnapshot S(PlayState st, double pos, double dur = 7200, string t = "a.mkv - PotPlayer") =>
        new(1, 100, st, TimeSpan.FromSeconds(pos), TimeSpan.FromSeconds(dur), t);

    [Fact]
    public void Start_Pause_Resume_Stop()
    {
        var m = new PlaybackMonitor();
        Assert.Contains(m.Observe(S(PlayState.Playing, 0), T0), e => e is PlaybackStarted);
        Assert.Single(m.Observe(S(PlayState.Paused, 5), T0.AddSeconds(5)), e => e is PlaybackPaused);
        Assert.Single(m.Observe(S(PlayState.Playing, 5), T0.AddSeconds(60)), e => e is PlaybackResumed);
        Assert.Single(m.Observe(S(PlayState.Stopped, 0), T0.AddSeconds(65)), e => e is PlaybackStopped);
    }

    [Fact]
    public void Normal_playback_is_not_a_seek()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 10), T0);
        Assert.DoesNotContain(m.Observe(S(PlayState.Playing, 11), T0.AddSeconds(1)), e => e is PlaybackSeeked);
    }

    [Fact]
    public void Forward_and_backward_seeks_detected()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 10), T0);
        Assert.Single(m.Observe(S(PlayState.Playing, 600), T0.AddSeconds(1)), e => e is PlaybackSeeked);
        Assert.Single(m.Observe(S(PlayState.Playing, 20), T0.AddSeconds(2)), e => e is PlaybackSeeked);
    }

    [Fact]
    public void Paused_position_does_not_drift_with_wall_clock()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Paused, 100), T0);
        Assert.DoesNotContain(m.Observe(S(PlayState.Paused, 100), T0.AddMinutes(10)), e => e is PlaybackSeeked);
        Assert.Contains(m.Observe(S(PlayState.Paused, 500), T0.AddMinutes(11)), e => e is PlaybackSeeked);
    }

    [Fact]
    public void Stop_near_end_is_completion()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 7198), T0);
        Assert.Contains(m.Observe(S(PlayState.Stopped, 0), T0.AddSeconds(2)), e => e is PlaybackCompleted);
    }

    [Fact]
    public void Window_gone_while_playing_reports_PlayerClosed_with_last_position()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 300), T0);
        var ev = Assert.IsType<PlayerClosed>(Assert.Single(m.Observe(null, T0.AddSeconds(1))));
        Assert.Equal(TimeSpan.FromSeconds(300), ev.Position);
    }

    [Fact]
    public void Switching_file_emits_stop_changed_start()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 1000, 7200, "a.mkv - PotPlayer"), T0);
        var ev = m.Observe(S(PlayState.Playing, 1, 3000, "b.mkv - PotPlayer"), T0.AddSeconds(1));
        Assert.IsType<PlaybackStopped>(ev[0]);
        Assert.IsType<MediaChanged>(ev[1]);
        Assert.IsType<PlaybackStarted>(ev[2]);
    }

    // Regression from the real-PotPlayer probe log: episode ended at 42:38/42:39, then the next episode auto-started.
    [Fact]
    public void Auto_advance_at_end_reports_completed_not_stopped()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 2558, 2559, "Show.S03E01.mp4 - PotPlayer"), T0);
        var ev = m.Observe(S(PlayState.Playing, 0, 2568, "Show.S03E02.mp4 - PotPlayer"), T0.AddSeconds(3));
        Assert.IsType<PlaybackCompleted>(ev[0]);
        Assert.IsType<MediaChanged>(ev[1]);
        Assert.IsType<PlaybackStarted>(ev[2]);
    }

    [Fact]
    public void Switching_file_midway_is_still_stopped()
    {
        var m = new PlaybackMonitor();
        m.Observe(S(PlayState.Playing, 600, 2559, "Show.S03E01.mp4 - PotPlayer"), T0);
        var ev = m.Observe(S(PlayState.Playing, 0, 2568, "Show.S03E02.mp4 - PotPlayer"), T0.AddSeconds(1));
        Assert.IsType<PlaybackStopped>(ev[0]);
    }
}

namespace Markt.PotPlayer;

/// <summary>
/// Pure state machine: feed it successive polls, get semantic events. No timers or I/O, so it is
/// fully unit-testable. Position always comes from PotPlayer; wall-clock deltas are used ONLY to
/// decide whether a position jump is a seek, never to compute progress.
/// </summary>
public sealed class PlaybackMonitor
{
    private readonly TimeSpan _seekTolerance;
    private readonly TimeSpan _completionEpsilon;
    private PlayerSnapshot? _last;
    private DateTimeOffset _lastAt;
    private bool _playerSeen;

    public PlaybackMonitor(TimeSpan? seekTolerance = null, TimeSpan? completionEpsilon = null)
    {
        _seekTolerance = seekTolerance ?? TimeSpan.FromSeconds(3);
        _completionEpsilon = completionEpsilon ?? TimeSpan.FromSeconds(2);
    }

    public IReadOnlyList<PlaybackEvent> Observe(PlayerSnapshot? now, DateTimeOffset at)
    {
        var events = new List<PlaybackEvent>();

        if (now is null)
        {
            if (_last is { State: not PlayState.Stopped } l)
                events.Add(new PlayerClosed(l.Position, l.Duration, l.WindowTitle));
            _last = null;
            _playerSeen = false;
            return events;
        }

        if (!_playerSeen) { events.Add(new PlayerOpened(now.ProcessId)); _playerSeen = true; }

        var prev = _last;
        var wasActive = prev is { State: not PlayState.Stopped };
        var isActive = now.State != PlayState.Stopped;

        if (!wasActive && isActive)
        {
            events.Add(new PlaybackStarted(now.Position, now.Duration, now.WindowTitle));
        }
        else if (wasActive && !isActive)
        {
            events.Add(EndOfItem(prev!, at));
        }
        else if (wasActive && isActive)
        {
            var p = prev!;
            if (IsMediaSwitch(p, now))
            {
                events.Add(EndOfItem(p, at)); // auto-advance to next episode at the end counts as completed
                events.Add(new MediaChanged(now.Position, now.Duration, now.WindowTitle));
                events.Add(new PlaybackStarted(now.Position, now.Duration, now.WindowTitle));
            }
            else
            {
                if (p.State == PlayState.Playing && now.State == PlayState.Paused)
                    events.Add(new PlaybackPaused(now.Position, now.Duration, now.WindowTitle));
                else if (p.State == PlayState.Paused && now.State == PlayState.Playing)
                    events.Add(new PlaybackResumed(now.Position, now.Duration, now.WindowTitle));

                var expected = p.State == PlayState.Playing ? p.Position + (at - _lastAt) : p.Position;
                if ((now.Position - expected).Duration() > _seekTolerance)
                    events.Add(new PlaybackSeeked(p.Position, now.Position, now.Duration, now.WindowTitle));
            }
        }

        _last = now;
        _lastAt = at;
        return events;
    }

    /// <summary>Completed if the previous item was within epsilon (plus the poll gap) of its end, else Stopped.</summary>
    private PlaybackEvent EndOfItem(PlayerSnapshot p, DateTimeOffset at)
    {
        var nearEnd = p.Duration > TimeSpan.Zero &&
                      p.Duration - p.Position <= _completionEpsilon + (at - _lastAt);
        return nearEnd
            ? new PlaybackCompleted(p.Duration, p.Duration, p.WindowTitle)
            : new PlaybackStopped(p.Position, p.Duration, p.WindowTitle);
    }

    private static bool IsMediaSwitch(PlayerSnapshot a, PlayerSnapshot b)
    {
        var durationChanged = a.Duration > TimeSpan.Zero && b.Duration > TimeSpan.Zero &&
                              (a.Duration - b.Duration).Duration() > TimeSpan.FromSeconds(1);
        var titleChanged = !string.Equals(StripTitle(a.WindowTitle), StripTitle(b.WindowTitle),
                                          StringComparison.OrdinalIgnoreCase);
        return durationChanged || titleChanged;
    }

    private static string StripTitle(string? t) => PotPlayerTitle.Strip(t);
}

namespace Markt.PotPlayer;

public abstract record PlaybackEvent(TimeSpan Position, TimeSpan Duration, string? WindowTitle);
public sealed record PlayerOpened(int ProcessId) : PlaybackEvent(TimeSpan.Zero, TimeSpan.Zero, null);
public sealed record MediaChanged(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
public sealed record PlaybackStarted(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
public sealed record PlaybackPaused(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
public sealed record PlaybackResumed(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
public sealed record PlaybackSeeked(TimeSpan From, TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
public sealed record PlaybackStopped(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
/// <summary>Stopped at (or within epsilon of) the end of the file.</summary>
public sealed record PlaybackCompleted(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);
/// <summary>Player vanished while media was active; carries last-known values.</summary>
public sealed record PlayerClosed(TimeSpan Position, TimeSpan Duration, string? WindowTitle) : PlaybackEvent(Position, Duration, WindowTitle);

namespace Markt.PotPlayer;

public enum PlayState { Stopped, Paused, Playing }

/// <summary>One poll of a PotPlayer window.</summary>
public sealed record PlayerSnapshot(
    nint WindowHandle, int ProcessId, PlayState State,
    TimeSpan Position, TimeSpan Duration, string? WindowTitle);

/// <summary>
/// Closed = no PotPlayer window exists.
/// Busy   = the window exists but did not answer in time (buffering a stream, loading, seeking): NOT closed.
/// Ok     = <see cref="PollResult.Snapshot"/> is valid.
/// </summary>
public enum PollStatus { Closed, Busy, Ok }

public sealed record PollResult(PollStatus Status, PlayerSnapshot? Snapshot = null);

public interface IPotPlayerSource
{
    PollResult Poll();
}
